using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Crash.Helper.Updates;

namespace Crash.Helper
{
	public static class Program
	{
        [STAThread]
		public static void Main(string[] args)
		{
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool recover = args.Length == 0 && UpdateInstaller.IsStagedWorker(typeof(Program).Assembly.Location);
            if (recover || (args.Length == 1 && args[0] == UpdateInstaller.Switch))
            {
                using (var progress = new UpdateDialog())
                {
                    progress.StartPosition = FormStartPosition.CenterScreen;
                    progress.Shown += async (s, e) =>
                    {
                        if (!await Task.Run(() => UpdateInstaller.Run(recover)))
                            MessageBox.Show(progress, "The update could not finish. Close any running copy of Crash Helper, then reopen the updater to retry recovery.\n\n" + AppDomain.CurrentDomain.BaseDirectory,
                                "Crash Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        progress.Complete();
                    };
                    Application.Run(progress);
                }
                return;
            }
            if (args.Length == 3 && args[0] == UpdateInstaller.ConfirmSwitch && UpdateInstaller.IsUpdateId(args[1]) && UpdateInstaller.IsUpdateId(args[2]))
            {
                using (var helper = new HelperForm())
                {
                    helper.Shown += (s, e) => helper.BeginInvoke(new Action(() =>
                    {
                        try { UpdateInstaller.SignalStartup(args[2]); }
                        catch (Exception ex) { HelperLog.Error("Confirm update startup", ex); }
                        Task.Run(() => UpdateInstaller.CleanupCompleted(UpdateInstaller.StagingRoot, args[1]));
                    }));
                    Application.Run(helper);
                }
                return;
            }
            string pendingCleanup = args.Length == 2 && args[0] == UpdateInstaller.CleanupSwitch ? args[1] : null;
            Task.Run(() => UpdateInstaller.CleanupCompleted(UpdateInstaller.StagingRoot, pendingCleanup));
            if (args.Contains(UpdateInstaller.RecoverySwitch))
            {
                // A failed installation must not restart into another automatic update loop.
                using (var helper = new HelperForm()) Application.Run(helper);
                return;
            }
            using (var helper = new HelperForm())
            using (var updates = new UpdateCoordinator(helper))
            {
                Application.Run(helper);
                if (updates.Pending != null)
                {
                    try { UpdateInstaller.Start(updates.Pending); }
                    catch (Exception ex)
                    {
                        HelperLog.Error("Start update installer", ex);
                        MessageBox.Show("Could not start the update. The existing application has not been replaced.\n" + ex.Message,
                            "Crash Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }
            }
		}
	}
}
