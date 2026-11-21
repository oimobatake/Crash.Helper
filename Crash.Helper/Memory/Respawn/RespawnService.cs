using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class RespawnService : IDisposable
    {
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        // A positive override is consumed by the native death animation graph.
        private static readonly byte[] ShortDuration = BitConverter.GetBytes(0.001f);
        private static readonly long ShortDurationBits = BitConverter.ToUInt32(ShortDuration, 0);
        private RuntimeMemory memory;
        private DeathAnimationDuration duration;
        private byte[] original;
        private CancellationTokenSource cancellation;
        private Task worker;
        private int generation;

        internal Task ConfigureAsync(Process process, GameMemoryProfile profile, bool enabled)
        {
            int version = Interlocked.Increment(ref generation);
            return Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (version != Volatile.Read(ref generation)) return;
                    enabled &= process != null && ReferenceEquals(profile, GameMemoryProfile.Steam);
                    if (enabled && memory != null && !memory.Process.HasExited && memory.Process.Id == process.Id && worker != null && !worker.IsCompleted) return;
                    if (cancellation != null)
                    {
                        cancellation.Cancel();
                        try { await worker.ConfigureAwait(false); }
                        catch (Exception ex) { HelperLog.Error("Stop instant respawn worker", ex); }
                        cancellation.Dispose(); cancellation = null; worker = null;
                    }
                    RestoreDuration();
                    memory?.Dispose(); memory = null;
                    if (!enabled) return;
                    memory = new RuntimeMemory(process);
                    cancellation = new CancellationTokenSource(); var token = cancellation.Token;
                    worker = Task.Run(async () =>
                    {
                        bool reported = false;
                        while (!token.IsCancellationRequested)
                        {
                            try
                            {
                                if (memory.Process.HasExited) break;
                                UpdateDuration(); reported = false;
                            }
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
                finally { gate.Release(); }
            });
        }

        private void UpdateDuration()
        {
            if (duration == null || !memory.Matches(duration.Guards))
            {
                var next = memory.FindDeathAnimationDuration();
                if (next == null) return;
                if (!SameDuration(next)) original = null;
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
            if (original != null)
            {
                try
                {
                    if (!memory.Process.HasExited)
                    {
                        memory.WhilePaused(() =>
                        {
                            if (!memory.Matches(duration.Guards))
                            {
                                var current = memory.FindDeathAnimationDuration();
                                if (!SameDuration(current)) return;
                                duration = current;
                            }
                            if (memory.Number(duration.Address, 4) == ShortDurationBits)
                                memory.Write(duration.Address, original);
                        });
                    }
                }
                catch (Win32Exception) when (memory.Process.HasExited) { }
            }
            duration = null;
            original = null;
        }

        private bool SameDuration(DeathAnimationDuration other) => other != null && duration != null &&
            other.Address == duration.Address && other.Definition == duration.Definition;

        public void Dispose() => ConfigureAsync(null, null, false).GetAwaiter().GetResult();
    }
}
