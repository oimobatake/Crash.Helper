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
        internal readonly Dictionary<long, (RuntimeGuard Session, RuntimeGuard Counter)> Counters =
            new Dictionary<long, (RuntimeGuard, RuntimeGuard)>();
        internal readonly List<LevelTimerGoal> Goals = new List<LevelTimerGoal>();
        internal readonly List<LevelTimerTeleporter> Teleporters = new List<LevelTimerTeleporter>();
        internal readonly Dictionary<long, (long Entity, bool SpawnsRoadSign, string Name)[]> GoalEntities =
            new Dictionary<long, (long, bool, string)[]>();
        internal readonly Dictionary<(string Directory, string Entity), bool> BonusPadStates =
            new Dictionary<(string, string), bool>();
        internal string Map;
        internal long StorySavedSlot, StorySessionSlots, TrialProject, TrialFinalTime, TrialResultText, NextTrialScan, NextGoalScan;
        internal readonly List<RuntimeGuard> TrialGuards = new List<RuntimeGuard>();
        internal DeathAnimationVariable TrialActive, BonusRoundActive;
        internal bool SawTrial, TrialResultsWereHidden;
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

        internal LevelTimerCompletion BindLevelTimerCompletion(string map, LevelTimerCompletion existing, bool trackTeleports)
        {
            var watch = existing ?? new LevelTimerCompletion { Map = map };
            // Each source can become available at a different point during streaming.
            try { BindStoryCompletion(watch); }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            try { RefreshLevelTimerGoals(watch, trackTeleports); }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
            if (map.StartsWith("crash1/", StringComparison.OrdinalIgnoreCase) &&
                (watch.BonusRoundActive == null || !Matches(watch.BonusRoundActive.Guards)))
            {
                watch.BonusRoundActive = null;
                try { watch.BonusRoundActive = FindBonusRoundActive(); }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            if (watch.TrialActive == null || !Matches(watch.TrialActive.Guards))
            {
                watch.TrialActive = null;
                try { watch.TrialActive = FindGameVariable("TimeTrialActive", "CGameBoolVariable"); }
                catch (Win32Exception) { }
                catch (InvalidOperationException) { }
            }
            return watch;
        }

        internal bool IsLevelTimerBonusActive(LevelTimerCompletion watch) =>
            watch?.BonusRoundActive != null && Matches(watch.BonusRoundActive.Guards) && Number(watch.BonusRoundActive.Address, 1) == 1;

        internal bool LevelTimerCompleted(LevelTimerCompletion watch, string currentMap)
        {
            // The outgoing goal can still be readable after the destination path changes.
            bool sameStage = string.Equals(currentMap, watch.Map, StringComparison.OrdinalIgnoreCase);
            if (LevelTimerGoalReached(watch.Goals, sameStage)) return true;
            if (sameStage && string.Equals(watch.Map, "crash3/l311_dinomight/l311_dinomight", StringComparison.OrdinalIgnoreCase) &&
                PterodactylCarriesPlayer(PositionSubject())) return true;

            if (watch.Counters.Count > 0 && Matches(watch.Guards))
            {
                foreach (var entry in watch.Counters.Values)
                    if (Number(entry.Session.Address) == entry.Session.Value &&
                        Number(entry.Counter.Address, 4) > entry.Counter.Value) return true;
            }

            return sameStage && LevelTimerTrialResults(watch);
        }

        private void BindStoryCompletion(LevelTimerCompletion watch)
        {
            if (watch.StorySessionSlots != 0 && Matches(watch.Guards))
            {
                ReadStoryCounters(watch);
                return;
            }
            var guards = new List<RuntimeGuard>();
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
                if (!Matches(guards)) return;
                if (watch.StorySessionSlots != save + sessions) watch.Counters.Clear();
                watch.Guards.Clear();
                watch.Guards.AddRange(guards);
                watch.StorySavedSlot = save + saved;
                watch.StorySessionSlots = save + sessions;
                ReadStoryCounters(watch);
                return;
            }
        }

        private void ReadStoryCounters(LevelTimerCompletion watch)
        {
            ReadStoryCounter(watch, watch.StorySavedSlot, Number(watch.StorySavedSlot));
            const int sessionCount = 17;
            byte[] sessions = Read(watch.StorySessionSlots, sessionCount * 8);
            for (int i = 0; i < sessionCount; i++)
                ReadStoryCounter(watch, watch.StorySessionSlots + i * 8L, BitConverter.ToInt64(sessions, i * 8));
        }

        private void ReadStoryCounter(LevelTimerCompletion watch, long slot, long session)
        {
            if (watch.Counters.TryGetValue(slot, out var entry) && entry.Session.Value == session) return;
            watch.Counters.Remove(slot);
            if (session == 0 || TypeName(session) != "CZoneInfoUserSession" ||
                !Fields(session).TryGetValue("_storyModeLevelCompletions", out int field)) return;
            long address = session + field;
            watch.Counters.Add(slot, (new RuntimeGuard(slot, session), new RuntimeGuard(address, Number(address, 4), 4)));
        }

        private bool LevelTimerTrialResults(LevelTimerCompletion watch)
        {
            if (watch.TrialActive == null || !Matches(watch.TrialActive.Guards)) return false;
            bool active = Number(watch.TrialActive.Address, 1) == 1;
            if (active) watch.SawTrial = true;
            if (!watch.SawTrial) return false;

            bool? visible = ReadTrialResults(watch);
            if (active && visible == false) watch.TrialResultsWereHidden = true;
            return visible == true && watch.TrialResultsWereHidden;
        }

        private bool? ReadTrialResults(LevelTimerCompletion watch)
        {
            if (watch.TrialProject != 0 && Matches(watch.TrialGuards))
                return TrialResultsVisible(watch);

            long now = Stopwatch.GetTimestamp();
            if (now < watch.NextTrialScan) return null;
            watch.NextTrialScan = now + Stopwatch.Frequency / 5;
            watch.TrialProject = 0;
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
                if (project == 0 || !TrialProjectVisible(project)) continue;
                long root = Number(project + 0x10);
                if (root == 0) continue;
                long results = FindTrialPlaceable(root, "[Result]");
                if (results == 0) continue;
                long finalTime = FindTrialPlaceable(results, "FinalTime");
                long resultsPanel = FindTrialPlaceable(results, "Results_Container");
                if (finalTime == 0 || resultsPanel == 0) continue;
                long resultText = FindTrialPlaceable(resultsPanel, "Display_Text");
                if (resultText == 0) continue;
                Capture(guards, gui + 0x30);
                Capture(guards, context + 0x48);
                Capture(guards, projects + 0x20);
                if (Capture(guards, entriesAddress + i * 8L) != project || Capture(guards, project + 0x10) != root)
                    return false;
                Capture(guards, finalTime);
                Capture(guards, resultText);
                watch.TrialProject = project;
                watch.TrialFinalTime = finalTime;
                watch.TrialResultText = resultText;
                return TrialResultsVisible(watch);
            }
            return false;
        }

        private bool TrialProjectVisible(long project)
        {
            long flags = Number(project + 0x34, 1);
            return (flags & 0x10) == 0 && (flags & 0x22) != 0;
        }

        private bool TrialResultsVisible(LevelTimerCompletion watch) => TrialProjectVisible(watch.TrialProject) &&
            (TrialTextVisible(watch.TrialFinalTime) || TrialTextVisible(watch.TrialResultText));

        private bool TrialTextVisible(long text)
        {
            // The container already exists during the run. The results animation fades these labels in from zero.
            return (Number(text + 0x10, 4) & 0x4900) == 0 && BitConverter.ToSingle(Read(text + 0xD0, 4), 0) > 0f;
        }

        private long FindTrialPlaceable(long root, string target)
        {
            var pending = new Queue<long>();
            pending.Enqueue(root);
            for (int remaining = 320; pending.Count > 0 && remaining > 0; remaining--)
            {
                long placeable = pending.Dequeue();
                if (placeable == 0) continue;
                long name = Number(placeable + 0x30);
                if (name != 0 && Text(name) == target) return placeable;
                long children = Number(placeable + 0x50);
                if (children == 0) continue;
                foreach (long child in List(children, new List<RuntimeGuard>(), 128, false)) pending.Enqueue(child);
            }
            return 0;
        }
    }
}
