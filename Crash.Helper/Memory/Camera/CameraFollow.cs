using System;
using System.Diagnostics;
using System.Threading;

namespace Crash.Helper.Memory.Camera
{
    // Keeps the camera at a fixed offset from the player. The offset is captured from the
    // current camera and player positions when following starts, so the two coordinate
    // systems only need parallel axes, not the same origin. Scale converts player units
    // into camera units.
    internal sealed class CameraFollow
    {
        private const double TwoPi = Math.PI * 2;
        private const double DefaultOrbitDistance = 600;
        internal const double OrbitStepSeconds = 0.05;

        private sealed class State
        {
            private static long nextGeneration;
            internal readonly long Generation = Interlocked.Increment(ref nextGeneration);
            internal readonly float Scale;
            internal float[] Offset;
            internal float TrackedZ;
            internal volatile bool StartWithDefaultDistance;
            // Orbit angles use the camera's yaw and pitch convention, in radians.
            internal double OrbitYaw, OrbitPitch, Distance = -1;
            internal double RenderYaw, RenderPitch, RenderDistance;
            internal State(float scale) { Scale = scale; }
        }

        internal sealed class RespawnView
        {
            internal readonly float[] Offset;
            internal readonly float? Yaw, Pitch;
            internal readonly double OrbitYaw, OrbitPitch, Zoom;
            internal bool IsOrbit => Offset == null;

            internal RespawnView(float[] offset, float? yaw, float? pitch)
            { Offset = offset; Yaw = yaw; Pitch = pitch; }

            internal RespawnView(double yaw, double pitch, double zoom)
            { OrbitYaw = yaw; OrbitPitch = pitch; Zoom = zoom; }
        }

        private State state = new State(1);
        private volatile float deadzone, speed;
        private volatile bool orbit;
        private volatile double[] requestedAngles, orbitAngles;
        private volatile float orbitDistance = -1;
        private readonly object stepSync = new object();
        private double stepYaw, stepPitch, stepDistance, requestedDistance = double.NaN;
        private sealed class OrbitMotion
        {
            internal readonly double Yaw, Pitch, Distance, YawStart, PitchStart, DistanceStart;
            internal OrbitMotion(double yaw, double pitch, double distance, OrbitMotion previous)
            {
                Yaw = yaw; Pitch = pitch; Distance = distance;
                double start = Clock() + OrbitStepSeconds;
                YawStart = previous != null && previous.Yaw == yaw ? previous.YawStart : start;
                PitchStart = previous != null && previous.Pitch == pitch ? previous.PitchStart : start;
                DistanceStart = previous != null && previous.Distance == distance ? previous.DistanceStart : start;
            }
            internal static double Clock() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
            internal static double Delta(double rate, double start, double now, double seconds) =>
                rate * Math.Max(0, Math.Min(Math.Min(seconds, 0.05), now - start));
        }
        private volatile OrbitMotion motion = new OrbitMotion(0, 0, 0, null);

        internal bool SetOrbitMovement(double yawDegreesPerSecond, double pitchDegreesPerSecond, double distancePerSecond)
        {
            var previous = motion;
            double yaw = yawDegreesPerSecond * Math.PI / 180, pitch = pitchDegreesPerSecond * Math.PI / 180;
            if (previous.Yaw == yaw && previous.Pitch == pitch && previous.Distance == distancePerSecond) return false;
            // The initial press supplies one configured step. Continue smoothly after its first 50 ms.
            motion = new OrbitMotion(yaw, pitch, distancePerSecond, previous);
            return true;
        }

        internal void Reset(float scale) => state = new State(scale) { StartWithDefaultDistance = state.StartWithDefaultDistance };

        // Deadzone is in player units: vertical movement inside it does not move the camera.
        // Speed is the per-second approach rate toward the target; zero moves instantly.
        internal void SetSmoothing(float verticalDeadzone, float followSpeed)
        {
            deadzone = Math.Max(0, verticalDeadzone);
            speed = Math.Max(0, followSpeed);
        }

        internal bool Orbiting => orbit;
        internal float Scale => state.Scale;
        internal float[] FollowOffset => state.Offset == null ? null : (float[])state.Offset.Clone();
        internal long Generation => state.Generation;
        internal float Deadzone => deadzone;
        internal float Speed => speed;

        internal void SetOrbit(bool enabled)
        {
            if (orbit == enabled) return;
            orbit = enabled;
            requestedAngles = null;
            orbitAngles = null;
            orbitDistance = -1;
            lock (stepSync) { stepYaw = stepPitch = stepDistance = 0; requestedDistance = double.NaN; }
            // Reinitialize follow or orbit from the current viewing direction.
            state = new State(state.Scale) { StartWithDefaultDistance = enabled };
        }

        // Degrees in [0, 360). NaN keeps that angle unchanged.
        internal void RequestOrbitAngles(double yawDegrees, double pitchDegrees) =>
            requestedAngles = new[] { yawDegrees * Math.PI / 180, pitchDegrees * Math.PI / 180 };

        // Adds degrees to the orbit angles on the next update. Repeated presses accumulate.
        internal void StepOrbitAngles(double yawDegrees, double pitchDegrees)
        {
            lock (stepSync)
            {
                stepYaw += yawDegrees * Math.PI / 180;
                stepPitch += pitchDegrees * Math.PI / 180;
            }
        }

        // Distances are in player units, so they stay readable whatever Follow scale is.
        internal void RequestOrbitDistance(double distance)
        {
            lock (stepSync) { requestedDistance = distance; stepDistance = 0; }
        }

        internal void StepOrbitDistance(double distance)
        {
            lock (stepSync) stepDistance += distance;
        }

        // Current distance from the player in player units, or a negative value before the first orbit update.
        internal float OrbitDistance => orbitDistance;

        // Current orbit yaw and pitch in degrees, or null before the first orbit update.
        internal double[] OrbitDegrees
        {
            get
            {
                var angles = orbitAngles;
                return angles == null ? null : new[] { angles[0] * 180 / Math.PI, angles[1] * 180 / Math.PI };
            }
        }

        internal RespawnView CaptureRespawnView(float[] camera, float[] player, bool lockRotation)
        {
            var current = state;
            if (orbit)
                return current.Distance > 0 ? new RespawnView(current.OrbitYaw, current.OrbitPitch, current.Distance / current.Scale) : null;

            var offset = new float[3];
            for (int i = 0; i < offset.Length; i++) offset[i] = camera[i] - player[i] * current.Scale;
            return new RespawnView(offset, lockRotation ? (float?)camera[3] : null, lockRotation ? (float?)camera[4] : null);
        }

        internal float[] RestoreRespawnView(RespawnView view, float[] camera, float[] target)
        {
            if (view.IsOrbit != orbit) return null;
            var next = new State(state.Scale) { TrackedZ = target[2] };
            var pose = (float[])camera.Clone();
            if (view.IsOrbit)
            {
                next.Offset = new float[3];
                next.OrbitYaw = next.RenderYaw = view.OrbitYaw;
                next.OrbitPitch = next.RenderPitch = view.OrbitPitch;
                next.Distance = next.RenderDistance = view.Zoom * next.Scale;
                requestedAngles = null;
                lock (stepSync) { stepYaw = stepPitch = stepDistance = 0; requestedDistance = double.NaN; }
                orbitAngles = new[] { Wrap(next.OrbitYaw), Wrap(next.OrbitPitch) };
                orbitDistance = (float)view.Zoom;

                var offset = OrbitOffset(next.OrbitYaw, next.OrbitPitch, next.Distance);
                pose[0] = (float)(target[0] * next.Scale + offset.X);
                pose[1] = (float)(target[1] * next.Scale + offset.Y);
                pose[2] = (float)(target[2] * next.Scale + offset.Z);
                pose[3] = (float)next.OrbitYaw;
                pose[4] = (float)next.OrbitPitch;
            }
            else
            {
                next.Offset = (float[])view.Offset.Clone();
                for (int i = 0; i < next.Offset.Length; i++) pose[i] = target[i] * next.Scale + next.Offset[i];
                pose[3] = view.Yaw ?? camera[3];
                pose[4] = view.Pitch ?? camera[4];
            }
            state = next;
            return pose;
        }

        // Converts the manual movement delta into the delta that moves toward the follow target.
        // Manual XYZ movement shifts the stored offset instead of fighting the follow.
        internal float?[] Apply(float[] camera, float?[] delta, float[] player, double seconds)
        {
            // Reset can run on another thread, so work on one captured state.
            var current = state;
            var offset = current.Offset;
            if (player == null)
            {
                // Keep manual movement while the player is unavailable, such as during a fade.
                if (offset != null)
                    for (int i = 0; i < 3; i++) if (delta[i].HasValue) offset[i] += delta[i].Value;
                return delta;
            }
            float scale = current.Scale;
            if (offset == null)
            {
                current.Offset = offset = new[] { camera[0] - player[0] * scale, camera[1] - player[1] * scale, camera[2] - player[2] * scale };
                current.TrackedZ = player[2];
            }
            var target = Target(current, player);
            double blend = Blend(seconds);
            var result = (float?[])delta.Clone();
            for (int i = 0; i < 3; i++)
            {
                if (delta[i].HasValue) offset[i] += delta[i].Value;
                result[i] = (float)((target[i] + offset[i] - camera[i]) * blend);
            }
            return result;
        }

        // Circles the camera around the player while looking at it. Movement and rotation input
        // drives the orbit: Left/Right and Yaw change the horizontal angle, Up/Down and Pitch the
        // vertical angle, and Forward/Back the distance.
        internal float?[] Orbit(float[] camera, int[] directions, float xyzSpeed, float rotationSpeed, double seconds,
            double mouseYaw, double mousePitch, float[] player)
        {
            var result = new float?[5];
            if (player == null) return result;
            var current = state;
            if (current.Offset == null)
            {
                // Convert the caller's orbit center to camera units.
                current.Offset = new float[3];
                current.TrackedZ = player[2];
            }
            // Orbit always aims at the live center, including jumps. Follow's height deadzone
            // must not leave the orbit aimed at a previous player position.
            var target = new double[] { player[0] * current.Scale, player[1] * current.Scale, player[2] * current.Scale };
            if (current.Distance < 0)
            {
                double dx = target[0] - camera[0], dy = target[1] - camera[1], dz = target[2] - camera[2];
                double flat = Math.Sqrt(dx * dx + dy * dy);
                double startingDistance = current.StartWithDefaultDistance ? DefaultOrbitDistance * current.Scale : Math.Sqrt(flat * flat + dz * dz);
                current.Distance = Math.Max(1, startingDistance);
                current.StartWithDefaultDistance = false;
                current.OrbitYaw = NearAngle(Math.Atan2(dy, dx), camera[3]);
                current.OrbitPitch = Math.Atan2(-dz, flat);
                current.RenderYaw = current.OrbitYaw; current.RenderPitch = current.OrbitPitch; current.RenderDistance = current.Distance;
            }
            var movement = motion;
            double now = OrbitMotion.Clock();
            current.OrbitYaw += OrbitMotion.Delta(movement.Yaw, movement.YawStart, now, seconds);
            current.OrbitPitch += OrbitMotion.Delta(movement.Pitch, movement.PitchStart, now, seconds);
            current.Distance = Math.Max(1, current.Distance + OrbitMotion.Delta(movement.Distance, movement.DistanceStart, now, seconds) * current.Scale);
            var requested = requestedAngles;
            if (requested != null)
            {
                requestedAngles = null;
                if (!double.IsNaN(requested[0])) current.OrbitYaw = NearAngle(requested[0], current.OrbitYaw);
                if (!double.IsNaN(requested[1])) current.OrbitPitch = SignedAngle(requested[1]);
            }
            lock (stepSync)
            {
                current.OrbitYaw += stepYaw;
                current.OrbitPitch += stepPitch;
                stepYaw = stepPitch = 0;
                // Keep at least one camera unit so the look-at direction stays defined.
                if (!double.IsNaN(requestedDistance)) current.Distance = Math.Max(1, requestedDistance * current.Scale);
                current.Distance = Math.Max(1, current.Distance + stepDistance * current.Scale);
                requestedDistance = double.NaN;
                stepDistance = 0;
            }
            // Match CameraMovement: speeds are per 30 ms, and mouse deltas are per event.
            double step = Math.Max(0, Math.Min(seconds, 0.05)) / 0.03;
            current.OrbitYaw += (directions[0] + directions[3]) * rotationSpeed * step + mouseYaw;
            current.OrbitPitch += (directions[2] + directions[4]) * rotationSpeed * step + mousePitch;
            current.Distance = Math.Max(1, current.Distance - directions[1] * xyzSpeed * step);
            // Clamp instead of wrapping: crossing straight up or down flips the yaw and reverses the controls.
            current.OrbitPitch = Math.Max(-CameraMovement.PitchLimit, Math.Min(CameraMovement.PitchLimit, current.OrbitPitch));
            orbitAngles = new[] { Wrap(current.OrbitYaw), Wrap(current.OrbitPitch) };
            orbitDistance = (float)(current.Distance / Math.Max(current.Scale, 0.0001f));

            // Advance one continuous orbit state rather than feeding a delayed rendered pose
            // back into the next calculation. Explicit edits and TP reset this state in the service.
            double yaw = current.RenderYaw, pitch = current.RenderPitch, distance = current.RenderDistance;
            double blend = Blend(seconds);
            yaw += (current.OrbitYaw - yaw) * blend;
            pitch += (current.OrbitPitch - pitch) * blend;
            pitch = Math.Max(-CameraMovement.PitchLimit, Math.Min(CameraMovement.PitchLimit, pitch));
            distance = Math.Max(1, distance + (current.Distance - distance) * blend);
            current.RenderYaw = yaw; current.RenderPitch = pitch; current.RenderDistance = distance;

            // Interpolate on the orbit, not along a chord through its center. Position and
            // orientation come from one pose, keeping the player centered and the radius stable.
            var offset = OrbitOffset(yaw, pitch, distance);
            result[0] = (float)(target[0] + offset.X - camera[0]);
            result[1] = (float)(target[1] + offset.Y - camera[1]);
            result[2] = (float)(target[2] + offset.Z - camera[2]);
            result[3] = (float)(yaw - camera[3]);
            result[4] = (float)(pitch - camera[4]);
            return result;
        }

        private static (double X, double Y, double Z) OrbitOffset(double yaw, double pitch, double distance)
        {
            double horizontal = -distance * Math.Cos(pitch);
            return (horizontal * Math.Cos(yaw), horizontal * Math.Sin(yaw), distance * Math.Sin(pitch));
        }

        private static double NearAngle(double angle, double reference) =>
            angle + Math.Round((reference - angle) / TwoPi) * TwoPi;

        private double[] Target(State current, float[] player)
        {
            // Drag the tracked height only by the amount the player leaves the deadzone.
            float zone = deadzone, rise = player[2] - current.TrackedZ;
            if (rise > zone) current.TrackedZ = player[2] - zone;
            else if (rise < -zone) current.TrackedZ = player[2] + zone;
            return new double[] { player[0] * current.Scale, player[1] * current.Scale, current.TrackedZ * current.Scale };
        }

        // Exponential approach keeps the same feel regardless of the loop interval.
        private double Blend(double seconds)
        {
            float rate = speed;
            return rate <= 0 ? 1 : 1 - Math.Exp(-rate * Math.Max(0, Math.Min(seconds, 0.1)));
        }

        // Maps an angle to (-pi, pi], so 350 degrees means 10 degrees upward.
        private static double SignedAngle(double angle)
        {
            angle = Wrap(angle);
            return angle > Math.PI ? angle - TwoPi : angle;
        }

        private static double Wrap(double angle)
        {
            angle %= TwoPi;
            return angle < 0 ? angle + TwoPi : angle;
        }
    }
}
