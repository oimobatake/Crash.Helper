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
            var helperPage = new TabPage("CrashHelper") { Padding = new Padding(8), AutoScroll = true };
            var hotkeysPage = new TabPage("Hotkeys") { Padding = new Padding(12), AutoScroll = true, AutoScrollMargin = new Size(12, 12) };
            tabs.TabPages.Add(gamePage);
            tabs.TabPages.Add(helperPage);
            tabs.TabPages.Add(hotkeysPage);
            gamePage.Controls.Add(new GameFlagControl(memory, canEditGame) { Dock = DockStyle.Top });
            var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Top };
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
            AddDisplayPosition(layout, "Enabled display position", draft.EnabledDisplayPosition, position => draft.EnabledDisplayPosition = position);
            AddDisplayPosition(layout, "Level Timer position", draft.LevelTimerPosition, position => draft.LevelTimerPosition = position);
            var resetOnDeath = new CheckBox { Text = "Reset Level Timer on death", AutoSize = true, Checked = draft.LevelTimerResetOnDeath };
            resetOnDeath.CheckedChanged += (s, e) => draft.LevelTimerResetOnDeath = resetOnDeath.Checked;
            layout.Controls.Add(resetOnDeath);
            layout.Controls.Add(new Label { Text = "Stage action on death", AutoSize = true });
            var deathAction = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Stage action on death" };
            deathAction.Items.AddRange(new[] { "Normal respawn", "Retry without loading (Steam)", "Level Restart (reload stage)" });
            deathAction.SelectedIndex = Enum.IsDefined(typeof(PracticeDeathAction), draft.DeathAction) ? (int)draft.DeathAction : 0;
            deathAction.SelectedIndexChanged += (s, e) => draft.DeathAction = (PracticeDeathAction)deathAction.SelectedIndex;
            deathAction.Enter += (s, e) => manager.SetEditing(true);
            deathAction.Leave += (s, e) => manager.SetEditing(false);
            layout.Controls.Add(deathAction);
            layout.Controls.Add(CreateLapSettings());
            var levelImage = new CheckBox { Text = "Level Image", AutoSize = true, Checked = draft.LevelImageEnabled };
            levelImage.CheckedChanged += (s, e) => draft.LevelImageEnabled = levelImage.Checked;
            layout.Controls.Add(levelImage);
            var autoUpdate = new CheckBox { Text = "Auto Update", AutoSize = true, Checked = draft.AutoUpdate };
            autoUpdate.CheckedChanged += (s, e) => draft.AutoUpdate = autoUpdate.Checked;
            layout.Controls.Add(autoUpdate);
            helperPage.Controls.Add(layout);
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
                    hotkeysPage.Controls.Add(hotkeys);
                    WireFocusClearing(hotkeys);
                    hotkeysPage.ResumeLayout(true);
                }
                ActiveControl = tabs; tabs.Focus(); path.Select(0, 0);
            };
            FormClosed += (s, e) => manager.SetEditing(false);
            ResumeLayout(true);
        }

        private GroupBox CreateLapSettings()
        {
            var group = new GroupBox { Text = "Level Timer laps", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            var rows = new FlowLayoutPanel
            {
                AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Location = group.DisplayRectangle.Location, Padding = new Padding(5, 2, 5, 5)
            };
            AddLapOption(rows, LevelTimerLapTriggers.CheckpointPass, "Pass a checkpoint crate");
            AddLapOption(rows, LevelTimerLapTriggers.CheckpointBreak, "Break a checkpoint crate");
            AddLapOption(rows, LevelTimerLapTriggers.Crystal, "Collect a Power Crystal (Crash 2 / 3)");
            AddLapOption(rows, LevelTimerLapTriggers.Gem, "Collect a gem (Crash 2 / 3)");
            AddLapOption(rows, LevelTimerLapTriggers.Platform, "Board a forced-movement platform");
            group.Controls.Add(rows);
            return group;
        }

        private void AddLapOption(FlowLayoutPanel rows, LevelTimerLapTriggers trigger, string label)
        {
            var option = new CheckBox { Text = label, AutoSize = true, Checked = (draft.LevelTimerLaps & trigger) != 0 };
            option.CheckedChanged += (s, e) =>
            {
                if (option.Checked) draft.LevelTimerLaps |= trigger;
                else draft.LevelTimerLaps &= ~trigger;
            };
            rows.Controls.Add(option);
        }

        private void AddDisplayPosition(FlowLayoutPanel layout, string label, EnabledDisplayPosition selected,
            Action<EnabledDisplayPosition> setPosition)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true });
            var position = new ComboBox { Width = 300, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = label };
            position.Items.AddRange(new[] { "Top left", "Top right", "Bottom left", "Bottom right" });
            position.SelectedIndex = (int)selected;
            position.SelectedIndexChanged += (s, e) => setPosition((EnabledDisplayPosition)position.SelectedIndex);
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
