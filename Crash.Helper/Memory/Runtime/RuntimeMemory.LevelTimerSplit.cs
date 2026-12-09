using System;
using System.Collections.Generic;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed partial class RuntimeMemory
    {
        internal bool? ReadLevelTimerPlatform()
        {
            int[] offsets = Profile.ForcedMovementPlatform;
            if (offsets == null) return null;
            var guards = new List<RuntimeGuard>();
            long address = Base;
            for (int i = 0; i < offsets.Length - 1; i++)
            {
                address = Pointer(guards, address + offsets[i], allowMissing: true);
                if (address == 0) return null;
            }
            long flag = Number(address + offsets[offsets.Length - 1], 1);
            return flag <= 1 && Matches(guards) ? (bool?)(flag == 1) : null;
        }

        internal int? ReadLevelTimerMasks()
        {
            var guards = new List<RuntimeGuard>();
            int[] offsets = Profile.Masks;
            long root = Pointer(guards, Base + offsets[0], allowMissing: true);
            if (root == 0) return null;
            long variables = Pointer(guards, root + offsets[1], allowMissing: true);
            if (variables == 0) return null;
            long count = Number(variables + offsets[2], 4);
            return count <= 3 && Matches(guards) ? (int?)count : null;
        }

        internal uint? ReadLevelTimerRewards(string map)
        {
            var guards = new List<RuntimeGuard>();
            if (!TryFindPendingRewards(map, guards, out long address)) return null;
            uint value = address == 0 ? 0 : (uint)Number(address, 4);
            return Matches(guards) ? (uint?)value : null;
        }

        private bool TryFindPendingRewards(string map, List<RuntimeGuard> guards, out long address)
        {
            address = 0;
            long system = Pointer(guards, Base + Profile.ZoneInfoSystem, allowMissing: true);
            if (system == 0) return false;
            Type(system, "CZoneInfoSystem");
            if (!Fields(system).TryGetValue("_zoneCollectiblesPendingMap", out int tableOffset)) return false;
            long table = Pointer(guards, system + tableOffset, allowMissing: true);
            if (table == 0) return false;
            Type(table, "igStringUnsignedIntHashTable");

            // igString keys and uint values use parallel storage. Confirm the table before using a slot.
            long size = Capture(guards, table + 0x10, 4);
            if (size == 0) return true;
            if (size > 16384 || size % 4 != 0 || Capture(guards, table + 0x20, 4) != size * 2) return false;
            long values = Pointer(guards, table + 0x18);
            long keys = Pointer(guards, table + 0x28);
            byte[] entries = Read(keys, (int)size * 2);
            for (int i = 0; i < size / 4; i++)
            {
                long name = BitConverter.ToInt64(entries, i * 8);
                if (name == 0 || !string.Equals(Text(name), map, StringComparison.OrdinalIgnoreCase)) continue;
                if (Capture(guards, keys + i * 8L) != name) return false;
                address = values + i * 4L;
                break;
            }
            return true;
        }
    }
}
