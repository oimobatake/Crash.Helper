using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Camera
{
    // Every frame claims one immutable command slot. The host never edits an in-flight pose.
    internal sealed class CameraFramePatch : IDisposable
    {
        private readonly RuntimeMemory memory;
        private readonly long hook;
        private readonly CameraFrameProfile frame;
        private long cave, header, model, actor, epoch, returnRequest;
        private int groups;
        private bool installed, followSuspended, orbit, returnPending, deathHold, holding;
        private float scale = 1;
        private const float DefaultPlayerCameraHeight = 45f;
        private float[] desired, orbitPlayer, lastPose, heldPose;
        private long sceneFirst, sceneSecond;
        private CameraFollow.RespawnView lastFollowView, respawnView;
        private long orbitHeightEpoch = -1;
        private float orbitHeight;
        private float[] followOffset;
        private float followDeadzone, followSpeed;
        private long followGeneration;
        private long returnBox, returnCamera, returnDeadline;
        private bool returnThroughBox;
        private long monitoredCamera, nextRailCheck, returnFromCamera;
        private List<RuntimeGuard> returnGuards;
        private byte[] jump;
        private readonly byte[] framePacket = new byte[4096];
        private List<RuntimeGuard> binding;
        internal CameraFramePatch(RuntimeMemory memory)
        {
            this.memory = memory;
            frame = memory.Profile.Camera.Frame;
            hook = memory.Base + frame.Hook;
        }

        internal void Enable(bool xyz, bool rotation)
        {
            int next = (xyz ? 1 : 0) | (rotation ? 2 : 0);
            lastFollowView = respawnView = null;
            var current = ReadValues();
            if (groups == next) return;
            bool released = (groups & ~next) != 0;
            if ((next & ~groups) != 0)
            {
                returnPending = false;
                monitoredCamera = 0;
            }
            groups = next; orbit = false;
            if (next == 0)
            {
                desired = lastPose = heldPose = null;
                holding = false;
            }
            else if (desired != null && current != null) desired = current;
            if (next != 0) EnsureInstalled();
            if (installed) Publish(released && actor != 0 && !LoadingMemory.Read(memory.Process, memory.Profile.Loading, memory.Base));
            RestoreWhenIdle();
        }
        internal void ReturnToPlayer()
        {
            if (groups != 0 || ReadValues() == null || actor == 0) return;
            EnsureInstalled();
            Publish(true);
        }
        private void EnsureInstalled()
        {
            if (installed) return;
            memory.Require(hook, frame.Original);
            memory.Require(memory.Base + frame.Commit, new byte[] { 0x48, 0x89, 0x5C, 0x24 });
            memory.Require(memory.Base + frame.ActivateBox, new byte[] { 0x40, 0x53, 0x56, 0x57, 0x48, 0x83, 0xEC, 0x20 });
            memory.Require(memory.Base + frame.Reset, frame.ResetEntry);
            if (cave == 0)
            {
                cave = memory.Allocate(hook, 20480); header = cave + 4096; jump = RuntimeCode.Jump(hook, cave, frame.Original.Length);
                memory.Write(cave, CameraFrameCode.Build(cave, header, memory.Base, memory.Profile)); memory.Protect(cave);
            }
            memory.WhilePaused(() =>
            {
                memory.Require(hook, frame.Original);
                ProcessNative.RelocateThreads(memory.Process, rip =>
                {
                    if (rip == hook + frame.ModelArgument.Length) return cave + 0xF00;
                    if (rip > hook && rip < hook + frame.Original.Length) throw new InvalidOperationException("Unexpected camera commit instruction boundary.");
                    return rip;
                });
                installed = true;
                try { memory.WriteCode(hook, jump); }
                catch { memory.WriteCode(hook, frame.Original); installed = false; throw; }
            });
            Publish(false);
        }
        internal void SetFollowAvailable(bool available)
        {
            if (followSuspended == !available) return;
            followSuspended = !available;
            ReadValues();
        }
        internal void SetDeathHold(bool value, bool following)
        {
            if (!following) lastFollowView = respawnView = null;
            else if (value && !deathHold && respawnView == null) respawnView = lastFollowView;
            deathHold = value;
        }

        internal void RememberFollow(CameraFollow follow, float[] pose, float[] player)
        {
            var view = follow.CaptureRespawnView(pose, player, (groups & 2) != 0);
            if (view != null) lastFollowView = view;
        }

        internal bool ResumeFollowIfPending(CameraFollow follow, float[] player)
        {
            if (respawnView == null) return false;
            ReadValues(follow, player);
            return true;
        }

        internal void SetOrbit(bool enabled, float[] player, float followScale)
        {
            orbit = enabled && player != null && player.All(RuntimeMemory.Finite) && followScale > 0 && RuntimeMemory.Finite(followScale);
            orbitPlayer = orbit ? (float[])player.Clone() : null; scale = followScale;
        }
        internal float[] OrbitCenter(float[] player)
        {
            if (orbitHeightEpoch != epoch)
            {
                orbitHeight = memory.PlayerCameraHeight(model - 0x80, actor) ?? DefaultPlayerCameraHeight;
                orbitHeightEpoch = epoch;
            }
            return new[] { player[0], player[1], player[2] + orbitHeight };
        }

        internal void SetNativeFollow(CameraFollow follow)
        {
            followOffset = follow?.FollowOffset;
            if (follow == null) return;
            followDeadzone = follow.Deadzone; followSpeed = follow.Speed; followGeneration = follow.Generation;
        }
        internal float[] ReadValues() => ReadValues(null, null);

        private float[] ReadValues(CameraFollow resumedFollow, float[] player)
        {
            try
            {
                var cameraGuards = new List<RuntimeGuard>(); long address = memory.Camera(cameraGuards);
                if (address == 0 || (cameraGuards[0].Value & 0xff) == 0) { Invalidate(); return null; }
                var values = Pose(memory.Read(address, 24));
                if (!values.All(RuntimeMemory.Finite)) { Invalidate(); return null; }
                var guards = new List<RuntimeGuard>(cameraGuards);
                long subject = memory.CameraSubject(guards);
                bool sameScene = cameraGuards[0].Value == sceneFirst && cameraGuards[1].Value == sceneSecond;
                if (!sameScene)
                {
                    sceneFirst = cameraGuards[0].Value; sceneSecond = cameraGuards[1].Value;
                    lastPose = heldPose = null;
                    lastFollowView = respawnView = null;
                }
                if (subject == 0 && respawnView == null) respawnView = lastFollowView;
                bool resuming = respawnView != null && !deathHold && !followSuspended && subject != 0 &&
                    resumedFollow != null && player != null && player.All(RuntimeMemory.Finite);
                bool hold = groups != 0 && (deathHold || (respawnView != null && !resuming) ||
                    (lastPose != null && (subject == 0 || followSuspended)));
                if (hold)
                {
                    // An absolute pose does not depend on an actor that can despawn or lose its camera target.
                    guards = cameraGuards;
                    subject = 0;
                }
                if (!memory.Matches(guards)) return null;
                bool holdChanged = holding != hold;
                bool rebound = model != address || actor != subject || !SameGuards(binding, guards);
                if (hold && heldPose == null) heldPose = (sameScene ? FramePose(96) ?? lastPose : null) ?? (float[])values.Clone();
                if (holdChanged)
                {
                    holding = hold;
                    desired = hold ? null : heldPose;
                    if (!hold && !resuming) heldPose = null;
                    orbit = false;
                    followOffset = null;
                    returnPending = false;
                }
                if (rebound)
                {
                    model = address; actor = subject; binding = guards; orbit = false; epoch++;
                    if (!holdChanged) desired = null;
                    returnPending = false;
                    monitoredCamera = 0;
                }
                if (resuming)
                {
                    var view = respawnView;
                    var restored = resumedFollow.RestoreRespawnView(view, values, view.IsOrbit ? OrbitCenter(player) : player);
                    if (restored != null)
                    {
                        desired = restored;
                        SetOrbit(view.IsOrbit, player, resumedFollow.Scale);
                        SetNativeFollow(view.IsOrbit ? null : resumedFollow);
                    }
                    // Publish the restored pose with the new actor in the same packet.
                    if (installed && !Publish(false)) return null;
                    respawnView = null;
                    heldPose = null;
                }
                else if (installed && (rebound || holdChanged)) Publish(false);
                if (holding) return (float[])heldPose.Clone();
                if (returnPending)
                {
                    if (memory.Number(header + CameraFrameCode.ReturnAcknowledgement) == returnRequest)
                    {
                        returnPending = false;
                        monitoredCamera = returnCamera;
                        nextRailCheck = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 4;
                    }
                    else if (ReturnExpired()) returnPending = false;
                    if (returnPending || groups != 0) Publish(false);
                }
                if (groups == 0 && !returnPending && actor != 0) CheckCameraRail();
                RestoreWhenIdle();
                if (actor == 0 || followSuspended) return values;
                if (desired == null && groups != 0)
                {
                    desired = AutomaticPose();
                    if (desired == null && LoadingMemory.Read(memory.Process, memory.Profile.Camera.PauseMenu, memory.Base)) desired = (float[])values.Clone();
                    if (desired != null && installed) Publish(false);
                }
                if (desired != null)
                    for (int i = 0; i < 5; i++) if ((groups & (i < 3 ? 1 : 2)) != 0) values[i] = desired[i];
                if (groups != 0)
                {
                    var applied = FramePose(96);
                    if (followOffset != null && applied != null)
                        for (int i = 0; i < 3; i++) values[i] = applied[i];
                    lastPose = applied ?? (float[])values.Clone();
                }
                return values;
            }
            catch (Win32Exception) { Invalidate(); return null; }
            catch (InvalidOperationException) { Invalidate(); return null; }
            catch (OverflowException) { Invalidate(); return null; }
        }
        private float[] AutomaticPose() => FramePose(64);
        private float[] FramePose(int offset)
        {
            if (!installed) return null;
            long sequence = memory.Number(header + 16, 4);
            if (sequence == 0 || (sequence & 1) != 0 || memory.Number(header + 24) != epoch) return null;
            var result = Pose(memory.Read(header + offset, 24));
            return result.All(RuntimeMemory.Finite) && sequence == memory.Number(header + 16, 4) ? result : null;
        }
        private static float[] Pose(byte[] bytes) => new[] { BitConverter.ToSingle(bytes, 0), BitConverter.ToSingle(bytes, 4), BitConverter.ToSingle(bytes, 8), BitConverter.ToSingle(bytes, 20), BitConverter.ToSingle(bytes, 16) };
        private static bool SameGuards(List<RuntimeGuard> first, List<RuntimeGuard> second) => first != null && first.Count == second.Count && first.Zip(second, (a, b) => a.Address == b.Address && a.Value == b.Value && a.Size == b.Size && a.Mask == b.Mask).All(value => value);
        private void Invalidate()
        {
            model = actor = 0; binding = null; desired = null; orbit = false; epoch++;
            returnPending = false;
            monitoredCamera = 0;
            if (installed && !memory.Process.HasExited) memory.Write(header, new byte[8]);
            RestoreWhenIdle();
        }
        private bool ReturnExpired()
        {
            if (LoadingMemory.Read(memory.Process, memory.Profile.Camera.PauseMenu, memory.Base))
            {
                returnDeadline = 0;
                return false;
            }
            long now = Stopwatch.GetTimestamp();
            if (returnDeadline == 0) returnDeadline = now + Stopwatch.Frequency;
            return now >= returnDeadline;
        }
        private void RestoreWhenIdle()
        {
            if (groups == 0 && !returnPending) Uninstall();
        }
        internal static int SelectSlot(long first, long current, long inUse)
            => RuntimeCode.SelectSlot(first, current, inUse);
        private void CheckCameraRail()
        {
            long now = Stopwatch.GetTimestamp();
            if (monitoredCamera == 0 || now < nextRailCheck) return;
            nextRailCheck = now + Stopwatch.Frequency / 4;
            long instance = model - 0x80;
            long current = memory.CurrentCamera(instance);
            if (current == 0) return;
            if (current != monitoredCamera) { monitoredCamera = 0; return; } // The game already changed cameras.
            if (LoadingMemory.Read(memory.Process, memory.Profile.Camera.PauseMenu, memory.Base)) return;

            var guards = new List<RuntimeGuard>(binding);
            long box;
            long camera;
            try { box = memory.CameraBeyondRail(instance, actor, current, guards, out camera); }
            catch (Win32Exception) { return; }
            catch (InvalidOperationException) { return; }
            if (camera == 0) return;

            EnsureInstalled();
            returnFromCamera = current;
            returnBox = box;
            returnCamera = camera;
            returnThroughBox = false;
            returnGuards = guards;
            returnRequest++;
            returnPending = true;
            returnDeadline = 0;
            Publish(false);
        }
        private bool Publish(bool returnToPlayer)
        {
            if (!installed || binding == null) return false;
            if (returnToPlayer)
            {
                returnFromCamera = 0;
                returnRequest++;
                returnPending = true;
                returnGuards = null;
                returnDeadline = 0;
            }
            if (returnPending && memory.Number(header + CameraFrameCode.ReturnAcknowledgement) == returnRequest) returnPending = false;
            var guards = new List<RuntimeGuard>(binding); long nearest = 0, camera = 0;
            if (returnPending && actor != 0)
            {
                try
                {
                    if (returnGuards == null || !memory.Matches(returnGuards))
                    {
                        returnBox = returnFromCamera == 0
                            ? memory.NearestCamera(model - 0x80, actor, guards, out returnCamera)
                            : memory.CameraBeyondRail(model - 0x80, actor, returnFromCamera, guards, out returnCamera);
                        returnThroughBox = false;
                        if (returnCamera == 0) returnGuards = null;
                        else
                        {
                            if (returnBox != 0 && returnFromCamera == 0)
                            {
                                long previous = memory.Capture(guards, returnBox + 0x138);
                                long allowed = memory.Capture(guards, returnBox + 0x140);
                                // A transition may require a different branch to be active first.
                                returnThroughBox = previous == 0 &&
                                    (allowed == 0 || memory.Capture(guards, allowed + 0x10, 4) == 0);
                            }
                            returnGuards = new List<RuntimeGuard>(guards);
                        }
                    }
                    if (returnGuards != null) { guards = new List<RuntimeGuard>(returnGuards); nearest = returnBox; camera = returnCamera; }
                }
                catch (Win32Exception) { camera = nearest = 0; guards = new List<RuntimeGuard>(binding); }
                catch (InvalidOperationException) { camera = nearest = 0; guards = new List<RuntimeGuard>(binding); }
            }
            if (!memory.Matches(guards)) return false;
            long first = header + 4096;
            long slot = first + SelectSlot(first, memory.Number(header), memory.Number(header + 8)) * 4096L;
            var bytes = framePacket;
            Array.Clear(bytes, 0, 256);
            BitConverter.GetBytes(epoch).CopyTo(bytes, 0);
            bool controlling = !holding && actor != 0 && desired != null && !followSuspended;
            bool nativeOrbit = controlling && orbit && orbitPlayer != null && groups == 3;
            bool nativeFollow = controlling && followOffset != null && !nativeOrbit && (groups & 1) != 0;
            int mode = holding ? 3 : controlling ? groups | (nativeOrbit ? 4 : nativeFollow ? 8 : 0) : 0;
            BitConverter.GetBytes(mode).CopyTo(bytes, 8);
            BitConverter.GetBytes(model).CopyTo(bytes, 16); BitConverter.GetBytes(actor).CopyTo(bytes, 24);
            var pose = holding ? heldPose : desired;
            if (pose != null)
            {
                var payload = (float[])pose.Clone();
                // The offset includes the orbit center height. Native code applies it
                // to the actor's same-frame origin, so the center stays with the player.
                if (nativeOrbit) for (int i = 0; i < 3; i++) payload[i] -= orbitPlayer[i] * scale;
                PackPose(bytes, 32, payload);
            }
            BitConverter.GetBytes(scale).CopyTo(bytes, 56); BitConverter.GetBytes(camera != 0 ? 1 : 0).CopyTo(bytes, 60);
            BitConverter.GetBytes(returnThroughBox ? nearest : 0L).CopyTo(bytes, 128);
            BitConverter.GetBytes(model - 0x80).CopyTo(bytes, 136);
            BitConverter.GetBytes(returnRequest).CopyTo(bytes, CameraFrameCode.ReturnRequest);
            BitConverter.GetBytes(camera).CopyTo(bytes, 232);
            if (nativeFollow)
            {
                for (int i = 0; i < 3; i++) BitConverter.GetBytes(followOffset[i]).CopyTo(bytes, 176 + i * 4);
                BitConverter.GetBytes(followGeneration).CopyTo(bytes, 216);
                long clock = memory.Pointer(guards, memory.Base + memory.Profile.FrameClock);
                if (memory.TypeName(clock) != "CClock") throw new InvalidOperationException("The camera clock is unavailable.");
                memory.Capture(guards, clock); BitConverter.GetBytes(clock).CopyTo(bytes, 240);
            }
            BitConverter.GetBytes(followDeadzone).CopyTo(bytes, 188); BitConverter.GetBytes(followSpeed).CopyTo(bytes, 192);
            foreach (var constant in new[] { new { Offset = 200, Value = 1f }, new { Offset = 204, Value = 0.5f }, new { Offset = 208, Value = 1f / 6 }, new { Offset = 212, Value = 1f / 24 }, new { Offset = 224, Value = 0.05f } })
                BitConverter.GetBytes(constant.Value).CopyTo(bytes, constant.Offset);
            RuntimeCode.PackGuards(bytes, guards);
            if (!memory.Matches(guards)) return false;
            memory.Write(slot, bytes); memory.Write(header, BitConverter.GetBytes(slot));
            return true;
        }
        private static void PackPose(byte[] bytes, int offset, float[] values)
        {
            for (int i = 0; i < 5; i++) BitConverter.GetBytes(values[i]).CopyTo(bytes, offset + (i < 3 ? i * 4 : i == 3 ? 20 : 16));
        }
        internal void WriteValues(float?[] update, bool relative, Func<float[], float?[]> calculate = null)
        {
            var current = ReadValues(); if (current == null || groups == 0 || actor == 0 || desired == null || followSuspended) return;
            if (calculate != null) update = calculate(current);
            if (update == null || !update.Any(value => value.HasValue)) return;
            for (int i = 0; i < 5; i++)
            {
                if (!update[i].HasValue || (groups & (i < 3 ? 1 : 2)) == 0) continue;
                float previous = current[i]; current[i] = relative ? previous + update[i].Value : update[i].Value;
                if (i == 4 && relative) current[i] = CameraMovement.ClampPitch(current[i], previous);
                if (!RuntimeMemory.Finite(current[i])) throw new ArgumentOutOfRangeException(nameof(update));
            }
            desired = current; Publish(false);
            if (LoadingMemory.Read(memory.Process, memory.Profile.Camera.PauseMenu, memory.Base))
                memory.WhilePaused(() =>
                {
                    if (binding == null || !memory.Matches(binding) || !LoadingMemory.Read(memory.Process, memory.Profile.Camera.PauseMenu, memory.Base)) return;
                    var pose = memory.Read(model, 24);
                    for (int i = 0; i < 5; i++) if ((groups & (i < 3 ? 1 : 2)) != 0)
                        BitConverter.GetBytes(current[i]).CopyTo(pose, i < 3 ? i * 4 : i == 3 ? 20 : 16);
                    memory.Write(model, pose);
                });
        }
        internal void Disable()
        {
            groups = 0; model = actor = 0; binding = null; desired = null; orbit = false;
            holding = deathHold = followSuspended = false;
            lastPose = heldPose = null;
            lastFollowView = respawnView = null;
            returnPending = false;
            monitoredCamera = 0;
            Uninstall();
        }
        private void Uninstall()
        {
            if (!installed || memory.Process.HasExited) { installed = false; return; }
            memory.WhilePaused(() =>
            {
                memory.Write(header, new byte[8]);
                if (memory.Read(hook, frame.Original.Length).SequenceEqual(frame.Original)) { installed = false; return; }
                memory.Require(hook, jump);
                ProcessNative.RelocateThreads(memory.Process, rip => rip >= hook + 5 && rip < hook + frame.Original.Length ? hook + frame.Original.Length : rip);
                memory.WriteCode(hook, frame.Original); installed = false;
            });
            epoch++;
        }
        public void Dispose() { Disable(); memory.Retire(); }
    }
}
