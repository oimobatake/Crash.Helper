using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Crash.Helper.Memory
{
    internal sealed class LevelTimerRun
    {
        private const double MaxSampleDistance = 500;
        private const double PassageHalfWidth = 450;
        private const double PassageHeight = 300;
        private const double VerticalPassageHalfWidth = 150;
        private readonly HashSet<int> visited = new HashSet<int>();
        private readonly long start;
        private long? finish;
        private string splits = string.Empty;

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
                AddSplit("C" + visited.Count.ToString(CultureInfo.InvariantCulture), now);
        }

        internal void AddSplit(string label, long now)
        {
            if (!Finished) splits += "\n" + label + " " + Format(now - start);
        }
        internal void Finish(long now)
        {
            if (!Finished) finish = now;
        }

        internal string Caption(long now) => Format((finish ?? now) - start) + splits;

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
