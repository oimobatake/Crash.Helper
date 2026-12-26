using System;
using System.Drawing;
using System.Threading.Tasks;
using Crash.Helper.Input;
using Crash.Helper.Launcher;
using System.Windows.Forms;
using Crash.Helper.Controls;
using Crash.Helper.Memory;
using Crash.Helper.Memory.Fade;
using Crash.Helper.Memory.Respawn;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper
{
    public partial class HelperForm : Form
    {
        private readonly CrashMemory memory;
        private readonly DataControl dataControl;
        private readonly LevelSelectorControl levelSelector;
        private readonly LevelRestart levelRestart;
        private readonly AutoLevelRestartService autoLevelRestart;
        private readonly EnabledDisplayService enabledDisplay = new EnabledDisplayService();
        private readonly LevelTimerService levelTimer;
        private readonly PositionControl positionControl;
        private readonly CheckableGroupBox positionBox;
        private readonly PracticeControl practiceControl;
        private bool advancedAvailable;
        private bool helperActive;
        private readonly CameraControl cameraControl;
        private readonly CheckableGroupBox cameraBox;
        private readonly ProcessControl processControl;
        private readonly Timer refreshTimer;
        private readonly Timer loadingTimer = new Timer { Interval = 33 };
        private readonly Timer launchAvailabilityTimer = new Timer { Interval = 500 };
        private readonly HelperSettings settings;
        private readonly ChangeLog changeLog;
        private readonly Button settingsButton;
        private readonly Button advancedButton;
        private readonly FlowLayoutPanel rightColumn;
        private readonly HotkeyManager hotkeyManager;
        private readonly GameLauncher launcher;
        private bool launchingGame;
        private bool levelLockCleanupComplete;
        private bool levelLockCleanupPending;
        private bool gameSessionSeen;
        private Task<bool> restoration;
        internal bool RestoreRequired { get; private set; }
        private bool Restoring => restoration != null && !restoration.IsCompleted;
        internal bool UpdateClosePending => levelLockCleanupPending || levelLockCleanupComplete || Restoring;

        public HelperForm() : this(new CrashMemory()) { }

        internal HelperForm(CrashMemory memory)
        {
            InitializeComponent();
            try { settings = HelperSettings.Load(); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not load settings: " + ex.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                settings = new HelperSettings();
            }
            this.memory = memory ?? throw new ArgumentNullException(nameof(memory));
            changeLog = new ChangeLog(settings);
            dataControl = new DataControl(memory);
            levelRestart = new LevelRestart(memory);
            levelSelector = new LevelSelectorControl(dataControl)
            {
                IsGameRunning = () => launchingGame || processControl?.WaitingForLaunch == true || RestoreRequired || memory.IsProcessRunning,
                CanRestart = () => levelRestart.CanRestart
            };
            launchAvailabilityTimer.Tick += (s, e) =>
            {
                if (UpdateSuspended || UpdateClosePending) return;
                RefreshLogContext();
                RefreshGameSession();
                levelSelector.RefreshLaunchAvailability();
                if (!helperActive && !UpdateClosePending) enabledDisplay.Refresh(null, null, settings.EnabledDisplayPosition);
            };
            launchAvailabilityTimer.Start();
            Disposed += (s, e) => launchAvailabilityTimer.Dispose();
            levelSelector.SelectLevel(settings.StartupLevel);
            levelSelector.SetLevelImageVisible(settings.LevelImageEnabled);
            launcher = new GameLauncher(settings);
            levelSelector.LaunchRequested += LaunchGame;
            levelSelector.RestartRequested += RestartLevel;
            positionControl = new PositionControl(memory) { Enabled = false };
            cameraControl = new CameraControl { IsLoading = () => memory.IsLoading, PlayerPosition = positionControl.ReadPlayerPosition };
            positionControl.ResetCameraAfterTeleport = cameraControl.ResetForPositionTeleportAsync;
            practiceControl = new PracticeControl();
            practiceControl.SetDeathReset(settings.DeathReset);
            autoLevelRestart = new AutoLevelRestartService(RequestAutoLevelRestart, practiceControl.TakeAutoRestart);
            levelTimer = new LevelTimerService(practiceControl.TakeDeathReset);
            dataControl.AttachChangeLog(changeLog);
            levelSelector.AttachChangeLog(changeLog);
            positionControl.AttachChangeLog(changeLog);
            cameraControl.AttachChangeLog(changeLog);
            practiceControl.AttachChangeLog(changeLog);
            practiceControl.FadeWriteDisabledChanged += positionControl.SetFadeWriteDisabled;
            hotkeyManager = new HotkeyManager(HelperHotkeyActions.Create(memory, dataControl, levelSelector, positionControl, cameraControl, practiceControl), settings,
                () => memory.ProcessHooked, action => { if (!IsDisposed && IsHandleCreated) BeginInvoke(action); },
                () => ForegroundApplication.IsGameOrHelper(memory.LoadMap.Process));
            hotkeyManager.AdvancedControlsEnabled = () => advancedAvailable;
            hotkeyManager.AdvancedInputBlocked = () => LoadingMemory.Read(memory.LoadMap.Process, memory.Profile?.Camera?.PauseMenu);
            hotkeyManager.CombinedActions = cameraControl.HandleCombinedHotkeys;
            hotkeyManager.RunAction = changeLog.RunHotkey;
            cameraControl.EditingChanged += hotkeyManager.SetEditing;
            positionControl.EditingChanged += hotkeyManager.SetEditing;
            hotkeyManager.PositionMovementChanged += positionControl.SetMovement;
            hotkeyManager.PositionSpeedBoostChanged += positionControl.SetSpeedBoost;
            hotkeyManager.CameraMovementChanged += cameraControl.SetMovement;
            hotkeyManager.OrbitMovementChanged += cameraControl.SetOrbitMovement;
            hotkeyManager.CameraSpeedBoostChanged += cameraControl.SetSpeedBoost;
            Deactivate += (s, e) => cameraControl.EndEditing();
            processControl = new ProcessControl(memory, this);
            settingsButton = new Button { Text = "Settings", AutoSize = true, UseVisualStyleBackColor = true };
            settingsButton.Click += (s, e) =>
            {
                using (var window = new SettingsForm(settings, hotkeyManager, memory, () => dataControl.Enabled, processControl.HelperEnabled)) window.ShowDialog(this);
                practiceControl.SetDeathReset(settings.DeathReset);
                if (!settings.ChangeLogEnabled) changeLog.Clear();
                levelSelector.SetLevelImageVisible(settings.LevelImageEnabled);
                hotkeyManager.SetEditing(false);
            };
            advancedButton = new Button
            {
                Text = "Advanced Controls", AutoSize = true, UseVisualStyleBackColor = true,
                TextAlign = ContentAlignment.MiddleCenter
            };
            flowLayoutPanel.FlowDirection = FlowDirection.LeftToRight;
            flowLayoutPanel.WrapContents = false;
            var leftColumn = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
            rightColumn = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(12, 0, 0, 0), Visible = settings.AdvancedControlsEnabled };
            flowLayoutPanel.Controls.Add(leftColumn);
            flowLayoutPanel.Controls.Add(rightColumn);
            leftColumn.Controls.Add(processControl);
            leftColumn.Controls.Add(dataControl);
            leftColumn.Controls.Add(levelSelector);
            leftColumn.Controls.Add(practiceControl);
            positionControl.Location = new Point(7, 19);
            positionControl.Margin = Padding.Empty;
            positionBox = new CheckableGroupBox("Position", positionControl)
            {
                Size = new Size(positionControl.Width + 15, positionControl.Height + 26), Margin = Padding.Empty
            };
            positionBox.CheckedChanged += positionControl.SetGroupEnabled;
            rightColumn.Controls.Add(positionBox);
            cameraControl.Location = new Point(7, 19);
            cameraControl.Margin = Padding.Empty;
            cameraBox = new CheckableGroupBox("Camera", cameraControl)
            {
                Width = cameraControl.Width + 15, Margin = new Padding(0, 5, 0, 0)
            };
            cameraBox.CheckedChanged += cameraControl.SetGroupEnabled;
            cameraControl.SizeChanged += (s, e) => cameraBox.Height = cameraControl.Height + 26;
            cameraBox.Height = cameraControl.Height + 26;
            rightColumn.Controls.Add(cameraBox);
            positionControl.InputStateChanged += RefreshAdvancedGroups;
            cameraControl.InputStateChanged += RefreshAdvancedGroups;
            var settingsRow = new Panel { Height = Math.Max(settingsButton.PreferredSize.Height, advancedButton.PreferredSize.Height), Width = levelSelector.Width, Margin = new Padding(levelSelector.Margin.Left, 3, levelSelector.Margin.Right, 3) };
            settingsButton.AutoSize = false;
            settingsButton.Size = settingsButton.PreferredSize;
            settingsRow.Controls.Add(settingsButton);
            settingsRow.Controls.Add(advancedButton);
            settingsRow.Layout += (s, e) =>
            {
                int width = settingsButton.Width + 8 + advancedButton.Width;
                settingsButton.Location = new Point((settingsRow.ClientSize.Width - width) / 2, 0);
                advancedButton.Location = new Point(settingsButton.Right + 8, 0);
            };
            leftColumn.Controls.Add(settingsRow);
            levelSelector.Layout += (s, e) => settingsRow.Width = levelSelector.Width;
            flowLayoutPanel.Height--;
            refreshTimer = new Timer { Interval = 100 };
            refreshTimer.Tick += (s, e) => RefreshHelper();
            loadingTimer.Tick += (s, e) => RefreshLoading();
            advancedButton.Click += (s, e) => ToggleAdvancedControls();
            hotkeyManager.StatusChanged += (s, e) => RefreshCameraInput();
            RefreshCameraInput();
            processControl.Rescan();
        }

        private void RefreshCameraInput()
        {
            cameraControl.ApplySettings(settings, hotkeyManager.Hotkeys);
            cameraControl.SetInputEnabled(hotkeyManager.CanUseAdvancedInput);
            positionControl.ApplySettings(settings, cameraControl.GetViewOrientation);
            positionControl.SetInputEnabled(hotkeyManager.CanUseAdvancedInput);
        }

        private void RefreshAdvancedGroups()
        {
            positionBox.SetState(helperActive && positionControl.GroupEnabled, advancedAvailable,
                advancedAvailable && !positionControl.InputDisabled);
            bool cameraAvailable = advancedAvailable && memory.Profile?.Camera != null;
            cameraBox.SetState(helperActive && cameraControl.GroupEnabled, cameraAvailable,
                cameraAvailable && !cameraControl.InputDisabled);
        }

        private void RefreshLoading()
        {
            bool loading = memory.IsLevelLoading;
            string map = memory.CurrentLevel.Read();
            RefreshLogContext(map, loading);
            if (UpdateSuspended) { updateLoadingSeen |= loading; return; }
            RefreshLevelTimer();
            autoLevelRestart.Refresh(memory.LoadMap.Process, memory.Profile, practiceControl.AutoLevelRestartEnabled);
            dataControl.SetMaskLoading(loading);
            dataControl.RefreshCurrentLevel(map);
            if (!advancedAvailable) return;
            bool loadingScreen = memory.IsLoading;
            positionControl.SetLoading(loadingScreen);
            positionControl.SetFadeBlocked(FadeMemory.SuspendPositionFreeze(memory.PositionX.Process, memory.Profile));
            cameraControl.SetGameState(loadingScreen, memory.IsDead, map);
        }

        private void RefreshLevelTimer()
        {
            levelTimer.Configure(memory.LoadMap.Process, memory.Profile, practiceControl.LevelTimerEnabled,
                settings.LevelTimerSplit, settings.DeathReset);
            enabledDisplay.Refresh(memory.LoadMap.Process, memory.Profile, settings.EnabledDisplayPosition,
                levelTimer.Display, settings.LevelTimerDisplayPosition, settings.SingleSplitTimeDisplay, settings.SplitsTimeOnly,
                settings.SegmentTime, (settings.LevelTimerSplit & LevelTimerSplitTriggers.ClearTime) != 0,
                changeLog.CurrentMessages, settings.ChangeLogDisplayPosition);
        }

        private void RefreshLogContext(string map = null, bool? loading = null)
        {
            var profile = memory.ProcessHooked ? memory.Profile : null;
            if (profile == null) { HelperLog.SetGameContext("Unknown", "Unknown", "Unknown"); return; }
            map = map ?? memory.CurrentLevel.Read();
            string stage = DataControl.GetLevelDisplayName(map);
            if (string.IsNullOrEmpty(stage)) stage = string.IsNullOrEmpty(map) ? "Unknown" : map;
            bool transitioning = string.IsNullOrEmpty(map) || (loading ?? memory.IsLevelLoading);
            HelperLog.SetGameContext(profile == GameMemoryProfile.Steam ? "Steam" : "Xbox (PC)", stage,
                transitioning ? "Loading" : "In game");
        }

        private void ToggleAdvancedControls()
        {
            bool enabled = !settings.AdvancedControlsEnabled;
            try
            {
                HelperSettings.SaveAdvancedControls(enabled);
                settings.AdvancedControlsEnabled = enabled;
            }
            catch (Exception ex)
            {
                HelperLog.Error("Save Advanced Controls", ex);
                MessageBox.Show(this, "Could not save Advanced Controls.\n" + ex.Message, "Settings", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            cameraControl.EndEditing();
            processControl.Rescan();
            if (!settings.AdvancedControlsEnabled)
            {
                positionControl.ResetControls();
                cameraControl.ResetControls();
            }
            SuspendLayout();
            rightColumn.Visible = settings.AdvancedControlsEnabled;
            ResumeLayout(true);
            PerformLayout();
        }

        private void RefreshGameSession()
        {
            if (memory.ProcessHooked) { gameSessionSeen = true; return; }
            levelRestart.Refresh();
            dataControl.RefreshGameSession();
            if (!gameSessionSeen) return;
            gameSessionSeen = false;
            positionControl.ResetControls();
            cameraControl.ResetControls();
            practiceControl.ResetControls();
        }

        public void ApplyAvailability(bool helperEnabled, bool ready)
        {
            if (UpdateSuspended || Restoring || (helperEnabled && RestoreRequired)) return;
            bool disabling = !helperEnabled && helperActive && !processControl.WaitingForLaunch && !UpdateClosePending;
            RefreshLogContext();
            RefreshGameSession();
            bool canConfigure = !levelLockCleanupPending && !levelLockCleanupComplete;
            ready = canConfigure && helperEnabled && ready && memory.IsSupportedVersion;
            if (!ready && canConfigure)
            {
                try { levelRestart.Stop(); }
                catch (Exception ex) { HelperLog.Error("Stop level restart", ex); }
            }
            dataControl.Enabled = ready;
            if (!helperEnabled && helperActive && !processControl.WaitingForLaunch)
                dataControl.CancelPendingSecret();
            bool advancedReady = ready && settings.AdvancedControlsEnabled;
            advancedAvailable = advancedReady;
            positionControl.SetAvailability(advancedReady);
            cameraControl.SetAvailability(advancedReady ? memory.LoadMap.Process : null, advancedReady ? memory.Profile?.Camera : null);
            if (helperActive != helperEnabled)
            {
                helperActive = helperEnabled;
                positionControl.SetGroupEnabled(helperEnabled);
                cameraControl.SetGroupEnabled(helperEnabled);
            }
            if (disabling)
            {
                dataControl.ResetHelperToggles();
                positionControl.ResetControls(resetMotion: false);
            }
            if (advancedReady) positionControl.RefreshValues();
            RefreshAdvancedGroups();
            practiceControl.SetAvailability(ready ? memory.LoadMap.Process : null, ready ? memory.Profile : null);
            if (disabling) practiceControl.ResetControls();
            else if (!helperEnabled) practiceControl.ResetSessionToggles();
            levelSelector.ApplyAvailability(canConfigure);
            settingsButton.Enabled = canConfigure;
            advancedButton.Enabled = canConfigure;
            hotkeyManager.SetReady(ready);
            RefreshCameraInput();
            if (ready) { RefreshLoading(); loadingTimer.Start(); }
            else
            {
                loadingTimer.Stop();
                changeLog.Clear();
                levelTimer.Stop();
                autoLevelRestart.Dispose();
                enabledDisplay.Refresh(null, null, settings.EnabledDisplayPosition);
            }
            if (ready) refreshTimer.Start();
            else refreshTimer.Stop();
            if (disabling) _ = RetryRestoreAsync();
        }

        internal Task<bool> RetryRestoreAsync()
        {
            if (!Restoring) restoration = RestoreBeforeEnableAsync();
            return restoration;
        }

        private async Task<bool> RestoreBeforeEnableAsync()
        {
            RestoreRequired = true;
            processControl.SetRestoring(true);
            settingsButton.Enabled = advancedButton.Enabled = false;
            levelSelector.ApplyAvailability(false);
            try
            {
                await RestoreGameAsync();
                RestoreRequired = false;
                return true;
            }
            catch (Exception ex)
            {
                HelperLog.Error("Restore game on disable", ex);
                if (!levelLockCleanupPending)
                    MessageBox.Show(this, "Game restoration is incomplete. Enable Helper again to retry before resuming.\n" + ex.Message,
                        "Crash Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                if (!levelLockCleanupPending)
                {
                    processControl.SetRestoring(false);
                    settingsButton.Enabled = advancedButton.Enabled = true;
                    levelSelector.ApplyAvailability(!RestoreRequired);
                }
            }
        }

        private static async Task RetryAsync(Func<Task> action)
        {
            for (int attempt = 0; ; attempt++)
            {
                try { await action(); return; }
                catch (Exception) when (attempt < 2) { await Task.Delay(150 * (attempt + 1)); }
            }
        }

        private async Task RestoreGameAsync()
        {
            try
            {
                await Task.WhenAll(
                    RetryAsync(() => { levelRestart.Dispose(); return Task.CompletedTask; }),
                    RetryAsync(() => { dataControl.RestoreSecretLaunch(); return Task.CompletedTask; }),
                    RetryAsync(dataControl.ReleaseGameAsync),
                    RetryAsync(practiceControl.ReleaseGameAsync),
                    RetryAsync(positionControl.ReleaseGameAsync),
                    RetryAsync(cameraControl.ReleaseGameAsync),
                    RetryAsync(enabledDisplay.StopAsync));
            }
            finally { await RetiredMemory.CollectAsync(); }
        }

        private void LaunchGame(string map)
        {
            if (UpdateSuspended || UpdateClosePending || RestoreRequired || launchingGame || memory.IsProcessRunning) { levelSelector.RefreshLaunchAvailability(); return; }
            var version = settings.LaunchGameVersion;
            launchingGame = true;
            levelSelector.RefreshLaunchAvailability();
            try
            {
                dataControl.BeginLaunchSecret(map, version == GameLaunchVersion.XboxPc ? GameMemoryProfile.Xbox : GameMemoryProfile.Steam);
                launcher.Launch(version, map);
            }
            catch (Exception ex)
            {
                dataControl.CancelPendingSecret();
                string message = version == GameLaunchVersion.XboxPc
                    ? "Failed to launch Xbox (PC). Check that the game is installed for this Windows account."
                    : $"Failed to launch Steam. Tried: {settings.SteamPath}";
                MessageBox.Show(this, $"{message}\nError: {ex.Message}", "Launch failed", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            finally
            {
                launchingGame = false;
                levelSelector.RefreshLaunchAvailability();
            }
            processControl.PrepareForLaunch();
            levelSelector.RefreshLaunchAvailability();
        }

        private void RestartLevel(string map)
        {
            if (UpdateSuspended || !dataControl.Enabled) return;
            try
            {
                int? secret = dataControl.GetRestartSecretValue(map);
                if (levelRestart.FullRestart(map, secret)) OnRestartQueued(map, secret);
            }
            catch (Exception ex)
            {
                HelperLog.Error("Restart level", ex);
                MessageBox.Show(this, "Could not restart the level.\n" + ex.Message, "Level Restart", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            levelSelector.RefreshRestartAvailability();
        }

        private bool RequestAutoLevelRestart(LevelTimerStage stage)
        {
            if (!dataControl.Enabled || !levelRestart.CanRestart) return false;
            try
            {
                string command = "loadmap " + stage.Map;
                int? secret = dataControl.GetRestartSecretValue(command);
                if (!levelRestart.ExecuteAutoLevelRestart(stage, secret)) return false;
                OnRestartQueued(command, secret);
                levelSelector.RefreshRestartAvailability();
                return true;
            }
            catch (Exception ex) { HelperLog.Error("Auto Level Restart", ex); return false; }
        }

        private void OnRestartQueued(string map, int? secret)
        {
            levelTimer.ExpectRestart();
            if (secret.HasValue) dataControl.BeginRestartSecret(map, secret.Value, () => levelRestart.IsLoading);
        }

        private void RefreshHelper()
        {
            if (UpdateSuspended) return;
            if (!memory.HookProcess()) { processControl.OnUnhook(); return; }
            memory.Refresh();
            try { levelRestart.Refresh(); }
            catch (Exception ex) { HelperLog.Error("Refresh level restart", ex); }
            levelSelector.RefreshRestartAvailability();
            if (advancedAvailable) positionControl.RefreshValues();
        }

        private async void HelperForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (!levelLockCleanupComplete)
            {
                e.Cancel = true;
                if (levelLockCleanupPending) return;
                levelLockCleanupPending = true;
                try
                {
                    if (Restoring) await restoration;
                    processControl.SetRestoring(true);
                    dataControl.CancelPendingSecret();
                    ApplyAvailability(false, false);
                    await RestoreGameAsync();
                    await System.Threading.Tasks.Task.WhenAll(practiceControl.ShutdownAsync(), cameraControl.ShutdownAsync(), positionControl.ShutdownAsync(), dataControl.ShutdownLevelLockAsync(), dataControl.ShutdownMasksAsync(), enabledDisplay.StopAsync());
                    levelLockCleanupComplete = true;
                }
                catch (Exception ex)
                {
                    RestoreRequired = true;
                    HelperLog.Error("Restore game hooks on close", ex);
                    MessageBox.Show(this, "Could not restore game hooks.\n" + ex.Message,
                        "Crash Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally { levelLockCleanupPending = false; }
                if (levelLockCleanupComplete) Close();
                return;
            }
            ApplyAvailability(false, false);
            refreshTimer.Dispose();
            loadingTimer.Dispose();
            launchAvailabilityTimer.Dispose();

            hotkeyManager.Dispose();
        }
    }
}
