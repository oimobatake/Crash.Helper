using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;

namespace Crash.Helper.Memory.Runtime
{
    internal sealed partial class RuntimeMemory
    {
        private readonly Dictionary<long, Dictionary<string, int>> fieldCache = new Dictionary<long, Dictionary<string, int>>();
        private PlayerBinding cachedPlayer;
        internal string PlayerUnavailableReason { get; private set; }

        private Dictionary<string, int> Fields(long address)
        {
            long meta = Meta(address); Dictionary<string, int> result;
            if (fieldCache.TryGetValue(meta, out result)) return result;
            int count = checked((int)Number(meta + 0x18, 4));
            if (count < 0 || count > 1024) throw new InvalidOperationException("Invalid engine field list.");
            long array = Number(meta + 0x28); result = new Dictionary<string, int>();
            for (int i = 0; i < count; i++)
            { long field = Number(array + i * 8); result[Text(Number(field + 0x30))] = checked((int)Number(field + 0x18, 4)); }
            fieldCache[meta] = result; return result;
        }

        private long ScriptFieldStorage(long address, Dictionary<string, int> fields, List<RuntimeGuard> guards)
        {
            // Xbox metadata describes authored fields relative to the dynamic field buffer.
            if (!Profile.RelativeScriptFields) return address;
            if (!fields.TryGetValue("_dynamicFieldMemory", out int offset))
                throw new InvalidOperationException("The script field storage is unavailable.");
            return Pointer(guards, address + offset);
        }
        internal long LocalPlayer(List<RuntimeGuard> guards, bool allowMissing = false)
        {
            long manager = Pointer(guards, Base + Profile.PlayerManager, allowMissing);
            if (manager == 0) return 0;
            Type(manager, "CPlayerManager");
            long list = Pointer(guards, manager + 0x10, allowMissing);
            if (list == 0) return 0;
            Type(list, "CPlayerList");
            long selected = 0;
            foreach (long player in List(list, guards, 16))
            {
                if (player == 0) continue; Type(player, "CPlayer");
                if (Number(player + 0x94, 4) != 0) continue;
                if (selected != 0) throw new InvalidOperationException("The local player is ambiguous.");
                Capture(guards, player + 0x94, 4); selected = player;
            }
            if (selected == 0 && !allowMissing) throw new InvalidOperationException("The local player is unavailable.");
            return selected;
        }
        private long Actor(long actor, List<RuntimeGuard> guards)
        {
            Type(actor, "CActor"); Capture(guards, actor); long id = Capture(guards, actor + 0x88, 4);
            if (Capture(guards, actor + 0x38, 4, 0x105) != 0x105) throw new InvalidOperationException("The player actor is not spawned.");
            if (Number(Number(actor) + Profile.ActorTeleportSlot) != Base + Profile.ActorTeleport) throw new InvalidOperationException("The actor teleport method does not match.");
            return id;
        }
        internal void ResetPlayerCache()
        {
            cachedPlayer = null;
            fieldCache.Clear();
        }

        internal PlayerBinding Player()
        {
            PlayerUnavailableReason = null;
            try
            {
                if (cachedPlayer != null && Matches(cachedPlayer.Guards)) return cachedPlayer;
                cachedPlayer = null; fieldCache.Clear();
                var binding = new PlayerBinding(); var guards = binding.Guards;
                binding.SceneFirst = Capture(guards, Base + Profile.CurrentLevel[0]); binding.SceneSecond = Capture(guards, Base + Profile.CurrentLevel[0] + 8);
                binding.Player = LocalPlayer(guards);
                long handle = Pointer(guards, binding.Player + 0x10);
                binding.Actor = Pointer(guards, handle + 0x28); binding.ActorId = Actor(binding.Actor, guards);
                binding.Parent = Capture(guards, binding.Actor + 0x10);
                binding.Driver = binding.Actor;
                long components = Pointer(guards, binding.Actor + 0x18);
                var componentList = List(components, guards, 128);
                if (RespawnInProgress(componentList, guards)) { PlayerUnavailableReason = "The player is respawning."; return null; }
                long physics = componentList.FirstOrDefault(component => component != 0 && TypeName(component) == "CBehaviorPhysicsGenericShapeComponent");
                binding.PhysicsActive = physics == 0 || Capture(guards, physics + 0x20, 4, 0x59) == 0x41;
                long vehicle = Capture(guards, binding.Player + 0x18);
                if (vehicle != 0)
                {
                    long driver = Capture(guards, vehicle + 0x28);
                    if (driver != 0 && Capture(guards, driver + 0x38, 4, 0x105) == 0x105) binding.Driver = driver;
                }
                if (binding.Driver == binding.Actor && !binding.PhysicsActive)
                {
                    foreach (long component in componentList)
                    {
                        if (component == 0 || TypeName(component) != "CVehicleRiderComponent") continue;
                        if (Capture(guards, component + 0x20, 4, 0x59) != 0x41 || Capture(guards, component + 0x64, 1) == 0) continue;
                        long riderHandle = Capture(guards, component + 0x30);
                        if (riderHandle == 0) continue;
                        long driver = Capture(guards, riderHandle + 0x28);
                        if (driver != 0 && Capture(guards, driver + 0x38, 4, 0x105) == 0x105) binding.Driver = driver;
                    }
                }
                if (binding.Driver == binding.Actor && !binding.PhysicsActive)
                {
                    foreach (long component in componentList)
                    {
                        if (component == 0) continue;
                        string name = TypeName(component);
                        if (!name.StartsWith("Scripts.Graph.", StringComparison.Ordinal) || name.IndexOf("_Ride_", StringComparison.Ordinal) < 0) continue;
                        var fields = Fields(component);
                        var ride = fields.FirstOrDefault(f => f.Key.StartsWith("RideEntity", StringComparison.Ordinal) || (f.Key.StartsWith("Ride", StringComparison.Ordinal) && f.Key.EndsWith("Entity", StringComparison.Ordinal)));
                        if (ride.Key == null) continue;
                        long storage = ScriptFieldStorage(component, fields, guards);
                        bool updating = false;
                        foreach (var updater in fields.Where(f => f.Key.IndexOf("updateNodeUpdater", StringComparison.Ordinal) >= 0))
                        {
                            long update = Capture(guards, storage + updater.Value);
                            if (update == 0) continue;
                            Type(update, "CUpdateNodeUpdater");
                            if (Capture(guards, update + 0x20) != 0) updating = true;
                        }
                        if (!updating) continue;
                        long rideHandle = Capture(guards, storage + ride.Value);
                        if (rideHandle == 0) continue;
                        long driver = Capture(guards, rideHandle + 0x28);
                        // A ride script can keep its updater and an empty weak handle after dismount.
                        if (driver == 0) continue;
                        if (Capture(guards, driver + 0x38, 4, 0x105) != 0x105) continue;
                        if (binding.Driver != binding.Actor && binding.Driver != driver) throw new InvalidOperationException("The controlled actor is ambiguous.");
                        binding.Driver = driver;
                    }
                }
                binding.DriverId = binding.Driver == binding.Actor ? binding.ActorId : Actor(binding.Driver, guards);
                binding.DriverParent = binding.Driver == binding.Actor ? binding.Parent : Capture(guards, binding.Driver + 0x10);
                binding.Writable = binding.PhysicsActive || binding.Driver != binding.Actor;
                if (physics != 0 && binding.PhysicsActive && binding.Parent == 0)
                    binding.PhysicsMotion = FindPhysicsMotion(physics, binding.Actor, guards);
                if (binding.Driver != binding.Actor)
                {
                    var driverComponents = List(Pointer(guards, binding.Driver + 0x18), guards, 128, false);
                    if (RespawnInProgress(driverComponents, guards)) { PlayerUnavailableReason = "The controlled vehicle is respawning."; return null; }
                    if (binding.DriverParent == 0)
                    {
                        foreach (long component in driverComponents)
                        {
                            if (component == 0 || TypeName(component) != "CBehaviorPhysicsGenericShapeComponent") continue;
                            if (Capture(guards, component + 0x20, 4, 0x59) != 0x41) continue;
                            binding.DriverPhysicsMotion = FindPhysicsMotion(component, binding.Driver, guards);
                            if (binding.DriverPhysicsMotion != 0) break;
                        }
                    }
                }
                if (CapturePlayerDeathFlag(guards) != 0) { PlayerUnavailableReason = "The player is dead."; return null; }
                if (!Matches(guards)) { PlayerUnavailableReason = "The player changed during discovery."; return null; }
                cachedPlayer = binding; return binding;
            }
            catch (Win32Exception ex) { PlayerUnavailableReason = ex.Message; return null; }
            catch (InvalidOperationException ex) { PlayerUnavailableReason = ex.Message; return null; }
            catch (OverflowException ex) { PlayerUnavailableReason = ex.Message; return null; }
        }
        private bool RespawnInProgress(IEnumerable<long> components, List<RuntimeGuard> guards)
        {
            // Vehicle deaths can queue a respawn without setting the walking player's death flag.
            foreach (long component in components)
                if (component != 0 && TypeName(component) == "CPlayerRespawnComponent" &&
                    Capture(guards, component + 0x38, 4) != 0) return true;
            return false;
        }

        private long FindPhysicsMotion(long physics, long actor, List<RuntimeGuard> guards)
        {
            try
            {
                var bodyGuards = new List<RuntimeGuard>();
                Capture(bodyGuards, physics);
                if (Capture(bodyGuards, physics + 0x18) != actor) return 0;
                long bodyId = Capture(bodyGuards, physics + 0x50, 4);
                long world = Pointer(bodyGuards, Base + Profile.Position[0][0]);
                if (Capture(bodyGuards, physics + 0x58) != world) return 0;
                long bodies = Pointer(bodyGuards, world + 0x20);
                long bodyCapacity = Capture(bodyGuards, world + 0x28, 4);
                if (bodyId == 0 || bodyId >= bodyCapacity || (bodies & 15) != 0) return 0;
                // The shape's body ID and its solver motion ID can differ, especially for vehicles.
                long body = bodies + 144 * bodyId;
                if (Capture(bodyGuards, body + 0x60, 4) != bodyId || (Capture(bodyGuards, body + 0x88) & ~1L) != actor) return 0;
                long motionId = Capture(bodyGuards, body + 0x68, 4);
                long table = Pointer(bodyGuards, world + 0x18);
                long motions = Pointer(bodyGuards, table + 8);
                long motionCapacity = Capture(bodyGuards, table + 0x10, 4);
                if (motionId == 0 || motionId >= motionCapacity || (motions & 15) != 0) return 0;
                long motion = motions + 128 * motionId;
                if (Capture(bodyGuards, motion + 0x28, 4) != bodyId || !Vector(motion).All(Finite) || !Matches(bodyGuards)) return 0;
                guards.AddRange(bodyGuards);
                return motion;
            }
            catch (Win32Exception) { return 0; }
            catch (InvalidOperationException) { return 0; }
        }
        internal float[] UnattachedPosition(PlayerBinding binding, bool justValidated = false)
        {
            try
            {
                if (binding == null || (!justValidated && !Matches(binding.Guards)) || binding.Parent != 0) return null;
                var data = Read(binding.Actor + 0x20, 12);
                var result = new[] { BitConverter.ToSingle(data, 0), BitConverter.ToSingle(data, 4), BitConverter.ToSingle(data, 8) };
                return Finite(result[0]) && Finite(result[1]) && Finite(result[2]) && Matches(binding.Guards) ? result : null;
            }
            catch (Win32Exception) { return null; }
        }
        internal PlayerBinding PositionSubject()
        {
            try
            {
                var subject = new PlayerBinding(); var guards = subject.Guards;
                subject.SceneFirst = Capture(guards, Base + Profile.CurrentLevel[0]); subject.SceneSecond = Capture(guards, Base + Profile.CurrentLevel[0] + 8);
                subject.Actor = CameraSubject(guards); if (subject.Actor == 0) return null;
                subject.ActorId = Number(subject.Actor + 0x88, 4); subject.Parent = Capture(guards, subject.Actor + 0x10);
                subject.Driver = subject.Actor; subject.DriverId = subject.ActorId;
                return Matches(guards) ? subject : null;
            }
            catch (Win32Exception) { return null; }
            catch (InvalidOperationException) { return null; }
        }
        internal long CameraSubject(List<RuntimeGuard> guards)
        {
            try
            {
                long player = LocalPlayer(guards), handle = Pointer(guards, player + 0x10), actor = Pointer(guards, handle + 0x28);
                Type(actor, "CActor"); Capture(guards, actor); Capture(guards, actor + 0x88, 4);
                if (Capture(guards, actor + 0x38, 4, 0x105) != 0x105) return 0;
                return CapturePlayerDeathFlag(guards) == 0 ? actor : 0;
            }
            catch (Win32Exception) { return 0; }
            catch (InvalidOperationException) { return 0; }
        }

        private long CapturePlayerDeathFlag(List<RuntimeGuard> guards, bool allowMissing = false)
        {
            int[] offsets = Profile.DeathFlag;
            long address = Base;
            for (int i = 0; i < offsets.Length - 1; i++)
            {
                address = Pointer(guards, address + offsets[i], allowMissing);
                if (address == 0) return 0;
            }
            return Capture(guards, address + offsets[offsets.Length - 1], 1);
        }
    }
}
