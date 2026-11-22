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
    }

    internal struct DeathSequenceTimer
    {
        internal readonly long Field;
        internal readonly float MinimumPlayback;
        internal readonly long ClipField;
        internal readonly string ExpectedClip;
        internal readonly float ExpectedDuration;
        internal readonly long ForcedHoldField, AttackerField;
        internal readonly long[] ChaseActorFields;

        internal DeathSequenceTimer(long field, float minimumPlayback, long clipField = 0, string expectedClip = null,
            float expectedDuration = 0, long forcedHoldField = 0, long attackerField = 0, long[] chaseActorFields = null)
        {
            Field = field;
            MinimumPlayback = minimumPlayback;
            ClipField = clipField;
            ExpectedClip = expectedClip;
            ExpectedDuration = expectedDuration;
            ForcedHoldField = forcedHoldField;
            AttackerField = attackerField;
            ChaseActorFields = chaseActorFields;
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
        private const string BoulderScript = "Scripts.Graph.Crash_Boulder";
        private const string ChaseHazard = "Scripts.Graph.Hazard_HavokBased_Chase_Behavior";
        private const string UnBearableLevel = "crash2/l215_unbearable/l215_unbearable";
        private const string BoardRider = "Scripts.Graph.Crash_Ride_Board";
        private const string BearRider = "Scripts.Graph.Crash_Ride_Bear";
        private const string HogRider = "Scripts.Graph.Crash_Ride_Hog";
        private const string TigerRider = "Scripts.Graph.Crash_Ride_Tiger";
        private const string HogPitDeath = "Ride_Hog_Pit_Death";
        private const string TigerPitDeath = "Ride_Tiger_Death_Pit";
        private const int VscTimerVtable = 0x17610B8;
        internal const float ShortDeathDuration = 0.001f;
        private const float MaximumSharedFallPlayback = 0.5f;
        private static readonly byte[] EndPlayback = BitConverter.GetBytes(ShortDeathDuration);

        // Each rider script takes the clip length, then subtracts its fade overlap where applicable.
        private static readonly Dictionary<string, Dictionary<string, float>> RideDeathFadeOverlap =
            new Dictionary<string, Dictionary<string, float>>(StringComparer.Ordinal)
        {
            [BearRider] = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["Ride_Bear_Death_Ice"] = 1f,
                ["Ride_Bear_Death_Ice_NoBear"] = 1f,
                ["Ride_Bear_Death_Angel_Bear"] = 1f,
                ["Death_Electrocuted"] = 1f,
                ["Ride_Bear_Death_Nitro"] = 0.85f,
                ["Ride_Bear_Death_Impact"] = 0.85f
            },
            [HogRider] = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["Ride_Hog_Death_End"] = 0f,
                [HogPitDeath] = 0f
            },
            [TigerRider] = new Dictionary<string, float>(StringComparer.Ordinal)
            {
                ["Ride_Tiger_Death_End"] = 1f,
                ["Ride_Tiger_Death_Impact_Wall_End"] = 1f,
                [TigerPitDeath] = 0f
            }
        };

        private static readonly Dictionary<string, string> RideFallTimers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HogPitDeath] = "InternalStore__timer_id_d5tyj1l8",
            [TigerPitDeath] = "InternalStore__timer_id_cgnbbc30"
        };

        private static readonly Dictionary<string, (string Field, float Amount)> RideImpactLift =
            new Dictionary<string, (string Field, float Amount)>(StringComparer.Ordinal)
        {
            [BearRider] = ("Float_id_csv2yiur", 1450f),
            [HogRider] = ("Float_id_ojzxy5a7", 1500f),
            [TigerRider] = ("Float_id_6crjyu4d", 1900f)
        };

        internal DeathAnimationVariable FindDeathAnimationDuration() =>
            FindDeathAnimationVariable("Crash_Death_DurationOverride", "CGameFloatVariable");

        internal DeathAnimationVariable FindBonusRoundActive() =>
            FindDeathAnimationVariable("BonusRoundActive", "CGameBoolVariable");

        private DeathAnimationVariable FindDeathAnimationVariable(string variable, string definitionType)
        {
            var result = new DeathAnimationVariable();
            var guards = result.Guards;
            long root = Pointer(guards, Base + 0x1A69A98, allowMissing: true);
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
        {
            fieldCache.Clear();
            var result = new DeathSequenceTimings();
            var playerGuards = result.OwnerGuards;
            Capture(playerGuards, Base + 0x1A5C6E0);
            Capture(playerGuards, Base + 0x1A5C6E8);
            Capture(playerGuards, Base + 0x1A5C6F0);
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
            long actorComponents = Pointer(playerGuards, actor + 0x18, allowMissing: true);
            if (actorComponents == 0) return null;
            bool ridingManagedVehicle = false;
            long vehicleHandle = Capture(playerGuards, player + 0x18);
            if (vehicleHandle != 0)
            {
                long vehicle = Capture(playerGuards, vehicleHandle + 0x28);
                if (vehicle != 0 && vehicle != actor)
                {
                    Type(vehicle, "CActor");
                    long vehicleComponents = Pointer(playerGuards, vehicle + 0x18, allowMissing: true);
                    if (vehicleComponents == 0) return null;
                    foreach (long component in List(vehicleComponents, playerGuards, 128, false))
                    {
                        if (component != 0 && TypeName(component) == VehicleDamageManager)
                        {
                            AddVehicleDeathTimers(result, vehicle, component);
                            ridingManagedVehicle = true;
                        }
                    }
                }
            }
            var components = List(actorComponents, playerGuards, 128, false);
            long behavior = 0, damageManager = 0;
            bool hasBoulderScript = false;
            var rideClips = new Dictionary<string, (float FadeOverlap, long Rider)>(StringComparer.Ordinal);
            foreach (long component in components)
            {
                if (component == 0) continue;
                string type = TypeName(component);
                if (type == "CBehaviorComponent") behavior = component;
                if (type == DamageManager) damageManager = component;
                if (type == BoulderScript) hasBoulderScript = true;
                if (type == BoardRider) AddBoardDeathTimer(result, component);
                if (type == VehicleDamageManager)
                {
                    AddVehicleDeathTimers(result, actor, component);
                    ridingManagedVehicle = true;
                }
                if (type == BearRider)
                    AddPlaybackTimers(result, actor, component, 0, "InternalStore__timer_id_x3bexpi9");
                // This hold starts after the wall-death graph has obtained the ground-query result.
                if (type == TigerRider)
                    AddPlaybackTimers(result, actor, component, 0, "InternalStore__timer_id_tfzog0jh");
                if (RideImpactLift.TryGetValue(type, out var lift))
                    AddRideImpactLiftOverride(result, component, type, lift.Field, lift.Amount);
                if (RideDeathFadeOverlap.TryGetValue(type, out var clipsForRide))
                    foreach (var clip in clipsForRide) rideClips[clip.Key] = (clip.Value, component);
            }
            if (!inBonus && hasBoulderScript && damageManager != 0)
                AddChaseDeathTimers(result, actor, damageManager);
            if ((rideClips.Count == 0 && !inBonus && !ridingManagedVehicle) || behavior == 0)
                return result.PlaybackTimers.Count > 0 && Matches(playerGuards) ? result : null;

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
                bool timeRideDeath = rideClips.TryGetValue(name, out var rideClip);
                bool playBonusDeath = inBonus && name.StartsWith("Death_", StringComparison.Ordinal) &&
                    !name.StartsWith("Death_Recover", StringComparison.Ordinal);
                bool playVehicleDeath = ridingManagedVehicle && (name.StartsWith("Ride_Jetski_Death_", StringComparison.Ordinal) || name == "Death_Parachute_Start");
                bool shortenPlayback = playBonusDeath || playVehicleDeath;
                if (!timeRideDeath && !shortenPlayback) continue;
                if (!found.Add(name) || Capture(guards, keys + offset) != key) return null;
                long clip = Pointer(guards, values + offset, allowMissing: true);
                if (clip == 0) return null;
                Type(clip, "CBehaviorClip");
                Capture(guards, clip);
                if (Capture(guards, clip + 0x10) != key) return null;
                if (timeRideDeath)
                {
                    float original = BitConverter.ToSingle(Read(clip + 0x18, 4), 0);
                    float shortened = rideClip.FadeOverlap + ShortDeathDuration;
                    if (Finite(original) && original > shortened)
                    {
                        result.Timings.Add(new DeathSequenceTiming(clip + 0x18, original, shortened));
                        // Let both actors fall together before the pit callback stops the mount's motion.
                        if (RideFallTimers.TryGetValue(name, out string fallTimer))
                            AddPlaybackTimers(result, actor, rideClip.Rider, Math.Min(original, MaximumSharedFallPlayback), fallTimer);
                    }
                }
                if (shortenPlayback) FindDeathClipPlayback(result, clip, name);
            }
            return (result.Timings.Count > 0 || result.PlaybackTimers.Count > 0) && Matches(playerGuards) && Matches(guards) ? result : null;
        }

        private void AddVehicleDeathTimers(DeathSequenceTimings result, long actor, long component) =>
            AddPlaybackTimers(result, actor, component, 0, "InternalStore__timer_id_mqbq83dm", "InternalStore__timer_id_eb4t7h23");

        private void AddChaseDeathTimers(DeathSequenceTimings result, long actor, long component)
        {
            var fields = Fields(component);
            if (!fields.TryGetValue("InternalStore__timer_id_93wtj7b0", out int timerOffset) ||
                !fields.TryGetValue("deathClip", out int clipOffset)) return;
            var guards = result.OwnerGuards;
            Capture(guards, component);
            if (Capture(guards, component + 0x18) != actor) return;

            // Boulder deaths set a five-second hold. Leaving the death state runs the boulder's effect cleanup.
            long timer = component + timerOffset, clip = component + clipOffset;
            result.PlaybackTimers.Add(new DeathSequenceTimer(timer, 0, clip, "Death_Boulder", 5f));

            if (Text(Base + 0x1A5C6E0) != UnBearableLevel ||
                !fields.TryGetValue("Attacker", out int attackerOffset) ||
                !fields.TryGetValue("Bool_id_zniylig1", out int forcedHoldOffset)) return;
            long[] chaseActors = FindPapaBearActorFields(guards);
            // The bear plays an angel animation while the damage manager retains its default clip name.
            // The manager marks the forced hold until its timer callback finishes.
            if (chaseActors.Length > 0)
                result.PlaybackTimers.Add(new DeathSequenceTimer(timer, 0, expectedDuration: 2f, forcedHoldField: component + forcedHoldOffset,
                    attackerField: component + attackerOffset, chaseActorFields: chaseActors));
        }

        private long[] FindPapaBearActorFields(List<RuntimeGuard> guards)
        {
            long manager = Number(Base + 0x1A74BF8);
            if (manager == 0) return Array.Empty<long>();
            Type(manager, "CEntityManager");
            long callbacks = Number(manager + 0x18);
            if (callbacks == 0) return Array.Empty<long>();
            Type(callbacks, "CEntityFrameCallbackList");

            var owners = new HashSet<long>();
            var lookup = new List<RuntimeGuard>();
            var actors = new List<long>();
            foreach (long callback in List(callbacks, lookup, 8192, false))
            {
                if (callback == 0) continue;
                long owner = Number(callback + 0x18);
                if (owner == 0 || !owners.Add(owner)) continue;
                string type = TypeName(owner);
                if (type != "CActor" && type != "CEntity" && type != "CGameEntity") continue;
                long components = Number(owner + 0x18);
                if (components == 0) continue;
                lookup.Clear();
                foreach (long hazard in List(components, lookup, 128, false))
                {
                    if (hazard == 0 || TypeName(hazard) != ChaseHazard || Number(hazard + 0x18) != owner ||
                        !Fields(hazard).TryGetValue("SpawnedEntity_id_8b08046u", out int offset)) continue;
                    Capture(guards, hazard);
                    if (Capture(guards, hazard + 0x18) != owner) return Array.Empty<long>();
                    // Check the live handle when damage arrives, since the chase script spawns a new actor on each attempt.
                    actors.Add(hazard + offset);
                }
            }
            return actors.ToArray();
        }

        private void AddRideImpactLiftOverride(DeathSequenceTimings result, long rider, string type, string field, float original)
        {
            var guards = result.SettingGuards;
            long data = Capture(guards, rider + 0x10);
            if (data == 0 || TypeName(data) != type + "Data") return;
            Capture(guards, data);
            // Remove the added lift from the fatal impact. The game's collision still determines when the player lands.
            if (!Fields(data).TryGetValue(field, out int offset)) return;
            float lift = BitConverter.ToSingle(Read(data + offset, 4), 0);
            if (lift == original) result.Timings.Add(new DeathSequenceTiming(data + offset, lift, 0f));
        }

        // The board's own timer hands off to the damage manager. Keep the authored playback rate.
        private void AddBoardDeathTimer(DeathSequenceTimings result, long rider)
        {
            if (!Fields(rider).TryGetValue("RideEntity_id_3gw4hsto", out int rideOffset)) return;
            var guards = result.OwnerGuards;
            long handle = Capture(guards, rider + rideOffset);
            if (handle == 0) return;
            long board = Capture(guards, handle + 0x28);
            if (board == 0) return;
            Type(board, "CActor");
            long components = Pointer(guards, board + 0x18, allowMissing: true);
            if (components == 0) return;
            foreach (long component in List(components, guards, 128, false))
            {
                if (component != 0 && TypeName(component) == "Scripts.Graph.Ride_Board_Manager")
                {
                    AddPlaybackTimers(result, board, component, 0, "InternalStore__timer_id_4fuy6yjm");
                    return;
                }
            }
        }

        private void AddPlaybackTimers(DeathSequenceTimings result, long actor, long component, float minimumPlayback, params string[] names)
        {
            if (Number(component + 0x18) != actor) return;
            var guards = result.OwnerGuards;
            Capture(guards, component);
            if (Capture(guards, component + 0x18) != actor) return;
            var fields = Fields(component);
            foreach (string name in names)
                if (fields.TryGetValue(name, out int offset)) result.PlaybackTimers.Add(new DeathSequenceTimer(component + offset, minimumPlayback));
        }

        internal void ShortenDeathPlayback(DeathSequenceTimings binding)
        {
            if (binding == null || binding.PlaybackTimers.Count == 0 || !Matches(binding.OwnerGuards)) return;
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
        }

        private bool CanShortenPlayback(long timer, DeathSequenceTimer playback)
        {
            if (timer == 0 || Number(timer) != Base + VscTimerVtable) return false;
            byte[] state = Read(timer + 0x48, 12);
            if (state[5] != 1) return false;
            float remaining = BitConverter.ToSingle(state, 8);
            if (!Finite(remaining) || remaining <= ShortDeathDuration) return false;
            float duration = BitConverter.ToSingle(state, 0);
            if (playback.ExpectedDuration > 0 && (duration != playback.ExpectedDuration || !LocalPlayerDied())) return false;
            if (playback.ClipField != 0)
            {
                long clip = Number(playback.ClipField);
                if (clip == 0 || Text(clip) != playback.ExpectedClip) return false;
            }
            if (playback.ForcedHoldField != 0 && Number(playback.ForcedHoldField, 1) != 1) return false;
            if (playback.AttackerField != 0 && !IsChaseAttacker(playback)) return false;
            return playback.MinimumPlayback <= 0 || (Finite(duration) && duration - remaining >= playback.MinimumPlayback);
        }

        private bool IsChaseAttacker(DeathSequenceTimer playback)
        {
            long attacker = Number(playback.AttackerField);
            if (attacker == 0) return false;
            long actor = Number(attacker + 0x28);
            foreach (long field in playback.ChaseActorFields)
            {
                long chaser = Number(field);
                if (chaser != 0 && (chaser == attacker || (actor != 0 && Number(chaser + 0x28) == actor))) return true;
            }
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
                if (machine == 0 || Capture(guards, machine) != Base + 0x181ABD8) continue;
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
                    for (int depth = 0; depth < 4 && generator != 0 && Capture(guards, generator) == Base + 0x181E498; depth++)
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
            if (generator == 0 || Capture(guards, generator) != Base + 0x181B348 || Capture(guards, generator + 0xBE, 1) != 0) return;
            long generatorName = Capture(guards, generator + 0x38) & ~1L;
            if (generatorName == 0 || Text(generatorName) != name) return;
            float speed = BitConverter.ToSingle(Read(generator + 0xB0, 4), 0);
            if (speed == 1f) binding.Timings.Add(new DeathSequenceTiming(generator + 0xB0, speed, 32f));
        }
    }
}
