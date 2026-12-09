using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Crash.Helper.Memory
{
    internal readonly struct LevelTimerSplit
    {
        internal readonly string Name, Time;

        internal LevelTimerSplit(string name, string time) { Name = name; Time = time; }
    }

    internal sealed class LevelTimerDisplay
    {
        internal const int MaxSplits = 47;
        internal static readonly LevelTimerDisplay Reset = new LevelTimerDisplay("00:00.00", false, Array.Empty<LevelTimerSplit>());
        internal readonly string Time;
        internal readonly bool Finished;
        internal readonly LevelTimerSplit[] Splits;

        internal LevelTimerDisplay(string time, bool finished, LevelTimerSplit[] splits)
        { Time = time; Finished = finished; Splits = splits; }
    }

    internal sealed class LevelTimerRun
    {
        private const double MaxSampleDistance = 500;
        private const double PassageHalfWidth = 450;
        private const double PassageHeight = 300;
        private const double VerticalPassageHalfWidth = 150;
        private readonly HashSet<int> visited = new HashSet<int>();
        private readonly long start;
        private long? finish;
        private readonly List<LevelTimerSplit> splits = new List<LevelTimerSplit>();
        private LevelTimerSplit[] publishedSplits;
        private LevelTimerDisplay display;
        private int gems, platforms;

        internal readonly string Map;
        internal bool Finished => finish.HasValue;

        internal LevelTimerRun(string map, long start)
        {
            Map = map;
            this.start = start;
        }

        internal bool HasPassedCheckpoint(int id) => visited.Contains(id);

        internal void PassCheckpoint(int id, long now)
        {
            if (!Finished && visited.Add(id))
                AddSplit("Checkpoint " + visited.Count.ToString(CultureInfo.InvariantCulture), now);
        }

        internal void AddSplit(string label, long now)
        {
            if (Finished) return;
            if (splits.Count == LevelTimerDisplay.MaxSplits) splits.RemoveAt(0);
            splits.Add(new LevelTimerSplit(label, Format(now - start)));
            publishedSplits = null;
        }

        internal void CollectGem(long now) => AddSplit("Gem " + (++gems).ToString(CultureInfo.InvariantCulture), now);
        internal void StepOnPlatform(long now) => AddSplit("Platform " + (++platforms).ToString(CultureInfo.InvariantCulture), now);

        internal void Finish(long now)
        {
            if (!Finished) finish = now;
        }

        internal LevelTimerDisplay GetDisplay(long now)
        {
            string time = Format((finish ?? now) - start);
            if (publishedSplits == null) publishedSplits = splits.ToArray();
            if (display == null || display.Time != time || display.Finished != Finished || display.Splits != publishedSplits)
                display = new LevelTimerDisplay(time, Finished, publishedSplits);
            return display;
        }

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

        internal static string Format(long ticks)
        {
            long centiseconds = (long)(Math.Max(0, ticks) * (100.0 / Stopwatch.Frequency));
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:00}",
                centiseconds / 6000, centiseconds / 100 % 60, centiseconds % 100);
        }
    }
}
