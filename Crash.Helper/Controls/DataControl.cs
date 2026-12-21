using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;
using System.Threading;

namespace Crash.Helper.Controls
{
    public partial class DataControl : UserControl
    {
        // Event fired when map lock state changes. Parameter is storedMap or null when unlocked.
        public event EventHandler<string> MapLockChanged;

        // suppress checkbox event when setting Checked programmatically
        private bool suppressLevelLockCheckboxEvent;
        // suppress restart checkbox programmatic event
        private bool suppressRestartCheckboxEvent = false;
        private System.Threading.Timer restartTimer;
        // when true, always keep Restart flag true in memory
        private bool restartForceEnabled = false;
        private CrashMemory memory;

        private int storedLives = 1;
        private volatile bool updateSuspended;
        private bool resumingUpdate;
        private string storedMap = null;

        private System.Threading.Timer livesFreezeTimer;
        private bool freezeMapEnabled = false;

        public DataControl(CrashMemory memory)
        {
            this.memory = memory ?? throw new ArgumentNullException(nameof(memory));

            memory.Lives.OnValueChange += OnLivesChange;
            memory.Masks.OnValueChange += OnMasksChange;
            //memory.Restart.OnValueChange += OnRestartChange;

            InitializeComponent();
            InitializeMasks();
            InitializeSecretLevel();
            levelLockCheckbox.CheckedChanged += OnLevelLockCheckedChanged;
            damageMaskformCheckbox.Enabled = false;
        }

        public DataControl()
        {
            InitializeComponent();
            InitializeMasks();
            InitializeSecretLevel();
            levelLockCheckbox.CheckedChanged += OnLevelLockCheckedChanged;
            damageMaskformCheckbox.Enabled = false;
        }

        // Public accessor for whether map freeze is active
        public bool IsMapFrozen => freezeMapEnabled;

        public int Lives
        {
            set => RefreshLives(value);
        }

        public int Masks
        {
            set => RefreshMasks(value);
        }

        private void OnLivesChange(int oldLives, int newLives)
        {
            SafeAction(() => {
                if (!Enabled || !memory.ProcessHooked) return;
                if (freezeLivesCheckbox.Checked)
                {
                    memory.Lives.Write(storedLives);
                }
                else
                {
                    RefreshLives();
                }
            });
        }

        /*
        private void OnRestartChange(byte oldValue, byte newValue)
        {
            // Update UI to reflect actual memory value (do not write back here)
            SafeAction(() => {
                try
                {
                    suppressRestartCheckboxEvent = true;
                    displayRestartCheckBox.Checked = newValue != 0;
                }
                finally { suppressRestartCheckboxEvent = false; }
            });
        }
        */

        private void livesUpButton_Click(object sender, EventArgs e) => WriteLives(memory.Lives.Read() + 1);
        private void livesDownButton_Click(object sender, EventArgs e) => WriteLives(memory.Lives.Read() - 1);

        private void WriteLives(int value)
        {
            memory.Lives.Write(value);
            RefreshLives(value);
            changeLog?.RecordValue("Lives", value);
        }

        private void freezeLivesCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            if (freezeLivesCheckbox.Checked)
            {
                FreezeLives();
                StartLivesFreeze();
            }
            else
            {
                StopLivesFreeze();
                storedLives = -1;
                livesLabel.ForeColor = Color.Black;
            }
        }

        /*
        private void displayRestartCheckBox_CheckedChanged(object sender, EventArgs e)
        {
            if (suppressRestartCheckboxEvent) return;

            // user toggled the checkbox: if checked, force Restart=true continuously; if unchecked, follow game state
            restartForceEnabled = displayRestartCheckBox.Checked;
            if (restartForceEnabled)
            {
                // immediately write true and start timer to maintain it
                try { memory.Restart.Write((byte)1); } catch { }
                StartRestart();
            }
            else
            {
                // stop forcing; stop timer and reflect current memory state in UI
                StopRestart();
                try
                {
                    suppressRestartCheckboxEvent = true;
                    displayRestartCheckBox.Checked = memory.Restart.Read() != 0;
                }
                catch { }
                finally { suppressRestartCheckboxEvent = false; }
            }
        }

        private void StartRestart()
        {
            StopRestart();
            restartTimer = new System.Threading.Timer(_ => {
                try { memory.Restart.Write((byte)1); } catch { }
            }, null, 0, 50);
        }
        */

        private void StopRestart()
        {
            DrainStoppedTimer(ref restartTimer);
        }

        private void FreezeLives()
        {
            storedLives = memory.Lives.Read();
            livesLabel.ForeColor = Color.DodgerBlue;
        }

        /*
        private void DisplayRestart(bool restart)
        {
            memory.Restart.Write(restart ? (byte)1 : (byte)0);
        }
        */

        private void StartLivesFreeze()
        {
            StopLivesFreeze();
            livesFreezeTimer = new System.Threading.Timer(_ =>
            {
                if (memory == null || !Enabled || !memory.ProcessHooked) return;

                int target = storedLives;
                if (target >= 0 && memory.Lives.Read() != target && target == storedLives && Enabled)
                {
                    memory.Lives.Write(target);
                }
            }, null, 0, 10);
        }

        private void StopLivesFreeze()
        {
            DrainStoppedTimer(ref livesFreezeTimer);
        }

        private void RefreshLives(int newLives = -1)
        {
            int lives = newLives != -1 ? newLives : memory.Lives.Read();

            SafeAction(() =>
            {
                livesDownButton.Enabled = lives > 0;
                livesUpButton.Enabled = lives < 999;
                livesLabel.Text = "Lives: " + lives;

                if (storedLives != -1)
                {
                    storedLives = lives;
                }
            });
        }

        private void SafeAction(Action action)
        {
            if (action == null) return;
            if (this.InvokeRequired)
            {
                try
                {
                    this.Invoke(action);
                }
                catch (ObjectDisposedException)
                {
                    System.Diagnostics.Trace.WriteLine("[DataControl] SafeAction skipped: control disposed.");
                }
                catch (InvalidOperationException)
                {
                    System.Diagnostics.Trace.WriteLine("[DataControl] SafeAction skipped: invalid invoke state.");
                }
            }
            else
            {
                action();
            }
        }

        internal void RefreshGameSession()
        {
            if (memory == null || memory.ProcessHooked) return;
            currentLevelMap = null;
            nowMapLabels.Text = "-";
            ResetDataToggles();
        }

        internal void ResetHelperToggles()
        {
            secretLevelSelected = false;
            ResetDataToggles();
        }

        private void ResetDataToggles()
        {
            freezeLivesCheckbox.Checked = false;
            freezeMasksCheckbox.Checked = false;
            damageMaskformCheckbox.Checked = false;
            ClearLevelLock();
            UpdateSecretLevel();
        }

        private void dataBox_EnabledChanged(object sender, EventArgs e)
        {
            if (memory == null || updateSuspended) return;
            ConfigureMaskEvents();

            if (Enabled)
            {
                if (!freezeMasksCheckbox.Checked)
                {
                    SyncStoredMasksWithCurrent();
                }

                RefreshLives(resumingUpdate && freezeLivesCheckbox.Checked ? storedLives : -1);
                RefreshMasks();

                if (freezeLivesCheckbox.Checked)
                {
                    // 再フック時は直前の保持値を優先して再適用する
                    if (storedLives < 0)
                    {
                        storedLives = memory.Lives.Read();
                    }
                    memory.Lives.Write(storedLives);
                    livesLabel.ForeColor = Color.DodgerBlue;
                    StartLivesFreeze();
                }
                damageMaskformCheckbox.Enabled = freezeMasksCheckbox.Checked;
                if (freezeMapEnabled && !string.IsNullOrEmpty(storedMap))
                {
                    SetMapLock(storedMap);
                }

                /*
                if (restartForceEnabled || displayRestartCheckBox.Checked)
                {
                    // 再フック時にRestart強制状態を復元
                    restartForceEnabled = true;
                    try { memory.Restart.Write((byte)1); } catch { }
                    StartRestart();
                }
                */
            }
            else
            {
                StopLivesFreeze();
                StopMapFreeze();
                StopRestart();
            }
        }

        public void SetLives(int value)
        {
            if (!Enabled || !memory.ProcessHooked) return;
            storedLives = value;
            WriteLives(value);
        }

        private ChangeLog changeLog;

        internal void AttachChangeLog(ChangeLog log)
        {
            changeLog = log;
            log.Track(freezeLivesCheckbox);
            log.Track(freezeMasksCheckbox);
            log.Track(levelLockCheckbox);
            log.Track(secretLevelCheckbox);
        }

        public void ToggleFreezeLives() => ToggleWithLog(freezeLivesCheckbox);
        public void ToggleFreezeMasks() => ToggleWithLog(freezeMasksCheckbox);

        private void ToggleWithLog(CheckBox checkBox)
        {
            if (!checkBox.Enabled) return;
            checkBox.Checked = !checkBox.Checked;
            changeLog?.Record(checkBox);
        }

        private void StopAllTimers()
        {
            updateSuspended = true;
            launchSecret.Stop();
            StopLivesFreeze();
            maskStatusTimer.Dispose();
            maskEvents.Dispose();
            _ = ShutdownLevelLockAsync();
            StopRestart();
            secretLevelTimer?.Dispose();
        }

        internal async Task SuspendForUpdateAsync()
        {
            updateSuspended = true;
            SetMaskLoading(false);
            launchSecret.Stop();
            ++levelLockRevision;
            mapLockActive = false;
            if (restartLoading != null) ClearPendingSecret();
            secretLevelTimer.Stop();
            maskStatusTimer.Stop();
            var lives = livesFreezeTimer; livesFreezeTimer = null;
            var restart = restartTimer; restartTimer = null;
            await Task.WhenAll(timerDrain, DrainTimerAsync(lives), DrainTimerAsync(restart), levelLock.SetAsync(null, null), maskEvents.StopAsync());
        }

        private Task timerDrain = Task.CompletedTask;
        private void DrainStoppedTimer(ref System.Threading.Timer timer)
        {
            if (timer == null) return;
            var stopped = timer;
            timer = null;
            stopped.Change(Timeout.Infinite, Timeout.Infinite);
            var drain = DrainTimerAsync(stopped);
            timerDrain = timerDrain.Status == TaskStatus.RanToCompletion ? drain : Task.WhenAll(timerDrain, drain);
        }

        internal async Task ReleaseGameAsync()
        {
            StopLivesFreeze();
            StopRestart();
            secretLevelTimer.Stop();
            ClearPendingSecret();
            await Task.WhenAll(timerDrain, levelLock.ShutdownAsync(), maskEvents.StopAsync());
        }

        internal void RestoreSecretLaunch() => launchSecret.Stop(true);

        private static Task DrainTimerAsync(System.Threading.Timer timer)
        {
            if (timer == null) return Task.CompletedTask;
            return Task.Run(() =>
            {
                using (var drained = new ManualResetEvent(false))
                    if (timer.Dispose(drained)) drained.WaitOne();
            });
        }

        internal void ResumeAfterUpdate()
        {
            updateSuspended = false;
            resumingUpdate = true;
            try { dataBox_EnabledChanged(this, EventArgs.Empty); }
            finally { resumingUpdate = false; }
        }
    }
}
