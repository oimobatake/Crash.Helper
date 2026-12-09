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
        internal long Directory, Owner, ContactBits, FinishedFlag, ObjectivesList;
        internal bool HadObjectives;
    }

    internal sealed partial class RuntimeMemory
    {
        private void RefreshLevelTimerGoals(LevelTimerCompletion watch)
        {
            long now = Stopwatch.GetTimestamp();
            if (now < watch.NextGoalScan) return;
            watch.NextGoalScan = now + Stopwatch.Frequency / 2;
            var guards = new List<RuntimeGuard>();
            long manager = Pointer(guards, Base + Profile.Restart.StreamingManager);
            Type(manager, "CStreamingLevelManager");
            string prefix = "maps:/" + watch.Map;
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
                                    ? ReadLevelTimerGoalEntities(directory) : Array.Empty<long>();
                                watch.GoalEntities.Add(directory, entities);
                            }
                            foreach (long entity in entities)
                            {
                                if (watch.Goals.Any(goal => goal.Owner == entity)) continue;
                                var goal = BindLevelTimerGoal(directory, entity);
                                if (goal != null) watch.Goals.Add(goal);
                            }
                        }
                        catch (Win32Exception) { }
                        catch (InvalidOperationException) { }
                    }
                }
            }
            foreach (long directory in watch.GoalEntities.Keys.Where(directory => !loaded.Contains(directory)).ToArray())
                watch.GoalEntities.Remove(directory);
            watch.Goals.RemoveAll(goal => !loaded.Contains(goal.Directory) || !Matches(goal.Guards));
        }

        private long[] ReadLevelTimerGoalEntities(long directory)
        {
            long names = Number(directory + 0x38), objects = Number(directory + 0x28);
            if (names == 0 || objects == 0) return Array.Empty<long>();
            int count = checked((int)Number(names + 0x10, 4));
            if (count <= 0 || count > 65536 || count != Number(objects + 0x10, 4) ||
                Number(names + 0x18, 4) < count * 16L) return Array.Empty<long>();
            var guards = new List<RuntimeGuard>();
            long[] entries = List(objects, guards, 65536, false);
            byte[] nameEntries = Read(Number(names + 0x20), count * 16);
            var entities = new List<long>();
            for (int i = 0; i < entries.Length; i++)
            {
                long entity = entries[i], nameAddress = BitConverter.ToInt64(nameEntries, i * 16);
                if (entity == 0 || nameAddress == 0) continue;
                try
                {
                    string name = Text(nameAddress);
                    if (name != "WorldInstance" && name != "CGameEntity" &&
                        !name.StartsWith("FinishLine", StringComparison.OrdinalIgnoreCase) &&
                        name.IndexOf("LevelEnd", StringComparison.OrdinalIgnoreCase) < 0 &&
                        name.IndexOf("MountedLevel", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string kind = TypeName(entity);
                    if (kind != "CEntity" && kind != "CGameEntity" && kind != "CWorldEntity") continue;
                    entities.Add(entity);
                }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return entities.ToArray();
        }

        private static bool IsExitTrigger(string kind) => kind == "CTriggerVolumeCylinderComponent" ||
            kind == "CTriggerVolumeBoxComponent" || kind == "CTriggerVolumeSphereComponent";

        private LevelTimerGoal BindLevelTimerGoal(long directory, long owner)
        {
            var goal = new LevelTimerGoal { Directory = directory, Owner = owner };
            var guards = goal.Guards;
            Capture(guards, directory + 0x20);
            Capture(guards, owner);
            long list = Number(owner + 0x18);
            if (list == 0) return null;

            long trigger = 0;
            bool exit = false;
            foreach (long script in List(list, new List<RuntimeGuard>(), 128, false))
            {
                if (script == 0) continue;
                string graph = TypeName(script);
                if (IsExitTrigger(graph))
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
                if (graph == "Scripts.Graph.common_LevelEndTeleporter")
                {
                    long config = Pointer(guards, script + 0x10);
                    var fields = Fields(config);
                    if (!fields.TryGetValue("IsBonusRoundTeleporter", out int offset) &&
                        !fields.TryGetValue("_IsBonusRoundTeleporter", out offset)) return null;
                    if (Number(ScriptFieldStorage(config, fields, guards) + offset, 1) != 0) return null;
                }
                else if (graph != "Scripts.Graph.common_finish_race" &&
                    graph != "Scripts.Graph.common_Mounted_LevelEnd_Trigger_g" &&
                    graph != "Scripts.Graph.L127_TheGreatHall_LevelEndTeleporter" &&
                    graph != "Scripts.Graph.L332_EggipusRex_C3_LevelEndTeleporter") continue;
                exit = true;
            }
            if (!exit || trigger == 0 || !Fields(trigger).TryGetValue("_collidingEntities", out int contacts)) return null;
            Capture(guards, trigger);
            if (Capture(guards, trigger + 0x18) != owner) return null;
            goal.ContactBits = trigger + contacts;
            return goal;
        }

        private bool LevelTimerGoalReached(List<LevelTimerGoal> goals)
        {
            if (goals.Count == 0) return false;
            var player = PositionSubject();
            foreach (var goal in goals)
            {
                if (!Matches(goal.Guards)) continue;
                if (goal.FinishedFlag != 0 && Number(goal.FinishedFlag, 1) == 1) return true;
                if (goal.ObjectivesList != 0)
                {
                    long objectives = Number(goal.ObjectivesList);
                    if (objectives != 0 && TypeName(objectives) == "CEntityHandleList")
                    {
                        long count = Number(objectives + 0x10, 4);
                        if (player != null && goal.HadObjectives && count == 0) return true;
                        goal.HadObjectives |= count > 0;
                    }
                }
                if (goal.ContactBits != 0 && player != null)
                {
                    if (TouchesGoal(goal.ContactBits, player.ActorId)) return true;
                    if (player.Parent != 0)
                    {
                        var driver = Player();
                        if (driver != null && driver.DriverId != player.ActorId && TouchesGoal(goal.ContactBits, driver.DriverId))
                            return true;
                    }
                }
            }
            return false;
        }

        private bool TouchesGoal(long contacts, long id)
        {
            // The trigger stores its occupants by the 12-bit engine entity slot.
            int slot = (int)(id & 4095);
            return (Number(contacts + slot / 8, 1) & (1 << (slot % 8))) != 0;
        }
    }
}
