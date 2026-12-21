using System;
using System.Drawing;
using System.Globalization;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;
using Crash.Helper.Memory.Fade;
using Crash.Helper.Memory.Position;

namespace Crash.Helper.Controls
{
    internal sealed class PositionControl : UserControl
    {
        private readonly CrashMemory memory;
        private readonly TextBox[] editors = new TextBox[3];
        private readonly string[] axes = { "X", "Y", "Z" };
        private readonly GamePointer<float>[] pointers;
        private readonly Button teleportButton;
        private float[] savedPosition;
        private readonly CheckBox[] freezeCheckboxes = new CheckBox[3];
        private readonly PositionService motion = new PositionService();
        private readonly LegacyPositionService patchService = new LegacyPositionService();
        private HelperSettings settings;
        private Func<float[]> viewOrientation;
        private int[] heldDirections = new int[3];
        private readonly HoldButton[,] movementButtons = new HoldButton[3, 2];
        private readonly bool[,] buttonHeld = new bool[3, 2];
        private bool inputEnabled, closing, requestedPatch;
        private bool speedBoost;
        private Process patchProcess;
        private int patchOffset;
        private bool loading, fadeBlocked, fadeWriteDisabled;
        private bool available;
        private bool updateSuspended;
        private bool runtimeAvailable;
        private bool teleporting;
        private long lastTeleportTime, lastTeleportVersion;
        private float[] lastTeleportTarget;
        internal Func<Task> ResetCameraAfterTeleport { get; set; }
        private float[] displayedPosition;
        private long bindingVersion;
        private bool UsesEngine => memory.Profile?.PositionStores != null;
        internal bool GroupEnabled { get; private set; } = true;
        internal bool InputDisabled => !GroupEnabled || (UsesEngine ? !runtimeAvailable : loading || fadeBlocked || fadeWriteDisabled);
        internal event Action InputStateChanged;

        internal void SetAvailability(bool value) { available = value; UpdateState(); }
        internal bool CanAdjustSpeed => CanEdit && freezeCheckboxes.Any(box => box.Checked);
        private bool CanEdit => !updateSuspended && available && memory.ProcessHooked && !closing && !InputDisabled && (UsesEngine || !FadeMemory.SuspendPositionFreeze(memory.PositionX.Process, memory.Profile));
        internal event Action<bool> EditingChanged;
        private ChangeLog changeLog;

        internal void AttachChangeLog(ChangeLog log)
        {
            changeLog = log;
            foreach (var checkBox in freezeCheckboxes) log.Track(checkBox, "Position " + checkBox.Text);
        }

        public PositionControl(CrashMemory memory)
        {
            this.memory = memory;
            pointers = new[] { memory.PositionX, memory.PositionY, memory.PositionZ };
            Size = new Size(340, 112);
            for (int i = 0; i < editors.Length; i++)
            {
                int index = i;
                var label = new Label { Text = axes[i] + ":", AutoSize = true, Left = 12, Top = i * 26 + 4 };
                var editor = new TextBox { Left = 48, Top = i * 26, Width = 100, Text = "-", TextAlign = HorizontalAlignment.Right };
                var freeze = new CheckBox { Text = "Freeze " + axes[i], AutoSize = true, Left = 222, Top = i * 26 + 2 };
                freeze.CheckedChanged += (s, e) =>
                {
                    UpdateState();
                };
                freezeCheckboxes[i] = freeze;
                Controls.Add(label);
                Controls.Add(freeze);
                editor.KeyDown += (s, e) =>
                {
                    if (e.KeyCode != Keys.Enter) { EditingChanged?.Invoke(true); return; }
                    e.SuppressKeyPress = true;
                    if (!CanEdit) return;
                    float value;
                    if (!TryParseCoordinate(editor.Text, axes[index], out value))
                    {
                        MessageBox.Show(this, "Enter a finite number for " + axes[index] + ".", "Position", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    var update = new float?[3]; update[index] = value;
                    WritePosition(update);
                    editor.Text = FormatCoordinate(value);
                    editor.Select(0, 0);
                    var form = FindForm();
                    if (form != null) form.ActiveControl = null;
                };
                editor.Enter += (s, e) => EditingChanged?.Invoke(true);
                editor.MouseDown += (s, e) => EditingChanged?.Invoke(true);
                editor.Leave += (s, e) => { editor.Select(0, 0); UpdateEditor(index); EditingChanged?.Invoke(false); };
                editors[i] = editor;
                Controls.Add(editor);
                for (int side = 0; side < 2; side++)
                {
                    int buttonSide = side;
                    var button = HoldButton.Adjustment(editor, side == 0 ? -1 : 1,
                        "Position " + axes[i] + (side == 0 ? " minus" : " plus"), pressed =>
                        {
                            buttonHeld[index, buttonSide] = pressed;
                            PublishMotion();
                        });
                    movementButtons[i, side] = button;
                    Controls.Add(button);
                }
            }
            var save = new Button { Text = "Save", Left = 87, Top = 80, Width = 80, UseVisualStyleBackColor = true };
            teleportButton = new HoldButton { Text = "TP", Left = 172, Top = 80, Width = 80, Enabled = false, HeldAction = Teleport };
            save.Click += (s, e) => SavePosition();
            Controls.Add(save);
            Controls.Add(teleportButton);
            // Keep centered buttons inside the top and bottom edges of the control.
            foreach (Control control in Controls) control.Top += 2;
            Height += 4;
            EnabledChanged += (s, e) => UpdateState();
        }

        internal static bool TryParseCoordinate(string text, string axis, out float value)
        {
            text = text.Trim();
            if (text.StartsWith(axis + ":", StringComparison.OrdinalIgnoreCase)) text = text.Substring(2).Trim();
            return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // Framework Single formatting rounds to seven significant digits before padding F8.
        // Widen only for display so the stored float's decimal places are retained.
        private static string FormatCoordinate(float value) => ((double)value).ToString("F8", CultureInfo.InvariantCulture);

        private void UpdateEditor(int index)
        {
            if (UsesEngine) { editors[index].Text = displayedPosition == null ? "-" : FormatCoordinate(displayedPosition[index]); return; }
            if (loading) return;
            editors[index].Text = available && memory.ProcessHooked ? FormatCoordinate(pointers[index].Read()) : "-";
        }

        public void RefreshValues()
        {
            bool previous = runtimeAvailable;
            displayedPosition = UsesEngine ? ReadPlayerPosition() : null;
            runtimeAvailable = displayedPosition != null && motion.CanWrite;
            long currentVersion = motion.BindingVersion;
            if (UsesEngine && (!runtimeAvailable || currentVersion != bindingVersion))
            {
                Array.Clear(buttonHeld, 0, buttonHeld.Length);
                foreach (var box in freezeCheckboxes) if (box.Checked) box.Checked = false;
            }
            bindingVersion = currentVersion;
            UpdateState();
            for (int i = 0; i < editors.Length; i++) if (!editors[i].Focused) UpdateEditor(i);
            if (previous != runtimeAvailable) InputStateChanged?.Invoke();
        }

        // Engine transforms depend on actor lifetime, including when the screen is fading.
        internal float[] ReadPlayerPosition()
        {
            if (closing) return null;
            try { return motion.ReadValues(); }
            catch (System.ComponentModel.Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        internal void SavePosition()
        {
            if (!CanEdit) return;
            changeLog?.Record("Position Save");
            try
            {
                var current = motion.ReadValues();
                if (current == null) return;
                savedPosition = current;
                teleportButton.Enabled = CanEdit;
            }
            catch (Exception ex) { HelperLog.Error("Save player position", ex); }
        }

        internal async void Teleport()
        {
            if (!CanEdit || savedPosition == null || teleporting) return;
            changeLog?.Record("Position TP");
            long now = Stopwatch.GetTimestamp();
            long version = motion.BindingVersion;
            bool repeated = lastTeleportTarget != null && lastTeleportTarget.SequenceEqual(savedPosition) &&
                lastTeleportVersion == version && (now - lastTeleportTime) / (double)Stopwatch.Frequency < 0.25;
            lastTeleportTime = now;
            lastTeleportVersion = version;
            lastTeleportTarget = (float[])savedPosition.Clone();
            teleporting = true;
            try
            {
                bool applied = await motion.TeleportAsync((float[])savedPosition.Clone());
                if (applied && !repeated && !closing && settings?.ResetCameraWhenPositionTP != false && ResetCameraAfterTeleport != null)
                    await ResetCameraAfterTeleport();
                if (!closing) RefreshValues();
            }
            catch (Exception ex) { HelperLog.Error("Teleport player", ex); }
            finally { teleporting = false; }
        }
        internal void ToggleFreeze(int axis)
        {
            if (!CanEdit) return;
            var checkBox = freezeCheckboxes[axis];
            checkBox.Checked = !checkBox.Checked;
            changeLog?.Record(checkBox, "Position " + checkBox.Text);
        }

        private void UpdateState()
        {
            bool connected = !updateSuspended && available && memory.ProcessHooked && !closing;
            bool writable = connected && (UsesEngine ? runtimeAvailable : !loading && !fadeBlocked && !fadeWriteDisabled && !memory.IsLoading);
            foreach (var editor in editors) if (editor != null) editor.Enabled = CanEdit;
            foreach (var checkbox in freezeCheckboxes) if (checkbox != null) checkbox.Enabled = writable && GroupEnabled;
            foreach (var button in Controls.OfType<Button>())
                if (!(button is HoldButton) || button == teleportButton)
                    button.Enabled = CanEdit && (button != teleportButton || savedPosition != null);
            for (int axis = 0; axis < 3; axis++)
                for (int side = 0; side < 2; side++)
                    movementButtons[axis, side].Enabled = CanEdit;
            PublishMotion();
            UpdatePatch(connected ? memory.PositionX.Process : null, connected ? memory.Profile?.PositionCodeOffset ?? 0 : 0,
                !UsesEngine && writable && freezeCheckboxes.All(box => box != null && box.Checked));
        }

        private void PublishMotion()
        {
            if (closing) return;
            try
            {
                var adjustments = new int[3];
                bool canAdjust = CanEdit;
                for (int axis = 0; axis < adjustments.Length; axis++)
                    adjustments[axis] = canAdjust ? (buttonHeld[axis, 1] ? 1 : 0) - (buttonHeld[axis, 0] ? 1 : 0) : 0;
                float speed = settings?.PositionXYZSpeed ?? HelperSettings.DefaultPositionXYZSpeed;
                if (!UsesEngine) speed *= 0.0254f;
                bool connected = !updateSuspended && available && memory.ProcessHooked;
                motion.Configure(connected ? memory.PositionX.Process : null, connected ? memory.Profile : null, connected,
                    freezeCheckboxes.Select(box => box != null && box.Checked).ToArray(), inputEnabled && GroupEnabled,
                    heldDirections, speed * (speedBoost ? 2 : 1), viewOrientation, adjustments);
            }
            catch (Exception ex) { HelperLog.Error("Configure player movement", ex); }
        }

        private void WritePosition(float?[] values)
        {
            if (!CanEdit) return;
            try { motion.Write(values); }
            catch (Exception ex) { HelperLog.Error("Write player position", ex); }
        }

        internal void ResetControls(bool resetMotion = true)
        {
            if (resetMotion) motion.ResetForLoading();
            heldDirections = new int[3];
            speedBoost = false;
            foreach (var box in freezeCheckboxes) box.Checked = false;
            UpdateState(); InputStateChanged?.Invoke();
        }

        internal void SetFadeWriteDisabled(bool value)
        {
            fadeWriteDisabled = value;
            motion.SetFadeWriteDisabled(value);
            patchService.SetFadeWriteDisabled(value);
            if (value && !UsesEngine) foreach (var box in freezeCheckboxes) box.Checked = false;
            UpdateState(); InputStateChanged?.Invoke();
        }

        internal void SetLoading(bool value)
        {
            if (loading == value) return;
            loading = value;
            if (value) motion.ResetForLoading();
            if (value) foreach (var box in freezeCheckboxes) box.Checked = false;
            UpdateState(); InputStateChanged?.Invoke();
        }

        internal void SetFadeBlocked(bool value)
        {
            if (fadeBlocked == value) return;
            fadeBlocked = value; UpdateState(); InputStateChanged?.Invoke();
        }

        internal void ToggleMovement()
        {
            if (available && !updateSuspended && !closing) SetGroupEnabled(!GroupEnabled);
        }

        internal void SetGroupEnabled(bool value)
        {
            if (GroupEnabled == value) return;
            GroupEnabled = value;
            if (!value)
            {
                heldDirections = new int[3];
                Array.Clear(buttonHeld, 0, buttonHeld.Length);
                speedBoost = false;
            }
            UpdateState();
            InputStateChanged?.Invoke();
        }

        private async void UpdatePatch(Process target, int offset, bool enabled)
        {
            if (closing || (ReferenceEquals(target, patchProcess) && offset == patchOffset && enabled == requestedPatch)) return;
            patchProcess = target; patchOffset = offset; requestedPatch = enabled;
            try { await patchService.ConfigureAsync(target, offset, enabled, memory.Profile); }
            catch (Exception ex) { HelperLog.Error("Configure player position instructions", ex); }
        }

        internal void ApplySettings(HelperSettings settings, Func<float[]> orientation)
        {
            this.settings = settings;
            viewOrientation = orientation;
            PublishMotion();
        }

        internal void SetMovement(int[] directions)
        {
            heldDirections = (int[])directions.Clone(); PublishMotion();
        }

        internal void SetSpeedBoost(bool enabled) { speedBoost = enabled; PublishMotion(); }

        internal void SetInputEnabled(bool enabled)
        {
            inputEnabled = enabled;
            if (!enabled) { heldDirections = new int[3]; speedBoost = false; }
            PublishMotion();
        }

        internal Task ReleaseGameAsync() => Task.WhenAll(Task.Run(motion.ReleaseInactive),
            patchService.ConfigureAsync(null, 0, false));

        internal async Task ShutdownAsync()
        {
            closing = true; inputEnabled = false;
            await motion.ShutdownAsync();
            await patchService.ConfigureAsync(null, 0, false);
        }

        internal Task SuspendForUpdateAsync()
        {
            updateSuspended = true;
            PublishMotion();
            patchProcess = null; patchOffset = 0; requestedPatch = false;
            return patchService.ConfigureAsync(null, 0, false);
        }

        internal void ResumeAfterUpdate() { updateSuspended = false; UpdateState(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { closing = true; motion.Dispose(); patchService.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
