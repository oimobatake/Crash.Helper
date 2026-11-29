using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Crash.Helper.Controls;
using Crash.Helper.Memory;
using Crash.Helper.Input;

namespace Crash.Helper
{
	[Flags]
	public enum KeyModifiers
	{
		None = 0,
		Alt = 1,
		Control = 2,
		Shift = 4,
		Win = 8
	}

	public class Hotkey
	{
		public Hotkey(string label, KeyModifiers modifier, uint key, Action callback)
		{
			Label = label;
            Modifier = modifier;
            Key = key;
			Callback = callback;
		}

		public KeyModifiers Modifier { get; set; }

		public uint Key { get; set; }

        // bitmask of GamepadButton values (wButtons). Use null when no binding.
        public uint? GamepadMask { get; set; }
        public List<HotkeyBinding> Alternatives { get; set; } = new List<HotkeyBinding>();

        internal IEnumerable<HotkeyBinding> GetBindings()
        {
            yield return new HotkeyBinding { Key = Key, Modifiers = Modifier, Gamepad = GamepadMask ?? 0 };
            foreach (var binding in Alternatives) if (binding != null) yield return binding;
        }

		public int ID { get; set; }
		
		public string Label { get; }

		public Action Callback { get; }

        public string Group { get; set; } = "General";
        public bool RepeatWhileHeld { get; set; }
        public int RepeatIntervalMilliseconds { get; set; }
        public bool CameraSpeedBoost { get; set; }
        public bool PositionSpeedBoost { get; set; }
        public int PositionAxis { get; set; } = -1;
        public int PositionDirection { get; set; }
        public int CameraAxis { get; set; } = -1;
        public int CameraDirection { get; set; }
        public int OrbitAxis { get; set; } = -1;
        public int OrbitDirection { get; set; }

		public override string ToString()
		{
			if (Key == 0 && (!GamepadMask.HasValue || GamepadMask.Value == 0)) return "None";
            StringBuilder builder = new StringBuilder();

			void AppendFunction(object value)
			{
				if (builder.Length > 0)
				{
					builder.Append(" + ");
				}

				builder.Append(value);
			}

			bool alt = (Modifier & KeyModifiers.Alt) > 0;
			bool control = (Modifier & KeyModifiers.Control) > 0;
			bool shift = (Modifier & KeyModifiers.Shift) > 0;

			if (alt)
			{
				AppendFunction("Alt");
			}

			if (control)
			{
				AppendFunction("Ctrl");
			}

			if (shift)
			{
				AppendFunction("Shift");
			}

			if ((Modifier & KeyModifiers.Win) != 0) AppendFunction("Win");

            if (Key != 0) AppendFunction(HotkeyDisplay.KeyName((System.Windows.Forms.Keys)Key));

            if (GamepadMask.HasValue && GamepadMask.Value != 0)
            {
                // expand mask into names
                var names = new List<string>();
                foreach (GamepadButton b in Enum.GetValues(typeof(GamepadButton)))
                {
                    uint mask = (uint)b;
                    if ((GamepadMask.Value & mask) != 0)
                    {
                        names.Add(GamepadInput.Name(b));
                    }
                }
                if (names.Count > 0)
                {
                    AppendFunction(string.Join(" + ", names));
                }
            }
			

			return builder.ToString();
		}
	}
}
