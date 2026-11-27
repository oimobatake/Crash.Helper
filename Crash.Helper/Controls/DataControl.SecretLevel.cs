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
        private bool secretBeforeLaunch;
        private string secretLevelSelection, pendingSecretLevel;
        private bool secretLevelSelected, pendingLoadingSeen, waitingForRestartTarget;
        private int pendingSecretValue, pendingSecretProcessId;
        private DateTime pendingSecretDeadline, pendingReadySince;
        private Func<bool> restartLoading;
        private bool refreshingSecretCheckbox;

        internal void SetSecretLevelSelection(string level)
        {
            secretLevelSelection = level;
            UpdateSecretLevel();
        }

        internal void SetSecretLaunchAvailability(bool enabled)
        {
            secretBeforeLaunch = enabled;
            UpdateSecretLevel();
        }

        internal void BeginLaunchSecret(string map)
        {
            if (memory == null || memory.ProcessHooked) return;
            string level = GetLevelDisplayName(map);
            BeginPendingSecret(level, SecretLevelRules.GetValue(level, secretLevelSelected), 0, null);
        }

        internal int? GetRestartSecretValue(string map) => freezeMapEnabled ? (int?)null :
            SecretLevelRules.GetValue(GetLevelDisplayName(map), secretLevelSelected);

        internal void BeginRestartSecret(string map, int value, Func<bool> isLoading)
        {
            if (!memory.ProcessHooked) return;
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
                    waitingForRestartTarget = false;
                    pendingSecretDeadline = now.AddSeconds(60);
                }
            }

            bool loading = restartLoading?.Invoke() ?? memory.IsLoading;
            pendingLoadingSeen |= loading;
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
            if (pendingSecretLevel != null) UpdatePendingSecret(canRead);
            bool active = Enabled && canRead && freezeMapEnabled && mapLockActive;
            bool preparing = secretBeforeLaunch && memory != null && !memory.ProcessHooked;
            bool canRestartWithSelection = Enabled && canRead && !freezeMapEnabled && memory.Profile == GameMemoryProfile.Steam;
            string level = active ? GetLevelDisplayName(storedMap) : secretLevelSelection;
            secretLevelCheckbox.Enabled = pendingSecretLevel == null && (active || preparing || canRestartWithSelection) &&
                SecretLevelRules.GetValue(level, true) != SecretLevelRules.GetValue(level, false);
            if (secretLevelCheckbox.Enabled || canRead)
            {
                refreshingSecretCheckbox = true;
                try { secretLevelCheckbox.Checked = secretLevelCheckbox.Enabled ? secretLevelSelected : memory.SecretLevel.Read() != 0; }
                finally { refreshingSecretCheckbox = false; }
            }
            secretLevelTimer.Interval = active || pendingSecretLevel != null ? 10 : 100;
            if (active || pendingSecretLevel != null || (canRead && !secretLevelCheckbox.Enabled)) secretLevelTimer.Start();
            else secretLevelTimer.Stop();
            if (active && pendingSecretLevel == null) memory.SecretLevel.Write(SecretLevelRules.GetValue(level, secretLevelSelected));
        }

        public void ToggleSecretLevel() { if (secretLevelCheckbox.Enabled) secretLevelCheckbox.Checked = !secretLevelCheckbox.Checked; }
    }
}
