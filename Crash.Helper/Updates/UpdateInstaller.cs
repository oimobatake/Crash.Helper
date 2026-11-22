using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Crash.Helper.Updates
{
    internal static class UpdateInstaller
    {
        internal const string Switch = "--apply-update";
        internal const string RecoverySwitch = "--skip-update-once";
        internal const string CleanupSwitch = "--clean-up-update";
        internal const string ConfirmSwitch = "--confirm-update-startup";
        private const string WorkerName = "updater.exe";
        private const string LegacyCompletionMarker = "installed";
        private const string Replacing = "replacing", AwaitingStartup = "awaiting-startup", Restoring = "restoring";
        private const string Installed = "installed", Restored = "restored";
        internal static string StagingRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashHelper", "Updates");

        internal static void Start(UpdatePackage package)
        {
            package.Validate(package.PayloadPath);
            using (var parent = Process.GetCurrentProcess())
            {
                package.ParentId = parent.Id;
                package.ParentStartTicks = parent.StartTime.ToUniversalTime().Ticks;
            }
            package.Save();
            string worker = Path.Combine(package.DirectoryPath, WorkerName);
            File.Copy(typeof(Program).Assembly.Location, worker, false);
            string config = typeof(Program).Assembly.Location + ".config";
            if (File.Exists(config)) File.Copy(config, worker + ".config", false);
            using (var process = Process.Start(new ProcessStartInfo(worker, Switch)
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = package.DirectoryPath
            }))
                if (process == null) throw new IOException("Could not start the update installer.");
        }

        internal static bool Run(bool recoveryOnly = false)
        {
            UpdatePackage package = null;
            try
            {
                package = UpdatePackage.Load(AppDomain.CurrentDomain.BaseDirectory);
                if (!IsUpdateId(package.Id)) throw new InvalidDataException("The update ID is invalid.");
                string target = ValidateTargetPath(package);
                using (var mutex = new Mutex(false, InstallLockName(target)))
                {
                    bool acquired;
                    try { acquired = mutex.WaitOne(0); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired) throw new IOException("An update is already running for this copy of Crash Helper.");
                    try
                    {
                        package = UpdatePackage.Load(package.DirectoryPath);
                        if (!string.Equals(target, ValidateTargetPath(package), StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("The update destination changed while waiting for the installer.");
                        if (IsComplete(package.Phase)) return true;
                        WaitForParentToExit(package);
                        EnsureTargetIsClosed(target);
                        Action<string> confirmStartup = path => StartAndConfirm(path, package.Id);
                        if (recoveryOnly || package.Phase != null)
                        {
                            Recover(package, confirmStartup);
                            return true;
                        }

                        try { Install(package, confirmStartup); }
                        catch (Exception ex)
                        {
                            Log(package, ex);
                            EnsureTargetIsClosed(target);
                            Recover(package, confirmStartup);
                            return true;
                        }
                        // A failure to save the final record must not roll back a confirmed running app.
                        package.SetPhase(Installed);
                        return true;
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (Exception ex)
            {
                Log(package, ex);
                return false;
            }
        }

        private static string InstallLockName(string target)
        {
            using (var hash = SHA256.Create())
                return @"Local\CrashHelper.Update." + BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).Replace("-", "");
        }

        private static void WaitForParentToExit(UpdatePackage package)
        {
            if (package.ParentId <= 0 || package.ParentStartTicks <= 0)
                throw new InvalidDataException("The update parent process is invalid.");
            Process parent;
            try { parent = Process.GetProcessById(package.ParentId); }
            catch (ArgumentException) { return; }
            using (parent)
            {
                // Give the helper time to restore its game patches through normal shutdown.
                try
                {
                    if (parent.StartTime.ToUniversalTime().Ticks == package.ParentStartTicks && !parent.WaitForExit(60000))
                        throw new TimeoutException("The helper has not finished shutting down. The update was not installed.");
                }
                catch (InvalidOperationException) when (parent.HasExited) { }
            }
        }

        private static void EnsureTargetIsClosed(string target)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(target));
            try
            {
                foreach (var process in processes)
                {
                    if (process.HasExited) continue;
                    try
                    {
                        if (string.Equals(target, process.MainModule?.FileName, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("Close the running copy of Crash Helper before resuming the update.");
                    }
                    catch (Exception ex) when (Crash.Helper.Memory.ProcessNative.ExitedDuringAccess(process, ex)) { }
                }
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }

        private static string ValidateTargetPath(UpdatePackage package)
        {
            string target = Path.GetFullPath(package.TargetPath);
            string staging = Path.GetFullPath(package.DirectoryPath).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!Path.IsPathRooted(package.TargetPath) || !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith(staging, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update target is invalid.");
            return target;
        }

        private static bool HasHash(string path, string expected) => File.Exists(path) &&
            string.Equals(UpdatePackage.Hash(path), expected, StringComparison.OrdinalIgnoreCase);

        private static string Sibling(UpdatePackage package, string target, string purpose) => target + "." + purpose + "-" + package.Id;

        internal static void Install(UpdatePackage package, Action<string> confirmStartup)
        {
            string target = ValidateTargetPath(package);
            package.Validate(package.PayloadPath);
            var current = AssemblyName.GetAssemblyName(target);
            Version incoming;
            if (current.Name != "Crash.Helper" || !UpdateRelease.TryVersion(package.Tag, out incoming) || incoming <= current.Version ||
                !HasHash(target, package.PreviousSha256))
                throw new InvalidDataException("The installed executable changed after the update was prepared.");

            if (!HasHash(package.PreviousPath, package.PreviousSha256))
            {
                string temporaryBackup = package.PreviousPath + ".tmp";
                File.Delete(temporaryBackup);
                UpdatePackage.CopyFlushed(target, temporaryBackup);
                if (!HasHash(temporaryBackup, package.PreviousSha256))
                    throw new InvalidDataException("The saved executable does not match the installed version.");
                UpdatePackage.MoveInPlace(temporaryBackup, package.PreviousPath, overwrite: true);
            }
            // Stage beside the target so the replacement stays on the installation volume.
            string candidate = Sibling(package, target, "update");
            File.Delete(candidate);
            UpdatePackage.CopyFlushed(package.PayloadPath, candidate);
            package.Validate(candidate);
            package.SetPhase(Replacing);
            if (!HasHash(target, package.PreviousSha256))
                throw new InvalidDataException("The installed executable changed while preparing the replacement.");
            File.Replace(candidate, target, Sibling(package, target, "previous"));
            package.SetPhase(AwaitingStartup);
            confirmStartup(target);
        }

        internal static void Recover(UpdatePackage package, Action<string> confirmStartup)
        {
            string target = ValidateTargetPath(package);
            package.SetPhase(Restoring);
            if (!HasHash(target, package.PreviousSha256))
            {
                bool hasTarget = File.Exists(target);
                if (hasTarget && !HasHash(target, package.Sha256))
                    throw new InvalidDataException("The update target was changed by another process.");
                if (!HasHash(package.PreviousPath, package.PreviousSha256) || AssemblyName.GetAssemblyName(package.PreviousPath).Name != "Crash.Helper")
                    throw new InvalidDataException("The previous executable could not be verified.");
                string restore = Sibling(package, target, "restore");
                File.Delete(restore);
                UpdatePackage.CopyFlushed(package.PreviousPath, restore);
                if (!HasHash(restore, package.PreviousSha256))
                    throw new InvalidDataException("The recovery copy of the previous executable could not be verified.");
                if (hasTarget) File.Replace(restore, target, null);
                else UpdatePackage.MoveInPlace(restore, target, overwrite: false);
            }
            if (!HasHash(target, package.PreviousSha256) || AssemblyName.GetAssemblyName(target).Name != "Crash.Helper")
                throw new InvalidDataException("The previous executable could not be restored.");
            confirmStartup(target);
            package.SetPhase(Restored);
        }

        internal static void CleanupCompleted(string root, string pendingId)
        {
            try
            {
                if (!Directory.Exists(root) || (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
                bool launchedByUpdater = IsUpdateId(pendingId);
                // Older workers remove the payload and manifest just after launching the helper.
                if (!launchedByUpdater) Thread.Sleep(1000);
                foreach (string directory in Directory.EnumerateDirectories(root))
                {
                    string id = Path.GetFileName(directory);
                    if (!string.Equals(id, pendingId, StringComparison.OrdinalIgnoreCase))
                        TryRemoveCompletedPackage(root, id);
                }
                if (!launchedByUpdater) return;
                var wait = Stopwatch.StartNew();
                while (wait.Elapsed < TimeSpan.FromSeconds(30))
                {
                    if (TryRemoveCompletedPackage(root, pendingId)) return;
                    Thread.Sleep(250);
                }
                HelperLog.Error("Clean up update", new IOException("The update worker did not release its staging files."));
            }
            catch (Exception ex) { HelperLog.Error("Clean up update", ex); }
        }

        private static bool IsComplete(string phase) => phase == Installed || phase == Restored;
        internal static bool IsUpdateId(string id) => id?.Length == 32 && Guid.TryParseExact(id, "N", out _);

        internal static bool IsStagedWorker(string executable)
        {
            var directory = new FileInfo(executable).Directory;
            return string.Equals(Path.GetFileName(executable), WorkerName, StringComparison.OrdinalIgnoreCase) &&
                IsUpdateId(directory?.Name) && string.Equals(directory.Parent?.FullName, StagingRoot, StringComparison.OrdinalIgnoreCase) &&
                (directory.Attributes & FileAttributes.ReparsePoint) == 0 &&
                (directory.Parent.Attributes & FileAttributes.ReparsePoint) == 0 &&
                File.Exists(Path.Combine(directory.FullName, "update.json"));
        }

        internal static bool TryRemoveCompletedPackage(string root, string id)
        {
            if (!IsUpdateId(id)) return false;
            string directory = Path.Combine(root, id);
            string marker = Path.Combine(directory, LegacyCompletionMarker);
            try
            {
                if (!Directory.Exists(directory)) return true;
                if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
                string worker = Path.Combine(directory, WorkerName);
                string config = worker + ".config";
                var package = new UpdatePackage { DirectoryPath = directory };
                if (File.Exists(package.ManifestPath)) package = UpdatePackage.Load(directory);
                if (!IsComplete(package.Phase) && (package.Phase != null || File.Exists(package.PreviousPath))) return false;
                // Old installers left only these two files when the replacement succeeded.
                if (!IsComplete(package.Phase) && !File.Exists(marker) && Directory.EnumerateFileSystemEntries(directory).Any(path =>
                    !string.Equals(path, worker, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(path, config, StringComparison.OrdinalIgnoreCase))) return false;
                File.Delete(worker);
                File.Delete(config);
                if (IsComplete(package.Phase))
                {
                    string target = ValidateTargetPath(package);
                    File.Delete(Sibling(package, target, "update"));
                    File.Delete(Sibling(package, target, "previous"));
                    File.Delete(Sibling(package, target, "restore"));
                    File.Delete(package.PreviousPath);
                    File.Delete(package.PreviousPath + ".tmp");
                    File.Delete(package.ManifestPath + ".tmp");
                    File.Delete(Path.Combine(directory, "CrashHelper.log"));
                }
                File.Delete(package.PayloadPath);
                File.Delete(marker);
                File.Delete(package.ManifestPath);
                if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                return true;
            }
            catch (DirectoryNotFoundException) { return true; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (SerializationException) { return false; }
        }

        private static string StartupEvent(string token) => @"Local\CrashHelper.Update.Ready." + token;

        internal static void SignalStartup(string token)
        {
            if (EventWaitHandle.TryOpenExisting(StartupEvent(token), out var ready))
            {
                using (ready) ready.Set();
            }
        }

        private static void StartAndConfirm(string path, string id)
        {
            string token = Guid.NewGuid().ToString("N");
            using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, StartupEvent(token)))
            using (var process = Process.Start(new ProcessStartInfo(path, ConfirmSwitch + " " + id + " " + token)
            {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(path)
            }))
            {
                if (process == null) throw new IOException("Could not restart Crash Helper.");
                var wait = Stopwatch.StartNew();
                while (!process.HasExited && wait.Elapsed < TimeSpan.FromSeconds(30))
                    if (ready.WaitOne(100) && !process.HasExited) return;
                // Request normal shutdown before restoring the executable. A stuck app can be
                // closed by the user before reopening the worker to finish recovery.
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!process.WaitForExit(5000)) throw new IOException("Crash Helper did not finish starting or closing.");
                }
                throw new IOException("Crash Helper exited or did not report that it finished starting.");
            }
        }

        private static void Log(UpdatePackage package, Exception error)
        {
            HelperLog.Error("Install update", error);
            if (package == null) return;
            try
            {
                File.AppendAllText(Path.Combine(Path.GetDirectoryName(package.TargetPath), "CrashHelper.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " Install update: " + error + Environment.NewLine);
            }
            catch { }
        }
    }
}
