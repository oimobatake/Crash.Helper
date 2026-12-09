using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class PracticeDeathService : IDisposable
    {
        private readonly LevelRestart restart;
        private RuntimeMemory memory;
        private LevelTimerStage visit;
        private PracticeDeathAction action;
        private uint? initialRewards;
        private CheckpointSpawnerState[] checkpointProgress;
        private bool requested;
        private PracticeRetryCommand pendingRespawn;
        private LevelTimerCheckpoint[] crates;
        private int nextCrate;
        private long nextError;

        internal PracticeDeathService(LevelRestart restart) => this.restart = restart;

        internal void Refresh(Process process, GameMemoryProfile profile, PracticeDeathAction selected,
            Func<LevelTimerStage, bool> reload)
        {
            bool enabled = selected == PracticeDeathAction.RestartLevel ||
                (selected == PracticeDeathAction.RetryWithoutLoading && profile == GameMemoryProfile.Steam);
            if (process == null || profile?.Restart == null || !enabled)
            {
                Dispose();
                return;
            }
            try
            {
                if (memory?.Process.Id != process.Id || action != selected)
                {
                    Dispose();
                    memory = new RuntimeMemory(process, profile);
                    action = selected;
                }
                Sample(reload);
            }
            catch (Win32Exception) when (process.HasExited) { Dispose(); }
            catch (Win32Exception) { } // Scene data can be released between reads.
            catch (Exception ex) when (ex is InvalidOperationException || ex is OverflowException)
            {
                long now = Stopwatch.GetTimestamp();
                if (now >= nextError)
                {
                    nextError = now + Stopwatch.Frequency * 5;
                    HelperLog.Error("Prepare practice retry on death", ex);
                }
            }
        }

        private void Sample(Func<LevelTimerStage, bool> reload)
        {
            var stage = memory.ReadLevelTimerStage();
            if (!stage.IsPlayableStage || stage.Instance == 0 || !stage.IsSameVisit(visit)) ResetVisit(stage);
            if (!stage.IsPlayableStage || stage.Instance == 0 || stage.Loading || stage.Streaming) return;

            bool died = memory.LocalPlayerDied();
            if (action == PracticeDeathAction.RestartLevel)
            {
                if (died && !requested) requested = reload(stage);
                else if (!died && requested && memory.Player() != null) requested = false;
                return;
            }

            if (pendingRespawn != null)
            {
                if (!pendingRespawn.Completed) return;
                requested = pendingRespawn.Succeeded;
                pendingRespawn = null;
            }

            if (died)
            {
                if (requested) return;
                checkpointProgress = checkpointProgress ?? memory.CaptureCheckpointProgress();
                var command = memory.PreparePracticeRespawn(stage.Map, initialRewards, checkpointProgress);
                if (command == null || !restart.ExecutePracticeRetry(stage, command)) return;
                requested = true;
                pendingRespawn = command;
                crates = null;
                nextCrate = 0;
                return;
            }

            if (!requested)
            {
                if (!initialRewards.HasValue) initialRewards = memory.ReadLevelTimerRewards(stage.Map);
                if (checkpointProgress == null && memory.PositionSubject() != null)
                    checkpointProgress = memory.CaptureCheckpointProgress();
                return;
            }
            if (!restart.CanRestart || memory.Player() == null) return;

            if (crates == null)
            {
                var scan = memory.ScanLevelTimerCheckpoints(true, true);
                if (scan == null) return;
                crates = scan.Where(crate => crate.Break?.Spawner > 0).ToArray();
            }
            while (nextCrate < crates.Length)
            {
                var command = memory.PrepareCheckpointRebuild(stage.Map, crates[nextCrate].Break);
                if (command != null && !restart.ExecutePracticeRetry(stage, command)) return;
                nextCrate++;
                if (command != null) return;
            }
            requested = false;
            crates = null;
        }

        private void ResetVisit(LevelTimerStage stage)
        {
            visit = stage;
            initialRewards = null;
            checkpointProgress = null;
            requested = false;
            pendingRespawn = null;
            crates = null;
            nextCrate = 0;
        }

        public void Dispose()
        {
            memory?.Dispose();
            memory = null;
            ResetVisit(default);
        }
    }
}
