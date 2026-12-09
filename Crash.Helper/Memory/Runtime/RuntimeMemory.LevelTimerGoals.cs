using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class LevelTimerGoal
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal long Directory, Owner, ContactBits, EnteredActor, TransitionData, FinishedFlag, ObjectivesList;
        internal long ContactActor;
        internal bool HadObjectives, SawInactiveFlag, SawClearContact, SawIdleTransition;
    }

    internal sealed class LevelTimerTeleporter
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal long Directory, Owner, ContactBits, ActiveFlag, BonusCompletedFlag;
        internal (string Directory, string Entity) BonusPad;
        internal bool Touched;
    }

    internal sealed partial class RuntimeMemory
    {
        private const string LevelEndTeleporterGraph = "Scripts.Graph.common_LevelEndTeleporter";
        private const string LevelEndEnteringPlayer = "crash";
        private const string HotCocoTransitionGraph = "Scripts.Graph.L314_RoadCrash_HotCoco_Transition";

        private void RefreshLevelTimerGoals(LevelTimerCompletion watch, bool trackTeleports)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < watch.NextGoalScan) return;
            watch.NextGoalScan = now + Stopwatch.Frequency / 2;
            var guards = new List<RuntimeGuard>();
            long manager = Pointer(guards, Base + Profile.Restart.StreamingManager);
            Type(manager, "CStreamingLevelManager");
            string prefix = "maps:/" + watch.Map;
            bool crashOne = watch.Map.StartsWith("crash1/", StringComparison.OrdinalIgnoreCase);
            var loaded = new HashSet<long>();
            foreach (long level in StreamingEntries(manager + 0x10, guards, 32, out _))
            {
                if (level == 0 || TypeName(level) != "CStandardStreamingLevel" ||
                    !string.Equals(Text(Number(level + 0x30)), watch.Map, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (long chunk in StreamingEntries(level + 0x18, guards, 128, out _))
                {
                    if (chunk == 0 || Number(chunk + 0x28, 4) != 2) continue;
                    foreach (long directory in StreamingEntries(chunk + 0x78, guards, 8192, out _))
                    {
                        if (directory == 0 || !loaded.Add(directory)) continue;
                        try
                        {
                            if (Number(directory + 0x7C, 4) == 0 || TypeName(directory) != "igObjectDirectory") continue;
                            if (!watch.GoalEntities.TryGetValue(directory, out var entities))
                            {
                                long name = Number(directory + 0x20);
                                entities = name != 0 && Text(name).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                                    ? ReadLevelTimerGoalEntities(directory) : Array.Empty<(long, bool, string)>();
                                watch.GoalEntities.Add(directory, entities);
                            }
                            foreach (var entity in entities)
                                BindLevelTimerGoalEntity(watch, directory, entity.Entity, entity.Name, entity.SpawnsRoadSign, trackTeleports, crashOne);
                        }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            foreach (long directory in watch.GoalEntities.Keys.Where(directory => !loaded.Contains(directory)).ToArray())
                watch.GoalEntities.Remove(directory);
            watch.Goals.RemoveAll(goal => !loaded.Contains(goal.Directory) || !Matches(goal.Guards));
            watch.Teleporters.RemoveAll(teleporter => !loaded.Contains(teleporter.Directory) || !Matches(teleporter.Guards));
        }

        private void BindLevelTimerGoalEntity(LevelTimerCompletion watch, long directory, long entity, string name,
            bool spawnsRoadSign, bool trackTeleports, bool crashOne)
        {
            try
            {
                if (spawnsRoadSign)
                {
                    BindRoadSignGoal(watch, directory, entity);
                    return;
                }
                if (!watch.Goals.Any(goal => goal.Owner == entity))
                {
                    var goal = BindLevelTimerGoal(directory, entity);
                    if (goal != null) watch.Goals.Add(goal);
                }
                if (trackTeleports && !watch.Teleporters.Any(teleporter => teleporter.Owner == entity))
                {
                    var teleporter = BindLevelTimerTeleporter(directory, entity, crashOne, name);
                    if (teleporter != null) watch.Teleporters.Add(teleporter);
                }
            }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }

        private (long Entity, bool SpawnsRoadSign, string Name)[] ReadLevelTimerGoalEntities(long directory)
        {
            long names = Number(directory + 0x38), objects = Number(directory + 0x28);
            if (names == 0 || objects == 0) return Array.Empty<(long, bool, string)>();
            int count = checked((int)Number(names + 0x10, 4));
            if (count <= 0 || count > 65536 || count != Number(objects + 0x10, 4) ||
                Number(names + 0x18, 4) < count * 16L) return Array.Empty<(long, bool, string)>();
            var guards = new List<RuntimeGuard>();
            long[] entries = List(objects, guards, 65536, false);
            byte[] nameEntries = Read(Number(names + 0x20), count * 16);
            var entities = new List<(long, bool, string)>();
            for (int i = 0; i < entries.Length; i++)
            {
                long entity = entries[i], nameAddress = BitConverter.ToInt64(nameEntries, i * 16);
                if (entity == 0 || nameAddress == 0) continue;
                try
                {
                    string name = Text(nameAddress);
                    bool namedTeleporter = name.IndexOf("Teleport", StringComparison.OrdinalIgnoreCase) >= 0;
                    bool spawnsRoadSign = name.StartsWith("Motorcycle_AlienRoadSign_Spawner", StringComparison.OrdinalIgnoreCase);
                    if (name != "WorldInstance" && name != "CGameEntity" &&
                        !name.StartsWith("FinishLine", StringComparison.OrdinalIgnoreCase) &&
                        !name.StartsWith("Alien_RoadSign", StringComparison.OrdinalIgnoreCase) &&
                        name.IndexOf("LevelEnd", StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf("MountedLevel", StringComparison.OrdinalIgnoreCase) < 0 && !namedTeleporter && !spawnsRoadSign) continue;
                    string kind = TypeName(entity);
                    if (kind != "CEntity" && kind != "CGameEntity" && kind != "CWorldEntity" && kind != "CScriptTriggerEntity") continue;
                    entities.Add((entity, spawnsRoadSign, name));
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return entities.ToArray();
        }

        private static bool IsTriggerVolume(string kind) => kind.StartsWith("CTriggerVolume", StringComparison.Ordinal) &&
            kind.EndsWith("Component", StringComparison.Ordinal);

        private void BindRoadSignGoal(LevelTimerCompletion watch, long directory, long owner)
        {
            var guards = new List<RuntimeGuard>();
            long components = Pointer(guards, owner + 0x18, allowMissing: true);
            if (components == 0) return;
            foreach (long component in List(components, guards, 128, false))
            {
                if (component == 0 || TypeName(component) != CrateSpawner) continue;
                long spawnedField = LevelTimerScriptField(component, owner, "SpawnedEntity", guards);
                if (spawnedField == 0) return;
                long handle = Capture(guards, spawnedField);
                long sign = LevelTimerHandleTarget(handle);
                if (sign == 0 || watch.Goals.Any(goal => goal.Owner == sign) ||
                    Capture(guards, handle + 0x28) != sign || !Matches(guards)) return;
                var binding = BindLevelTimerGoal(directory, sign);
                if (binding == null || binding.TransitionData == 0) return;
                binding.Guards.AddRange(guards);
                watch.Goals.Add(binding);
                return;
            }
        }

        private LevelTimerGoal BindLevelTimerGoal(long directory, long owner)
        {
            var goal = new LevelTimerGoal { Directory = directory, Owner = owner };
            var guards = goal.Guards;
            Capture(guards, directory + 0x20);
            Capture(guards, owner);
            long list = Pointer(guards, owner + 0x18, allowMissing: true);
            if (list == 0) return null;

            long trigger = 0;
            bool exit = false;
            foreach (long script in List(list, new List<RuntimeGuard>(), 128, false))
            {
                if (script == 0) continue;
                string graph = TypeName(script);
                if (IsTriggerVolume(graph))
                {
                    trigger = script;
                    continue;
                }
                if (graph == "Scripts.Graph.common_LevelManagerBossFight" ||
                    graph == "Scripts.Graph.common_Objective_Count_Manager")
                {
                    var fields = Fields(script);
                    Capture(guards, script);
                    if (Capture(guards, script + 0x18) != owner) return null;
                    long storage = ScriptFieldStorage(script, fields, guards);
                    if (graph.EndsWith("BossFight", StringComparison.Ordinal) &&
                        fields.TryGetValue("isBossFightEndOn", out int finished)) goal.FinishedFlag = storage + finished;
                    // The shared flight graph sends All_Objectives_Completed after removing the last entry.
                    if (graph.EndsWith("Objective_Count_Manager", StringComparison.Ordinal) &&
                        fields.TryGetValue("Entity_List_id_j5zzcpyk", out int active)) goal.ObjectivesList = storage + active;
                    return goal.FinishedFlag != 0 || goal.ObjectivesList != 0 ? goal : null;
                }
                if (graph == LevelEndTeleporterGraph)
                {
                    if (IsBonusExit(script, guards) != false) continue;
                    // The shared OnEnter graph stores the player before it starts either exit sequence.
                    goal.EnteredActor = LevelTimerScriptField(script, owner, LevelEndEnteringPlayer, guards);
                }
                else if (graph == HotCocoTransitionGraph)
                    goal.TransitionData = LevelTimerScriptField(script, owner, "InternalStore_sliderData_id_tnetyi4u", guards);
                else if (graph != "Scripts.Graph.common_finish_race" &&
                    graph != "Scripts.Graph.common_Mounted_LevelEnd_Trigger_g" &&
                    graph != "Scripts.Graph.L127_TheGreatHall_LevelEndTeleporter" &&
                    graph != "Scripts.Graph.L332_EggipusRex_C3_LevelEndTeleporter") continue;
                exit = true;
            }
            if (!exit) return null;
            if (goal.TransitionData == 0) goal.ContactBits = LevelTimerContactBits(trigger, owner, guards);
            return goal.ContactBits != 0 || goal.EnteredActor != 0 || goal.TransitionData != 0 ? goal : null;
        }

        private bool? IsBonusExit(long script, List<RuntimeGuard> guards)
        {
            long config = Pointer(guards, script + 0x10);
            var fields = Fields(config);
            if (!fields.TryGetValue("IsBonusRoundTeleporter", out int offset) &&
                !fields.TryGetValue("_IsBonusRoundTeleporter", out offset)) return null;
            return Capture(guards, ScriptFieldStorage(config, fields, guards) + offset, 1) != 0;
        }

        private LevelTimerTeleporter BindLevelTimerTeleporter(long directory, long owner, bool crashOne, string name)
        {
            var teleporter = new LevelTimerTeleporter { Directory = directory, Owner = owner };
            var guards = teleporter.Guards;
            long path = Capture(guards, directory + 0x20);
            Capture(guards, owner);
            long list = Pointer(guards, owner + 0x18, allowMissing: true);
            if (list == 0) return null;

            long trigger = 0, script = 0;
            string flag = null;
            bool bonusPad = false;
            foreach (long component in List(list, new List<RuntimeGuard>(), 128, false))
            {
                if (component == 0) continue;
                string kind = TypeName(component);
                if (IsTriggerVolume(kind)) trigger = component;
                string field;
                if (kind == "Scripts.Graph.common_Generic_Path_Teleporter_Start")
                    field = "Bool_id_hjh93wp4"; // The graph sets this on CEnterMessage and clears it after the warp.
                else if (kind == "Scripts.Graph.common_Basic_BonusRound_Platform_Start")
                    field = "Bool_id_r1zeaajv"; // Set when the bonus trigger accepts the player.
                else if (crashOne && kind == "Scripts.Graph.common_BonusRoundTeleporter")
                {
                    field = "Bool_id_a28fl90z"; // On Enter/Exit store the contact state in the script.
                    bonusPad = true;
                }
                else continue;
                script = component;
                flag = field;
            }
            if (script == 0) return null;
            teleporter.ActiveFlag = LevelTimerScriptField(script, owner, flag, guards);
            if (bonusPad)
            {
                // CompleteBonusMode marks the entrance pad consumed. It can be read after the exit object is unloaded.
                teleporter.BonusCompletedFlag = LevelTimerScriptField(script, owner, "Bool_id_nwdlc3gk", guards);
                if (teleporter.BonusCompletedFlag != 0) teleporter.BonusPad = (Text(path), name);
            }
            if (teleporter.ActiveFlag == 0) teleporter.ContactBits = LevelTimerContactBits(trigger, owner, guards);
            return (teleporter.BonusCompletedFlag != 0 || teleporter.ActiveFlag != 0 || teleporter.ContactBits != 0) &&
                Matches(guards) ? teleporter : null;
        }

        private long LevelTimerScriptField(long component, long owner, string field, List<RuntimeGuard> guards)
        {
            var fields = Fields(component);
            if (!fields.TryGetValue(field, out int offset)) return 0;
            Capture(guards, component);
            return Capture(guards, component + 0x18) == owner ? ScriptFieldStorage(component, fields, guards) + offset : 0;
        }

        private long LevelTimerHandleTarget(long handle) =>
            handle >= 0x10000 && (Number(handle, 4) & 0x30000000) == 0 ? Number(handle + 0x28) : 0;

        private bool PterodactylCarriesPlayer(PlayerBinding player)
        {
            if (player == null || player.Parent == 0) return false;
            var guards = player.Guards;
            if (!Fields(player.Parent).TryGetValue("_entityToBoltTo", out int boltTarget)) return false;
            long handle = Capture(guards, player.Parent + boltTarget);
            long carrier = LevelTimerHandleTarget(handle);
            if (carrier == 0 || Capture(guards, handle + 0x28) != carrier) return false;
            long components = Pointer(guards, carrier + 0x18, allowMissing: true);
            if (components == 0) return false;
            foreach (long component in List(components, guards, 128, false))
            {
                if (component == 0 || TypeName(component) != "Scripts.Graph.Prehistoric_Enemy_Pterodactyl_Behavior") continue;
                Capture(guards, component);
                if (Capture(guards, component + 0x18) != carrier) return false;
                long config = Pointer(guards, component + 0x10);
                var fields = Fields(config);
                // Only the pterodactyl configured for the hidden route uses the player-carry branch.
                return fields.TryGetValue("Bool_id_k2lqgce5", out int carriesPlayer) &&
                    Number(ScriptFieldStorage(config, fields, guards) + carriesPlayer, 1) == 1 && Matches(guards);
            }
            return false;
        }

        private long LevelTimerContactBits(long trigger, long owner, List<RuntimeGuard> guards)
        {
            if (trigger == 0 || !Fields(trigger).TryGetValue("_collidingEntities", out int contacts)) return 0;
            Capture(guards, trigger);
            return Capture(guards, trigger + 0x18) == owner ? trigger + contacts : 0;
        }

        internal int CountLevelTimerTeleports(LevelTimerCompletion watch, bool loading = false)
        {
            if (watch.Teleporters.Count == 0) return 0;
            int entered = 0;
            PlayerBinding player = null;
            bool checkedPlayer = false;
            foreach (var teleporter in watch.Teleporters)
            {
                if (loading && teleporter.BonusCompletedFlag == 0) continue;
                if (!Matches(teleporter.Guards)) continue;
                if (teleporter.BonusCompletedFlag != 0)
                {
                    bool completed = Number(teleporter.BonusCompletedFlag, 1) == 1;
                    if (watch.BonusPadStates.TryGetValue(teleporter.BonusPad, out bool wasCompleted))
                    {
                        if (wasCompleted) continue;
                        if (completed) entered++;
                    }
                    // The pad stays consumed for this visit, even if streaming replaces its runtime object.
                    watch.BonusPadStates[teleporter.BonusPad] = completed;
                    if (completed) continue;
                }
                if (loading) continue;
                bool touched;
                if (teleporter.ActiveFlag != 0) touched = Number(teleporter.ActiveFlag, 1) != 0;
                else
                {
                    if (teleporter.ContactBits == 0) continue;
                    if (!checkedPlayer) { player = PositionSubject(); checkedPlayer = true; }
                    if (player == null) continue;
                    touched = TouchesGoal(teleporter.ContactBits, player);
                }
                if (touched && !teleporter.Touched) entered++;
                teleporter.Touched = touched;
            }
            return entered;
        }

        private bool LevelTimerGoalReached(List<LevelTimerGoal> goals, bool sameStage)
        {
            if (goals.Count == 0) return false;
            foreach (var goal in goals)
            {
                if (!Matches(goal.Guards)) continue;
                if (goal.EnteredActor != 0 || goal.TransitionData != 0)
                {
                    bool entered = goal.EnteredActor != 0
                        ? LevelTimerHandleTarget(Number(goal.EnteredActor)) != 0
                        : Number(goal.TransitionData) != 0;
                    if (entered && goal.SawIdleTransition) return true;
                    if (!entered) goal.SawIdleTransition = true;
                }
                if (goal.FinishedFlag != 0)
                {
                    long flag = Number(goal.FinishedFlag, 1);
                    if (flag == 1 && goal.SawInactiveFlag) return true;
                    if (flag == 0) goal.SawInactiveFlag = true;
                }
                if (sameStage && goal.ObjectivesList != 0)
                {
                    long objectives = Number(goal.ObjectivesList);
                    if (objectives != 0 && TypeName(objectives) == "CEntityHandleList")
                    {
                        long count = Number(objectives + 0x10, 4);
                        if (goal.HadObjectives && count == 0 && PositionSubject() != null) return true;
                        goal.HadObjectives |= count > 0;
                    }
                }
                if (sameStage && goal.ContactBits != 0)
                {
                    var player = PositionSubject();
                    if (player == null)
                    {
                        goal.SawClearContact = false;
                        continue;
                    }
                    if (goal.ContactActor != player.ActorId)
                    {
                        goal.ContactActor = player.ActorId;
                        goal.SawClearContact = false;
                    }
                    if (!TouchesGoal(goal.ContactBits, player)) goal.SawClearContact = true;
                    else if (goal.SawClearContact) return true;
                }
            }
            return false;
        }

        private bool TouchesGoal(long contacts, PlayerBinding player)
        {
            if (player == null) return false;
            if (TouchesGoal(contacts, player.ActorId)) return true;
            if (player.Parent == 0) return false;
            var driver = Player();
            return driver != null && driver.DriverId != player.ActorId && TouchesGoal(contacts, driver.DriverId);
        }

        private bool TouchesGoal(long contacts, long id)
        {
            // The trigger stores its occupants by the 12-bit engine entity slot.
            int slot = (int)(id & 4095);
            return (Number(contacts + slot / 8, 1) & (1 << (slot % 8))) != 0;
        }
    }
}
