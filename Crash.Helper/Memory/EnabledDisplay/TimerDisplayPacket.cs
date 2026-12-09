using System;
using System.Text;

namespace Crash.Helper.Memory
{
    internal sealed class TimerDisplayPacket
    {
        internal const int Side = 0, Count = 4, Entries = 8, EntrySize = 32;
        internal const int TextOffset = 0, Revision = 4, Alignment = 8, Style = 12, X = 16, Y = 20, Width = 24, Height = 28;
        internal const int LegacyStyle = 0, TrialColors = 1, TrialFont = 2;
        private const int PartsPerRow = 6, TextSize = 32;
        internal const int MaxParts = PartsPerRow * (1 + LevelTimerDisplay.MaxSplits);
        private const int TextStart = Entries + MaxParts * EntrySize;
        internal const int Size = TextStart + MaxParts * TextSize;
        private const float TimerMargin = 64f, MainRowHeight = 42f, SplitRowHeight = 34f;
        private const float MainTextHeight = 36f, SplitTextHeight = 28f, MaxHeight = 880f;
        private const int LeftAligned = 0, Centered = 2;

        private readonly struct TimeColumns
        {
            internal readonly float Minutes, Pair, Separator, SeparatorOverlap;
            internal float Width => Minutes + 2 * (Pair + Separator - 2 * SeparatorOverlap);

            internal TimeColumns(int minuteDigits, float pair, float separator, float separatorOverlap = 0f)
            {
                Minutes = Math.Max(2, minuteDigits) * pair / 2;
                Pair = pair;
                Separator = separator;
                SeparatorOverlap = separatorOverlap;
            }
        }

        private readonly string[] previous = new string[MaxParts];
        private readonly int[] revisions = new int[MaxParts];

        internal byte[] Build(TimerDisplayPosition side, LevelTimerDisplay display, bool singleSplit, bool splitOnly)
        {
            var packet = new byte[Size];
            BitConverter.GetBytes((int)side).CopyTo(packet, Side);
            if (display == null) return packet;

            bool right = side == TimerDisplayPosition.Right;
            var splits = display.Splits;
            bool showClearTime = splitOnly && display.Finished;
            int first = 0;
            if (singleSplit) first = showClearTime ? splits.Length : Math.Max(0, splits.Length - 1);
            int splitCount = splits.Length - first;
            float mainHeight = splitOnly ? 0f : MainRowHeight;
            float height = mainHeight + (splitCount + (showClearTime ? 1 : 0)) * SplitRowHeight;
            float scale = height > MaxHeight ? MaxHeight / height : 1f;
            int index = 0;
            float Left(float rowWidth) => right ? -EnabledDisplayCode.HorizontalMargin - rowWidth * scale : EnabledDisplayCode.HorizontalMargin;

            if (!splitOnly)
            {
                const float titleBox = 192f, timeOffset = 183f;
                var columns = new TimeColumns(display.Time.IndexOf(':'), 40f, 9f);
                float x = Left(timeOffset + columns.Width);
                Write(packet, index++, "LEVEL TIMER", TrialFont, x, TimerMargin, titleBox * scale, MainTextHeight * scale, LeftAligned);
                WriteTime(packet, ref index, display.Time, TrialFont, columns, x + timeOffset * scale, TimerMargin, scale);
            }

            int splitMinuteDigits = 2;
            for (int i = first; i < splits.Length; i++)
                splitMinuteDigits = Math.Max(splitMinuteDigits, splits[i].Time.IndexOf(':'));
            if (showClearTime) splitMinuteDigits = Math.Max(splitMinuteDigits, display.Time.IndexOf(':'));
            var splitColumns = new TimeColumns(splitMinuteDigits, 32f, 7f, separatorOverlap: 2f);
            const float nameWidth = 178f, splitTimeOffset = nameWidth + 8f;
            float splitX = Left(splitTimeOffset + splitColumns.Width);

            void WriteSplit(LevelTimerSplit split, int row)
            {
                float y = TimerMargin + (mainHeight + row * SplitRowHeight) * scale;
                Write(packet, index++, split.Name, TrialColors, splitX, y, nameWidth * scale, SplitTextHeight * scale, LeftAligned);
                WriteTime(packet, ref index, split.Time, LegacyStyle, splitColumns, splitX + splitTimeOffset * scale, y, scale);
            }

            for (int i = first; i < splits.Length; i++) WriteSplit(splits[i], i - first);
            if (showClearTime) WriteSplit(new LevelTimerSplit("Clear Time", display.Time), splitCount);
            BitConverter.GetBytes(index).CopyTo(packet, Count);
            return packet;
        }

        private void WriteTime(byte[] packet, ref int index, string time, int style, TimeColumns columns, float x, float y, float scale)
        {
            // Keep proportional digits centered in fixed cells, independent of the text width.
            int colon = time.IndexOf(':');
            float height = (style == TrialFont ? MainTextHeight : SplitTextHeight) * scale;
            float minutes = columns.Minutes * scale, pair = columns.Pair * scale, separator = columns.Separator * scale;
            // Narrow the gaps at the punctuation without narrowing the glyph boxes.
            float overlap = columns.SeparatorOverlap * scale;
            Write(packet, index++, time.Substring(0, colon), style, x, y, minutes, height, Centered);
            x += minutes - overlap;
            Write(packet, index++, ":", style, x, y, separator, height, Centered);
            x += separator - overlap;
            Write(packet, index++, time.Substring(colon + 1, 2), style, x, y, pair, height, Centered);
            x += pair - overlap;
            Write(packet, index++, ".", style, x, y, separator, height, Centered);
            x += separator - overlap;
            Write(packet, index++, time.Substring(colon + 4), style, x, y, pair, height, Centered);
        }

        private void Write(byte[] packet, int index, string text, int style, float x, float y, float width, float height, int alignment)
        {
            if (previous[index] != text)
            {
                previous[index] = text;
                if (++revisions[index] == 0) revisions[index]++;
            }
            int entry = Entries + index * EntrySize;
            int textOffset = TextStart + index * TextSize;
            Encoding.ASCII.GetBytes(text, 0, text.Length, packet, textOffset);
            BitConverter.GetBytes(textOffset).CopyTo(packet, entry + TextOffset);
            BitConverter.GetBytes(revisions[index]).CopyTo(packet, entry + Revision);
            BitConverter.GetBytes(alignment).CopyTo(packet, entry + Alignment);
            BitConverter.GetBytes(style).CopyTo(packet, entry + Style);
            BitConverter.GetBytes(x).CopyTo(packet, entry + X);
            BitConverter.GetBytes(y).CopyTo(packet, entry + Y);
            BitConverter.GetBytes(width).CopyTo(packet, entry + Width);
            BitConverter.GetBytes(height).CopyTo(packet, entry + Height);
        }
    }
}
