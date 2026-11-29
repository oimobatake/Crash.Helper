using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Crash.Helper.Memory
{
    internal sealed class EnabledDisplayService
    {
        private EnabledDisplayPatch patch;
        private Task worker = Task.CompletedTask;
        private DateTime nextCheck;
        private int requestedProcess;
        private EnabledDisplayPosition requestedPosition;
        private string lastError;

        // Requests come from the form thread. Only the current worker accesses the patch.
        internal void Refresh(Process process, GameMemoryProfile profile, EnabledDisplayPosition position)
        {
            var now = DateTime.UtcNow;
            if (process == null || profile?.EnabledDisplay == null)
            {
                if (requestedProcess != 0 || (worker.IsCompleted && patch != null && now >= nextCheck))
                    QueueStop(reportFailure: true);
                return;
            }
            if (!worker.IsCompleted || (requestedProcess == process.Id && requestedPosition == position && now < nextCheck))
                return;
            requestedProcess = process.Id;
            requestedPosition = position;
            nextCheck = now.AddMilliseconds(500);
            worker = Task.Run(async () =>
            {
                try
                {
                    if (patch != null && (patch.Process.HasExited || patch.Process.Id != process.Id || patch.NeedsReplacement))
                        await RemoveAsync().ConfigureAwait(false);
                    if (!process.HasExited)
                    {
                        if (patch == null) patch = EnabledDisplayPatch.TryInstall(process, profile, position);
                        else patch.SetPosition(position);
                    }
                    lastError = null;
                }
                catch (Exception ex)
                {
                    if (!ProcessNative.ExitedDuringAccess(process, ex))
                        ReportError("Update enabled display", ex);
                }
            });
        }

        internal Task StopAsync() => QueueStop(reportFailure: false);

        private Task QueueStop(bool reportFailure)
        {
            requestedProcess = 0;
            nextCheck = DateTime.UtcNow.AddSeconds(1);
            Task previous = worker;
            return worker = Task.Run(async () =>
            {
                // A previous teardown can be retried after the game starts drawing again.
                try { await previous.ConfigureAwait(false); }
                catch (Exception ex) { ReportError("Remove enabled display", ex); }
                try { await RemoveAsync().ConfigureAwait(false); }
                catch (Exception ex) when (reportFailure) { ReportError("Remove enabled display", ex); }
            });
        }

        private async Task RemoveAsync()
        {
            if (patch == null) return;
            await patch.StopAsync().ConfigureAwait(false);
            patch = null;
            lastError = null;
        }

        private void ReportError(string operation, Exception error)
        {
            if (lastError == error.Message) return;
            lastError = error.Message;
            HelperLog.Error(operation, error);
        }
    }
}
