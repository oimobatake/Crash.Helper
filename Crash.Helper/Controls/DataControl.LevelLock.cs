using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;
using Crash.Helper.Memory.LevelLock;

namespace Crash.Helper.Controls
{
    public partial class DataControl
    {
        private readonly LevelLockService levelLock = new LevelLockService();
        private int levelLockRevision;
        private Task levelLockShutdown;
        private bool showCurrentLevel;
        private bool mapLockActive;
        private ComboBox levelList;
        private string observedLevel;
        internal event EventHandler<string> CurrentLevelChanged;

        private async void ClearLevelLockForExitedGame()
        {
            if (memory == null || memory.ProcessHooked || (!freezeMapEnabled && !mapLockActive && !levelLockCheckbox.Checked)) return;
            ++levelLockRevision;
            freezeMapEnabled = false;
            mapLockActive = false;
            storedMap = null;
            showCurrentLevel = true;
            ShowMapLock("-", false, Color.Black);
            MapLockChanged?.Invoke(this, null);
            if (levelLockShutdown != null) return;
            try { await levelLock.SetAsync(null, null); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { HelperLog.Error("Release exited game's level lock", ex); }
        }

        internal void AttachLevelControls(GroupBox levelBox, ComboBox levelList)
        {
            this.levelList = levelList;
            levelLabel.Text = "Level:";
            nowMapLabels.Text = "-";
            levelLabel.Location = new Point(7, 22);
            nowMapLabels.Location = new Point(46, 22);
            levelLockCheckbox.Top = secretLevelCheckbox.Top = 107;
            var controls = new Control[] { levelLabel, nowMapLabels, levelLockCheckbox, secretLevelCheckbox };
            foreach (var control in controls)
            {
                control.Enabled = control != secretLevelCheckbox && Enabled;
                levelBox.Controls.Add(control);
            }
            levelBox.Layout += (s, e) => LevelSelectorControl.CenterPair(levelBox, levelLockCheckbox, secretLevelCheckbox, levelList.Left);
            LevelSelectorControl.CenterPair(levelBox, levelLockCheckbox, secretLevelCheckbox, levelList.Left);
            // These controls now live outside Data, but still follow the helper/game availability.
            EnabledChanged += (s, e) =>
            {
                foreach (var control in controls) if (control != secretLevelCheckbox) control.Enabled = Enabled;
                UpdateSecretLevel();
            };
            Height = 100;
        }

        internal static string GetMapCommand(string level)
        {
            if (string.IsNullOrWhiteSpace(level)) return string.Empty;
            level = level.Trim();
            const string prefix = "loadmap ";
            if (level.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) level = level.Substring(prefix.Length).Trim();
            return prefix + level;
        }

        private static string GetLevelDisplayName(string level)
        {
            string command = GetMapCommand(level);
            return LevelSelectorControl.Levels.FirstOrDefault(pair => string.Equals(pair.Value, command, StringComparison.OrdinalIgnoreCase)).Key ?? string.Empty;
        }

        private void OnCurrentLevelChanged(string oldValue, string newValue)
        {
            SafeAction(() =>
            {
                RefreshLevelDisplay();
                if (!Enabled || !memory.ProcessHooked || memory.Profile != GameMemoryProfile.Steam) return;
                string command = GetMapCommand(newValue);
                if (command.Length == 0 || string.Equals(observedLevel, command, StringComparison.OrdinalIgnoreCase)) return;
                observedLevel = command;
                CurrentLevelChanged?.Invoke(this, GetLevelDisplayName(command));
            });
        }

        private void OnLevelLockCheckedChanged(object sender, EventArgs e)
        {
            if (suppressLevelLockCheckboxEvent || !Enabled || memory == null || !memory.ProcessHooked) return;
            if (levelLockCheckbox.Checked) LockSelectedLevel();
            else StopMapLock();
        }

        internal void LockSelectedLevel()
        {
            var level = levelList?.SelectedItem as string ?? string.Empty;
            if (LevelSelectorControl.Levels.TryGetValue(level, out var map)) SetMapLock(map, level);
            else if (!freezeMapEnabled) ShowMapLock(nowMapLabels.Text, false, Color.Black);
        }

        internal void ToggleLevelLock() { if (levelLockCheckbox.Enabled) levelLockCheckbox.Checked = !levelLockCheckbox.Checked; }

        private void OnLoadMapChanged(string oldValue, string newValue)
        {
            SafeAction(() =>
            {
                if (memory == null || !Enabled || !memory.ProcessHooked) return;
                if (!freezeMapEnabled)
                {
                    storedMap = newValue;
                    // A new game-side command replaces the current-level display used after unlocking.
                    showCurrentLevel = false;
                }
                RefreshLevelDisplay();
            });
        }

        private void RefreshLevelDisplay()
        {
            if (memory == null || !Enabled || !memory.ProcessHooked) return;
            string map = showCurrentLevel ? null : memory.LoadMap.Read();
            if (string.IsNullOrWhiteSpace(map)) map = memory.CurrentLevel.Read();
            else if (freezeMapEnabled) map = storedMap;
            nowMapLabels.Text = GetLevelDisplayName(map);
        }

        public async void SetMapLock(string mapValue, string mapKey, bool startFreeze = true)
        {
            if (levelLockShutdown != null || !Enabled || memory == null || !memory.ProcessHooked || !memory.IsSupportedVersion || string.IsNullOrEmpty(mapValue)) return;
            mapValue = GetMapCommand(mapValue);
            if (mapValue.Length == 0) return;
            int revision = ++levelLockRevision;
            showCurrentLevel = false;
            storedMap = mapValue;
            freezeMapEnabled = startFreeze;
            mapLockActive = false;
            ShowMapLock(mapKey, startFreeze, startFreeze ? Color.DarkGoldenrod : Color.Black);
            MapLockChanged?.Invoke(this, storedMap);
            var process = memory.LoadMap.Process;
            try
            {
                await levelLock.SetAsync(startFreeze ? process : null, startFreeze ? mapValue : null);
                if (revision != levelLockRevision || IsDisposed || levelLockShutdown != null || updateSuspended || !Enabled || !memory.ProcessHooked || process.HasExited || memory.LoadMap.Process?.Id != process.Id) return;
                mapLockActive = startFreeze;
                UpdateSecretLevel();
                // Apply the selected map once; subsequent writes are intercepted inside the game.
                memory.LoadMap.Write(mapValue);
                ShowMapLock(mapKey, startFreeze, startFreeze ? Color.DodgerBlue : Color.Black);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (process.HasExited) { RefreshGameSession(); return; }
                ReportLevelLockFailure(revision, ex);
            }
        }

        public async void StopMapLock()
        {
            int revision = ++levelLockRevision;
            freezeMapEnabled = false;
            mapLockActive = false;
            storedMap = null;
            showCurrentLevel = true;
            ShowMapLock(GetLevelDisplayName(memory?.CurrentLevel.Read()), false, Color.Black);
            MapLockChanged?.Invoke(this, null);
            if (levelLockShutdown != null) return;
            try { await levelLock.SetAsync(null, null); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportLevelLockFailure(revision, ex); }
        }

        private async void StopMapFreeze()
        {
            mapLockActive = false;
            UpdateSecretLevel();
            if (levelLockShutdown != null) return;
            int revision = ++levelLockRevision;
            try { await levelLock.SetAsync(null, null); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ReportLevelLockFailure(revision, ex); }
        }

        private void ShowMapLock(string label, bool enabled, Color color)
        {
            nowMapLabels.Text = label;
            nowMapLabels.ForeColor = color;
            suppressLevelLockCheckboxEvent = true;
            try { levelLockCheckbox.Checked = enabled; }
            finally { suppressLevelLockCheckboxEvent = false; }
            UpdateSecretLevel();
        }

        private void ReportLevelLockFailure(int revision, Exception error)
        {
            System.Diagnostics.Trace.WriteLine("[LevelLock] " + error);
            if (revision != levelLockRevision || IsDisposed || levelLockShutdown != null) return;
            if (memory == null || !memory.ProcessHooked) { RefreshGameSession(); return; }
            freezeMapEnabled = false;
            mapLockActive = false;
            storedMap = null;
            showCurrentLevel = true;
            ShowMapLock(GetLevelDisplayName(memory?.CurrentLevel.Read()), false, Color.Black);
            MapLockChanged?.Invoke(this, null);
            System.Windows.Forms.MessageBox.Show(this, "Could not change level lock.\n" + error.Message,
                "Level lock", System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
        }

        internal Task ShutdownLevelLockAsync()
        {
            if (levelLockShutdown == null || levelLockShutdown.IsFaulted || levelLockShutdown.IsCanceled)
            {
                ++levelLockRevision;
                mapLockActive = false;
                UpdateSecretLevel();
                levelLockShutdown = levelLock.ShutdownAsync();
            }
            return levelLockShutdown;
        }
    }
}
