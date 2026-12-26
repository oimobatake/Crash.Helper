using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal sealed class LevelTimerService
    {
        private Session session;
        private readonly Func<RuntimeMemory, bool> takeDeathReset;

        internal LevelTimerService(Func<RuntimeMemory, bool> takeDeathReset)
            => this.takeDeathReset = takeDeathReset;

        // The form only reads published display data. The worker owns all engine reads and run state.
        internal LevelTimerDisplay Display => session == null ? null : Volatile.Read(ref session.Display);

        internal void Configure(Process process, GameMemoryProfile profile, bool enabled, LevelTimerSplitTriggers splits, bool deathReset)
        {
            if (!enabled || profile?.EnabledDisplay == null || profile.Restart == null || profile.Respawn == null)
                process = null;
            if (process != null && session?.Id == process.Id)
            {
                session.SetOptions(splits, deathReset);
                return;
            }
            Stop();
            if (process != null) session = new Session(process, profile, splits, deathReset, takeDeathReset);
        }

        internal void Stop()
        {
            session?.Cancel();
            session = null;
        }

        internal void ExpectRestart() => session?.ExpectRestart();

        private sealed class Session
        {
            private static readonly long ScanInterval = Stopwatch.Frequency / 4;
            private const LevelTimerSplitTriggers CheckpointSplits = LevelTimerSplitTriggers.PassCheckpointCrates | LevelTimerSplitTriggers.BreakCheckpointCrates;
            private const LevelTimerSplitTriggers RewardSplits = LevelTimerSplitTriggers.CollectCrystals | LevelTimerSplitTriggers.CollectGems;
            private const uint PowerCrystal = 0x200, Gems = 0x1FE;
            private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
            private readonly HashSet<int> intactCheckpoints = new HashSet<int>();
            private LevelTimerRun run;
            private LevelTimerCheckpoint[] checkpoints = Array.Empty<LevelTimerCheckpoint>();
            private LevelTimerCompletion completion;
            private long nextScan;
            private string lastMap;
            private long lastInstance, entryTime;
            private bool screenWasUp, entryPending, sawUnload;
            private long restartRequest;
            private float[] previousPosition;
            private long previousSample;
            private uint? lastRewards;
            private bool? lastPlatform;
            private int? lastMasks;
            private int requestedSplits;
            private LevelTimerSplitTriggers splits;
            private bool deathReset, waitingForRespawn, sawCrashOneBonus;
            private DeathSequenceTimings deathSignals;
            private long readyActor;
            internal readonly int Id;
            internal LevelTimerDisplay Display;

            private readonly Func<RuntimeMemory, bool> takeDeathReset;
            private bool discardDeathReset = true;

            internal Session(Process process, GameMemoryProfile profile, LevelTimerSplitTriggers triggers, bool deathReset,
                Func<RuntimeMemory, bool> takeDeathReset)
            {
                this.takeDeathReset = takeDeathReset;
                Id = process.Id;
                SetOptions(triggers, deathReset);
                var token = cancellation.Token;
                Task.Run(() => PollAsync(process, profile, token));
            }

            internal void Cancel() => cancellation.Cancel();
            internal void ExpectRestart() => Interlocked.Exchange(ref restartRequest, Stopwatch.GetTimestamp());
            internal void SetOptions(LevelTimerSplitTriggers triggers, bool deathReset)
            {
                Volatile.Write(ref requestedSplits, (int)triggers);
                Volatile.Write(ref this.deathReset, deathReset);
            }

            private async Task PollAsync(Process process, GameMemoryProfile profile, CancellationToken token)
            {
                try
                {
                    using (var memory = new RuntimeMemory(process, profile))
                    {
                        while (!token.IsCancellationRequested && !memory.Process.HasExited)
                        {
                            try { Sample(memory); }
                            catch (Win32Exception) { previousPosition = null; }
                            catch (InvalidOperationException) { previousPosition = null; }
                            catch (OverflowException) { previousPosition = null; }
                            await Task.Delay(15, token).ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(process, ex)) { }
                catch (Exception ex) { HelperLog.Error("Read Level Timer", ex); }
                finally { Volatile.Write(ref Display, null); }
            }

            private void Sample(RuntimeMemory memory)
            {
                var state = memory.ReadLevelTimerStage();
                if (state.Loading || state.Streaming || state.Instance == 0 || run == null ||
                    state.Instance != lastInstance || !SameMap(run.Map, state.Map))
                {
                    discardDeathReset = true;
                    memory.ResetCheckpointCache();
                    ResetDeathObservation();
                }
                long now = Stopwatch.GetTimestamp();
                UpdateSplitTriggers();

                // Observe the outgoing run before switching maps. Completion can be reported during the exit transition.
                var outgoing = run;
                bool crashOneVisit = outgoing != null && !outgoing.Finished &&
                    outgoing.Map.StartsWith("crash1/", StringComparison.OrdinalIgnoreCase) &&
                    (SameMap(outgoing.Map, state.Map) || string.IsNullOrEmpty(state.Map));
                if (crashOneVisit && state.Loading) outgoing.PauseForLoading(now);
                bool bonusActive = crashOneVisit && memory.IsLevelTimerBonusActive(completion);
                sawCrashOneBonus |= bonusActive;

                bool finished = run != null && !run.Finished && completion != null && memory.LevelTimerCompleted(completion, state.Map);
                if (finished && (state.Loading || !SameMap(run.Map, state.Map))) run.Finish(now);

                if (!ObserveStage(state, now))
                {
                    // Keep the last published time and splits until a new stage can start.
                    previousPosition = null;
                    if (finished)
                    {
                        outgoing.Finish(now);
                        Volatile.Write(ref Display, outgoing.GetDisplay(now));
                    }
                    else if (crashOneVisit && outgoing.IsPausedForLoading)
                    {
                        // The entrance pad can report completion during the return load.
                        sawCrashOneBonus |= SampleTeleports(memory, now, loading: true);
                        if (sawCrashOneBonus) Volatile.Write(ref Display, outgoing.GetDisplay(now));
                    }
                    return;
                }

                if (run == null && state.IsHub) return;

                bool runningHere = run != null && !run.Finished && SameMap(run.Map, state.Map);
                if (runningHere && run.IsPausedForLoading)
                {
                    run.ResumeAfterLoading(now, sawCrashOneBonus);
                    sawCrashOneBonus = bonusActive;
                }
                if (runningHere && !finished && WaitForRespawn(memory, state, now)) return;
                try
                {
                    if (runningHere) SampleRun(memory, state, now);
                }
                finally
                {
                    if (finished) outgoing.Finish(now);
                    Volatile.Write(ref Display, run?.GetDisplay(now));
                }
            }

            private void SampleRun(RuntimeMemory memory, LevelTimerStage state, long now)
            {
                bool scan = now >= nextScan && !state.Streaming;
                if (scan)
                {
                    nextScan = now + ScanInterval;
                    completion = memory.BindLevelTimerCompletion(run.Map, completion, HasSplit(LevelTimerSplitTriggers.Teleport));
                }
                SampleTeleports(memory, now);
                if (state.Streaming) previousPosition = null;
                else
                {
                    if (HasSplit(LevelTimerSplitTriggers.PassCheckpointCrates)) SampleCheckpoints(memory.LevelTimerPlayerPosition(), now);
                    // A broken box can be removed before the next scan finds its replacement.
                    if (HasSplit(LevelTimerSplitTriggers.BreakCheckpointCrates)) SampleCrateBreaks(memory, now);
                }
                if (scan && HasSplit(CheckpointSplits))
                {
                    var currentCheckpoints = memory.LevelTimerCheckpoints(HasSplit(LevelTimerSplitTriggers.BreakCheckpointCrates));
                    if (currentCheckpoints != null) checkpoints = currentCheckpoints;
                }
                if (HasSplit(RewardSplits) && AllowsRewardSplits(run.Map)) SampleRewards(memory.ReadLevelTimerRewards(run.Map), now);
                if (HasSplit(LevelTimerSplitTriggers.StepOnPlatforms)) SamplePlatform(memory.ReadLevelTimerPlatform(), now);
                if (HasSplit(LevelTimerSplitTriggers.Maskform)) SampleMasks(memory.ReadLevelTimerMasks(), now);
            }

            private bool SampleTeleports(RuntimeMemory memory, long now, bool loading = false)
            {
                if (!HasSplit(LevelTimerSplitTriggers.Teleport) || completion == null) return false;
                int count = memory.CountLevelTimerTeleports(completion, loading);
                for (int i = 0; i < count; i++) run.TouchTeleporter(now);
                return count != 0;
            }

            private void ResetDeathObservation()
            {
                deathSignals = null;
                readyActor = 0;
            }

            private bool SpecialDeathActive(RuntimeMemory memory)
            {
                // A mount can disappear during a sample. Keep the normal timer and splits running.
                try { return memory.SpecialDeathActive(ref deathSignals, ref readyActor); }
                catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException || ex is OverflowException)
                {
                    ResetDeathObservation();
                    return false;
                }
            }

            private bool WaitForRespawn(RuntimeMemory memory, LevelTimerStage state, long now)
            {
                if (!Volatile.Read(ref deathReset))
                {
                    waitingForRespawn = false;
                    discardDeathReset = true;
                    ResetDeathObservation();
                    return false;
                }
                bool checkpointDeath = false;
                if (!state.Streaming && state.Instance != 0)
                {
                    // Drop stale flags on entry, then retain each request until the player returns.
                    checkpointDeath = takeDeathReset(memory) && !discardDeathReset;
                    discardDeathReset = false;
                }
                bool died = checkpointDeath || memory.LocalPlayerDied() ||
                    (!state.Streaming && state.Instance != 0 && SpecialDeathActive(memory));
                if (!waitingForRespawn && !died) return false;
                waitingForRespawn = true;
                if (died || state.Streaming || state.Instance == 0 || memory.Player() == null) return true;

                // Start the next attempt on respawn, after the death animation and fade.
                Begin(state, now);
                return false;
            }

            private void UpdateSplitTriggers()
            {
                var requested = (LevelTimerSplitTriggers)Volatile.Read(ref requestedSplits);
                var changed = splits ^ requested;
                if ((changed & CheckpointSplits) != 0) nextScan = 0;
                if ((changed & LevelTimerSplitTriggers.PassCheckpointCrates) != 0) previousPosition = null;
                if ((changed & LevelTimerSplitTriggers.BreakCheckpointCrates) != 0) intactCheckpoints.Clear();
                if ((changed & RewardSplits) != 0) lastRewards = null;
                if ((changed & LevelTimerSplitTriggers.StepOnPlatforms) != 0) lastPlatform = null;
                if ((changed & LevelTimerSplitTriggers.Maskform) != 0) lastMasks = null;
                if ((changed & LevelTimerSplitTriggers.Teleport) != 0 && completion != null)
                {
                    completion.Teleporters.Clear();
                    completion.BonusPadStates.Clear();
                    completion.NextGoalScan = nextScan = 0;
                }
                splits = requested;
            }

            private bool HasSplit(LevelTimerSplitTriggers trigger) => (splits & trigger) != 0;

            private static bool AllowsRewardSplits(string map) =>
                map.StartsWith("crash2/", StringComparison.OrdinalIgnoreCase) ||
                map.StartsWith("crash3/", StringComparison.OrdinalIgnoreCase);

            private void SampleCrateBreaks(RuntimeMemory memory, long now)
            {
                foreach (var checkpoint in checkpoints)
                {
                    if (run.HasPassedCheckpoint(checkpoint.Id)) continue;
                    bool? broken = memory.ReadLevelTimerCrateBroken(checkpoint.Break);
                    if (broken == false) intactCheckpoints.Add(checkpoint.Id);
                    else if (broken == true && intactCheckpoints.Remove(checkpoint.Id)) run.PassCheckpoint(checkpoint.Id, now);
                }
            }

            private void SampleRewards(uint? current, long now)
            {
                if (!current.HasValue) return;
                uint collected = current.Value & ~(lastRewards ?? current.Value);
                lastRewards = current;
                if (HasSplit(LevelTimerSplitTriggers.CollectCrystals) && (collected & PowerCrystal) != 0) run.AddSplit("Crystal", now);
                if (!HasSplit(LevelTimerSplitTriggers.CollectGems)) return;
                for (uint gems = collected & Gems; gems != 0; gems &= gems - 1) run.CollectGem(now);
            }

            private void SamplePlatform(bool? current, long now)
            {
                if (!current.HasValue) return;
                if (current.Value && lastPlatform == false) run.StepOnPlatform(now);
                lastPlatform = current;
            }

            private void SampleMasks(int? current, long now)
            {
                if (!current.HasValue) return;
                if (current == 3 && lastMasks.HasValue && lastMasks < 3) run.EnterMaskform(now);
                lastMasks = current;
            }

            private bool ObserveStage(LevelTimerStage state, long now)
            {
                if (state.Loading && !screenWasUp)
                {
                    entryPending = true;
                    entryTime = 0;
                }
                if (!state.Loading && screenWasUp) entryTime = now;
                screenWasUp = state.Loading;

                // The streaming level can disappear before the loading screen opens.
                // Keep this edge even if the game later reuses the same instance address.
                if (lastInstance != 0 && state.Instance == 0 && (state.Streaming || state.Loading))
                {
                    if (!entryPending) entryTime = 0;
                    entryPending = true;
                    sawUnload = true;
                }
                if (state.Loading || string.IsNullOrEmpty(state.Map)) return false;

                bool mapChanged = lastMap != null && !SameMap(state.Map, lastMap);
                bool newInstance = state.Instance != 0 && lastInstance != 0 && state.Instance != lastInstance;
                long restart = Interlocked.Read(ref restartRequest);
                bool restartExpected = restart != 0 && now - restart < Stopwatch.Frequency * 10;
                bool resumingBonus = run?.IsPausedForLoading == true && sawCrashOneBonus && !mapChanged &&
                    state.Instance != 0 && state.Instance == lastInstance;
                bool reloaded = entryPending && (lastMap == null || (sawUnload && state.Instance != 0 && !resumingBonus) ||
                    (run?.Finished == true && entryTime != 0 && state.Instance != 0) || restartExpected);
                bool enteringStage = state.IsPlayableStage && (mapChanged || newInstance || reloaded);
                // The map path can change before the loading screen or streaming flags are set.
                if (state.Instance == 0 && (enteringStage || sawUnload)) return false;
                if (enteringStage)
                {
                    // Streaming can continue after the load-screen flag falls.
                    if (!waitingForRespawn || mapChanged)
                        Begin(state, entryPending && entryTime != 0 ? entryTime : now);
                    entryPending = false;
                    sawUnload = false;
                    Interlocked.Exchange(ref restartRequest, 0);
                }
                else if (mapChanged)
                {
                    if (run?.Finished != true) run = null;
                    entryPending = false;
                    sawUnload = false;
                }
                if (state.Instance != 0) lastInstance = state.Instance;
                else if (mapChanged) lastInstance = 0;
                lastMap = state.Map;
                if (entryPending && state.Instance != 0 && (resumingBonus || !state.Streaming))
                {
                    entryPending = false;
                    sawUnload = false;
                }

                return true;
            }

            private void Begin(LevelTimerStage state, long start)
            {
                run = new LevelTimerRun(state.Map, start);
                checkpoints = Array.Empty<LevelTimerCheckpoint>();
                intactCheckpoints.Clear();
                lastRewards = null;
                lastPlatform = null;
                lastMasks = null;
                completion = null;
                previousPosition = null;
                nextScan = 0;
                waitingForRespawn = false;
                ResetDeathObservation();
                sawCrashOneBonus = false;
                Volatile.Write(ref Display, LevelTimerDisplay.Reset);
            }

            private void SampleCheckpoints(float[] position, long now)
            {
                if (position != null && previousPosition != null && now - previousSample < Stopwatch.Frequency / 10)
                    PassCheckpoints(previousPosition, position, now);
                previousPosition = position;
                previousSample = now;
            }

            private void PassCheckpoints(float[] from, float[] position, long now)
            {
                List<Tuple<int, double>> crossings = null;
                foreach (var checkpoint in checkpoints)
                {
                    if (run.HasPassedCheckpoint(checkpoint.Id) ||
                        !LevelTimerRun.TryCheckpointCrossing(from, position, checkpoint.Position, out double fraction)) continue;
                    if (crossings == null) crossings = new List<Tuple<int, double>>();
                    crossings.Add(Tuple.Create(checkpoint.Id, fraction));
                }
                if (crossings == null) return;
                crossings.Sort((first, second) => first.Item2.CompareTo(second.Item2));
                foreach (var crossing in crossings)
                    run.PassCheckpoint(crossing.Item1, previousSample + (long)((now - previousSample) * crossing.Item2));
            }

            private static bool SameMap(string first, string second) =>
                string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }
    }
}
