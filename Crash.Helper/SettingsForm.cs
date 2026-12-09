using System;
using System.Drawing;
using System.Windows.Forms;
using Crash.Helper.Controls;
using Crash.Helper.Input;
using Crash.Helper.Memory;

namespace Crash.Helper
{
    public sealed class SettingsForm : Form
    {
        private readonly HelperSettings settings;
        private readonly HelperSettings draft;
        private readonly HotkeyManager manager;
        private readonly TextBox path;
        private readonly Button save;
        private readonly TabControl tabs;
        private HotkeyControl hotkeys;
        private string pathBeforeEdit;

        internal SettingsForm(HelperSettings settings, HotkeyManager manager, CrashMemory memory, Func<bool> canEditGame, bool helperEnabled)
        {
            SuspendLayout();
            this.settings = settings;
            this.manager = manager;
            draft = settings.Clone();
            Text = "Crash Helper Settings";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(640, Math.Min(620, Screen.PrimaryScreen.WorkingArea.Height - 80));
            FormBorderStyle = FormBorderStyle.Sizable;
            // The Framework size grip misreads negative monitor coordinates; keep native border resizing.
            SizeGripStyle = SizeGripStyle.Hide;
            MinimumSize = new Size(600, 260);
            MaximizeBox = true;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            tabs = new TabControl { Dock = DockStyle.Fill, TabIndex = 0 };
            var gamePage = new TabPage("GameFlag") { Padding = new Padding(10), AutoScroll = true };
            var helperPage = new TabPage("CrashHelper") { Padding = new Padding(12), AutoScroll = true, AutoScrollMargin = new Size(12, 12) };
            var hotkeysPage = new TabPage("Hotkeys") { Padding = new Padding(12), AutoScroll = true, AutoScrollMargin = new Size(12, 12) };
            tabs.TabPages.Add(gamePage);
            tabs.TabPages.Add(helperPage);
            tabs.TabPages.Add(hotkeysPage);
            gamePage.Controls.Add(new GameFlagControl(memory, canEditGame) { Dock = DockStyle.Top });
            var groups = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top };
            var layout = AddSettingsGroup(groups, "Crash Helper", HotkeyControl.MinimumGroupWidth);
            layout.Controls.Add(new Label { Text = "Steam application", AutoSize = true });
            var pathRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            path = new TextBox { Width = 300, Text = draft.SteamPath };
            var browse = new Button { Text = "Browse...", AutoSize = true };
            pathRow.Controls.Add(path);
            pathRow.Controls.Add(browse);
            layout.Controls.Add(pathRow);
            layout.Controls.Add(new Label { Text = "Launch Game Version", AutoSize = true });
            var launchVersion = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
            launchVersion.Items.AddRange(new[] { "Steam", "Xbox (PC)" });
            launchVersion.SelectedIndex = draft.LaunchGameVersion == GameLaunchVersion.XboxPc ? 1 : 0;
            launchVersion.SelectedIndexChanged += (s, e) => draft.LaunchGameVersion = launchVersion.SelectedIndex == 1
                ? GameLaunchVersion.XboxPc : GameLaunchVersion.Steam;
            launchVersion.Enter += (s, e) => manager.SetEditing(true);
            launchVersion.Leave += (s, e) => manager.SetEditing(false);
            layout.Controls.Add(launchVersion);
            layout.Controls.Add(new Label { Text = "Startup level", AutoSize = true });
            var startupLevel = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList };
            startupLevel.Items.AddRange(LevelSelectorControl.GetOrderedLevels());
            startupLevel.SelectedItem = draft.StartupLevel;
            if (startupLevel.SelectedIndex < 0) startupLevel.SelectedItem = HelperSettings.DefaultStartupLevel;
            draft.StartupLevel = startupLevel.SelectedItem as string;
            startupLevel.SelectedIndexChanged += (s, e) => draft.StartupLevel = startupLevel.SelectedItem as string;
            startupLevel.Enter += (s, e) => manager.SetEditing(true);
            startupLevel.Leave += (s, e) => manager.SetEditing(false);
            layout.Controls.Add(startupLevel);
            var levelImage = new CheckBox { Text = "Level Image", AutoSize = true, Checked = draft.LevelImageEnabled };
            levelImage.CheckedChanged += (s, e) => draft.LevelImageEnabled = levelImage.Checked;
            layout.Controls.Add(levelImage);
            var autoUpdate = new CheckBox { Text = "Auto Update", AutoSize = true, Checked = draft.AutoUpdate };
            autoUpdate.CheckedChanged += (s, e) => draft.AutoUpdate = autoUpdate.Checked;
            layout.Controls.Add(autoUpdate);
            AddDisplayPosition(layout, "Enabled display position", (int)draft.EnabledDisplayPosition,
                position => draft.EnabledDisplayPosition = (EnabledDisplayPosition)position,
                "Top left", "Top right", "Bottom left", "Bottom right");

            var timerLayout = AddSettingsGroup(groups, "Level Timer", HotkeyControl.MinimumGroupWidth);
            AddDisplayPosition(timerLayout, "Level Timer display position", (int)draft.LevelTimerDisplayPosition,
                position => draft.LevelTimerDisplayPosition = (TimerDisplayPosition)position, "Left", "Right");
            var segmentTime = new CheckBox { Text = "Segment Time", AutoSize = true, Checked = draft.SegmentTime };
            segmentTime.CheckedChanged += (s, e) => draft.SegmentTime = segmentTime.Checked;
            timerLayout.Controls.Add(segmentTime);
            var singleSplitTimeDisplay = new CheckBox { Text = "Single Split Time display", AutoSize = true, Checked = draft.SingleSplitTimeDisplay };
            singleSplitTimeDisplay.CheckedChanged += (s, e) => draft.SingleSplitTimeDisplay = singleSplitTimeDisplay.Checked;
            timerLayout.Controls.Add(singleSplitTimeDisplay);
            var splitsTimeOnly = new CheckBox { Text = "Splits Time only", AutoSize = true, Checked = draft.SplitsTimeOnly };
            splitsTimeOnly.CheckedChanged += (s, e) => draft.SplitsTimeOnly = splitsTimeOnly.Checked;
            timerLayout.Controls.Add(splitsTimeOnly);
            var deathReset = new CheckBox { Text = "Death Reset", AutoSize = true, Checked = draft.DeathReset };
            deathReset.CheckedChanged += (s, e) => draft.DeathReset = deathReset.Checked;
            timerLayout.Controls.Add(deathReset);
            AddSplitSettings(timerLayout);
            AddChangeLogSettings(groups);
            helperPage.Controls.Add(groups);
            var footer = new Panel { Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(8) };
            save = new Button { Text = "Save", Size = new Size(75, 25), Anchor = AnchorStyles.Top | AnchorStyles.Right };
            footer.Controls.Add(save);
            footer.Resize += (s, e) => save.Location = new Point(footer.ClientSize.Width - footer.Padding.Right - save.Width, 8);
            Controls.Add(tabs);
            Controls.Add(footer);
            path.Enter += (s, e) => { pathBeforeEdit = path.Text; manager.SetEditing(true); };
            path.Leave += (s, e) => { FinishPathEdit(); manager.SetEditing(false); };
            browse.Click += (s, e) =>
            {
                using (var dialog = new OpenFileDialog { Filter = "Applications (*.exe)|*.exe", FileName = "steam.exe", Title = "Select Steam application" })
                    if (dialog.ShowDialog(this) == DialogResult.OK) { path.Text = dialog.FileName; draft.SteamPath = dialog.FileName; }
            };
            save.Click += (s, e) => SaveSettings();
            WireFocusClearing(this);
            Shown += (s, e) => { tabs.Focus(); path.Select(0, 0); };
            tabs.SelectedIndexChanged += (s, e) =>
            {
                if (tabs.SelectedTab == hotkeysPage && hotkeys == null)
                {
                    hotkeysPage.SuspendLayout();
                    hotkeys = new HotkeyControl(manager, draft) { Enabled = helperEnabled,
                        Location = new Point(hotkeysPage.Padding.Left, hotkeysPage.Padding.Top) };
                    hotkeys.SizeChanged += (sender, args) => MatchHotkeyGroupWidths(groups);
                    hotkeysPage.Controls.Add(hotkeys);
                    MatchHotkeyGroupWidths(groups);
                    WireFocusClearing(hotkeys);
                    hotkeysPage.ResumeLayout(true);
                }
                ActiveControl = tabs; tabs.Focus(); path.Select(0, 0);
            };
            FormClosed += (s, e) => manager.SetEditing(false);
            ResumeLayout(true);
        }

        private void MatchHotkeyGroupWidths(FlowLayoutPanel groups)
        {
            var size = new Size(hotkeys.Width, 0);
            foreach (GroupBox group in groups.Controls) group.MinimumSize = size;
        }

        private static FlowLayoutPanel AddSettingsGroup(FlowLayoutPanel parent, string title, int width = 0, bool compact = false)
        {
            var group = new GroupBox
            {
                Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(width, 0), Margin = new Padding(0, 4, 0, 4)
            };
            var rows = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Location = group.DisplayRectangle.Location, Padding = compact ? new Padding(5, 0, 5, 0) : new Padding(5, 2, 5, 5)
            };
            group.Controls.Add(rows);
            parent.Controls.Add(group);
            return rows;
        }

        private void AddSplitSettings(FlowLayoutPanel layout)
        {
            var rows = AddSettingsGroup(layout, "Splits", compact: true);
            rows.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            var columns = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2, RowCount = 4, Margin = Padding.Empty };
            for (int row = 0; row < columns.RowCount; row++) columns.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            rows.Controls.Add(columns);
            AddSplitOption(columns, LevelTimerSplitTriggers.PassCheckpointCrates, "Pass the Checkpoint Crates");
            AddSplitOption(columns, LevelTimerSplitTriggers.BreakCheckpointCrates, "Break the Checkpoint Crates");
            AddSplitOption(columns, LevelTimerSplitTriggers.CollectCrystals, "Collect the Crystals");
            AddSplitOption(columns, LevelTimerSplitTriggers.CollectGems, "Collect the Gems");
            AddSplitOption(columns, LevelTimerSplitTriggers.StepOnPlatforms, "Step on the Platforms");
            AddSplitOption(columns, LevelTimerSplitTriggers.Teleport, "Teleport");
            AddSplitOption(columns, LevelTimerSplitTriggers.Maskform, "Maskform");
            AddSplitOption(columns, LevelTimerSplitTriggers.ClearTime, "Clear Time");
            var group = (GroupBox)rows.Parent;
            // The title offset is already included in the rows' position.
            void FitHeight() => group.MaximumSize = new Size(0, rows.Bottom + group.Padding.Bottom);
            rows.SizeChanged += (s, e) => FitHeight();
            FitHeight();
        }

        private void AddSplitOption(TableLayoutPanel columns, LevelTimerSplitTriggers trigger, string label)
        {
            var option = new CheckBox { Text = label, AutoSize = true, Margin = new Padding(3, 1, 3, 1), Checked = (draft.LevelTimerSplit & trigger) != 0 };
            option.CheckedChanged += (s, e) =>
            {
                if (option.Checked) draft.LevelTimerSplit |= trigger;
                else draft.LevelTimerSplit &= ~trigger;
            };
            int index = columns.Controls.Count;
            columns.Controls.Add(option, index % 2, index / 2);
        }

        private void AddChangeLogSettings(FlowLayoutPanel groups)
        {
            var layout = AddSettingsGroup(groups, "Change Log", HotkeyControl.MinimumGroupWidth);
            var enabled = new CheckBox { Text = "Change Log", AutoSize = true, Checked = draft.ChangeLogEnabled };
            enabled.CheckedChanged += (s, e) => draft.ChangeLogEnabled = enabled.Checked;
            layout.Controls.Add(enabled);

            var durationRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            durationRow.Controls.Add(new Label { Text = "Display time", AutoSize = true, Anchor = AnchorStyles.Left });
            var duration = new NumericUpDown { Minimum = 1, Maximum = 10, Value = draft.ChangeLogDisplayTime, Width = 58, AccessibleName = "Display time" };
            duration.ValueChanged += (s, e) => draft.ChangeLogDisplayTime = (int)duration.Value;
            duration.Enter += (s, e) => manager.SetEditing(true);
            duration.Leave += (s, e) => manager.SetEditing(false);
            durationRow.Controls.Add(duration);
            durationRow.Controls.Add(new Label { Text = "seconds", AutoSize = true, Anchor = AnchorStyles.Left });
            layout.Controls.Add(durationRow);

            var hotkeyOnly = new CheckBox { Text = "Hotkey only", AutoSize = true, Checked = draft.ChangeLogHotkeyOnly };
            hotkeyOnly.CheckedChanged += (s, e) => draft.ChangeLogHotkeyOnly = hotkeyOnly.Checked;
            layout.Controls.Add(hotkeyOnly);
            AddDisplayPosition(layout, "Change Log display position", (int)draft.ChangeLogDisplayPosition,
                position => draft.ChangeLogDisplayPosition = (TimerDisplayPosition)position, "Left", "Right");
        }

        private void AddDisplayPosition(FlowLayoutPanel layout, string label, int selected, Action<int> setPosition, params string[] choices)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true });
            var position = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = label };
            position.Items.AddRange(choices);
            position.SelectedIndex = selected;
            position.SelectedIndexChanged += (s, e) => setPosition(position.SelectedIndex);
            position.Enter += (s, e) => manager.SetEditing(true);
            position.Leave += (s, e) => manager.SetEditing(false);
            layout.Controls.Add(position);
        }

        private void FinishPathEdit()
        {
            if (string.IsNullOrWhiteSpace(path.Text) || path.Text == pathBeforeEdit)
                path.Text = pathBeforeEdit ?? draft.SteamPath;
            draft.SteamPath = path.Text.Trim();
            path.Select(0, 0);
        }

        private void WireFocusClearing(Control root)
        {
            // Clearing focus during a button press cancels its mouse capture and click.
            // Only passive surfaces should clear the active editor; inputs handle focus normally.
            if (root is Form || root is Panel || root is GroupBox || root is Label || root is UserControl)
                root.MouseDown += (s, e) => { ActiveControl = null; };
            foreach (Control child in root.Controls)
            {
                WireFocusClearing(child);
            }
        }

        private void SaveSettings()
        {
            FinishPathEdit();
            if (hotkeys != null && !hotkeys.ValidateSpeeds()) return;
            try
            {
                hotkeys?.RemoveEmptyBindings();
                foreach (var binding in draft.Hotkeys.Values)
                {
                    binding.Alternatives?.RemoveAll(alternative => alternative == null || !alternative.IsAssigned);
                    if (binding.Alternatives?.Count == 0) binding.Alternatives = null;
                }
                draft.Save();
                settings.CopyFrom(draft);
                manager.ReloadSettings();
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not save settings: " + ex.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();
            // 
            // SettingsForm
            // 
            this.ClientSize = new System.Drawing.Size(284, 261);
            this.Name = "SettingsForm";
            this.ResumeLayout(false);

        }
    }
}
