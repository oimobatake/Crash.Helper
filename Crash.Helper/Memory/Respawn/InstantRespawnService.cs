using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class InstantRespawnService : IDisposable
    {
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        // A positive override is consumed by the native death animation graph.
        private static readonly byte[] ShortDuration = BitConverter.GetBytes(RuntimeMemory.ShortDeathDuration);
        private static readonly long ShortDurationBits = BitConverter.ToUInt32(ShortDuration, 0);
        private RuntimeMemory memory;
        private DeathAnimationVariable duration, bonusRound;
        private DeathSequenceTimings specialAnimations, giantBearTimings, incompleteTimings;
        private BonusFailureTiming bonusFailureTiming;
        private BonusCountPatch bonusCountPatch;
        private CheckpointFadePatch checkpointFadePatch;
        private readonly object checkpointLock = new object();

        internal bool TakeAutoRestart(RuntimeMemory reader) => TakeFlag(reader, autoRestart: true);
        internal bool TakeDeathReset(RuntimeMemory reader) => TakeFlag(reader, autoRestart: false);

        private bool TakeFlag(RuntimeMemory reader, bool autoRestart)
        {
            lock (checkpointLock)
            {
                if (checkpointFadePatch == null || reader.Process.Id != memory.Process.Id) return false;
                return checkpointFadePatch.TakeFlag(reader, autoRestart);
            }
        }

        private bool bonusFailureTimingApplied;
        private long nextSpecialLookup, nextBonusFailureLookup, nextGiantBearLookup;
        private byte[] original;
        private CancellationTokenSource cancellation;
        private Task worker;
        private int generation;
        private volatile bool disposed;

        internal Task ConfigureAsync(Process process, GameMemoryProfile profile, bool enabled, bool release = false,
            bool autoRestart = false, bool deathReset = false)
        {
            int version = Interlocked.Increment(ref generation);
            return Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (version != Volatile.Read(ref generation)) return;
                    bool available = !disposed && process != null && profile?.Respawn != null && !process.HasExited;
                    enabled &= available;
                    bool observe = available && (autoRestart || deathReset);
                    bool sameGame = available && memory != null && !memory.Process.HasExited &&
                        memory.Process.Id == process.Id && memory.Profile == profile;
                    if ((enabled || observe) && sameGame)
                    {
                        lock (checkpointLock)
                            checkpointFadePatch?.ConfigureFlags(autoRestart, deathReset);
                        if (enabled && worker != null && !worker.IsCompleted) return;
                        if (!enabled && checkpointFadePatch?.ObservingOnly == true) return;
                    }
                    if (cancellation != null)
                    {
                        cancellation.Cancel();
                        try { await worker.ConfigureAwait(false); }
                        catch (Exception ex) { HelperLog.Error("Stop instant respawn worker", ex); }
                        cancellation.Dispose(); cancellation = null; worker = null;
                    }
                    try
                    {
                        try
                        {
                            try { RestoreDuration(); }
                            finally { RestoreIncompleteTimings(); }
                        }
                        finally
                        {
                            try { RestoreTimings(specialAnimations); }
                            finally
                            {
                                try
                                {
                                    try { RestoreTimings(giantBearTimings); }
                                    finally { ResetBonusFailureTiming(); }
                                }
                                finally
                                {
                                    lock (checkpointLock)
                                        checkpointFadePatch?.Uninstall(preserveFlags: sameGame && observe);
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ProcessNative.ExitedDuringAccess(memory?.Process, ex)) { }
                    duration = null;
                    original = null;
                    specialAnimations = null;
                    giantBearTimings = incompleteTimings = null;
                    bonusFailureTiming = null;
                    bonusFailureTimingApplied = false;
                    nextSpecialLookup = nextBonusFailureLookup = nextGiantBearLookup = 0;
                    bonusRound = null;
                    if (memory != null && (disposed || release || memory.Process.HasExited ||
                        (process != null && (memory.Process.Id != process.Id || memory.Profile != profile))))
                    {
                        bonusCountPatch = null;
                        lock (checkpointLock) checkpointFadePatch = null;
                        memory.Retire();
                        memory = null;
                    }
                    if ((!enabled && !observe) || process.HasExited) return;
                    if (memory == null) memory = new RuntimeMemory(process, profile);
                    if (checkpointFadePatch == null)
                    {
                        var patch = new CheckpointFadePatch(memory);
                        patch.ConfigureFlags(autoRestart, deathReset);
                        lock (checkpointLock) checkpointFadePatch = patch;
                    }
                    checkpointFadePatch.Install(enabled);
                    if (!enabled) return;
                    cancellation = new CancellationTokenSource(); var token = cancellation.Token;
                    worker = Task.Run(async () =>
                    {
                        bool reported = false;
                        while (!token.IsCancellationRequested)
                        {
                            try
                            {
                                if (memory.Process.HasExited) break;
                                checkpointFadePatch.ClearInterruptedFade();
                                RestoreIncompleteTimings();
                                UpdateDuration();
                                UpdateSpecialAnimations();
                                memory.ShortenDeathPlayback(specialAnimations);
                                UpdateBonusFailureTiming();
                                UpdateGiantBearTimings();
                                reported = false;
                            }
                            catch (Exception ex) when (ProcessNative.ExitedDuringAccess(memory.Process, ex)) { break; }
                            catch (Win32Exception) { /* The variable store can disappear during a level transition. */ }
                            catch (InvalidOperationException ex)
                            {
                                if (!reported) HelperLog.Error("Resolve death animation duration", ex);
                                reported = true;
                            }
                            catch (Exception ex) { HelperLog.Error("Update instant respawn", ex); break; }
                            try { await Task.Delay(duration == null ? 100 : 32, token).ConfigureAwait(false); }
                            catch (OperationCanceledException) { break; }
                        }
                    });
                }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(process, ex)) { }
                finally { gate.Release(); }
            });
        }

        private void UpdateDuration()
        {
            if (duration == null || !memory.Matches(duration.Guards))
            {
                var next = memory.FindDeathAnimationDuration();
                if (next == null) return;
                if (!SameDuration(next) && original != null) RestoreDuration();
                duration = next;
            }
            if (memory.Number(duration.Address, 4) == ShortDurationBits) return;
            memory.WhilePaused(() =>
            {
                if (!memory.Matches(duration.Guards)) return;
                byte[] current = memory.Read(duration.Address, 4);
                if (BitConverter.ToUInt32(current, 0) == ShortDurationBits) return;
                if (!RuntimeMemory.Finite(BitConverter.ToSingle(current, 0))) return;
                original = current;
                memory.Write(duration.Address, ShortDuration);
            });
        }

        private void RestoreDuration()
        {
            if (original != null && !memory.Process.HasExited)
            {
                if (!memory.Matches(duration.Guards))
                {
                    var current = memory.FindDeathAnimationDuration();
                    if (SameDuration(current)) duration = current;
                    else if (StillOverridden(duration.Address, ShortDuration))
                        throw new InvalidOperationException("Cannot verify the death animation owner yet.");
                    else { duration = null; original = null; return; }
                }
                memory.WhilePaused(() =>
                {
                    if (!memory.Matches(duration.Guards))
                        throw new InvalidOperationException("The death animation owner changed during restoration.");
                    RestoreValue(duration.Address, ShortDuration, original);
                });
            }
            duration = null;
            original = null;
        }

        private bool StillOverridden(long address, byte[] shortened)
        {
            // An unloaded object has no setting to restore. A failed read of a live
            // allocation is different: keep its original value for the next attempt.
            if (ProcessNative.VirtualQueryEx(memory.Handle, new IntPtr(address), out var region,
                (UIntPtr)System.Runtime.InteropServices.Marshal.SizeOf(typeof(ProcessNative.Region))) != UIntPtr.Zero
                && region.State != 0x1000) return false;
            return memory.Number(address, 4) == BitConverter.ToUInt32(shortened, 0);
        }

        private void RestoreValue(long address, byte[] shortened, byte[] previous)
        {
            if (memory.Number(address, 4) != BitConverter.ToUInt32(shortened, 0)) return;
            memory.Write(address, previous);
            ProcessNative.Verify(memory.Handle, address, previous, "death animation timing");
        }

        private bool SameDuration(DeathAnimationVariable other) => other != null && duration != null &&
            other.Address == duration.Address && other.Definition == duration.Definition;

        private void UpdateSpecialAnimations()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextSpecialLookup) return;
            nextSpecialLookup = now + Stopwatch.Frequency / 2;
            if (specialAnimations != null)
            {
                if (memory.Matches(specialAnimations.OwnerGuards) && memory.Matches(specialAnimations.SettingGuards)) return;
                RestoreTimings(specialAnimations);
                specialAnimations = null;
            }
            if (bonusRound == null || !memory.Matches(bonusRound.Guards))
                bonusRound = memory.FindBonusRoundActive();
            var next = memory.FindSpecialDeathTimings(bonusRound);
            if (next != null && (next.Timings.Count == 0 || ApplyTimings(next) || next.HasPlayback))
                specialAnimations = next;
            checkpointFadePatch.BindDeathPosition(specialAnimations);
        }

        private void UpdateGiantBearTimings()
        {
            long now = Stopwatch.GetTimestamp();
            if (now < nextGiantBearLookup) return;
            nextGiantBearLookup = now + Stopwatch.Frequency / 2;
            // The chase belongs to the stage, independent of the player's current mount.
            if (giantBearTimings != null)
            {
                if (memory.Matches(giantBearTimings.OwnerGuards) && memory.Matches(giantBearTimings.SettingGuards)) return;
                RestoreTimings(giantBearTimings);
                giantBearTimings = null;
            }
            var next = memory.FindGiantBearDeathTimings();
            if (next != null && ApplyTimings(next)) giantBearTimings = next;
        }

        private void UpdateBonusFailureTiming()
        {
            if (bonusRound == null || !memory.Matches(bonusRound.Guards) || memory.Number(bonusRound.Address, 1) != 1)
            {
                ResetBonusFailureTiming();
                return;
            }
            bool died = memory.LocalPlayerDied();
            if (bonusFailureTimingApplied && !died) ResetBonusFailureTiming();
            if (bonusFailureTimingApplied) return;

            long now = Stopwatch.GetTimestamp();
            if (bonusFailureTiming == null && now >= nextBonusFailureLookup)
            {
                nextBonusFailureLookup = now + Stopwatch.Frequency / 2;
                bonusFailureTiming = memory.FindBonusFailureTiming();
                if (bonusFailureTiming?.Counters.Count == 3)
                {
                    try
                    {
                        if (bonusCountPatch == null) bonusCountPatch = new BonusCountPatch(memory);
                        bonusCountPatch.Configure(bonusFailureTiming, bonusRound);
                    }
                    catch (InvalidOperationException ex) { HelperLog.Error("Configure bonus failure tally", ex); }
                }
            }
            if (died && bonusFailureTiming != null)
            {
                bonusFailureTimingApplied = ApplyTimings(bonusFailureTiming.Delays, failureOnly: true);
                if (!bonusFailureTimingApplied) ResetBonusFailureTiming();
            }
        }

        private void ResetBonusFailureTiming()
        {
            try { bonusCountPatch?.Dispose(); }
            finally
            {
                if (bonusFailureTimingApplied) RestoreTimings(bonusFailureTiming.Delays);
            }
            bonusFailureTimingApplied = false;
            bonusFailureTiming = null;
        }

        private bool ApplyTimings(DeathSequenceTimings binding, bool failureOnly = false)
        {
            var changed = new DeathSequenceTiming[binding.Timings.Count];
            int written = 0;
            var pending = new DeathSequenceTimings();
            pending.SettingGuards.AddRange(binding.SettingGuards);
            pending.Timings.Capacity = changed.Length;
            memory.WhilePaused(() =>
            {
                if (!memory.Matches(binding.OwnerGuards) || !memory.Matches(binding.SettingGuards)) return;
                if (failureOnly && (!memory.Matches(bonusRound.Guards) || memory.Number(bonusRound.Address, 1) != 1 || !memory.LocalPlayerDied())) return;
                int count = 0;
                foreach (var clip in binding.Timings)
                    if (memory.Number(clip.Address, 4) == BitConverter.ToUInt32(clip.Original, 0))
                        changed[count++] = clip;
                // Record ownership before each write, including a write that may fail partway.
                incompleteTimings = pending;
                for (; written < count; written++)
                {
                    var clip = changed[written];
                    pending.Timings.Add(clip);
                    memory.Write(clip.Address, clip.Shortened);
                }
            });
            binding.Timings.Clear();
            binding.Timings.AddRange(pending.Timings);
            incompleteTimings = null;
            return written != 0;
        }

        private void RestoreIncompleteTimings()
        {
            if (incompleteTimings == null) return;
            RestoreTimings(incompleteTimings);
            incompleteTimings = null;
        }

        private void RestoreTimings(DeathSequenceTimings binding)
        {
            if (binding == null || binding.Timings.Count == 0 || memory.Process.HasExited) return;
            try
            {
                memory.WhilePaused(() =>
                {
                    if (!memory.Matches(binding.SettingGuards))
                    {
                        if (binding.Timings.Any(clip => StillOverridden(clip.Address, clip.Shortened)))
                            throw new InvalidOperationException("Cannot verify the death timing owner yet.");
                        return;
                    }
                    for (int i = binding.Timings.Count - 1; i >= 0; --i)
                    {
                        var clip = binding.Timings[i];
                        RestoreValue(clip.Address, clip.Shortened, clip.Original);
                        binding.Timings.RemoveAt(i);
                    }
                });
            }
            catch (Win32Exception) when (memory.Process.HasExited) { }
        }

        public void Dispose()
        {
            disposed = true;
            ConfigureAsync(null, null, false).GetAwaiter().GetResult();
        }
    }
}
