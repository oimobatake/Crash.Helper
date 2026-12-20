using System;
using System.Collections.Generic;
using System.ComponentModel;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class LevelTimerCheckpoint
    {
        internal readonly int Id;
        internal readonly float[] Position;
        internal readonly LevelTimerCrateBreak Break;

        internal LevelTimerCheckpoint(int id, float[] position, LevelTimerCrateBreak crateBreak)
        {
            Id = id;
            Position = position;
            Break = crateBreak;
        }
    }

    internal sealed class LevelTimerCrateBreak
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal long Used, Pending, DestructionStage;
    }

    internal sealed partial class RuntimeMemory
    {
        private const string CrateSpawner = "Scripts.Graph.common_Spawner_Template";
        private const string CheckpointBody = "Scripts.Graph.common_Crate_Checkpoint_SpawnedData";
        private const string CheckpointSequence = "Scripts.Graph.common_Crate_Checkpoint_SequenceData";

        private Dictionary<long, CheckpointCrateData> previousCrates;
        private readonly Dictionary<long, string> checkpointTypes = new Dictionary<long, string>();

        internal void ResetCheckpointCache()
        {
            previousCrates = null;
            checkpointTypes.Clear();
            fieldCache.Clear();
        }

        internal LevelTimerCheckpoint[] LevelTimerCheckpoints(bool trackBreaks)
        {
            var guards = new List<RuntimeGuard>();
            var callbacks = ReadLevelEntityCallbacks(guards);
            if (callbacks == null) return null;

            var owners = new HashSet<long>();
            var spawnedBodies = new HashSet<long>();
            var directCrates = new List<long>();
            var checkpoints = new List<LevelTimerCheckpoint>();
            var crateData = new Dictionary<long, CheckpointCrateData>();
            var types = checkpointTypes;
            foreach (long callback in callbacks)
            {
                if (callback == 0) continue;
                try
                {
                    long owner = Number(callback + 0x18);
                    if (owner == 0 || !owners.Add(owner) || !IsSpawnedCrateEntity(owner)) continue;
                    var info = ReadCheckpointCrateData(owner, crateData, types);
                    if (info.SpawnerConfig != 0)
                    {
                        long position = CheckpointSpawnPosition(owner, info.SpawnerConfig, crateData, types,
                            spawnedBodies, trackBreaks, out var crateBreak);
                        if (position != 0) AddCheckpoint(checkpoints, owner, position, crateBreak);
                    }
                    else if (info.IsCheckpoint) directCrates.Add(owner);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
                catch (OverflowException) { }
            }

            // Spawned bodies already use their placement's ID. Handle directly placed crates separately.
            foreach (long body in directCrates)
            {
                if (spawnedBodies.Contains(body)) continue;
                try { AddCheckpoint(checkpoints, body, body, trackBreaks ? ReadDirectCrateBreak(body) : null); }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            if (!Matches(guards)) return null;
            previousCrates = crateData;
            return checkpoints.ToArray();
        }

        private long[] ReadLevelEntityCallbacks(List<RuntimeGuard> guards)
        {
            long manager = Pointer(guards, Base + Profile.Respawn.EntityManager, allowMissing: true);
            if (manager == 0) return null;
            Type(manager, "CEntityManager");
            long callbacks = Pointer(guards, manager + 0x18);
            Type(callbacks, "CEntityFrameCallbackList");
            return List(callbacks, guards, 8192, false);
        }

        private bool IsSpawnedCrateEntity(long entity)
            => (Number(entity + 0x38, 4) & 7) == 5; // Spawned, spawnable, and not an archetype.

        private void AddCheckpoint(List<LevelTimerCheckpoint> checkpoints, long placement, long body, LevelTimerCrateBreak crateBreak)
        {
            int id = unchecked((int)Number(placement + 0x88, 4));
            if (id == 0) return;
            float[] position = LevelTimerWorldPosition(body);
            if (position != null) checkpoints.Add(new LevelTimerCheckpoint(id, position, crateBreak));
        }

        private long CheckpointSpawnPosition(long owner, long config, Dictionary<long, CheckpointCrateData> crateData,
            Dictionary<long, string> types, HashSet<long> spawnedBodies, bool trackBreaks,
            out LevelTimerCrateBreak crateBreak)
        {
            crateBreak = null;
            long component = FindLevelSpawner(owner, config, types);
            if (component == 0) return 0;
            long body = CheckpointEntityField(component, "SpawnedEntity");
            if (body != 0)
            {
                spawnedBodies.Add(body);
                if (IsSpawnedCrateEntity(body) && ReadCheckpointCrateData(body, crateData, types).IsCheckpoint)
                {
                    if (trackBreaks) crateBreak = ReadSpawnerCrateBreak(owner, component);
                    return body;
                }
            }
            // The stock time trial can replace the live C box. Keep its authored split location.
            long template = CheckpointEntityField(config, "EntityToSpawn");
            if (template == 0 || !ReadCheckpointCrateData(template, crateData, types).IsCheckpoint) return 0;
            long spawnAt = CheckpointEntityField(component, "spawnAt");
            if (spawnAt == 0) spawnAt = CheckpointEntityField(config, "SpawnAtEntity");
            return spawnAt != 0 ? spawnAt : owner;
        }

        private long FindLevelSpawner(long owner, long config, Dictionary<long, string> types)
        {
            long list = Number(owner + 0x18);
            if (list == 0) return 0;
            foreach (long component in List(list, new List<RuntimeGuard>(), 128, false))
            {
                if (component != 0 && Number(component + 0x10) == config &&
                    Number(component + 0x18) == owner && CheckpointType(component, types) == CrateSpawner)
                    return component;
            }
            return 0;
        }

        private LevelTimerCrateBreak ReadSpawnerCrateBreak(long owner, long spawner)
        {
            var fields = Fields(spawner);
            if (!fields.TryGetValue("used", out int used) || !fields.TryGetValue("pendingUsed", out int pending)) return null;
            var result = new LevelTimerCrateBreak();
            var guards = result.Guards;
            Capture(guards, owner + 0x88, 4);
            Capture(guards, spawner);
            if (Capture(guards, spawner + 0x18) != owner) return null;
            long storage = ScriptFieldStorage(spawner, fields, guards);
            result.Used = storage + used;
            result.Pending = storage + pending;
            return result;
        }

        private LevelTimerCrateBreak ReadDirectCrateBreak(long body)
        {
            var result = new LevelTimerCrateBreak();
            var guards = result.Guards;
            Capture(guards, body + 0x88, 4);
            long components = Pointer(guards, body + 0x18, allowMissing: true);
            if (components == 0) return null;
            foreach (long component in List(components, new List<RuntimeGuard>(), 128, false))
            {
                if (component == 0 || TypeName(component) != "CDestructibleComponent" ||
                    !Fields(component).TryGetValue("_currentStageIndex", out int offset)) continue;
                Capture(guards, component);
                if (Capture(guards, component + 0x18) != body) return null;
                result.DestructionStage = component + offset;
                return result;
            }
            return null;
        }

        internal bool? ReadLevelTimerCrateBroken(LevelTimerCrateBreak crateBreak)
        {
            if (crateBreak == null || !Matches(crateBreak.Guards)) return null;
            if (crateBreak.DestructionStage != 0)
            {
                long stage = Number(crateBreak.DestructionStage, 4);
                return stage <= 64 ? (bool?)(stage != 0) : null;
            }
            long used = Number(crateBreak.Used, 1);
            long pending = Number(crateBreak.Pending, 1);
            return used <= 1 && pending <= 1 ? (bool?)(used != 0 || pending != 0) : null;
        }

        private long CheckpointEntityField(long script, string name)
        {
            var fields = Fields(script);
            if (!fields.TryGetValue(name, out int offset)) return 0;
            long storage = ScriptFieldStorage(script, fields, new List<RuntimeGuard>());
            long handle = Number(storage + offset);
            return handle != 0 && (Number(handle, 4) & 0x30000000) == 0 ? Number(handle + 0x28) : 0;
        }

        private string CheckpointType(long address, Dictionary<long, string> types)
        {
            long meta = Meta(address);
            if (!types.TryGetValue(meta, out string type))
                types.Add(meta, type = Text(Number(meta + 0x10)));
            return type;
        }

        private struct CheckpointCrateData
        {
            internal long SpawnerConfig, Table, Values;
            internal byte[] Entries;
            internal bool IsCheckpoint;
        }

        private CheckpointCrateData ReadCheckpointCrateData(long entity, Dictionary<long, CheckpointCrateData> known,
            Dictionary<long, string> types)
        {
            var result = new CheckpointCrateData();
            long data = Number(entity + 0x40);
            if (data == 0) return result;
            if (known.TryGetValue(data, out result)) return result;
            long table = Number(data + 0x10);
            if (table != 0 && previousCrates != null && previousCrates.TryGetValue(data, out var cached) &&
                cached.Table == table && cached.Entries != null && Number(table + 0x10, 4) == cached.Entries.Length &&
                Number(table + 0x18) == cached.Values)
            {
                // Reuse only classification. The spawned body, placement and break state are always live.
                byte[] current = Read(cached.Values, cached.Entries.Length);
                if (System.Linq.Enumerable.SequenceEqual(current, cached.Entries)) return known[data] = cached;
            }
            if (table != 0 && CheckpointType(table, types) == "igComponentDataTable")
            {
                long size = Number(table + 0x10, 4);
                long values = Number(table + 0x18);
                if (size > 0 && size <= 128 * 8 && size % 8 == 0 && values != 0)
                {
                    byte[] entries = Read(values, (int)size);
                    result.Table = table;
                    result.Values = values;
                    result.Entries = entries;
                    for (int slot = 0; slot < entries.Length; slot += 8)
                    {
                        long config = BitConverter.ToInt64(entries, slot);
                        if (config == 0) continue;
                        string type = CheckpointType(config, types);
                        if (type == CrateSpawner + "Data") result.SpawnerConfig = config;
                        if (type == CheckpointBody || type == CheckpointSequence) result.IsCheckpoint = true;
                    }
                }
            }
            known[data] = result;
            return result;
        }
    }
}
