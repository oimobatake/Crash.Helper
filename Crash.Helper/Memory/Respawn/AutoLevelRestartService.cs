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

        internal AutoLevelRestartService(Func<LevelTimerStage, bool> restart) => this.restart = restart;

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
                if (!playable || !stage.IsSameVisit(visit))
                {
                    requested = false;
                    ResetRide();
                }
                visit = stage;
                if (!playable || stage.Loading || stage.Streaming) return;

                if (memory.LocalPlayerDied() || (profile.Respawn != null && memory.RideDeathActive(ref ride, ref readyActor)))
                {
                    if (!requested) requested = restart(stage);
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
            ResetRide();
            requested = false;
        }
    }
}
