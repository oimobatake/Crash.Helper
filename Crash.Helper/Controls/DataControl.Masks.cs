using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory.Masks;

namespace Crash.Helper.Controls
{
    public partial class DataControl
    {
        private readonly MaskService maskEvents = new MaskService();
        private readonly System.Windows.Forms.Timer maskStatusTimer = new System.Windows.Forms.Timer { Interval = 16 };
        private int storedMasks;
        private bool editingStartingMasks;
        private int? startingMasks;

        private void InitializeMasks()
        {
            maskStatusTimer.Tick += (s, e) => { if (Enabled && !updateSuspended) RefreshEventMaskUi(); };
        }

        private void ConfigureMaskEvents()
        {
            bool active = Enabled && !updateSuspended && memory?.Profile?.MaskEvents != null && memory.ProcessHooked;
            maskEvents.Configure(active ? memory.Masks.Process : null, freezeMasksCheckbox.Checked,
                storedMasks, damageMaskformCheckbox.Checked);
            SetMaskLoading(active && memory.IsLevelLoading);
            if (active) maskStatusTimer.Start(); else maskStatusTimer.Stop();
        }

        internal Task ShutdownMasksAsync() { maskStatusTimer.Stop(); return maskEvents.StopAsync(); }

        internal void SetMaskLoading(bool loading)
        {
            loading = loading && Enabled && !updateSuspended && memory?.Profile?.MaskEvents != null;
            if (editingStartingMasks == loading) return;
            editingStartingMasks = loading;
            startingMasks = null;
            maskEvents.SetLevelLoading(loading);
            RefreshEventMaskUi();
        }

        public int StoredMasks
        {
            get { return storedMasks; }
            set
            {
                if (MaskInputBlocked) return;
                SetMaskTarget(value);
                maskEvents.SetManualTarget(storedMasks);
                ConfigureMaskEvents();
            }
        }

        private void SetMaskTarget(int value) { storedMasks = Math.Max(0, Math.Min(3, value)); }

        private void OnMasksChange(int oldMasks, int newMasks) => SafeAction(RefreshEventMaskUi);

        private void freezeMasksCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            if (freezeMasksCheckbox.Checked)
            {
                SyncStoredMasksWithCurrent();
                damageMaskformCheckbox.Enabled = true;
            }
            else
            {
                damageMaskformCheckbox.Enabled = false;
                damageMaskformCheckbox.Checked = false;
            }
            ConfigureMaskEvents();
            RefreshEventMaskUi();
        }

        private void SyncStoredMasksWithCurrent()
        {
            if (memory == null || !memory.ProcessHooked) return;

            int? startingCount = startingMasks ?? maskEvents.PendingStartingCount;
            if (startingCount.HasValue)
            {
                SetMaskTarget(startingCount.Value);
                return;
            }

            var state = maskEvents.Latest;
            SetMaskTarget(state.Paused && state.CanConfigure ? maskEvents.DisplayCount : memory.Masks.Read());
        }

        private void damageMaskformCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            if (damageMaskformCheckbox.Checked) SetMaskTarget(2);
            if (!freezeMasksCheckbox.Checked) return;

            ConfigureMaskEvents();
            RefreshEventMaskUi();
        }

        private void masksUpButton_Click(object sender, EventArgs e) => ChangeMasks(1);

        private void masksDownButton_Click(object sender, EventArgs e) => ChangeMasks(-1);

        private bool MaskInputBlocked => !maskEvents.Latest.CanConfigure;

        public void ChangeMasks(int amount)
        {
            if (memory == null || !Enabled || updateSuspended || !memory.ProcessHooked) return;
            SetMaskLoading(memory.IsLevelLoading);
            if (editingStartingMasks)
            {
                int count = (int)Math.Max(0L, Math.Min(3L, (long)startingMasks.GetValueOrDefault() + amount));
                if (count == startingMasks) return;
                startingMasks = count;
                if (freezeMasksCheckbox.Checked && !damageMaskformCheckbox.Checked) SetMaskTarget(count);
                maskEvents.SetStartingCount(count);
                RefreshEventMaskUi();
                changeLog?.RecordValue("Masks", count);
                return;
            }
            if (MaskInputBlocked) return;

            if (freezeMasksCheckbox.Checked && !damageMaskformCheckbox.Checked)
            {
                int previous = storedMasks;
                StoredMasks = (int)Math.Max(0L, Math.Min(3L, (long)storedMasks + amount));
                if (storedMasks != previous) changeLog?.RecordValue("Masks", storedMasks);
            }
            else
                maskEvents.Change(amount, changeLog?.CaptureValue("Masks"));
        }

        private void RefreshMasks(int newMasks = -1)
        {
            if (newMasks >= 0 && !MaskInputBlocked) maskEvents.Change(newMasks - maskEvents.DisplayCount);
            RefreshEventMaskUi();
        }

        private void RefreshEventMaskUi()
        {
            SafeAction(() =>
            {
                if (editingStartingMasks)
                {
                    masksLabel.Text = "Masks: " + (startingMasks?.ToString() ?? "-");
                    masksLabel.ForeColor = freezeMasksCheckbox.Checked ? Color.DodgerBlue : Color.Black;
                    masksDownButton.Enabled = startingMasks != 0;
                    masksUpButton.Enabled = startingMasks != 3;
                    return;
                }
                var state = maskEvents.Latest;
                int masks = state.Binding != null ? maskEvents.DisplayCount : memory?.Masks.Read() ?? 0;
                masksLabel.Text = "Masks: " + masks;
                masksLabel.ForeColor = freezeMasksCheckbox.Checked
                    ? (state.Dead ? SystemColors.GrayText : Color.DodgerBlue)
                    : Color.Black;
                masksDownButton.Enabled = state.CanConfigure && masks > 0;
                masksUpButton.Enabled = state.CanConfigure && (freezeMasksCheckbox.Checked && !damageMaskformCheckbox.Checked
                    ? storedMasks < 3
                    : (state.Paused || !state.Invincible) && masks < 3);
            });
        }
    }
}
