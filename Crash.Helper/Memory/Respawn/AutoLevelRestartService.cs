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
        private DeathSequenceTimings ride;
        private long readyActor, nextError;

        private void ResetRide()
        {
            ride = null;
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
                bool playable = stage.IsPlayableStage && stage.Instance != 0;
                if (!playable || stage.Loading || stage.Streaming || !stage.IsSameVisit(visit))
                {
                    restartPending = false;
                    requested = false;
                    ResetRide();
                }
                visit = stage;
                if (stage.Loading || stage.Streaming || stage.IsHub)
                {
                    takeAutoRestart(memory);
                    return;
                }
                if (!playable) return;

                restartPending |= takeAutoRestart(memory);
                if (restartPending || memory.LocalPlayerDied() ||
                    (profile.Respawn != null && memory.RideDeathActive(ref ride, ref readyActor)))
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
            ResetRide();
            requested = false;
        }
    }
}
