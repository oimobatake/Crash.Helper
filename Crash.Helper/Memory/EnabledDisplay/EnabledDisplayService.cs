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
        private TimerDisplayPosition requestedTimerPosition;
        private LevelTimerDisplay requestedTimer;
        private bool requestedSingleSplit, requestedSplitOnly, requestedSegmentTime, requestedClearTime;
        private string[] requestedChangeMessages;
        private TimerDisplayPosition requestedChangePosition;
        private string lastError;

        // Requests come from the form thread. Only the current worker accesses the patch.
        internal void Refresh(Process process, GameMemoryProfile profile, EnabledDisplayPosition position,
            LevelTimerDisplay timer = null, TimerDisplayPosition timerPosition = TimerDisplayPosition.Right,
            bool singleSplit = false, bool splitOnly = false, bool segmentTime = false, bool clearTime = false,
            string[] changeMessages = null, TimerDisplayPosition changePosition = TimerDisplayPosition.Left)
        {
            var now = DateTime.UtcNow;
            if (process == null || profile?.EnabledDisplay == null)
            {
                if (requestedProcess != 0 || (worker.IsCompleted && patch != null && now >= nextCheck))
                    QueueStop(reportFailure: true);
                return;
            }
            bool check = requestedProcess != process.Id || now >= nextCheck;
            if (!worker.IsCompleted || (!check && requestedPosition == position &&
                (requestedTimer == timer || (splitOnly && timer != null && requestedTimer != null &&
                    !timer.Finished && !requestedTimer.Finished && timer.Splits == requestedTimer.Splits)) &&
                requestedClearTime == clearTime && requestedTimerPosition == timerPosition &&
                requestedSingleSplit == singleSplit && requestedSplitOnly == splitOnly && requestedSegmentTime == segmentTime &&
                requestedChangeMessages == changeMessages && requestedChangePosition == changePosition))
                return;
            requestedProcess = process.Id;
            requestedPosition = position;
            requestedTimer = timer;
            requestedTimerPosition = timerPosition;
            requestedSingleSplit = singleSplit;
            requestedSplitOnly = splitOnly;
            requestedSegmentTime = segmentTime;
            requestedClearTime = clearTime;
            requestedChangeMessages = changeMessages;
            requestedChangePosition = changePosition;
            if (check) nextCheck = now.AddMilliseconds(500);
            worker = Task.Run(async () =>
            {
                try
                {
                    if (patch != null && (patch.RemovalPending || (check && (patch.Process.HasExited || patch.Process.Id != process.Id || patch.NeedsReplacement))))
                        await RemoveAsync().ConfigureAwait(false);
                    if (!process.HasExited)
                    {
                        if (patch == null && check) patch = EnabledDisplayPatch.TryInstall(process, profile, position, failed => patch = failed);
                        patch?.SetPosition(position);
                        patch?.SetHud(timer, timerPosition, singleSplit, splitOnly, segmentTime, clearTime, changeMessages, changePosition);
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
