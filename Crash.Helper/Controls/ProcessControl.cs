using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Memory;

namespace Crash.Helper.Controls
{
	public partial class ProcessControl : UserControl
	{
		private const int RetryTime = 10;
		private const int LaunchConfirmIntervalMs = 100;
		private const int LaunchConfirmTimeoutSeconds = 60;

		private CrashMemory memory;
		private HelperForm parent;
		private Timer processTimer;
		private Timer launchConfirmTimer;

		private int retryTimeRemaining;
		private readonly Stopwatch launchConfirmAge = new Stopwatch();
		private bool reenableHelperAfterLaunch;
		private bool scanning;
		private string filler;

		public ProcessControl(CrashMemory memory, HelperForm parent)
		{
			this.memory = memory;
			this.parent = parent;

			InitializeComponent();

			processTimer = new Timer();
			processTimer.Interval = 1000;
			processTimer.Tick += (sender, e) =>
			{
                if (!scanning) { Rescan(); return; }
				retryTimeRemaining--;

				if (retryTimeRemaining == 0)
				{
					Rescan();
				}
				else
				{
					processLabel.Text = $"Process {filler}. Retrying in {retryTimeRemaining}...";
				}
			};

			filler = "not found";
        }

        public ProcessControl()
        {
            InitializeComponent();
        }

        internal void SetRestoring(bool restoring)
        {
            helperCheckbox.Enabled = !restoring;
            if (restoring) processLabel.Text = "Restoring game...";
            else if (!helperCheckbox.Checked) processLabel.Text = "Helper is disabled.";
        }

        public bool HelperEnabled => helperCheckbox.Checked;
        internal bool WaitingForLaunch => reenableHelperAfterLaunch || launchConfirmTimer != null;

        public void Rescan(bool skipFirstCheck = false)
		{
            if (parent.UpdateSuspended) return;
			if (!helperCheckbox.Checked) { UpdateVersionLabel(); parent.ApplyAvailability(false, false); return; }
            if (!skipFirstCheck && memory.HookProcess())
			{
                memory.RefreshVersion();
				processLabel.Text = "Process attached.";
				processLabel.ForeColor = Color.ForestGreen;
                if (memory.IsSupportedVersion) processTimer?.Stop();
                else processTimer?.Start();

				parent.ApplyAvailability(true, true);
				scanning = false;
			}
			else
			{
				parent.ApplyAvailability(helperCheckbox.Checked, false);
                retryTimeRemaining = RetryTime;
				processLabel.Text = $"Process {filler}. Retrying in {RetryTime}...";
				processTimer.Start();
				scanning = true;
			}
            UpdateVersionLabel();
		}

        private void UpdateVersionLabel()
        {
            versionLabel.Text = "Version: " + (helperCheckbox.Checked && memory != null && memory.ProcessHooked ? memory.VersionName : "Unknown");
        }

		public void OnUnhook()
		{
			filler = "lost";
			processLabel.ForeColor = SystemColors.ControlDarkDark;
			Rescan(true);
		}

		private async void helperCheckbox_CheckedChanged(object sender, EventArgs e)
        {
            if (helperCheckbox.Checked && parent.RestoreRequired)
            {
                if (!await parent.RetryRestoreAsync() || parent.UpdateClosePending)
                {
                    if (!IsDisposed) helperCheckbox.Checked = false;
                    return;
                }
            }
			if (helperCheckbox.Checked)
			{
				StopLaunchConfirm();
				reenableHelperAfterLaunch = false;

				filler = "not found";
				Rescan();
			}
			else
			{
				processLabel.Text = "Helper is disabled.";
				processLabel.ForeColor = SystemColors.ControlDarkDark;

                processTimer?.Stop();
                scanning = false;

				if (reenableHelperAfterLaunch)
				{
					StartLaunchConfirm();
				}
			}

			bool isReady = helperCheckbox.Checked && memory.ProcessHooked;

			parent.ApplyAvailability(helperCheckbox.Checked, isReady);
            UpdateVersionLabel();
		}

        public void PrepareForLaunch()
        {
            if (memory.ProcessHooked) return;
            launchConfirmAge.Restart();
            reenableHelperAfterLaunch = helperCheckbox.Checked;
            if (reenableHelperAfterLaunch) helperCheckbox.Checked = false;
            else StartLaunchConfirm();
            processLabel.Text = "Launching game... waiting for process.";
            processLabel.ForeColor = SystemColors.ControlDarkDark;
        }

        private void StartLaunchConfirm()
        {
            StopLaunchConfirm();
            launchConfirmTimer = new Timer { Interval = LaunchConfirmIntervalMs };
            launchConfirmTimer.Tick += (sender, e) =>
            {
                if (parent.UpdateSuspended || parent.UpdateClosePending) return;
                bool found = false;
                try { found = memory.HookProcess() && memory.RefreshVersion(); }
                catch (Exception) { /* The game module can still be loading. */ }

                int secondsLeft = LaunchConfirmTimeoutSeconds - (int)launchConfirmAge.Elapsed.TotalSeconds;
                if (!found && secondsLeft > 0)
                {
                    processLabel.Text = $"Waiting for game process... ({secondsLeft}s)";
                    return;
                }

                StopLaunchConfirm();
                bool resume = reenableHelperAfterLaunch;
                reenableHelperAfterLaunch = false;
                if (!found)
                {
                    processLabel.Text = "Launch not detected. Enable helper manually.";
                    processLabel.ForeColor = SystemColors.ControlDarkDark;
                }
                else if (resume) helperCheckbox.Checked = true;
                else
                {
                    processLabel.Text = "Helper is disabled.";
                    parent.ApplyAvailability(false, false);
                }
            };
            launchConfirmTimer.Start();
        }

		private void StopLaunchConfirm()
		{
			launchConfirmTimer?.Stop();
			launchConfirmTimer?.Dispose();
			launchConfirmTimer = null;
		}
	}
}
