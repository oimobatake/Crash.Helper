using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class BonusFailureTiming
    {
        internal readonly DeathSequenceTimings Delays = new DeathSequenceTimings();
        internal readonly List<long> Counters = new List<long>();
    }

    internal sealed partial class RuntimeMemory
    {
        private const string BonusManagerType = "Scripts.Graph.common_Basic_BonusRound_Manager";
        private const string BonusRollbackInterval = "Float_id_9kux36hi_metaField";

        internal bool LocalPlayerDied()
        {
            return CapturePlayerDeathFlag(new List<RuntimeGuard>(), allowMissing: true) == 1;
        }

        // Frame callbacks may also belong to objects without engine type metadata.
        private string BonusCandidateType(long candidate)
        {
            long meta = Meta(candidate, allowUnknown: true);
            return meta == 0 ? null : Text(Number(meta + 0x10));
        }

        internal BonusFailureTiming FindBonusFailureTiming()
        {
            long manager = Number(Base + Profile.Respawn.EntityManager);
            if (manager == 0) return null;
            Type(manager, "CEntityManager");
            long callbacks = Number(manager + 0x18);
            if (callbacks == 0) return null;
            Type(callbacks, "CEntityFrameCallbackList");

            var owners = new HashSet<long>();
            long entity = 0, script = 0;
            foreach (long callback in List(callbacks, new List<RuntimeGuard>(), 8192, false))
            {
                if (callback == 0) continue;
                try
                {
                    long owner = Number(callback + 0x18);
                    if (owner == 0 || !owners.Add(owner)) continue;
                    string ownerType = BonusCandidateType(owner);
                    if (ownerType != "CEntity" && ownerType != "CGameEntity") continue;
                    long components = Number(owner + 0x18);
                    if (components == 0) continue;
                    foreach (long component in List(components, new List<RuntimeGuard>(), 128, false))
                    {
                        if (component == 0 || BonusCandidateType(component) != BonusManagerType) continue;
                        if (Number(component + 0x18) != owner || (Number(component + 0x20, 4) & 0x59) != 0x41) continue;
                        if (script != 0) return null;
                        entity = owner;
                        script = component;
                    }
                }
                catch (Win32Exception) when (!Process.HasExited) { /* This callback was released during enumeration. */ }
            }
            if (script == 0) return null;

            var result = new BonusFailureTiming();
            var ownerGuards = result.Delays.OwnerGuards;
            long scene = Base + Profile.CurrentLevel[0];
            Capture(ownerGuards, scene); Capture(ownerGuards, scene + 8); Capture(ownerGuards, scene + 16);
            if (Capture(ownerGuards, script + 0x18) != entity) return null;

            var settingGuards = result.Delays.SettingGuards;
            Capture(settingGuards, script);
            long data = Pointer(settingGuards, script + 0x10);
            Type(data, BonusManagerType + "Data");
            Capture(settingGuards, data);
            var fields = Fields(data);
            long storage = ScriptFieldStorage(data, fields, settingGuards);
            if (fields.TryGetValue(BonusRollbackInterval, out int intervalOffset) &&
                Number(storage + intervalOffset, 4) == BitConverter.ToUInt32(BitConverter.GetBytes(0.025f), 0))
                result.Delays.Timings.Add(new DeathSequenceTiming(storage + intervalOffset, 0.025f, 0f));

            long graph = Pointer(settingGuards, script + 0x38);
            Type(graph, "igVscMetaObject");
            FindBonusFailureNodes(graph, storage, result);
            return result.Delays.Timings.Count == 0 || !Matches(ownerGuards) || !Matches(settingGuards) ? null : result;
        }

        private void FindBonusFailureNodes(long graph, long storage, BonusFailureTiming result)
        {
            var guards = result.Delays.SettingGuards;
            var pending = new Queue<long>();
            pending.Enqueue(Number(graph + 0x98));
            pending.Enqueue(Number(graph + 0xA0));
            pending.Enqueue(Number(graph + 0xB8));
            var seen = new HashSet<long>();
            var foundCounters = new HashSet<string>(StringComparer.Ordinal);
            bool foundHold = false;
            while (pending.Count > 0 && seen.Count < 12000)
            {
                long address = pending.Dequeue();
                if (address < 0x10000 || address >= 0x800000000000 || !seen.Add(address)) continue;
                string type;
                try { type = TypeName(address); }
                catch (Win32Exception) { continue; }
                catch (InvalidOperationException) { continue; }
                if (!type.StartsWith("igVsc", StringComparison.Ordinal) && !type.StartsWith("CVsc", StringComparison.Ordinal) &&
                    !type.StartsWith("igGuiVsc", StringComparison.Ordinal)) continue;

                if (type == "igVscSubtractIntNode")
                {
                    long count = Number(address + 0x10), step = Number(address + 0x18), action = Number(address + 0x28);
                    if (count == Number(address + 0x20) && count != 0 && step != 0 && TypeName(step) == "igVscConstIntAccessor" &&
                        Number(step + 0x18, 4) == 1 && TryBonusDelay(action, out long delay, out long method) &&
                        TypeName(delay) == "igVscIndirectFloatFieldAccessor" && Text(Number(Number(delay + 0x18) + 0x30)) == BonusRollbackInterval)
                    {
                        string name = Text(Number(method + 8));
                        if (IsBonusCounter(count, storage, name, guards) && foundCounters.Add(name))
                        {
                            Capture(guards, address);
                            Capture(guards, address + 0x10);
                            Capture(guards, address + 0x18);
                            Capture(guards, address + 0x20);
                            Capture(guards, address + 0x28);
                            result.Counters.Add(address);
                        }
                    }
                }
                if (type.EndsWith("List", StringComparison.Ordinal))
                {
                    foreach (long entry in List(address, new List<RuntimeGuard>(), 1024, false)) pending.Enqueue(entry);
                    continue;
                }
                if (type == "igVscCppActionNode")
                {
                    if (!foundHold && TryBonusDelay(address, out long delay, out long method) && TypeName(delay) == "igVscConstFloatAccessor" &&
                        Text(Number(method + 8)) == "method__id_v2tglnbv" && Number(delay + 0x18, 4) == 0x3F800000)
                    {
                        long arguments = Pointer(guards, address + 0x20);
                        if (Capture(guards, arguments + 8) != delay) return;
                        Capture(guards, delay);
                        result.Delays.Timings.Add(new DeathSequenceTiming(delay + 0x18, 1f, 0f));
                        foundHold = true;
                    }
                }
                if (foundHold && foundCounters.Count == 3) break;
                foreach (var field in Fields(address))
                {
                    if (field.Value < 0x10 || field.Key == "_meta" || field.Key == "_accessors") continue;
                    pending.Enqueue(Number(address + field.Value));
                }
            }
        }

        private bool IsBonusCounter(long accessor, long storage, string callback, List<RuntimeGuard> guards)
        {
            string expected;
            switch (callback)
            {
                case "method__id_mypcw7wx": expected = "BonusWumpaCount"; break;
                case "method__id_7yqnbzmk": expected = "BonusCrateCount"; break;
                case "method__id_417sqxxe": expected = "BonusLivesCount"; break;
                default: return false;
            }
            if (TypeName(accessor) != "igVscIndirectIntPropertyAccessor") return false;
            long fieldAccessor = Number(accessor + 0x18);
            if (fieldAccessor == 0 || TypeName(fieldAccessor) != "igVscIndirectObjectFieldAccessor") return false;
            long field = Number(fieldAccessor + 0x18);
            long offset = field == 0 ? 0 : Number(field + 0x18, 4);
            if (offset < 0x20 || offset > 0x400) return false;
            long handle = Number(storage + offset);
            if (handle == 0 || Text(Number(handle + 8)) != expected) return false;
            return Capture(guards, accessor + 0x18) == fieldAccessor && Capture(guards, fieldAccessor + 0x18) == field &&
                Capture(guards, storage + offset) == handle;
        }

        private bool TryBonusDelay(long address, out long delay, out long method)
        {
            delay = method = 0;
            if (address == 0 || TypeName(address) != "igVscCppActionNode" || Number(address + 0x10, 4) != 4) return false;
            long action = Number(address + 0x38);
            if (action == 0 || Number(action + 0x18) != Base + Profile.Respawn.BonusDelayAction) return false;
            long arguments = Number(address + 0x20), callback = Number(arguments + 24);
            delay = Number(arguments + 8);
            if (delay == 0 || callback == 0 || TypeName(callback) != "igVscConstObjectAccessor") return false;
            method = Number(callback + 0x18);
            return method != 0 && Text(Number(method + 0x18)) == "common_Basic_BonusRound_Manager";
        }
    }
}
