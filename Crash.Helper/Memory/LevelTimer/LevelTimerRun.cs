using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Crash.Helper.Memory
{
    internal readonly struct LevelTimerSplit
    {
        internal readonly string Name, Time, Segment;

        internal LevelTimerSplit(string name, string time, string segment) { Name = name; Time = time; Segment = segment; }
    }

    internal sealed class LevelTimerDisplay
    {
        internal const int MaxSplits = 47;
        internal static readonly LevelTimerDisplay Reset = new LevelTimerDisplay("00:00.00", false, Array.Empty<LevelTimerSplit>());
        internal readonly string Time, FinalSegment;
        internal readonly bool Finished;
        internal readonly LevelTimerSplit[] Splits;

        internal LevelTimerDisplay(string time, bool finished, LevelTimerSplit[] splits, string finalSegment = null)
        { Time = time; Finished = finished; Splits = splits; FinalSegment = finalSegment; }
    }

    internal sealed class LevelTimerRun
    {
        private const double MaxSampleDistance = 500;
        private const double PassageHalfWidth = 450;
        private const double PassageHeight = 300;
        private const double VerticalPassageHalfWidth = 150;
        private readonly HashSet<int> visited = new HashSet<int>();
        private long start;
        private long? finish, loadingSince;
        private readonly List<LevelTimerSplit> splits = new List<LevelTimerSplit>();
        private LevelTimerSplit[] publishedSplits;
        private LevelTimerDisplay display;
        private int gems, platforms, teleports, maskforms, previousSplitTime;

        internal readonly string Map;
        internal bool Finished => finish.HasValue;
        internal bool IsPausedForLoading => loadingSince.HasValue;

        internal LevelTimerRun(string map, long start)
        {
            Map = map;
            this.start = start;
        }

        internal bool HasPassedCheckpoint(int id) => visited.Contains(id);

        internal void PassCheckpoint(int id, long now)
        {
            if (!Finished && visited.Add(id))
                AddNumberedSplit("Checkpoint", visited.Count, now);
        }

        internal void AddSplit(string label, long now)
        {
            if (Finished) return;
            if (splits.Count == LevelTimerDisplay.MaxSplits) splits.RemoveAt(0);
            int elapsed = Math.Max(previousSplitTime, Elapsed(now));
            splits.Add(new LevelTimerSplit(label, FormatTime(elapsed), FormatTime(elapsed - previousSplitTime)));
            previousSplitTime = elapsed;
            publishedSplits = null;
        }

        internal void CollectGem(long now) => AddNumberedSplit("Gem", ++gems, now);
        internal void StepOnPlatform(long now) => AddNumberedSplit("Platform", ++platforms, now);
        internal void TouchTeleporter(long now) => AddNumberedSplit("Teleport", ++teleports, now);
        internal void EnterMaskform(long now) => AddNumberedSplit("Maskform", ++maskforms, now);

        private void AddNumberedSplit(string label, int count, long now) =>
            AddSplit(label + " " + Math.Min(count, 99).ToString(CultureInfo.InvariantCulture), now);

        internal void PauseForLoading(long now)
        {
            if (!loadingSince.HasValue) loadingSince = now;
        }

        internal void ResumeAfterLoading(long now, bool excludeLoading)
        {
            if (!loadingSince.HasValue) return;
            if (excludeLoading) start += now - loadingSince.Value;
            loadingSince = null;
        }

        internal void Finish(long now)
        {
            if (!Finished) finish = now;
        }

        internal LevelTimerDisplay GetDisplay(long now)
        {
            int elapsed = Elapsed(now);
            string time = FormatTime(elapsed);
            if (publishedSplits == null) publishedSplits = splits.ToArray();
            if (display == null || display.Time != time || display.Finished != Finished || display.Splits != publishedSplits)
                display = new LevelTimerDisplay(time, Finished, publishedSplits,
                    Finished ? FormatTime(Math.Max(0, elapsed - previousSplitTime)) : null);
            return display;
        }

        private int Elapsed(long now) => Centiseconds((finish ?? loadingSince ?? now) - start);

        internal static bool TryCheckpointCrossing(float[] from, float[] to, float[] checkpoint, out double fraction)
        {
            fraction = 0;
            double dx = to[0] - from[0], dy = to[1] - from[1], dz = to[2] - from[2];
            double horizontal = dx * dx + dy * dy;
            double distance = horizontal + dz * dz;
            if (distance == 0 || distance > MaxSampleDistance * MaxSampleDistance) return false;

            // Intersect the movement with the plane through the crate, perpendicular to travel.
            // A nearly vertical section uses the crate's height with a narrower horizontal corridor.
            double x = checkpoint[0] - from[0], y = checkpoint[1] - from[1], z = checkpoint[2] - from[2];
            bool vertical = horizontal < 1 && Math.Abs(dz) >= 1;
            if (!vertical && horizontal == 0) return false;
            fraction = vertical ? z / dz : (x * dx + y * dy) / horizontal;
            if (fraction < 0 || fraction > 1) return false;

            double sideX = x - fraction * dx, sideY = y - fraction * dy;
            double width = vertical ? VerticalPassageHalfWidth : PassageHalfWidth;
            return sideX * sideX + sideY * sideY <= width * width &&
                (vertical || Math.Abs(z - fraction * dz) <= PassageHeight);
        }

        private static int Centiseconds(long ticks) => (int)Math.Min(359999, Math.Max(0, ticks) * 100.0 / Stopwatch.Frequency);

        private static string FormatTime(int centiseconds) => string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:00}",
            centiseconds / 6000, centiseconds / 100 % 60, centiseconds % 100);
    }
}
