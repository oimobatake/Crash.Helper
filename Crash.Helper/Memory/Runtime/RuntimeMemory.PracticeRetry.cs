using System;
using System.Collections.Generic;
using Crash.Helper.Memory.Respawn;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed partial class RuntimeMemory
    {
        private const int SteamCheckpointStore = 0x1A64690;
        private const uint PracticeRewardBits = 0x3FE; // Power Crystal and all gem bits.
        private const string CreateSpawnerBody = "common_Spawner_Template_c.GraphEvent_id_wy40sznq_Definition";
        private const string RemoveSpawnerBody = "common_Spawner_Template_c.GraphEvent_id_3p1prsqd_Definition";

        internal PracticeRetryCommand PreparePracticeRespawn(string map, uint? initialRewards, CheckpointSpawnerState[] spawners)
        {
            if (Profile != GameMemoryProfile.Steam) return null;
            var command = new PracticeRetryCommand();
            var guards = command.Guards;
            if (CapturePlayerDeathFlag(guards, allowMissing: true) != 1) return null;
            GuardPracticeMap(map, guards);

            long store = Pointer(guards, Base + SteamCheckpointStore, allowMissing: true);
            if (store == 0) return null;
            Capture(guards, store);
            Require(Base + 0x130550, new byte[] { 0x48, 0x8D, 0x4F, 0x10 });
            Require(Base + 0x13055E, new byte[] { 0x48, 0x8D, 0x4F, 0x18 });
            foreach (int offset in new[] { 0x10, 0x18 })
            {
                long handle = Pointer(guards, store + offset, allowMissing: true);
                if (handle == 0) continue;
                if (Capture(guards, handle, 4, 0x30000000) != 0) return null;
                long checkpoint = Pointer(guards, handle + 0x28);
                Type(checkpoint, "CCheckpoint");
                long playerStart = Pointer(guards, checkpoint + 0x18);
                if (Capture(guards, playerStart, 4, 0x30000000) != 0) return null;
                Type(Pointer(guards, playerStart + 0x28), "CPlayerStartEntity");
            }
            command.Store = store;
            AddCheckpointProgressRestore(command, spawners);

            if (initialRewards.HasValue)
            {
                if (!TryFindPendingRewards(map, guards, out long slot)) return null;
                if (slot != 0)
                {
                    uint current = (uint)Capture(guards, slot, 4);
                    command.RewardSlot = slot;
                    command.RewardsToClear = current & ~initialRewards.Value & PracticeRewardBits;
                }
            }
            return Matches(guards) ? command : null;
        }

        internal PracticeRetryCommand PrepareCheckpointRebuild(string map, LevelTimerCrateBreak crate)
        {
            if (crate == null || crate.Spawner == 0 || ReadLevelTimerCrateBroken(crate) != true) return null;
            var command = new PracticeRetryCommand { Script = crate.Spawner, UsedFlag = crate.Used, PendingFlag = crate.Pending };
            var guards = command.Guards;
            guards.AddRange(crate.Guards);
            GuardPracticeMap(map, guards);
            if (CapturePlayerDeathFlag(guards, allowMissing: true) != 0) return null;
            long used = Capture(guards, crate.Used, 1), pending = Capture(guards, crate.Pending, 1);
            if (used > 1 || pending > 1 || (used | pending) == 0) return null;
            var fields = Fields(crate.Spawner);
            if (!fields.TryGetValue("SpawnedEntity", out int bodyOffset) ||
                !fields.TryGetValue("OverrideEntityToSpawn", out int overrideOffset) ||
                !fields.TryGetValue("spawnUsedEntity", out int spawnUsedOffset)) return null;
            long storage = ScriptFieldStorage(crate.Spawner, fields, guards);
            command.SpawnedBodySlot = storage + bodyOffset;
            command.Override = storage + overrideOffset;
            command.SpawnUsedFlag = storage + spawnUsedOffset;
            command.OriginalOverride = PracticeHandleTarget(command.Override, guards);
            long config = Pointer(guards, crate.Spawner + 0x10);
            Type(config, CrateSpawner + "Data");
            var configFields = Fields(config);
            if (!configFields.TryGetValue("EntityToSpawn", out int entityToSpawn)) return null;
            command.SpawnTemplate = PracticeHandleTarget(ScriptFieldStorage(config, configFields, guards) + entityToSpawn, guards);
            if (command.SpawnTemplate == 0 || !ReadCheckpointCrateData(command.SpawnTemplate,
                new Dictionary<long, CheckpointCrateData>(), new Dictionary<long, string>()).IsCheckpoint) return null;
            bool hasBody = PracticeHandleTarget(command.SpawnedBodySlot, guards) != 0;
            long delegates = Pointer(guards, Meta(crate.Spawner) + 0xA0);
            Type(delegates, "igVscDelegatorList");
            foreach (long entry in List(delegates, guards, 512, false))
            {
                if (entry == 0 || TypeName(entry) != "CVscComponentEntityMessageDelegator") continue;
                long message = Number(entry + 0x18);
                if (message == 0) continue;
                string name = Text(Number(message + 0x10));
                if (name != CreateSpawnerBody && (!hasBody || name != RemoveSpawnerBody)) continue;
                Capture(guards, entry + 0x18);
                long method = Pointer(guards, entry + 0x10);
                Type(method, "igVscMethod");
                Type(Pointer(guards, entry + 0x20), "CVscComponentEntityAccessor");
                if (name == CreateSpawnerBody)
                {
                    if (command.Spawn != 0) return null;
                    command.Spawn = method;
                }
                else
                {
                    if (command.Remove != 0) return null;
                    command.Remove = method;
                }
            }
            if (command.Spawn == 0 || (hasBody && command.Remove == 0)) return null;
            BindPracticeBoxCount(command);
            return Matches(guards) ? command : null;
        }

        private void BindPracticeBoxCount(PracticeRetryCommand command)
        {
            var guards = new List<RuntimeGuard>();
            long owner = Pointer(guards, command.Script + 0x18);
            foreach (long component in List(Pointer(guards, owner + 0x18), guards, 64, false))
            {
                if (component == 0 || TypeName(component) != "Scripts.Graph.common_Crate_LevelCount") continue;
                if (Capture(guards, component + 0x18) != owner) return;
                var fields = Fields(component);
                if (!fields.TryGetValue("Bool_id_ysm58ip6", out int countedOffset)) return;
                long counted = ScriptFieldStorage(component, fields, guards) + countedOffset;
                if (Capture(guards, counted, 1) != 1) return;
                long config = Pointer(guards, component + 0x10);
                Type(config, "Scripts.Graph.common_Crate_LevelCountData");
                var configFields = Fields(config);
                if (!configFields.TryGetValue("Count", out int countOffset)) return;
                long definition = PracticeHandleTarget(ScriptFieldStorage(config, configFields, guards) + countOffset, guards);
                if (definition == 0 || TypeName(definition) != "CGameIntVariable" || Capture(guards, definition + 0x10, 4) != 2) return;
                long countSlot = FindPracticeLevelValue(definition, guards);
                if (countSlot == 0) return;
                long count = Capture(guards, countSlot, 4);
                if (count > 8192) return;
                command.BoxCount = countSlot;
                command.BoxCounted = counted;
                command.OriginalCount = (uint)count;
                command.Guards.AddRange(guards);
                return;
            }
        }

        private long FindPracticeLevelValue(long definition, List<RuntimeGuard> guards)
        {
            long instruction = Base + 0x4E4716;
            Require(instruction, new byte[] { 0x48, 0x8B, 0x05 });
            long root = Pointer(guards, instruction + 7 + BitConverter.ToInt32(Read(instruction + 3, 4), 0));
            long store = Pointer(guards, Pointer(guards, root + 0x20) + 0x21F8);
            Type(store, "CGameVariableStore");
            long table = Pointer(guards, store + 0x10);
            Type(table, "CGameVariableValueTable");
            long size = Capture(guards, table + 0x10, 4);
            if (size == 0 || size > 128 * 1024 || size % 8 != 0 || Capture(guards, table + 0x20, 4) != size) return 0;
            long values = Pointer(guards, table + 0x18), keys = Pointer(guards, table + 0x28);
            byte[] entries = Read(keys, (int)size);
            for (int i = 0; i < entries.Length; i += 8)
            {
                long handle = BitConverter.ToInt64(entries, i);
                if (handle <= 0 || Number(handle + 0x28) != definition) continue;
                if (PracticeHandleTarget(keys + i, guards) != definition) return 0;
                long value = Pointer(guards, values + i);
                Type(value, "CGameVariableValue");
                return value + 0x10;
            }
            return 0;
        }

        private long PracticeHandleTarget(long slot, List<RuntimeGuard> guards)
        {
            long handle = Pointer(guards, slot, allowMissing: true);
            return handle != 0 && Capture(guards, handle, 4, 0x30000000) == 0
                ? Pointer(guards, handle + 0x28, allowMissing: true) : 0;
        }

        private void GuardPracticeMap(string name, List<RuntimeGuard> guards)
        {
            long map = Base + Profile.CurrentLevel[0];
            for (int offset = 0; offset <= name.Length; offset += 8) Capture(guards, map + offset);
        }
    }
}
