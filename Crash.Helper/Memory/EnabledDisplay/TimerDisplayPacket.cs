using System;
using System.Text;
using System.Linq;

namespace Crash.Helper.Memory
{
    internal sealed class TimerDisplayPacket
    {
        internal const int Count = 0, Entries = 8, EntrySize = 32;
        internal const int TextOffset = 0, Revision = 4, Alignment = 8, Style = 12, X = 16, Y = 20, Width = 24, Height = 28;
        internal const int LegacyStyle = 0, TrialColors = 1, TrialFont = 2, ChangeLogStyle = 3;
        internal const int RightSide = 4;
        private const int MaxPartsPerRow = 11, TextSize = 32, ChangeTextSize = 128;
        internal const int MaxParts = 6 + MaxPartsPerRow * (1 + LevelTimerDisplay.MaxSplits) + ChangeLog.MaxVisibleLines;
        private const int TextStart = Entries + MaxParts * EntrySize;
        private const int ChangeTextStart = TextStart + MaxParts * TextSize;
        internal const int Size = ChangeTextStart + ChangeLog.MaxVisibleLines * ChangeTextSize;
        private const float TimerMargin = 64f, MainRowHeight = 42f, SplitRowHeight = 34f;
        private const float MainTextHeight = 36f, SplitTextHeight = 28f, MaxHeight = 880f;
        private const int LeftAligned = 0, RightAligned = 1, Centered = 2;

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

        private readonly byte[] packet = new byte[Size];
        private readonly byte[] timeBlock = new byte[5 * EntrySize];
        private static readonly string[] Pairs = Enumerable.Range(0, 100)
            .Select(n => n.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)).ToArray();

        private static string PairAt(string time, int index)
            => Pairs[(time[index] - '0') * 10 + time[index + 1] - '0'];

        private readonly string[] previous = new string[MaxParts];
        private readonly int[] revisions = new int[MaxParts];

        internal byte[] Build(TimerDisplayPosition side, LevelTimerDisplay display, bool singleSplit, bool splitOnly, bool segmentTime, bool clearTime,
            string[] changeMessages, TimerDisplayPosition changeSide)
        {
            Array.Clear(packet, 0, Size);
            bool sharedSide = side == changeSide;
            int changeCount = Math.Min(changeMessages?.Length ?? 0, sharedSide ? 1 : ChangeLog.MaxVisibleLines);
            // Keep each log row on its own menu-font object even when timer parts appear or disappear.
            int count = display == null ? changeCount : WriteTimer(packet, side, display, singleSplit, splitOnly, segmentTime, clearTime,
                sharedSide ? TimerMargin + MainRowHeight : TimerMargin);
            if (changeCount != 0)
            {
                const float width = 900f;
                bool right = changeSide == TimerDisplayPosition.Right;
                float x = right ? -EnabledDisplayCode.HorizontalMargin - width : EnabledDisplayCode.HorizontalMargin;
                int alignment = right ? RightSide | RightAligned : LeftAligned;
                for (int row = 0; row < changeCount; row++)
                    Write(packet, row, changeMessages[row], ChangeLogStyle, x, TimerMargin + row * MainRowHeight,
                        width, MainTextHeight, alignment, row);
            }
            BitConverter.GetBytes(count).CopyTo(packet, Count);
            return packet;
        }

        private int WriteTimer(byte[] packet, TimerDisplayPosition side, LevelTimerDisplay display,
            bool singleSplit, bool splitOnly, bool segmentTime, bool clearTime, float timerY)
        {
            bool right = side == TimerDisplayPosition.Right;
            int sideFlag = right ? RightSide : 0;
            var splits = display.Splits;
            bool showClearTime = clearTime && display.Finished;
            int first = 0;
            if (singleSplit) first = showClearTime ? splits.Length : Math.Max(0, splits.Length - 1);
            int splitCount = splits.Length - first;
            float mainHeight = splitOnly ? 0f : MainRowHeight;
            float height = mainHeight + (splitCount + (showClearTime ? 1 : 0)) * SplitRowHeight;
            float scale = height > MaxHeight ? MaxHeight / height : 1f;
            int index = ChangeLog.MaxVisibleLines;
            float Left(float rowWidth) => right ? -EnabledDisplayCode.HorizontalMargin - rowWidth * scale : EnabledDisplayCode.HorizontalMargin;

            if (!splitOnly)
            {
                const float titleBox = 192f, timeOffset = 183f;
                var columns = new TimeColumns(display.Time.IndexOf(':'), 40f, 9f);
                float x = Left(timeOffset + columns.Width);
                Write(packet, index++, "LEVEL TIMER", TrialFont, x, timerY, titleBox * scale, MainTextHeight * scale, sideFlag | LeftAligned);
                WriteTime(packet, ref index, display.Time, TrialFont, columns, x + timeOffset * scale, timerY, scale, sideFlag);
            }

            int splitMinuteDigits = 2;
            for (int i = first; i < splits.Length; i++)
                splitMinuteDigits = Math.Max(splitMinuteDigits, splits[i].Time.IndexOf(':'));
            if (showClearTime) splitMinuteDigits = Math.Max(splitMinuteDigits, display.Time.IndexOf(':'));
            var splitColumns = new TimeColumns(splitMinuteDigits, 32f, 7f, separatorOverlap: 2f);
            const float nameWidth = 178f;
            float gap = segmentTime ? 14f : 8f;
            // Compact the label-to-time spacing while retaining the anchored edge.
            float splitTimeOffset = nameWidth + gap - (segmentTime ? 24f : 0f);
            float columnStep = splitColumns.Width + gap;
            float splitX = Left(splitTimeOffset + splitColumns.Width + (segmentTime ? columnStep : 0));

            void WriteSplit(LevelTimerSplit split, int row)
            {
                float y = timerY + (mainHeight + row * SplitRowHeight) * scale;
                Write(packet, index++, split.Name, TrialColors, splitX, y, nameWidth * scale, SplitTextHeight * scale, sideFlag | LeftAligned);
                float timeX = splitX + splitTimeOffset * scale;
                if (segmentTime)
                {
                    WriteTime(packet, ref index, split.Segment, LegacyStyle, splitColumns, timeX, y, scale, sideFlag);
                    timeX += columnStep * scale;
                }
                WriteTime(packet, ref index, split.Time, LegacyStyle, splitColumns, timeX, y, scale, sideFlag);
            }

            for (int i = first; i < splits.Length; i++) WriteSplit(splits[i], i - first);
            if (showClearTime) WriteSplit(new LevelTimerSplit("Clear Time", display.Time, display.FinalSegment ?? display.Time), splitCount);
            return index;
        }

        private void WriteTime(byte[] packet, ref int index, string time, int style, TimeColumns columns, float x, float y, float scale, int sideFlag)
        {
            // Keep proportional digits centered in fixed cells, independent of the text width.
            int colon = time.IndexOf(':');
            float height = (style == TrialFont ? MainTextHeight : SplitTextHeight) * scale;
            float minutes = columns.Minutes * scale, pair = columns.Pair * scale, separator = columns.Separator * scale;
            // Narrow the gaps at the punctuation without narrowing the glyph boxes.
            float overlap = columns.SeparatorOverlap * scale;
            int alignment = sideFlag | Centered;
            Write(packet, index++, colon == 2 ? PairAt(time, 0) : time.Substring(0, colon), style, x, y, minutes, height, alignment);
            x += minutes - overlap;
            Write(packet, index++, ":", style, x, y, separator, height, alignment);
            x += separator - overlap;
            Write(packet, index++, PairAt(time, colon + 1), style, x, y, pair, height, alignment);
            x += pair - overlap;
            Write(packet, index++, ".", style, x, y, separator, height, alignment);
            x += separator - overlap;
            Write(packet, index++, PairAt(time, colon + 4), style, x, y, pair, height, alignment);
        }

        // The packet layout is unchanged. Only the three digit pairs and their revisions change.
        internal void UpdateTime(string time)
        {
            int first = ChangeLog.MaxVisibleLines + 1;
            for (int i = 0; i < 3; i++)
            {
                int index = first + i * 2;
                string pair = PairAt(time, i * 3);
                if (previous[index] == pair) continue;
                previous[index] = pair;
                if (++revisions[index] == 0) revisions[index]++;
                int text = TextStart + index * TextSize;
                packet[text] = (byte)pair[0];
                packet[text + 1] = (byte)pair[1];
                BitConverter.GetBytes(revisions[index]).CopyTo(packet, Entries + index * EntrySize + Revision);
            }
        }

        internal void Publish(Runtime.RuntimeMemory memory, long slot, bool full)
        {
            if (full) { memory.Write(slot, packet); return; }
            // A free slot may be several frames old. Copy the entire clock, including unchanged pairs.
            int first = ChangeLog.MaxVisibleLines + 1;
            int entries = Entries + first * EntrySize, text = TextStart + first * TextSize;
            Buffer.BlockCopy(packet, entries, timeBlock, 0, timeBlock.Length);
            memory.Write(slot + entries, timeBlock);
            Buffer.BlockCopy(packet, text, timeBlock, 0, timeBlock.Length);
            memory.Write(slot + text, timeBlock);
        }

        private void Write(byte[] packet, int index, string text, int style, float x, float y, float width, float height, int alignment,
            int changeRow = -1)
        {
            if (previous[index] != text)
            {
                previous[index] = text;
                if (++revisions[index] == 0) revisions[index]++;
            }
            int entry = Entries + index * EntrySize;
            int textOffset = changeRow >= 0 ? ChangeTextStart + changeRow * ChangeTextSize : TextStart + index * TextSize;
            int maxLength = (changeRow >= 0 ? ChangeTextSize : TextSize) - 1;
            Encoding.ASCII.GetBytes(text, 0, Math.Min(text.Length, maxLength), packet, textOffset);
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
