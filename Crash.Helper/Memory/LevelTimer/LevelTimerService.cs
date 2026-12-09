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

        // The form only reads published display data. The worker owns all engine reads and run state.
        internal LevelTimerDisplay Display => session == null ? null : Volatile.Read(ref session.Display);

        internal void Configure(Process process, GameMemoryProfile profile, bool enabled, LevelTimerSplitTriggers splits, bool autoResetAfterDeath)
        {
            if (!enabled || profile?.EnabledDisplay == null || profile.Restart == null || profile.Respawn == null)
                process = null;
            if (process != null && session?.Id == process.Id)
            {
                session.SetOptions(splits, autoResetAfterDeath);
                return;
            }
            Stop();
            if (process != null) session = new Session(process, profile, splits, autoResetAfterDeath);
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
            private int requestedSplits;
            private LevelTimerSplitTriggers splits;
            private bool autoResetAfterDeath, waitingForRespawn;
            internal readonly int Id;
            internal LevelTimerDisplay Display;

            internal Session(Process process, GameMemoryProfile profile, LevelTimerSplitTriggers triggers, bool autoResetAfterDeath)
            {
                Id = process.Id;
                SetOptions(triggers, autoResetAfterDeath);
                var token = cancellation.Token;
                Task.Run(() => PollAsync(process, profile, token));
            }

            internal void Cancel() => cancellation.Cancel();
            internal void ExpectRestart() => Interlocked.Exchange(ref restartRequest, Stopwatch.GetTimestamp());
            internal void SetOptions(LevelTimerSplitTriggers triggers, bool autoResetAfterDeath)
            {
                Volatile.Write(ref requestedSplits, (int)triggers);
                Volatile.Write(ref this.autoResetAfterDeath, autoResetAfterDeath);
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
                long now = Stopwatch.GetTimestamp();
                UpdateSplitTriggers();

                // Observe the outgoing run before switching maps. Completion can be reported during the exit transition.
                var outgoing = run;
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
                    return;
                }

                if (run == null && state.IsHub) return;

                if (run != null && !run.Finished && SameMap(run.Map, state.Map))
                {
                    if (!finished && WaitForRespawn(memory, state, now))
                    {
                        Volatile.Write(ref Display, LevelTimerDisplay.Reset);
                        return;
                    }
                    if (state.Streaming) previousPosition = null;
                    else
                    {
                        if (HasSplit(LevelTimerSplitTriggers.PassCheckpointCrates)) SampleCheckpoints(memory.LevelTimerPlayerPosition(), now);
                        // A broken box can be removed before the next scan finds its replacement.
                        if (HasSplit(LevelTimerSplitTriggers.BreakCheckpointCrates)) SampleCrateBreaks(memory, now);
                    }
                    if (now >= nextScan && !state.Streaming)
                    {
                        nextScan = now + ScanInterval;
                        if (HasSplit(CheckpointSplits))
                        {
                            var currentCheckpoints = memory.LevelTimerCheckpoints(HasSplit(LevelTimerSplitTriggers.BreakCheckpointCrates));
                            if (currentCheckpoints != null) checkpoints = currentCheckpoints;
                        }
                        completion = memory.BindLevelTimerCompletion(run.Map, completion);
                    }
                    if (HasSplit(RewardSplits) && AllowsRewardSplits(run.Map)) SampleRewards(memory.ReadLevelTimerRewards(run.Map), now);
                    if (HasSplit(LevelTimerSplitTriggers.StepOnPlatforms)) SamplePlatform(memory.ReadLevelTimerPlatform(), now);
                }
                if (finished) outgoing.Finish(now);
                Volatile.Write(ref Display, run?.GetDisplay(now));
            }

            private bool WaitForRespawn(RuntimeMemory memory, LevelTimerStage state, long now)
            {
                if (!waitingForRespawn && !Volatile.Read(ref autoResetAfterDeath)) return false;
                bool died = memory.LocalPlayerDied();
                if (!waitingForRespawn && !died) return false;
                waitingForRespawn = true;
                if (died || state.Streaming || memory.Player() == null) return true;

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
                bool reloaded = entryPending && (lastMap == null || (sawUnload && state.Instance != 0) ||
                    (run?.Finished == true && entryTime != 0 && state.Instance != 0) ||
                    (restart != 0 && now - restart < Stopwatch.Frequency * 10));
                bool enteringStage = state.IsPlayableStage && (mapChanged || newInstance || reloaded);
                // The map path can change before the loading screen or streaming flags are set.
                if (state.Instance == 0 && (enteringStage || sawUnload)) return false;
                if (enteringStage)
                {
                    // Streaming can continue after the load-screen flag falls.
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
                if (entryPending && !state.Streaming && state.Instance != 0)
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
                completion = null;
                previousPosition = null;
                nextScan = 0;
                waitingForRespawn = false;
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
