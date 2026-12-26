using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;
using Crash.Helper.Memory.Fade;
using Crash.Helper.Memory.Respawn;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Controls
{
    internal sealed class PracticeControl : GroupBox
    {
        private readonly CheckBox autoLevelRestart = new CheckBox { Text = "Auto Level Restart", AutoSize = true, Location = new Point(12, 22), TabIndex = 0 };
        private readonly CheckBox instantRespawn = new CheckBox { Text = "Instant Respawn", AutoSize = true, Location = new Point(145, 22), TabIndex = 1 };
        private readonly CheckBox levelTimer = new CheckBox { Text = "Level Timer", AutoSize = true, Location = new Point(12, 48), TabIndex = 2 };
        private readonly CheckBox disableFade = new CheckBox { Text = "Disable fade write", AutoSize = true, Location = new Point(145, 48), TabIndex = 3 };
        private readonly FadeService service = new FadeService();
        private readonly InstantRespawnService instantRespawnService = new InstantRespawnService();
        private Process process;
        private GameMemoryProfile profile;
        private bool closing;
        private bool updateSuspended;
        private ChangeLog changeLog;
        internal event Action<bool> FadeWriteDisabledChanged;
        internal bool LevelTimerEnabled => levelTimer.Enabled && levelTimer.Checked;
        internal bool AutoLevelRestartEnabled => autoLevelRestart.Enabled && autoLevelRestart.Checked;

        private bool deathReset;
        internal Func<RuntimeMemory, bool> TakeAutoRestart => instantRespawnService.TakeAutoRestart;
        internal Func<RuntimeMemory, bool> TakeDeathReset => instantRespawnService.TakeDeathReset;

        internal void SetDeathReset(bool enabled)
        {
            if (deathReset == enabled) return;
            deathReset = enabled;
            if (LevelTimerEnabled) ConfigureRespawn();
        }

        internal PracticeControl()
        {
            Text = "Practice"; Size = new Size(285, 78); Margin = new Padding(0, 5, 0, 0);
            Controls.AddRange(new Control[] { autoLevelRestart, instantRespawn, levelTimer, disableFade });
            RefreshAvailability();
            levelTimer.CheckedChanged += (s, e) => { if (deathReset) ConfigureRespawn(); };
            autoLevelRestart.CheckedChanged += RespawnChanged;
            instantRespawn.CheckedChanged += RespawnChanged;
            void RespawnChanged(object sender, EventArgs args)
            {
                RefreshAvailability();
                ConfigureRespawn();
            }
            disableFade.CheckedChanged += (s, e) =>
            {
                FadeWriteDisabledChanged?.Invoke(disableFade.Checked);
                Configure();
            };
        }

        internal void SetAvailability(Process target, GameMemoryProfile memoryProfile)
        {
            process = target; profile = memoryProfile;
            RefreshAvailability();
            Configure();
            ConfigureRespawn();
        }

        private void RefreshAvailability()
        {
            Enabled = !closing && !updateSuspended && process != null && profile != null;
            levelTimer.Enabled = profile?.Restart != null;
            autoLevelRestart.Enabled = profile?.Restart != null && !instantRespawn.Checked;
            instantRespawn.Enabled = profile?.Respawn != null && !autoLevelRestart.Checked;
        }

        internal void ResetControls()
        {
            disableFade.Checked = false;
            ResetSessionToggles();
        }

        internal void ResetSessionToggles()
        {
            levelTimer.Checked = autoLevelRestart.Checked = instantRespawn.Checked = false;
        }

        internal void ToggleAutoLevelRestart() => Toggle(autoLevelRestart);
        internal void ToggleInstantRespawn() => Toggle(instantRespawn);
        internal void ToggleLevelTimer() => Toggle(levelTimer);
        internal void ToggleFade() => Toggle(disableFade);

        internal void AttachChangeLog(ChangeLog log)
        {
            changeLog = log;
            log.Track(autoLevelRestart);
            log.Track(instantRespawn);
            log.Track(levelTimer);
            log.Track(disableFade);
        }

        private void Toggle(CheckBox option)
        {
            if (!option.Enabled || closing || updateSuspended) return;
            option.Checked = !option.Checked;
            changeLog?.Record(option);
        }

        private async void Configure()
        {
            if (closing || updateSuspended) return;
            try { await service.ConfigureAsync(process, profile, disableFade.Enabled && disableFade.Checked); }
            catch (Exception ex) { HelperLog.Error("Configure fade instructions", ex); }
        }

        private async void ConfigureRespawn()
        {
            if (closing || updateSuspended) return;
            bool instant = instantRespawn.Enabled && instantRespawn.Checked;
            try
            {
                await instantRespawnService.ConfigureAsync(process, profile, instant,
                    autoRestart: AutoLevelRestartEnabled, deathReset: LevelTimerEnabled && deathReset);
            }
            catch (Exception ex)
            {
                HelperLog.Error(instant ? "Configure instant respawn" : "Configure checkpoint observation", ex);
                if (!instant) return;
                if (!closing && !IsDisposed)
                {
                    instantRespawn.Checked = false;
                    MessageBox.Show(this, "Could not enable Instant Respawn.\n" + ex.Message, "Instant Respawn", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        internal Task ReleaseGameAsync() => Task.WhenAll(service.ConfigureAsync(null, null, false),
            instantRespawnService.ConfigureAsync(null, null, false, release: true));

        internal Task ShutdownAsync()
        {
            closing = true;
            RefreshAvailability();
            return Task.WhenAll(service.ConfigureAsync(null, null, false), instantRespawnService.ConfigureAsync(null, null, false));
        }

        internal Task SuspendForUpdateAsync()
        {
            updateSuspended = true;
            RefreshAvailability();
            return Task.WhenAll(service.ConfigureAsync(null, null, false), instantRespawnService.ConfigureAsync(null, null, false));
        }

        internal void ResumeAfterUpdate() { updateSuspended = false; RefreshAvailability(); Configure(); ConfigureRespawn(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closing = true; service.Dispose(); instantRespawnService.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
