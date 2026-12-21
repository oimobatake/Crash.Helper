using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Crash.Helper.Memory.Camera
{
    internal sealed class CameraService : IDisposable
    {
        private readonly object sync = new object();
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private CancellationTokenSource pending;
        private CameraPatch patch;
        private int generation;
        private bool active;
        private readonly AutoResetEvent motionChanged = new AutoResetEvent(false);
        private readonly Task motionWorker;
        private int[] directions = new int[5];
        private float xyzSpeed = 0.5f, rotationSpeed = 0.01f;
        private bool followPitch, acceptMouse;
        private double pendingMouseYaw, pendingMousePitch;
        private readonly CameraFollow follow = new CameraFollow();
        private Func<float[]> followSource;
        private float followScale = 1;
        private bool stopping, disposed, shutdownComplete;
        private bool followMissing, deathHold;

        internal CameraService()
        {
            motionWorker = Task.Factory.StartNew(MoveLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        internal void SetMovement(int[] value, float xyz, float rotation, bool pitch = false, bool mouse = false)
        {
            lock (sync)
            {
                if (stopping || disposed) return;
                if (!mouse) pendingMouseYaw = pendingMousePitch = 0;
                if (directions.SequenceEqual(value) && xyzSpeed == xyz && rotationSpeed == rotation && followPitch == pitch && acceptMouse == mouse) return;
                directions = (int[])value.Clone();
                xyzSpeed = xyz;
                rotationSpeed = rotation;
                followPitch = pitch;
                acceptMouse = mouse;
                motionChanged.Set();
            }
        }

        // The source runs on the camera worker. It returns null while the player cannot be read.
        internal void SetFollow(Func<float[]> source, float scale, float verticalDeadzone, float speed)
        {
            lock (sync)
            {
                follow.SetSmoothing(verticalDeadzone, speed);
                if (stopping || disposed || (followSource == source && followScale == scale)) return;
                followSource = source;
                followScale = scale;
                // Recapture the offset whenever following starts again or its scale changes.
                follow.Reset(scale);
                motionChanged.Set();
            }
        }

        internal void SetOrbit(bool enabled)
        {
            lock (sync)
            {
                if (stopping || disposed || follow.Orbiting == enabled) return;
                follow.SetOrbit(enabled);
                motionChanged.Set();
            }
        }

        internal void SetDeathHold(bool value)
        {
            lock (sync)
            {
                if (stopping || disposed || deathHold == value) return;
                deathHold = value;
                pendingMouseYaw = pendingMousePitch = 0;
                motionChanged.Set();
            }
        }

        internal void RequestOrbitAngles(double yawDegrees, double pitchDegrees) => follow.RequestOrbitAngles(yawDegrees, pitchDegrees);

        internal void SetOrbitMovement(int[] directions, double horizontalSpeed, double verticalSpeed, double zoomSpeed)
        {
            lock (sync)
            {
                if (stopping || disposed) return;
                if (follow.SetOrbitMovement(directions[0] * horizontalSpeed, directions[1] * verticalSpeed, directions[2] * zoomSpeed))
                    motionChanged.Set();
            }
        }

        internal void StepOrbitAngles(double yawDegrees, double pitchDegrees) => follow.StepOrbitAngles(yawDegrees, pitchDegrees);

        internal double[] OrbitDegrees => follow.OrbitDegrees;

        internal void RequestOrbitDistance(double distance) => follow.RequestOrbitDistance(distance);

        internal void StepOrbitDistance(double distance) => follow.StepOrbitDistance(distance);

        internal float OrbitDistance => follow.OrbitDistance;

        internal void AddMouseMovement(double yaw, double pitch)
        {
            lock (sync)
            {
                if (stopping || disposed || !acceptMouse) return;
                pendingMouseYaw += yaw;
                pendingMousePitch += pitch;
                motionChanged.Set();
            }
        }

        private void MoveLoop()
        {
            bool preciseTimer = false;
            var clock = Stopwatch.StartNew();
            double previous = clock.Elapsed.TotalSeconds;
            double nextUpdate = previous;
            try
            {
                while (true)
                {
                    int[] input;
                    int version;
                    float xyz, rotation;
                    bool pitch, moving, hasMouse, hold;
                    Func<float[]> source;
                    float scale;
                    lock (sync)
                    {
                        if (stopping) return;
                        version = generation;
                        input = (int[])directions.Clone();
                        xyz = xyzSpeed;
                        rotation = rotationSpeed;
                        pitch = followPitch;
                        source = followSource;
                        scale = followScale;
                        hold = deathHold;
                        hasMouse = pendingMouseYaw != 0 || pendingMousePitch != 0;
                        moving = hold || source != null || input.Any(value => value != 0) || hasMouse;
                    }
                    if (!moving)
                    {
                        if (preciseTimer) { timeEndPeriod(1); preciseTimer = false; }
                        motionChanged.WaitOne();
                        previous = clock.Elapsed.TotalSeconds;
                        nextUpdate = previous;
                        continue;
                    }
                    if (!preciseTimer) preciseTimer = timeBeginPeriod(1) == 0;
                    double now = clock.Elapsed.TotalSeconds;
                    if (now < nextUpdate && !hasMouse)
                    {
                        // Timed motion keeps its cadence; mouse input is applied as soon as it arrives.
                        motionChanged.WaitOne(Math.Max(1, (int)Math.Ceiling((nextUpdate - now) * 1000)));
                        continue;
                    }
                    bool failed = false;
                    if (gate.Wait(0))
                    {
                        try
                        {
                            if (!active || patch.HasExited)
                            {
                                active = false;
                                lock (sync) pendingMouseYaw = pendingMousePitch = 0;
                                previous = now;
                                nextUpdate = now + 0.008;
                                continue;
                            }
                            bool apply;
                            double mouseYaw = 0, mousePitch = 0;
                            float[] player = null;
                            if (source != null && !hold)
                            {
                                try { player = source(); }
                                catch (Exception ex) when (!ProcessNative.ExitedDuringAccess(patch.TargetProcess, ex))
                                { HelperLog.Error("Read player position for camera follow", ex); }
                            }
                            bool missing = source != null && player == null;
                            if (!hold && missing != followMissing) { follow.Reset(scale); followMissing = missing; }
                            lock (sync)
                            {
                                apply = !stopping && active && version == generation && deathHold == hold &&
                                    directions.SequenceEqual(input) && followSource == source && followScale == scale;
                                if (apply)
                                {
                                    mouseYaw = pendingMouseYaw; mousePitch = pendingMousePitch;
                                    pendingMouseYaw = pendingMousePitch = 0;
                                }
                            }
                            now = clock.Elapsed.TotalSeconds;
                            double elapsed = now - previous;
                            previous = now;
                            if (apply)
                            {
                                patch.SetDeathHold(hold, source != null);
                                if (hold) patch.ReadValues();
                                else patch.Move(input, xyz, rotation, elapsed, pitch, mouseYaw, mousePitch, source == null ? null : follow, player);
                            }
                            nextUpdate = now + 0.008;
                        }
                        catch (Exception ex)
                        {
                            if (ProcessNative.ExitedDuringAccess(patch?.TargetProcess, ex)) active = false;
                            else HelperLog.Error("Move camera", ex);
                            failed = true;
                            lock (sync) { directions = new int[5]; pendingMouseYaw = pendingMousePitch = 0; follow.Reset(followScale); }
                        }
                        finally { gate.Release(); }
                    }
                    else
                    {
                        // Keep elapsed time and pending mouse deltas while another memory operation runs.
                        nextUpdate = clock.Elapsed.TotalSeconds + 0.001;
                        Thread.Sleep(1);
                    }
                    // Following keeps the loop running, so back off instead of retrying a failure every frame.
                    if (failed) { motionChanged.WaitOne(500); previous = nextUpdate = clock.Elapsed.TotalSeconds; }
                }
            }
            finally { if (preciseTimer) timeEndPeriod(1); }
        }

        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

        internal Task ConfigureAsync(Process process, CameraMemoryProfile profile, bool xyz, bool yawPitch, bool release = false)
        {
            CancellationTokenSource request;
            lock (sync)
            {
                generation++;
                pendingMouseYaw = pendingMousePitch = 0;
                follow.Reset(followScale);
                pending?.Cancel();
                pending = request = new CancellationTokenSource();
            }
            return Task.Run(async () =>
            {
                bool entered = false;
                try
                {
                    await gate.WaitAsync(request.Token).ConfigureAwait(false);
                    entered = true;
                    request.Token.ThrowIfCancellationRequested();
                    active = false;
                    if (patch?.HasExited == true) { patch.Dispose(); patch = null; }
                    if (process == null || profile == null || process.HasExited)
                    {
                        if (release) { patch?.Dispose(); patch = null; }
                        else patch?.Disable();
                        return;
                    }
                    if (patch != null && patch.ProcessId != process.Id) { patch.Dispose(); patch = null; }
                    if (patch == null) patch = new CameraPatch(process, profile);
                    try
                    {
                        // The executable may not expose its camera code immediately after startup.
                        while (true)
                        {
                            request.Token.ThrowIfCancellationRequested();
                            try { patch.Enable(xyz, yawPitch, request.Token); break; }
                            catch (CameraSignatureNotFoundException ex)
                            {
                                if (patch.HasExited) return;
                                Trace.WriteLine("Waiting for camera code: " + ex);
                                await Task.Delay(1000, request.Token).ConfigureAwait(false);
                                if (patch.HasExited) return;
                            }
                        }
                        active = true;
                    }
                    catch { patch.Disable(); throw; }
                }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(process, ex))
                {
                    if (patch?.HasExited == true) { patch.Dispose(); patch = null; }
                }
                finally
                {
                    if (entered) gate.Release();
                    lock (sync)
                    {
                        if (pending == request) pending = null;
                        request.Dispose();
                    }
                }
            });
        }

        internal Task<float[]> ReadAsync()
        {
            int version;
            lock (sync) version = generation;
            return Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    bool hold, following;
                    lock (sync)
                    {
                        if (version != generation) return null;
                        hold = deathHold;
                        following = followSource != null;
                    }
                    if (!active || patch.HasExited) return null;
                    patch.SetDeathHold(hold, following);
                    return patch.ReadValues();
                }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(patch?.TargetProcess, ex)) { active = false; return null; }
                finally { gate.Release(); }
            });
        }

        internal Task WriteAsync(float?[] values, bool relative = false, bool pauseGame = true)
        {
            var copy = (float?[])values.Clone();
            int version;
            lock (sync) version = generation;
            return Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    lock (sync) if (version != generation) return;
                    if (active && !patch.HasExited)
                    {
                        patch.WriteValues(copy, relative, pauseGame);
                        if (followSource != null) follow.Reset(followScale);
                    }
                }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(patch?.TargetProcess, ex)) { active = false; }
                finally { gate.Release(); }
            });
        }
        internal Task ReturnToPlayerAsync()
        {
            int version;
            lock (sync) version = generation;
            return Task.Run(async () =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    lock (sync)
                    {
                        if (stopping || disposed || version != generation) return;
                        followSource = null; follow.SetOrbit(false); follow.Reset(followScale);
                        directions = new int[5]; pendingMouseYaw = pendingMousePitch = 0;
                    }
                    if (active && patch != null && !patch.HasExited) patch.ReturnToPlayer();
                }
                catch (Exception ex) when (ProcessNative.ExitedDuringAccess(patch?.TargetProcess, ex)) { active = false; }
                finally { gate.Release(); }
            });
        }

        internal async Task ShutdownAsync()
        {
            lock (sync)
            {
                if (disposed || shutdownComplete) return;
                stopping = true;
                acceptMouse = false;
                pendingMouseYaw = pendingMousePitch = 0;
                directions = new int[5];
                followSource = null;
                motionChanged.Set();
            }
            await motionWorker.ConfigureAwait(false);
            await ConfigureAsync(null, null, false, false).ConfigureAwait(false);
            await gate.WaitAsync().ConfigureAwait(false);
            try { patch?.Dispose(); patch = null; shutdownComplete = true; }
            finally { gate.Release(); }
        }

        public void Dispose()
        {
            if (disposed) return;
            ShutdownAsync().GetAwaiter().GetResult();
            lock (sync) { disposed = true; motionChanged.Dispose(); }
        }
    }
}
