using System;
using Crash.Helper.Memory;
using System.Drawing;
using System.Windows.Forms;

namespace Crash.Helper.Controls
{
    public partial class DataControl
    {
        private CheckBox secretLevelCheckbox;
        private System.Windows.Forms.Timer secretLevelTimer;
        private readonly SecretLaunch launchSecret = new SecretLaunch();
        private bool secretBeforeLaunch;
        private string secretLevelSelection, pendingSecretLevel;
        private bool secretLevelSelected, pendingLoadingSeen, waitingForRestartTarget;
        private int pendingSecretValue, pendingSecretProcessId;
        private DateTime pendingSecretDeadline, pendingReadySince;
        private Func<bool> restartLoading;
        private bool refreshingSecretCheckbox;

        internal void SetSelectedLevel(string level)
        {
            secretLevelSelection = level;
            if (IsMapFrozen) LockSelectedLevel();
            UpdateSecretLevel();
        }

        internal void SetSecretLaunchAvailability(bool enabled)
        {
            secretBeforeLaunch = enabled;
            UpdateSecretLevel();
        }

        internal void BeginLaunchSecret(string map, GameMemoryProfile profile)
        {
            if (memory == null || memory.ProcessHooked) return;
            string level = GetLevelDisplayName(map);
            if (string.IsNullOrEmpty(level)) return;
            launchSecret.Begin(profile, GetMapCommand(map).Substring("loadmap ".Length), SecretLevelRules.GetValue(level, secretLevelSelected));
            UpdateSecretLevel();
        }

        internal int? GetRestartSecretValue(string map) => freezeMapEnabled ? (int?)null :
            SecretLevelRules.GetValue(GetLevelDisplayName(map), secretLevelSelected);

        internal void BeginRestartSecret(string map, int value, Func<bool> isLoading)
        {
            if (!memory.ProcessHooked) return;
            launchSecret.Stop();
            BeginPendingSecret(GetLevelDisplayName(map), value, memory.LoadMap.Process.Id, isLoading);
        }

        private void BeginPendingSecret(string level, int value, int processId, Func<bool> isRestartLoading)
        {
            if (string.IsNullOrEmpty(level)) { ClearPendingSecret(); return; }
            pendingSecretLevel = level;
            pendingSecretValue = value;
            pendingSecretProcessId = processId;
            pendingLoadingSeen = false;
            pendingReadySince = DateTime.MinValue;
            restartLoading = isRestartLoading;
            waitingForRestartTarget = restartLoading != null;
            pendingSecretDeadline = DateTime.UtcNow.AddSeconds(waitingForRestartTarget ? 2 : 60);
            UpdateSecretLevel();
        }

        private void ClearPendingSecret()
        {
            pendingSecretLevel = null;
            restartLoading = null;
        }

        internal void CancelPendingSecret()
        {
            launchSecret.Stop();
            ClearPendingSecret();
            UpdateSecretLevel();
        }

        private void InitializeSecretLevel()
        {
            secretLevelCheckbox = new CheckBox { Text = "Secret level", AutoSize = true, Location = new Point(125, 137), TabIndex = 25, Enabled = false };
            dataBox.Controls.Add(secretLevelCheckbox);
            secretLevelTimer = new System.Windows.Forms.Timer { Interval = 10 };
            secretLevelTimer.Tick += (s, e) => UpdateSecretLevel();
            secretLevelCheckbox.CheckedChanged += (s, e) =>
            {
                if (refreshingSecretCheckbox) return;
                secretLevelSelected = secretLevelCheckbox.Checked;
                UpdateSecretLevel();
            };
            EnabledChanged += (s, e) => UpdateSecretLevel();
        }

        private void UpdatePendingSecret(bool canRead)
        {
            var now = DateTime.UtcNow;
            if (now >= pendingSecretDeadline || (restartLoading != null && !Enabled) ||
                (pendingSecretProcessId != 0 && (!canRead || memory.LoadMap.Process?.Id != pendingSecretProcessId)))
            {
                ClearPendingSecret();
                return;
            }
            if (!canRead || !Enabled) return;

            pendingSecretProcessId = memory.LoadMap.Process.Id;
            bool atTarget = GetLevelDisplayName(memory.CurrentLevel.Read()) == pendingSecretLevel;
            bool loading = restartLoading?.Invoke() ?? memory.IsLoading;
            pendingLoadingSeen |= loading;
            if (restartLoading != null)
            {
                // The restart applies the initial value on the game thread. Only maintain it while its target loads.
                if (!atTarget)
                {
                    if (!waitingForRestartTarget) ClearPendingSecret();
                    return;
                }
                if (waitingForRestartTarget)
                {
                    // The current map can already match before a same-level restart begins.
                    if (!pendingLoadingSeen) return;
                    waitingForRestartTarget = false;
                    pendingSecretDeadline = now.AddSeconds(60);
                }
            }

            memory.SecretLevel.Write(pendingSecretValue);
            if (loading || !atTarget) pendingReadySince = DateTime.MinValue;
            else
            {
                if (pendingReadySince == DateTime.MinValue) pendingReadySince = now;
                if (pendingLoadingSeen || (now - pendingReadySince).TotalMilliseconds >= 100) ClearPendingSecret();
            }
        }

        private void UpdateSecretLevel()
        {
            if (secretLevelCheckbox == null || secretLevelTimer == null) return;
            if (updateSuspended)
            {
                if (restartLoading != null) ClearPendingSecret();
                secretLevelCheckbox.Enabled = false;
                secretLevelTimer.Stop();
                return;
            }

            bool canRead = memory != null && memory.ProcessHooked && memory.IsSupportedVersion;
            if (launchSecret.Pending)
            {
                if (freezeMapEnabled) launchSecret.Stop();
                else
                {
                    var process = canRead && Enabled ? memory.LoadMap.Process : null;
                    string map = process == null ? null : memory.CurrentLevel.Read();
                    var restart = process == null ? null : memory.Profile.Restart;
                    bool loading = restart == null || memory.IsLoading ||
                        LoadingMemory.Read(process, restart.StreamingIn) || LoadingMemory.Read(process, restart.StreamingOut);
                    launchSecret.Refresh(process, process == null ? null : memory.Profile, map, loading);
                }
            }
            if (freezeMapEnabled && pendingSecretLevel != null) ClearPendingSecret();
            if (pendingSecretLevel != null) UpdatePendingSecret(canRead);
            bool active = Enabled && canRead && freezeMapEnabled && mapLockActive;
            bool preparing = secretBeforeLaunch && memory != null && !memory.ProcessHooked;
            bool canRestartWithSelection = Enabled && canRead && !freezeMapEnabled && memory.Profile.Restart != null;
            string level = active ? GetLevelDisplayName(storedMap) : secretLevelSelection;
            int defaultValue = SecretLevelRules.GetValue(level, false);
            int secretValue = SecretLevelRules.GetValue(level, true);
            bool canChoose = defaultValue != secretValue;
            bool fixedSecret = !canChoose && defaultValue != 0;
            if (!canChoose) secretLevelSelected = false;
            bool available = active || preparing || canRestartWithSelection;
            secretLevelCheckbox.Enabled = !launchSecret.Pending && pendingSecretLevel == null && available && canChoose;
            refreshingSecretCheckbox = true;
            try { secretLevelCheckbox.Checked = fixedSecret || (available && secretLevelSelected); }
            finally { refreshingSecretCheckbox = false; }

            if (active || launchSecret.Pending || pendingSecretLevel != null) secretLevelTimer.Start();
            else secretLevelTimer.Stop();
            if (active) memory.SecretLevel.Write(secretLevelSelected ? secretValue : defaultValue);
        }

        public void ToggleSecretLevel() { if (secretLevelCheckbox.Enabled) secretLevelCheckbox.Checked = !secretLevelCheckbox.Checked; }
    }
}
