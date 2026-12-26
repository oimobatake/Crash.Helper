using System;
using System.Collections.Generic;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed class DeathAnimationVariable
    {
        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal long Address, Definition;
    }

    internal sealed class DeathSequenceTimings
    {
        internal readonly List<RuntimeGuard> OwnerGuards = new List<RuntimeGuard>();
        internal readonly List<RuntimeGuard> SettingGuards = new List<RuntimeGuard>();
        internal readonly List<DeathSequenceTiming> Timings = new List<DeathSequenceTiming>();
        internal readonly List<DeathSequenceTimer> PlaybackTimers = new List<DeathSequenceTimer>();
        internal readonly List<long> MotionFields = new List<long>();
        internal long Actor, CheckpointRespawnComponent;
        internal long VehicleRespawnComponent;
        internal bool HasRide;
        internal bool HasPlayback => PlaybackTimers.Count > 0 || MotionFields.Count > 0;
    }

    internal struct DeathSequenceTimer
    {
        internal readonly long Field;
        internal readonly float MinimumPlayback;
        internal readonly bool RequiresPlayerDeath;

        internal DeathSequenceTimer(long field, float minimumPlayback, bool requiresPlayerDeath)
        {
            Field = field;
            MinimumPlayback = minimumPlayback;
            RequiresPlayerDeath = requiresPlayerDeath;
        }
    }

    internal sealed class DeathSequenceTiming
    {
        internal readonly long Address;
        internal readonly byte[] Original, Shortened;

        internal DeathSequenceTiming(long address, float original, float shortened)
        {
            Address = address;
            Original = BitConverter.GetBytes(original);
            Shortened = BitConverter.GetBytes(shortened);
        }
    }

    internal sealed partial class RuntimeMemory
    {
        private const string VehicleDamageManager = "Scripts.Graph.Crash_Vehicle_Damage_Manager";
        private const string DamageManager = "Scripts.Graph.Crash_DamageManager";
        private const string JetBoardRider = "Scripts.Graph.Crash_Ride_Board";
        private const string HogRider = "Scripts.Graph.Crash_Ride_Hog";
        private const string BearRider = "Scripts.Graph.Crash_Ride_Bear";
        private const string TigerRider = "Scripts.Graph.Crash_Ride_Tiger";
        internal const float ShortDeathDuration = 0.001f;
        // The pit callback stops the mount, so give both actors a few frames of shared fall.
        private const float SharedRideFallPlayback = 0.1f;
        private static readonly byte[] EndPlayback = BitConverter.GetBytes(ShortDeathDuration);

        private static readonly Dictionary<string, (string Field, float Amount)> RideImpactLift =
            new Dictionary<string, (string Field, float Amount)>(StringComparer.Ordinal)
        {
            [HogRider] = ("Float_id_ojzxy5a7", 1500f),
            [BearRider] = ("Float_id_csv2yiur", 1450f),
            [TigerRider] = ("Float_id_6crjyu4d", 1900f)
        };

        internal DeathAnimationVariable FindDeathAnimationDuration() =>
            FindGameVariable("Crash_Death_DurationOverride", "CGameFloatVariable");

        internal DeathAnimationVariable FindBonusRoundActive() =>
            FindGameVariable("BonusRoundActive", "CGameBoolVariable");

        private DeathAnimationVariable FindGameVariable(string variable, string definitionType)
        {
            var result = new DeathAnimationVariable();
            var guards = result.Guards;
            long root = Pointer(guards, Base + Profile.Masks[0], allowMissing: true);
            if (root == 0) return null;
            long state = Pointer(guards, root + 0x20, allowMissing: true);
            if (state == 0) return null;
            long store = Pointer(guards, state + 0x21F8, allowMissing: true);
            if (store == 0) return null;
            long table = Pointer(guards, store + 0x10, allowMissing: true);
            if (table == 0) return null;
            long size = Capture(guards, table + 0x10, 4);
            if (size < 8 || size > 0x100000 || size % 8 != 0) return null;

            long valuesAddress = Pointer(guards, table + 0x18, allowMissing: true);
            long handlesAddress = Pointer(guards, table + 0x28, allowMissing: true);
            if (valuesAddress == 0 || handlesAddress == 0) return null;
            byte[] handles = Read(handlesAddress, (int)size);
            for (int offset = 0; offset < handles.Length; offset += 8)
            {
                long handle = BitConverter.ToInt64(handles, offset);
                if (handle == 0) continue;
                long name = Number(handle + 8);
                if (name == 0 || Text(name) != variable) continue;
                if (result.Address != 0) throw new InvalidOperationException("The game variable is ambiguous: " + variable);
                if (Capture(guards, handlesAddress + offset) != handle) return null;
                if (Capture(guards, handle + 8) != name) return null;
                long value = Pointer(guards, valuesAddress + offset, allowMissing: true);
                result.Definition = Pointer(guards, handle + 0x28, allowMissing: true);
                if (value == 0 || result.Definition == 0) return null;
                Type(value, "CGameVariableValue");
                Type(result.Definition, definitionType);
                Capture(guards, value);
                Capture(guards, result.Definition);
                result.Address = value + 0x10;
            }
            return result.Address != 0 && Matches(guards) ? result : null;
        }

        internal DeathSequenceTimings FindSpecialDeathTimings(DeathAnimationVariable bonusRound)
            => FindDeathTimings(bonusRound, rideSignalsOnly: false);

        private DeathSequenceTimings FindDeathTimings(DeathAnimationVariable bonusRound, bool rideSignalsOnly)
        {
            fieldCache.Clear();
            var result = new DeathSequenceTimings();
            var playerGuards = result.OwnerGuards;
            long scene = Base + Profile.CurrentLevel[0];
            Capture(playerGuards, scene); Capture(playerGuards, scene + 8); Capture(playerGuards, scene + 16);
            bool inBonus = bonusRound != null && Capture(playerGuards, bonusRound.Address, 1) == 1;
            if (bonusRound != null) playerGuards.AddRange(bonusRound.Guards);
            // A stage can publish the player before it creates the actor and its animation graph.
            long player = LocalPlayer(playerGuards, allowMissing: true);
            if (player == 0) return null;
            long handle = Pointer(playerGuards, player + 0x10, allowMissing: true);
            if (handle == 0) return null;
            long actor = Pointer(playerGuards, handle + 0x28, allowMissing: true);
            if (actor == 0) return null;
            Type(actor, "CActor");
            result.Actor = actor;
            long actorComponents = Pointer(playerGuards, actor + 0x18, allowMissing: true);
            if (actorComponents == 0) return null;
            var components = List(actorComponents, playerGuards, 128, rideSignalsOnly);
            bool ridingManagedVehicle = false;
            long vehicleHandle = Capture(playerGuards, player + 0x18);
            long vehicle = vehicleHandle == 0 ? 0 : Capture(playerGuards, vehicleHandle + 0x28);
            if (rideSignalsOnly && (vehicle == 0 || vehicle == actor))
            {
                // A weak vehicle handle can be empty even while the rider is active.
                foreach (long component in components)
                {
                    if (component == 0 || TypeName(component) != "CVehicleRiderComponent") continue;
                    if (Capture(playerGuards, component + 0x20, 4, 0x59) != 0x41 ||
                        Capture(playerGuards, component + 0x64, 1) == 0) continue;
                    long rideHandle = Capture(playerGuards, component + 0x30);
                    if (rideHandle == 0) continue;
                    vehicle = Capture(playerGuards, rideHandle + 0x28);
                    if (vehicle != 0 && vehicle != actor) break;
                }
            }
            if (vehicle != 0 && vehicle != actor)
            {
                Type(vehicle, "CActor");
                long vehicleComponents = Pointer(playerGuards, vehicle + 0x18, allowMissing: true);
                if (vehicleComponents == 0) return null;
                result.HasRide = true;
                foreach (long component in List(vehicleComponents, playerGuards, 128, rideSignalsOnly))
                {
                    if (component == 0) continue;
                    string type = TypeName(component);
                    if (rideSignalsOnly && type == "CPlayerRespawnComponent") result.VehicleRespawnComponent = component;
                    if (type == VehicleDamageManager)
                    {
                        AddVehicleDeathTimers(result, vehicle, component);
                        ridingManagedVehicle = true;
                    }
                }
            }
            long behavior = 0;
            foreach (long component in components)
            {
                if (component == 0) continue;
                string type = TypeName(component);
                if (type == "CBehaviorComponent") behavior = component;
                if (type == "CPlayerRespawnComponent" && !inBonus) result.CheckpointRespawnComponent = component;
                if (!rideSignalsOnly && type == DamageManager && !inBonus)
                    AddPlaybackTimers(result, actor, component, 0, true, "InternalStore__timer_id_93wtj7b0");
                if (type == JetBoardRider) AddJetBoardDeathTimer(result, component);
                if (type == VehicleDamageManager)
                {
                    AddVehicleDeathTimers(result, actor, component);
                    ridingManagedVehicle = true;
                }
                switch (type)
                {
                    case HogRider:
                        AddPlaybackTimers(result, actor, component, 0, false, "_Internal_TimerAction_id_k5pletkb_timer",
                            "InternalStore__timer_id_a3ifn0do", "InternalStore__timer_id_pu2wl2nj");
                        AddPlaybackTimers(result, actor, component, SharedRideFallPlayback, false, "InternalStore__timer_id_d5tyj1l8");
                        AddDeathMotionFields(result, actor, component, "InternalStore_sliderData_id_abj7obgr",
                            "InternalStore_sliderData_id_eq66dnbl", "InternalStore_sliderData_id_n1nyeyeo");
                        break;
                    case BearRider:
                        AddPlaybackTimers(result, actor, component, 0, false, "InternalStore__timer_id_9o02ny91", "InternalStore__timer_id_x3bexpi9");
                        AddDeathMotionFields(result, actor, component, "InternalStore_sliderData_id_xrlkc13h", "InternalStore_sliderData_id_qjmmjmvd");
                        break;
                    case TigerRider:
                        AddPlaybackTimers(result, actor, component, 0, false, "InternalStore__timer_id_tfzog0jh", "InternalStore__timer_id_3l8n30ie");
                        AddPlaybackTimers(result, actor, component, SharedRideFallPlayback, false, "InternalStore__timer_id_cgnbbc30");
                        AddDeathMotionFields(result, actor, component, "InternalStore_sliderData_id_ef4cd5zc", "InternalStore_sliderData_id_x5hnbuom");
                        break;
                }
                if (!rideSignalsOnly && RideImpactLift.TryGetValue(type, out var lift))
                    AddRideImpactLiftOverride(result, component, type, lift.Field, lift.Amount);
            }
            if (rideSignalsOnly)
            {
                result.HasRide |= result.HasPlayback;
                return Matches(playerGuards) ? result : null;
            }
            if ((!inBonus && !ridingManagedVehicle) || behavior == 0)
                return (result.Timings.Count > 0 || result.HasPlayback) &&
                    Matches(playerGuards) && Matches(result.SettingGuards) ? result : null;

            long character = Pointer(playerGuards, behavior + 0x38, allowMissing: true);
            if (character == 0) return null;
            Type(character, "CBehaviorCharacter");
            long reflection = Pointer(playerGuards, character + 0x70, allowMissing: true);
            if (reflection == 0) return null;
            var guards = result.SettingGuards;
            Type(reflection, "CBehaviorGraphReflectionData");
            Capture(guards, reflection);
            long clips = Pointer(guards, reflection + 0x18, allowMissing: true);
            if (clips == 0) return null;
            Type(clips, "CCharacterClipMap");
            long bytes = Capture(guards, clips + 0x10, 4);
            if (bytes < 8 || bytes > 0x10000 || bytes % 8 != 0 || Capture(guards, clips + 0x20, 4) != bytes) return null;
            long values = Pointer(guards, clips + 0x18, allowMissing: true);
            long keys = Pointer(guards, clips + 0x28, allowMissing: true);
            if (values == 0 || keys == 0) return null;
            byte[] names = Read(keys, (int)bytes);
            var found = new HashSet<string>();
            for (int offset = 0; offset < names.Length; offset += 8)
            {
                long key = BitConverter.ToInt64(names, offset);
                if (key == 0) continue;
                string name = Text(key);
                bool playBonusDeath = inBonus && name.StartsWith("Death_", StringComparison.Ordinal) &&
                    !name.StartsWith("Death_Recover", StringComparison.Ordinal);
                bool playVehicleDeath = ridingManagedVehicle && (name.StartsWith("Ride_Jetski_Death_", StringComparison.Ordinal) || name == "Death_Parachute_Start");
                if (!playBonusDeath && !playVehicleDeath) continue;
                if (!found.Add(name) || Capture(guards, keys + offset) != key) return null;
                long clip = Pointer(guards, values + offset, allowMissing: true);
                if (clip == 0) return null;
                Type(clip, "CBehaviorClip");
                Capture(guards, clip);
                if (Capture(guards, clip + 0x10) != key) return null;
                FindDeathClipPlayback(result, clip, name);
            }
            return (result.Timings.Count > 0 || result.HasPlayback) && Matches(playerGuards) && Matches(guards) ? result : null;
        }

        private void AddVehicleDeathTimers(DeathSequenceTimings result, long actor, long component) =>
            AddPlaybackTimers(result, actor, component, 0, false, "InternalStore__timer_id_mqbq83dm", "InternalStore__timer_id_eb4t7h23");

        internal DeathSequenceTimings FindGiantBearDeathTimings()
        {
            const string map = "crash2/l215_unbearable/l215_unbearable";
            long scene = Base + Profile.CurrentLevel[0];
            if (!string.Equals(Text(scene), map, StringComparison.OrdinalIgnoreCase)) return null;

            var result = new DeathSequenceTimings();
            var guards = result.OwnerGuards;
            Capture(guards, scene); Capture(guards, scene + 8); Capture(guards, scene + 16);
            long manager = Pointer(guards, Base + Profile.Restart.StreamingManager, allowMissing: true);
            if (manager == 0 || (Number(manager + 0x28, 4) & 0xFF00FF) != 0) return null;
            foreach (long level in StreamingEntries(manager + 0x10, guards, 32, out _))
            {
                if (level == 0 || TypeName(level) != "CStandardStreamingLevel" ||
                    !string.Equals(Text(Number(level + 0x30)), map, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (long chunk in StreamingEntries(level + 0x18, guards, 128, out _))
                {
                    if (chunk == 0 || Number(chunk + 0x28, 4) != 2) continue;
                    var directories = StreamingEntries(chunk + 0x78, guards, 8192, out long files);
                    for (int i = 0; i < directories.Length; i++)
                    {
                        long file = directories[i];
                        if (file == 0 || Number(file + 0x7C, 4) == 0 || TypeName(file) != "igObjectDirectory") continue;
                        long path = Number(file + 0x20);
                        if (path == 0 || !string.Equals(Text(path), "maps:/" + map + "_enemies.igz", StringComparison.OrdinalIgnoreCase)) continue;
                        if (Capture(guards, chunk + 0x28, 4) != 2 ||
                            Capture(guards, files + i * 8L) != file || Capture(guards, file + 0x20) != path) return null;
                        return BindGiantBearDeathTimings(result, file);
                    }
                }
            }
            return null;
        }

        private DeathSequenceTimings BindGiantBearDeathTimings(DeathSequenceTimings result, long directory)
        {
            const string graph = "Scripts.Graph.Hazard_HavokBased_Chase_Behavior";
            var guards = result.SettingGuards;
            Capture(guards, directory);
            if (Capture(guards, directory + 0x7C, 4) == 0) return null;
            long names = Pointer(guards, directory + 0x38);
            long objects = Pointer(guards, directory + 0x28);
            long[] entries = List(objects, guards, 65536, false);
            if (entries.Length == 0 || Capture(guards, names + 0x10, 4) != entries.Length ||
                Number(names + 0x18, 4) < entries.Length * 16L) return null;
            long array = Number(objects + 0x20);
            byte[] labels = Read(Pointer(guards, names + 0x20), entries.Length * 16);
            var sections = new HashSet<string>(StringComparer.Ordinal)
                { "Section01_Bear", "Section02_Bear", "Section03_Bear", "Section04_Bear" };
            fieldCache.Clear();
            for (int i = 0; i < entries.Length && sections.Count != 0; i++)
            {
                long entity = entries[i], name = BitConverter.ToInt64(labels, i * 16);
                if (entity == 0 || name == 0 || !sections.Remove(Text(name))) continue;
                if (Capture(guards, array + i * 8L) != entity || TypeName(entity) != "CEntity") return null;
                long components = Pointer(guards, entity + 0x18, allowMissing: true);
                if (components == 0) return null;
                foreach (long script in List(components, guards, 128))
                {
                    if (script == 0 || TypeName(script) != graph || Capture(guards, script + 0x18) != entity) continue;
                    long data = Pointer(guards, script + 0x10);
                    if (TypeName(data) != graph + "Data") return null;
                    Capture(guards, data);
                    var fields = Fields(data);
                    if (!fields.TryGetValue("Float_id_uwr4ewve", out int offset)) return null;
                    // A positive delay keeps the Giant Bear's DeathSequenceStarted stop callback active.
                    long address = ScriptFieldStorage(data, fields, guards) + offset;
                    if (BitConverter.ToSingle(Read(address, 4), 0) != 0.5f) return null;
                    result.Timings.Add(new DeathSequenceTiming(address, 0.5f, ShortDeathDuration));
                    break;
                }
            }
            return result.Timings.Count == 4 ? result : null;
        }

        private void AddRideImpactLiftOverride(DeathSequenceTimings result, long rider, string type, string field, float original)
        {
            var guards = result.SettingGuards;
            long data = Capture(guards, rider + 0x10);
            if (data == 0 || TypeName(data) != type + "Data") return;
            Capture(guards, data);
            // Remove the added lift from the fatal impact. The game's collision still determines when the player lands.
            var fields = Fields(data);
            if (!fields.TryGetValue(field, out int offset)) return;
            long address = ScriptFieldStorage(data, fields, guards) + offset;
            float lift = BitConverter.ToSingle(Read(address, 4), 0);
            if (lift == original) result.Timings.Add(new DeathSequenceTiming(address, lift, 0f));
        }

        // The Jet board's timer hands off to the damage manager with the authored playback rate.
        private void AddJetBoardDeathTimer(DeathSequenceTimings result, long rider)
        {
            var fields = Fields(rider);
            if (!fields.TryGetValue("RideEntity_id_3gw4hsto", out int rideOffset)) return;
            var guards = result.OwnerGuards;
            long handle = Capture(guards, ScriptFieldStorage(rider, fields, guards) + rideOffset);
            if (handle == 0) return;
            long jetBoard = Capture(guards, handle + 0x28);
            if (jetBoard == 0) return;
            Type(jetBoard, "CActor");
            long components = Pointer(guards, jetBoard + 0x18, allowMissing: true);
            if (components == 0) return;
            foreach (long component in List(components, guards, 128, false))
            {
                if (component != 0 && TypeName(component) == "Scripts.Graph.Ride_Board_Manager")
                {
                    AddPlaybackTimers(result, jetBoard, component, 0, false, "InternalStore__timer_id_4fuy6yjm");
                    return;
                }
            }
        }

        private void AddPlaybackTimers(DeathSequenceTimings result, long actor, long component, float minimumPlayback,
            bool requiresPlayerDeath, params string[] names)
        {
            if (Number(component + 0x18) != actor) return;
            var guards = result.OwnerGuards;
            Capture(guards, component);
            if (Capture(guards, component + 0x18) != actor) return;
            var fields = Fields(component);
            long storage = ScriptFieldStorage(component, fields, guards);
            foreach (string name in names)
                if (fields.TryGetValue(name, out int offset))
                    result.PlaybackTimers.Add(new DeathSequenceTimer(storage + offset, minimumPlayback, requiresPlayerDeath));
        }

        private void AddDeathMotionFields(DeathSequenceTimings result, long actor, long component, params string[] names)
        {
            var guards = result.OwnerGuards;
            Capture(guards, component);
            if (Capture(guards, component + 0x18) != actor) return;
            var fields = Fields(component);
            long storage = ScriptFieldStorage(component, fields, guards);
            foreach (string name in names)
                if (fields.TryGetValue(name, out int offset)) result.MotionFields.Add(storage + offset);
        }

        internal void ShortenDeathPlayback(DeathSequenceTimings binding)
        {
            if (binding == null || !binding.HasPlayback || !Matches(binding.OwnerGuards)) return;
            foreach (var playback in binding.PlaybackTimers)
            {
                long timer = Number(playback.Field);
                if (!CanShortenPlayback(timer, playback)) continue;
                WhilePaused(() =>
                {
                    if (!Matches(binding.OwnerGuards) || Number(playback.Field) != timer || !CanShortenPlayback(timer, playback)) return;
                    // Let the timer finish on its next game update and run its authored callback.
                    Write(timer + 0x50, EndPlayback);
                });
            }
            foreach (long field in binding.MotionFields)
            {
                long clock = ActiveDeathMotionClock(field, out _);
                if (clock == 0) continue;
                WhilePaused(() =>
                {
                    if (!Matches(binding.OwnerGuards) || ActiveDeathMotionClock(field, out float elapsed) != clock) return;
                    // The next game update applies the final position and calls the original completion handler.
                    Write(clock + 0x48, BitConverter.GetBytes(elapsed));
                });
            }
        }

        private long ActiveDeathMotionClock(long field, out float nearEnd)
        {
            nearEnd = 0;
            long motion = Number(field);
            if (motion == 0 || Number(motion) != Base + Profile.Respawn.VectorNodeVtable) return 0;
            long vector = Number(motion + 0x10);
            if (!IsDeathSlider(vector, "CVectorSlider")) return 0;
            long clock = Number(vector + 0x50);
            if (!IsDeathSlider(clock, "CSlider")) return 0;

            byte[] state = Read(clock + 0x28, 0x24);
            if (BitConverter.ToUInt32(state, 0x14) != 1 || state[0x18] != 0) return 0;
            float duration = BitConverter.ToSingle(state, 0);
            float elapsed = BitConverter.ToSingle(state, 0x20);
            if (!Finite(duration) || !Finite(elapsed) || elapsed < 0) return 0;
            nearEnd = duration - ShortDeathDuration;
            return elapsed < nearEnd ? clock : 0;
        }

        private bool IsDeathSlider(long address, string type)
        {
            int vtable = Profile.Respawn.DynamicObjectVtable;
            return address != 0 && (vtable == 0 || Number(address) == Base + vtable) && TypeName(address) == type;
        }

        private bool ActiveDeathTimer(long timer, out float duration, out float remaining)
        {
            duration = remaining = 0;
            if (timer == 0 || Number(timer) != Base + Profile.Respawn.TimerVtable) return false;
            byte[] state = Read(timer + 0x48, 12);
            if (state[5] != 1) return false;
            remaining = BitConverter.ToSingle(state, 8);
            duration = BitConverter.ToSingle(state, 0);
            return Finite(remaining) && remaining > 0;
        }

        private bool CanShortenPlayback(long timer, DeathSequenceTimer playback)
        {
            if (!ActiveDeathTimer(timer, out float duration, out float remaining) || remaining <= ShortDeathDuration) return false;
            if (playback.RequiresPlayerDeath && !LocalPlayerDied()) return false;
            return playback.MinimumPlayback <= 0 || (Finite(duration) && duration - remaining >= playback.MinimumPlayback);
        }

        // Only observe these signals. The minimum playback times and animation
        // overrides used by Instant Respawn must not affect an automatic restart.
        internal bool SpecialDeathActive(ref DeathSequenceTimings binding, ref long readyActor)
        {
            if (binding == null || !Matches(binding.OwnerGuards))
                binding = FindDeathTimings(null, rideSignalsOnly: true);
            if (binding == null) return false;

            if (!binding.HasRide && readyActor == 0) return false;
            bool queued = (binding.CheckpointRespawnComponent != 0 && Number(binding.CheckpointRespawnComponent + 0x38, 4) != 0) ||
                (binding.VehicleRespawnComponent != 0 && Number(binding.VehicleRespawnComponent + 0x38, 4) != 0);
            // Initial spawn and ordinary dismounts are not deaths. A fatal hit
            // can detach the ride before the player's respawn request is visible.
            if (queued && readyActor == binding.Actor) return Matches(binding.OwnerGuards);
            if (!queued) readyActor = binding.HasRide ? binding.Actor : 0;
            foreach (var playback in binding.PlaybackTimers)
            {
                long timer = Number(playback.Field);
                if (ActiveDeathTimer(timer, out _, out _) && Number(playback.Field) == timer)
                    return Matches(binding.OwnerGuards);
            }
            foreach (long field in binding.MotionFields)
                if (ActiveDeathMotionClock(field, out _) != 0) return Matches(binding.OwnerGuards);
            return false;
        }

        private void FindDeathClipPlayback(DeathSequenceTimings binding, long clip, string name)
        {
            var guards = binding.SettingGuards;
            long parents = Capture(guards, clip + 0x30);
            if (parents == 0 || TypeName(parents) != "CBehaviorStateList") return;
            foreach (long parent in List(parents, guards, 16))
            {
                if (parent == 0 || TypeName(parent) != "CBehaviorState") continue;
                long machine = Capture(guards, parent + 0x18);
                if (machine == 0 || Capture(guards, machine) != Base + Profile.Respawn.StateMachineVtable) continue;
                long stateId = Capture(guards, parent + 0x20, 4);
                long states = Pointer(guards, machine + 0xD0);
                long count = Capture(guards, machine + 0xD8, 4);
                if (count == 0 || count > 512) continue;
                byte[] entries = Read(states, (int)count * 8);
                for (int offset = 0; offset < entries.Length; offset += 8)
                {
                    long state = BitConverter.ToInt64(entries, offset);
                    if (state == 0 || Number(state + 0x68, 4) != stateId) continue;
                    if (Capture(guards, states + offset) != state || Capture(guards, state + 0x68, 4) != stateId) break;
                    long generator = Capture(guards, state + 0x58);
                    for (int depth = 0; depth < 4 && generator != 0 && Capture(guards, generator) == Base + Profile.Respawn.ModifierVtable; depth++)
                        generator = Capture(guards, generator + 0x90);
                    AddDeathGeneratorPlayback(binding, generator, name);
                    break;
                }
            }
        }

        private void AddDeathGeneratorPlayback(DeathSequenceTimings binding, long generator, string name)
        {
            // Looping and user-controlled clips keep their authored playback.
            var guards = binding.SettingGuards;
            if (generator == 0 || Capture(guards, generator) != Base + Profile.Respawn.ClipVtable || Capture(guards, generator + 0xBE, 1) != 0) return;
            long generatorName = Capture(guards, generator + 0x38) & ~1L;
            if (generatorName == 0 || Text(generatorName) != name) return;
            float speed = BitConverter.ToSingle(Read(generator + 0xB0, 4), 0);
            if (speed == 1f) binding.Timings.Add(new DeathSequenceTiming(generator + 0xB0, speed, 32f));
        }
    }
}
