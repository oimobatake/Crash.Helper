using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;
using Crash.Helper.Memory.Fade;
using Crash.Helper.Memory.Respawn;

namespace Crash.Helper.Controls
{
    internal sealed class OthersControl : GroupBox
    {
        private readonly CheckBox disableFade = new CheckBox { Text = "Disable fade write", AutoSize = true, Location = new Point(12, 22) };
        private readonly FadeService service = new FadeService();
        private readonly CheckBox instantRespawn = new CheckBox { Text = "Instant respawn", AutoSize = true };
        private readonly RespawnService respawnService = new RespawnService();
        private readonly ToolTip tips = new ToolTip();
        private Process process;
        private GameMemoryProfile profile;
        private bool closing;
        private bool updateSuspended;
        internal event Action<bool> FadeWriteDisabledChanged;

        internal OthersControl()
        {
            Text = "Others"; Size = new Size(285, 55); Margin = new Padding(0, 5, 0, 0); Enabled = false;
            Controls.Add(disableFade);
            instantRespawn.Location = new Point(disableFade.Right + 12, disableFade.Top);
            Controls.Add(instantRespawn);
            instantRespawn.CheckedChanged += (s, e) => ConfigureRespawn();
            tips.SetToolTip(instantRespawn, "Shorten death animations and bonus failure tallies (Steam).");
            disableFade.CheckedChanged += (s, e) =>
            {
                FadeWriteDisabledChanged?.Invoke(disableFade.Checked);
                Configure();
            };
        }

        internal void SetAvailability(Process target, GameMemoryProfile memoryProfile)
        {
            process = target; profile = memoryProfile;
            Enabled = !closing && process != null && profile != null;
            instantRespawn.Enabled = ReferenceEquals(profile, GameMemoryProfile.Steam);
            Configure();
            ConfigureRespawn();
        }

        internal void ResetControls() { disableFade.Checked = false; ResetInstantRespawn(); }

        internal void ResetInstantRespawn() => instantRespawn.Checked = false;

        internal void ToggleInstantRespawn()
        {
            if (instantRespawn.Enabled && !closing && !updateSuspended)
                instantRespawn.Checked = !instantRespawn.Checked;
        }

        internal void ToggleFade()
        {
            if (Enabled && !closing) disableFade.Checked = !disableFade.Checked;
        }

        private async void Configure()
        {
            if (closing || updateSuspended) return;
            try { await service.ConfigureAsync(process, profile, Enabled && disableFade.Checked); }
            catch (Exception ex) { HelperLog.Error("Configure fade instructions", ex); }
        }

        private async void ConfigureRespawn()
        {
            if (closing || updateSuspended) return;
            try { await respawnService.ConfigureAsync(process, profile, Enabled && instantRespawn.Checked); }
            catch (Exception ex)
            {
                HelperLog.Error("Configure instant respawn", ex);
                if (!closing && !IsDisposed)
                {
                    instantRespawn.Checked = false;
                    MessageBox.Show(this, "Could not enable instant respawn.\n" + ex.Message, "Instant respawn", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }

        internal Task ShutdownAsync()
        {
            closing = true;
            return Task.WhenAll(service.ConfigureAsync(null, null, false), respawnService.ConfigureAsync(null, null, false));
        }

        internal Task SuspendForUpdateAsync()
        {
            updateSuspended = true;
            return Task.WhenAll(service.ConfigureAsync(null, null, false), respawnService.ConfigureAsync(null, null, false));
        }

        internal void ResumeAfterUpdate() { updateSuspended = false; Configure(); ConfigureRespawn(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closing = true; service.Dispose(); respawnService.Dispose(); tips.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
