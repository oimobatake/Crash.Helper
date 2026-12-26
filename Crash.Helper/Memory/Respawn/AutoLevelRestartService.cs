using System;
using System.ComponentModel;
using System.Diagnostics;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class AutoLevelRestartService : IDisposable
    {
        private readonly Func<LevelTimerStage, bool> restart;
        private RuntimeMemory memory;
        private LevelTimerStage visit;
        private bool requested;
        private DeathSequenceTimings deathSignals;
        private long readyActor, nextError;

        private void ResetDeathObservation()
        {
            deathSignals = null;
            readyActor = 0;
        }

        private readonly Func<RuntimeMemory, bool> takeAutoRestart;
        private bool restartPending;

        internal AutoLevelRestartService(Func<LevelTimerStage, bool> restart, Func<RuntimeMemory, bool> takeAutoRestart)
        {
            this.restart = restart;
            this.takeAutoRestart = takeAutoRestart;
        }

        internal void Refresh(Process process, GameMemoryProfile profile, bool enabled)
        {
            if (!enabled || process == null || profile?.Restart == null)
            {
                Dispose();
                return;
            }

            try
            {
                if (memory?.Process.Id != process.Id)
                {
                    Dispose();
                    memory = new RuntimeMemory(process, profile);
                }

                var stage = memory.ReadLevelTimerStage();
                bool checkpointDeath = takeAutoRestart(memory);
                bool playable = stage.IsPlayableStage && stage.Instance != 0;
                // Discard stale requests across loads, including same-map restarts.
                if (!playable || stage.Loading || stage.Streaming || visit.Loading || visit.Streaming ||
                    !stage.IsSameVisit(visit))
                {
                    checkpointDeath = restartPending = false;
                    requested = false;
                    ResetDeathObservation();
                }
                visit = stage;
                if (!playable || stage.Loading || stage.Streaming) return;

                restartPending |= checkpointDeath;
                if (restartPending || memory.LocalPlayerDied() ||
                    (profile.Respawn != null && memory.SpecialDeathActive(ref deathSignals, ref readyActor)))
                {
                    if (!requested) requested = restart(stage);
                    // Retry a rejected restart even if the respawn has since completed.
                    if (requested) restartPending = false;
                }
                else if (requested && memory.Player() != null) requested = false;
            }
            catch (Win32Exception) when (process.HasExited) { Dispose(); }
            catch (Win32Exception) { } // Scene data can be released between reads.
            catch (Exception ex) when (ex is InvalidOperationException || ex is OverflowException)
            {
                long now = Stopwatch.GetTimestamp();
                if (now >= nextError)
                {
                    nextError = now + Stopwatch.Frequency * 5;
                    HelperLog.Error("Auto Level Restart", ex);
                }
            }
        }

        public void Dispose()
        {
            memory?.Dispose();
            memory = null;
            visit = default;
            restartPending = false;
            ResetDeathObservation();
            requested = false;
        }
    }
}
