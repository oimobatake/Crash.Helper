using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace Crash.Helper.Memory.Runtime
{
    internal struct LevelTimerStage
    {
        private static readonly Regex StagePath = new Regex(
            @"\Acrash[123]/(?:bosses/)?(?:l[123](?!00)\d{2}|b[123]\d{2})_[a-z0-9_]+/[a-z0-9_]+\z",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal string Map;
        internal long Instance;
        internal bool Loading, Streaming;

        internal bool IsPlayableStage => !string.IsNullOrEmpty(Map) && StagePath.IsMatch(Map);
        internal bool IsHub => string.Equals(Map, "crash1/l100_hub/l100_hub", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Map, "crash2/l200_hub/l200_hub", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Map, "crash3/l300_hub/l300_hub", StringComparison.OrdinalIgnoreCase);
        internal bool IsSameVisit(LevelTimerStage other) => Instance == other.Instance &&
            string.Equals(Map, other.Map, StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class LevelTimerCompletion
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal readonly List<RuntimeGuard> Counters = new List<RuntimeGuard>();
        internal readonly List<LevelTimerGoal> Goals = new List<LevelTimerGoal>();
        internal readonly Dictionary<long, long[]> GoalEntities = new Dictionary<long, long[]>();
        internal string Map;
        internal long TrialProject, TrialResults, NextTrialScan, NextGoalScan;
        internal readonly List<RuntimeGuard> TrialGuards = new List<RuntimeGuard>();
    }

    internal sealed partial class RuntimeMemory
    {
        internal LevelTimerStage ReadLevelTimerStage()
        {
            var state = new LevelTimerStage
            {
                Map = Text(Base + Profile.CurrentLevel[0]),
                Loading = LoadingMemory.Read(Process, Profile.Loading, Base)
            };
            var guards = new List<RuntimeGuard>();
            long manager = Pointer(guards, Base + Profile.Restart.StreamingManager, allowMissing: true);
            if (manager == 0) return state;
            long flags = Number(manager + 0x28, 4);
            state.Streaming = (flags & 0xFF00FF) != 0;
            if (state.Map.Length != 0)
            {
                foreach (long level in StreamingEntries(manager + 0x10, guards, 32, out _))
                {
                    if (level != 0 && Number(level + 0x14, 4) == 2 && TypeName(level) == "CStandardStreamingLevel" &&
                        string.Equals(Text(Number(level + 0x30)), state.Map, StringComparison.OrdinalIgnoreCase))
                    {
                        state.Instance = level;
                        break;
                    }
                }
            }
            return state;
        }

        internal float[] LevelTimerPlayerPosition()
        {
            var binding = PositionSubject();
            if (binding == null) return null;
            var position = LevelTimerWorldPosition(binding.Actor);
            return Matches(binding.Guards) ? position : null;
        }

        private float[] LevelTimerWorldPosition(long entity)
        {
            var position = Vector(entity + 0x20);
            long bolt = Number(entity + 0x10);
            for (int depth = 0; bolt != 0 && depth < 12; depth++)
            {
                if (!Fields(bolt).TryGetValue("_entityToBoltTo", out int handleField)) return null;
                long handle = Number(bolt + handleField);
                if (handle == 0) return position.All(Finite) ? position : null;
                if ((Number(handle, 4) & 0x30000000) != 0) return null;
                long parent = Number(handle + 0x28);
                if (parent == 0) return null;
                long transform = Number(parent + 0x30);
                if (transform != 0)
                {
                    var matrix = Read(transform + 0x20, 48);
                    float x = position[0], y = position[1], z = position[2];
                    for (int i = 0; i < position.Length; i++)
                        position[i] = x * BitConverter.ToSingle(matrix, i * 4) +
                            y * BitConverter.ToSingle(matrix, 16 + i * 4) + z * BitConverter.ToSingle(matrix, 32 + i * 4);
                }
                float[] translation = Vector(parent + 0x20);
                for (int i = 0; i < position.Length; i++) position[i] += translation[i];
                bolt = Number(parent + 0x10);
            }
            return position.All(Finite) && bolt == 0 ? position : null;
        }

        internal LevelTimerCompletion BindLevelTimerCompletion(string map, LevelTimerCompletion existing)
        {
            var watch = existing ?? new LevelTimerCompletion { Map = map };
            if (watch.Counters.Count == 0) BindStoryCompletion(watch);
            RefreshLevelTimerGoals(watch);
            return watch;
        }

        internal bool LevelTimerCompleted(LevelTimerCompletion watch, string currentMap)
        {
            if (watch.Counters.Count > 0 && Matches(watch.Guards))
            {
                foreach (var counter in watch.Counters)
                    if (Number(counter.Address, 4) > counter.Value) return true;
            }

            if (!string.Equals(currentMap, watch.Map, StringComparison.OrdinalIgnoreCase)) return false;
            return LevelTimerGoalReached(watch.Goals) || LevelTimerTrialResults(watch);
        }

        private void BindStoryCompletion(LevelTimerCompletion watch)
        {
            var guards = watch.Guards;
            guards.Clear();
            long system = Pointer(guards, Base + Profile.ZoneInfoSystem);
            Type(system, "CZoneInfoSystem");
            long list = Pointer(guards, system + 0x28);
            Type(list, "CZoneInfoList");
            foreach (long zone in List(list, guards, 256, false))
            {
                if (zone == 0 || TypeName(zone) != "CZoneInfo") continue;
                var fields = Fields(zone);
                if (!fields.TryGetValue("_name", out int nameField) || !fields.TryGetValue("_saveData", out int saveField) ||
                    !string.Equals(Text(Number(zone + nameField)), watch.Map, StringComparison.OrdinalIgnoreCase)) continue;
                long save = Pointer(guards, zone + saveField, allowMissing: true);
                if (save == 0) return;
                Type(save, "CZoneInfoSave");
                var saveFields = Fields(save);
                if (!saveFields.TryGetValue("_savedData", out int saved) ||
                    !saveFields.TryGetValue("_sessionData", out int sessions)) return;
                ReadStoryCounter(watch, save + saved);
                for (int i = 0; i < 12; i++) ReadStoryCounter(watch, save + sessions + i * 8L);
                return;
            }
        }

        private void ReadStoryCounter(LevelTimerCompletion watch, long slot)
        {
            long session = Pointer(watch.Guards, slot, allowMissing: true);
            if (session == 0 || TypeName(session) != "CZoneInfoUserSession" ||
                !Fields(session).TryGetValue("_storyModeLevelCompletions", out int field)) return;
            long address = session + field;
            if (!watch.Counters.Any(counter => counter.Address == address))
                watch.Counters.Add(new RuntimeGuard(address, Number(address, 4), 4));
        }

        private bool LevelTimerTrialResults(LevelTimerCompletion watch)
        {
            if (watch.TrialResults != 0 && Matches(watch.TrialGuards))
                return (Number(watch.TrialProject + 0x34, 1) & 0x30) == 0x20 &&
                    (Number(watch.TrialResults + 0x10, 4) & 0x4900) == 0;

            long now = Stopwatch.GetTimestamp();
            if (now < watch.NextTrialScan) return false;
            watch.NextTrialScan = now + Stopwatch.Frequency / 5;
            watch.TrialResults = 0;
            var guards = watch.TrialGuards;
            guards.Clear();
            long gui = Number(Base + Profile.Loading[0]);
            if (gui == 0) return false;
            long context = Number(gui + 0x30);
            if (context == 0) return false;
            long projects = Number(context + 0x48);
            if (projects == 0) return false;
            var entries = List(projects, guards, 256, false);
            long entriesAddress = Number(projects + 0x20);
            for (int i = 0; i < entries.Length; i++)
            {
                long project = entries[i];
                if (project == 0 || (Number(project + 0x34, 1) & 0x30) != 0x20) continue;
                long root = Number(project + 0x10);
                if (root == 0) continue;
                long results = FindTrialResults(root);
                if (results == 0) continue;
                Capture(guards, context + 0x48);
                Capture(guards, projects + 0x20);
                if (Capture(guards, entriesAddress + i * 8L) != project || Capture(guards, project + 0x10) != root)
                    return false;
                Capture(guards, results);
                watch.TrialProject = project;
                watch.TrialResults = results;
                return (Number(results + 0x10, 4) & 0x4900) == 0;
            }
            return false;
        }

        private long FindTrialResults(long root)
        {
            // TimeTrial.igz contains both the running clock and this initially hidden results panel.
            var pending = new Queue<long>();
            pending.Enqueue(root);
            for (int remaining = 320; pending.Count > 0 && remaining > 0; remaining--)
            {
                long placeable = pending.Dequeue();
                if (placeable == 0) continue;
                long name = Number(placeable + 0x30);
                if (name != 0 && Text(name) == "Results_Container") return placeable;
                long children = Number(placeable + 0x50);
                if (children == 0) continue;
                foreach (long child in List(children, new List<RuntimeGuard>(), 128, false)) pending.Enqueue(child);
            }
            return 0;
        }
    }
}
