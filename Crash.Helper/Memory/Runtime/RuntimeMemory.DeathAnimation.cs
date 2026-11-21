using System;
using System.Collections.Generic;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class DeathAnimationDuration
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal long Address, Definition;
    }

    internal sealed partial class RuntimeMemory
    {
        internal DeathAnimationDuration FindDeathAnimationDuration()
        {
            const string variable = "Crash_Death_DurationOverride";
            var result = new DeathAnimationDuration();
            var guards = result.Guards;
            long root = Pointer(guards, Base + 0x1A69A98);
            long state = Pointer(guards, root + 0x20);
            long store = Pointer(guards, state + 0x21F8);
            long table = Pointer(guards, store + 0x10);
            long size = Capture(guards, table + 0x10, 4);
            if (size < 8 || size > 0x100000 || size % 8 != 0) return null;

            long valuesAddress = Pointer(guards, table + 0x18);
            long handlesAddress = Pointer(guards, table + 0x28);
            byte[] handles = Read(handlesAddress, (int)size);
            for (int offset = 0; offset < handles.Length; offset += 8)
            {
                long handle = BitConverter.ToInt64(handles, offset);
                if (handle == 0) continue;
                long name = Number(handle + 8);
                if (name == 0 || Text(name) != variable) continue;
                if (result.Address != 0) throw new InvalidOperationException("The death animation duration is ambiguous.");
                if (Capture(guards, handlesAddress + offset) != handle) return null;
                if (Capture(guards, handle + 8) != name) return null;
                long value = Pointer(guards, valuesAddress + offset);
                result.Definition = Pointer(guards, handle + 0x28);
                Type(value, "CGameVariableValue");
                Type(result.Definition, "CGameFloatVariable");
                Capture(guards, value);
                Capture(guards, result.Definition);
                result.Address = value + 0x10;
            }
            return result.Address != 0 && Matches(guards) ? result : null;
        }
    }
}
