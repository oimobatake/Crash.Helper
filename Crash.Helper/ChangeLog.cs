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

        private readonly struct Entry
        {
            internal readonly string Item;
            internal readonly string Text;
            internal readonly long Order, Expires;
            internal Entry(string item, string text, long order, long expires)
            { Item = item; Text = text; Order = order; Expires = expires; }
        }

        private readonly HelperSettings settings;
        private readonly object gate = new object();
        private readonly List<Entry> entries = new List<Entry>();
        private bool hotkey;
        private long sequence, displayedSequence, clearedSequence;
        private readonly Dictionary<string, long> lastPublished = new Dictionary<string, long>();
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
            Publish(item, BeginChange(), message ?? item);
        }

        internal void RecordValue(string item, int value) => Record(item, item + ": " + value);

        // Mask events complete on the game worker. Retain the input source and ordering of the action.
        internal Action<int> CaptureValue(string label)
        {
            if (!AcceptsInput) return null;
            long order = BeginChange();
            return value => Publish(label, order, label + ": " + value);
        }

        private long BeginChange()
        {
            lock (gate) return ++sequence;
        }

        private void Publish(string item, long order, string message)
        {
            lock (gate)
            {
                bool single = SameSide;
                if (order <= clearedSequence || (lastPublished.TryGetValue(item, out long prior) && order <= prior) ||
                    (single && order < displayedSequence) || !settings.ChangeLogEnabled) return;
                lastPublished[item] = order;
                long now = Stopwatch.GetTimestamp();
                if (single) entries.Clear();
                else entries.RemoveAll(entry => entry.Expires <= now || entry.Item == item);

                int index = entries.FindIndex(entry => entry.Order <= order);
                if (index < 0) index = entries.Count;
                if (index == MaxVisibleLines) return;
                if (entries.Count == MaxVisibleLines) entries.RemoveAt(entries.Count - 1);
                entries.Insert(index, new Entry(item, message, order, now + settings.ChangeLogDisplayTime * Stopwatch.Frequency));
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
                lastPublished.Clear();
                entries.Clear();
                messages = Array.Empty<string>();
            }
        }
    }
}
