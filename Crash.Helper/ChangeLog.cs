using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;

namespace Crash.Helper
{
    internal sealed class ChangeLog
    {
        private readonly HelperSettings settings;
        private readonly object gate = new object();
        private bool hotkey;
        private long sequence, displayedSequence, expiry;
        private string text;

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
        internal void Record(CheckBox checkBox, string label = null) => Record((label ?? checkBox.Text) + " - " + checkBox.Checked);

        internal void Record(string message)
        {
            if (AcceptsInput) Publish(Interlocked.Increment(ref sequence), message);
        }

        // Mask events complete on the game worker. Retain the input source and ordering of the action.
        internal Action<int> CaptureValue(string label)
        {
            if (!AcceptsInput) return null;
            long order = Interlocked.Increment(ref sequence);
            return value => Publish(order, label + ": " + value);
        }

        private void Publish(long order, string message)
        {
            lock (gate)
            {
                if (order <= displayedSequence || !settings.ChangeLogEnabled) return;
                displayedSequence = order;
                text = message;
                expiry = Stopwatch.GetTimestamp() + settings.ChangeLogDisplayTime * Stopwatch.Frequency;
            }
        }

        internal string CurrentText
        {
            get { lock (gate) return settings.ChangeLogEnabled && Stopwatch.GetTimestamp() < expiry ? text : null; }
        }

        internal void Clear()
        {
            lock (gate)
            {
                displayedSequence = Interlocked.Increment(ref sequence);
                text = null;
                expiry = 0;
            }
        }
    }
}
