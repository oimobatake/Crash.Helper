using System;
using System.Collections.Generic;
using System.ComponentModel;
using Crash.Helper.Memory.Respawn;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class CheckpointSpawnerState
    {
        internal readonly List<RuntimeGuard> Guards;
        internal readonly long Address;
        internal readonly uint InitialFlags;

        internal CheckpointSpawnerState(List<RuntimeGuard> guards, long address, uint initialFlags)
        {
            Guards = guards;
            Address = address;
            InitialFlags = initialFlags;
        }
    }

    internal sealed partial class RuntimeMemory
    {
        private const string SpawnerSaveScope = "NewEnum11_id_6xic0fuw_id_wq27gg10";
        private const int LevelSpawnerScope = 1;
        private const uint SpawnerBooleanFlags = 0x01010101, CommittedSpawnerFlag = 0x01000000;

        internal CheckpointSpawnerState[] CaptureCheckpointProgress()
        {
            if (Profile != GameMemoryProfile.Steam) return null;
            var guards = new List<RuntimeGuard>();
            long checkpointStore = Pointer(guards, Base + SteamCheckpointStore, allowMissing: true);
            if (checkpointStore == 0) return null;
            bool alreadyReachedCheckpoint = Capture(guards, checkpointStore + 0x10) != 0;
            alreadyReachedCheckpoint |= Capture(guards, checkpointStore + 0x18) != 0;
            var callbacks = ReadLevelEntityCallbacks(guards);
            if (callbacks == null) return null;

            var owners = new HashSet<long>();
            var types = new Dictionary<long, string>();
            var crateData = new Dictionary<long, CheckpointCrateData>();
            var result = new List<CheckpointSpawnerState>();
            foreach (long callback in callbacks)
            {
                if (callback == 0) continue;
                try
                {
                    long owner = Number(callback + 0x18);
                    if (owner == 0 || !owners.Add(owner) || !IsSpawnedCrateEntity(owner)) continue;
                    long config = ReadCheckpointCrateData(owner, crateData, types).SpawnerConfig;
                    if (config == 0) continue;
                    var fields = Fields(config);
                    if (!fields.TryGetValue(SpawnerSaveScope, out int scope) || Number(config + scope, 4) != LevelSpawnerScope) continue;
                    long template = CheckpointEntityField(config, "EntityToSpawn");
                    // Checkpoint crates have a separate rebuild step after the stock respawn.
                    if (template == 0 || ReadCheckpointCrateData(template, crateData, types).IsCheckpoint) continue;
                    long spawner = FindLevelSpawner(owner, config, types);
                    if (spawner == 0) continue;
                    var state = ReadCheckpointSpawnerState(owner, config, spawner, scope, alreadyReachedCheckpoint);
                    if (state != null) result.Add(state);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return Matches(guards) ? result.ToArray() : null;
        }

        private CheckpointSpawnerState ReadCheckpointSpawnerState(long owner, long config, long spawner,
            int scope, bool alreadyReachedCheckpoint)
        {
            var fields = Fields(spawner);
            if (!fields.TryGetValue("spawnUsedEntity", out int start) ||
                !fields.TryGetValue("wasPending", out int previous) || previous != start + 1 ||
                !fields.TryGetValue("pendingUsed", out int pending) || pending != start + 2 ||
                !fields.TryGetValue("used", out int used) || used != start + 3) return null;
            var guards = new List<RuntimeGuard>();
            if (Capture(guards, spawner + 0x10) != config || Capture(guards, spawner + 0x18) != owner ||
                Capture(guards, owner + 0x88, 4) == 0 || Capture(guards, config + scope, 4) != LevelSpawnerScope) return null;
            long address = ScriptFieldStorage(spawner, fields, guards) + start;
            uint flags = (uint)Number(address, 4);
            if ((flags & ~SpawnerBooleanFlags) != 0) return null;
            // Enabling practice after a checkpoint must also discard the already committed entries.
            uint initial = alreadyReachedCheckpoint && (flags & CommittedSpawnerFlag) != 0 ? 0 : flags;
            return new CheckpointSpawnerState(guards, address, initial);
        }

        private void AddCheckpointProgressRestore(PracticeRetryCommand command, CheckpointSpawnerState[] spawners)
        {
            if (spawners == null) return;
            foreach (var spawner in spawners)
            {
                try
                {
                    uint flags = (uint)Number(spawner.Address, 4);
                    if (flags == spawner.InitialFlags || (flags & CommittedSpawnerFlag) == 0 ||
                        (flags & ~SpawnerBooleanFlags) != 0 || !Matches(spawner.Guards)) continue;
                    command.Spawners.Add(new CheckpointSpawnerRestore(spawner.Address, spawner.InitialFlags));
                    command.Guards.AddRange(spawner.Guards);
                    command.Guards.Add(new RuntimeGuard(spawner.Address, flags, 4));
                }
                catch (Win32Exception) { }
            }
        }
    }
}
