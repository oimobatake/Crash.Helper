using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Forms;

namespace Crash.Helper
{
    internal sealed class ChangeLog
    {
        internal const int MaxVisibleLines = 22;

        private sealed class ConsecutiveChanges
        {
            internal readonly string Item;
            internal long LastPublished;
            internal ConsecutiveChanges(string item) => Item = item;
        }

        private readonly struct Entry
        {
            internal readonly ConsecutiveChanges Changes;
            internal readonly string Text;
            internal readonly long Order, Expires;
            internal Entry(ConsecutiveChanges changes, string text, long order, long expires)
            { Changes = changes; Text = text; Order = order; Expires = expires; }
        }

        private readonly HelperSettings settings;
        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private bool hotkey;
        private long sequence, displayedSequence, clearedSequence;
        private ConsecutiveChanges lastChanges;
        private string[] messages = Array.Empty<string>();

        internal ChangeLog(HelperSettings settings) => this.settings = settings;

        internal void RunHotkey(Action action)
        {
            bool previous = hotkey;
            hotkey = true;
            try { action(); }
            finally { hotkey = previous; }
        }

        private bool AcceptsInput => settings.ChangeLogEnabled && (hotkey || !settings.ChangeLogHotkeyOnly);

        internal void Track(CheckBox checkBox, string label = null) => checkBox.Click += (s, e) => Record(checkBox, label);
        internal void Record(CheckBox checkBox, string label = null)
        {
            string item = label ?? checkBox.Text;
            Record(item, item + " - " + checkBox.Checked);
        }

        internal void Record(string item, string message = null)
        {
            if (!AcceptsInput) return;
            var changes = BeginChange(item, out long order);
            Publish(changes, order, message ?? item);
        }

        internal void RecordValue(string item, int value) => Record(item, item + ": " + value);

        // Mask events complete on the game worker. Retain the input source and ordering of the action.
        internal Action<int> CaptureValue(string label)
        {
            if (!AcceptsInput) return null;
            var changes = BeginChange(label, out long order);
            return value => Publish(changes, order, label + ": " + value);
        }

        private ConsecutiveChanges BeginChange(string item, out long order)
        {
            lock (gate)
            {
                order = ++sequence;
                if (lastChanges?.Item != item) lastChanges = new ConsecutiveChanges(item);
                return lastChanges;
            }
        }

        private void Publish(ConsecutiveChanges changes, long order, string message)
        {
            lock (gate)
            {
                bool single = SameSide;
                if (order <= clearedSequence || order <= changes.LastPublished ||
                    (single && order < displayedSequence) || !settings.ChangeLogEnabled) return;
                changes.LastPublished = order;
                long now = Stopwatch.GetTimestamp();
                if (single) entries.Clear();
                else entries.RemoveAll(entry => entry.Expires <= now || entry.Changes == changes);

                int index = entries.FindIndex(entry => entry.Order <= order);
                if (index < 0) index = entries.Count;
                if (index == MaxVisibleLines) return;
                if (entries.Count == MaxVisibleLines) entries.RemoveAt(entries.Count - 1);
                entries.Insert(index, new Entry(changes, message, order, now + settings.ChangeLogDisplayTime * Stopwatch.Frequency));
                displayedSequence = Math.Max(order, displayedSequence);
                messages = null;
            }
        }

        private bool SameSide => settings.ChangeLogDisplayPosition == settings.LevelTimerDisplayPosition;

        internal string[] CurrentMessages
        {
            get
            {
                lock (gate)
                {
                    if (!settings.ChangeLogEnabled) return Array.Empty<string>();
                    if (SameSide && entries.Count > 1)
                    {
                        entries.RemoveRange(1, entries.Count - 1);
                        messages = null;
                    }
                    long now = Stopwatch.GetTimestamp();
                    if (entries.RemoveAll(entry => entry.Expires <= now) != 0) messages = null;
                    return messages ?? (messages = entries.Select(entry => entry.Text).ToArray());
                }
            }
        }

        internal void Clear()
        {
            lock (gate)
            {
                displayedSequence = clearedSequence = ++sequence;
                lastChanges = null;
                entries.Clear();
                messages = Array.Empty<string>();
            }
        }
    }
}
