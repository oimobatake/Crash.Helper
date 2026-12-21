using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Crash.Helper.Memory.Masks
{
    // This worker never waits for WinForms. Input wakes it immediately; readback runs every 8 ms.
    internal sealed class MaskService : IDisposable
    {
        private sealed class MaskInput
        {
            internal readonly int Direction;
            internal readonly MaskBinding Binding;
            internal readonly Action<int> Applied;
            internal MaskInput(int direction, MaskBinding binding, Action<int> applied)
            { Direction = direction; Binding = binding; Applied = applied; }
        }

        private readonly object gate = new object();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Queue<MaskInput> inputs = new Queue<MaskInput>();
        private readonly MaskFreezePolicy policy = new MaskFreezePolicy();
        private readonly Task worker;
        private Process targetProcess;
        private int storedMasks, revision;
        private bool freeze, formOnHit, disposed, manualTarget;
        private MaskSnapshot latest = MaskSnapshot.Unavailable;
        private int? pausedTarget;
        private MaskBinding pausedBinding;
        private bool levelLoading;
        private int? startingTarget;
        private MaskBinding startingBinding;
        private TaskCompletionSource<bool> stopping;
        internal MaskSnapshot Latest { get { lock (gate) return latest; } }
        internal int? PendingStartingCount { get { lock (gate) return startingTarget; } }
        internal int DisplayCount
        {
            get
            {
                lock (gate)
                {
                    if (pausedTarget.HasValue && pausedBinding.SameScene(latest.Binding)) return pausedTarget.Value;
                    return latest.Paused && manualTarget && freeze && !formOnHit ? storedMasks : latest.Count;
                }
            }
        }
        private void ClearPausedTarget() { pausedTarget = null; pausedBinding = null; }
        private void ClearStartingTarget() { startingTarget = null; startingBinding = null; }

        internal MaskService() { worker = Task.Run((Action)Run); }
        internal void Configure(Process process, bool frozen, int stored, bool form)
        {
            lock (gate)
            {
                if (disposed) return;
                if (targetProcess == process && freeze == frozen && storedMasks == stored && formOnHit == form) return;
                if (targetProcess != process)
                {
                    levelLoading = false;
                    ClearStartingTarget();
                }
                if (targetProcess != process || form != formOnHit || !latest.CanConfigure) ClearPausedTarget();
                targetProcess = process; freeze = frozen; storedMasks = Math.Max(0, Math.Min(3, stored)); formOnHit = form;
                manualTarget = false;
                revision++; inputs.Clear();
            }
            wake.Set();
        }

        internal void SetLevelLoading(bool loading)
        {
            lock (gate)
            {
                if (disposed || levelLoading == loading) return;
                levelLoading = loading;
                if (loading)
                {
                    ClearStartingTarget();
                    ClearPausedTarget();
                    manualTarget = false;
                    inputs.Clear();
                    revision++;
                }
            }
            wake.Set();
        }

        internal void SetStartingCount(int count)
        {
            lock (gate)
            {
                if (disposed || targetProcess == null || !levelLoading) return;
                int selected = Math.Max(0, Math.Min(3, count));
                startingTarget = selected;
                if (freeze && !formOnHit) storedMasks = selected;
            }
        }

        internal void SetManualTarget(int target)
        {
            lock (gate)
            {
                target = Math.Max(0, Math.Min(3, target));
                if (disposed || !freeze || formOnHit || storedMasks == target) return;
                storedMasks = target; manualTarget = true; revision++; inputs.Clear();
                ClearPausedTarget();
            }
            wake.Set();
        }
        internal void Change(int amount, Action<int> applied = null)
        {
            int? pausedChange = null;
            lock (gate)
            {
                if (disposed || levelLoading || !latest.CanConfigure) return;
                if (latest.Paused || pausedTarget.HasValue)
                {
                    int current = pausedTarget.HasValue && pausedBinding.SameScene(latest.Binding) ? pausedTarget.Value : latest.Count;
                    pausedTarget = (int)Math.Max(0L, Math.Min(3L, (long)current + amount));
                    if (pausedTarget.Value != current) pausedChange = pausedTarget;
                    pausedBinding = latest.Binding;
                    // Paused edits select a final count, so + then - does not briefly trigger a third pickup.
                    revision++; inputs.Clear();
                }
                else
                {
                    if (!latest.Ready || (latest.Invincible && amount > 0)) return;
                    int count = (int)Math.Min(16L, Math.Abs((long)amount));
                    int direction = Math.Sign(amount);
                    while (count-- > 0 && inputs.Count < 32) inputs.Enqueue(new MaskInput(direction, latest.Binding, applied));
                }
            }
            if (pausedChange.HasValue) applied?.Invoke(pausedChange.Value);
            wake.Set();
        }
        internal Task StopAsync()
        {
            lock (gate)
            {
                if (disposed) return worker;
                targetProcess = null; revision++; inputs.Clear(); latest = MaskSnapshot.Unavailable;
                ClearPausedTarget();
                ClearStartingTarget();
                levelLoading = false;
                if (stopping == null) stopping = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                wake.Set(); return stopping.Task;
            }
        }
        private void Publish(MaskSnapshot value)
        {
            lock (gate)
            {
                latest = value;
                if (pausedTarget.HasValue && (!value.CanConfigure || !pausedBinding.SameScene(value.Binding))) ClearPausedTarget();
                if (startingBinding != null && (value.Dead || (value.Binding != null && !startingBinding.SameScene(value.Binding))))
                    ClearStartingTarget();
            }
        }
        private void CompleteStop(Exception error = null)
        {
            lock (gate)
            {
                if (stopping == null) return;
                if (error == null) stopping.TrySetResult(true); else stopping.TrySetException(error);
                stopping = null;
            }
        }
        private static void Close(ref MaskCommandPatch patch, ref MaskMemory memory, bool retain = false)
        {
            try
            {
                if (patch != null && !memory.Process.HasExited)
                {
                    patch.Cancel(); var watch = Stopwatch.StartNew();
                    while (patch.Pending && watch.ElapsedMilliseconds < 1000) { patch.Poll(); Thread.Sleep(1); }
                }
                patch?.Deactivate();
                if (retain && memory != null && !memory.Process.HasExited)
                {
                    memory.ResetScene();
                    return;
                }
            }
            catch (Exception ex) when (ProcessNative.ExitedDuringAccess(memory?.Process, ex)) { }
            patch = null; memory?.Dispose(); memory = null;
        }
        private void Run()
        {
            MaskMemory memory = null; MaskCommandPatch patch = null; MaskBinding previousScene = null;
            MaskBinding appearanceScene = null;
            long appearanceUntil = 0;
            MaskInput pendingInput = null;
            int seenRevision = -1; long nextAutomatic = 0; string lastError = null;
            try
            {
                while (true)
                {
                    Process game;
                    int generation, target; bool frozen, form, quit, explicitTarget, loading, release;
                    lock (gate)
                    {
                        release = stopping != null; game = targetProcess; generation = revision; target = storedMasks; frozen = freeze;
                        form = formOnHit; quit = disposed; explicitTarget = manualTarget; loading = levelLoading;
                    }
                    try
                    {
                        if (game == null || quit || game.HasExited)
                        {
                            Close(ref patch, ref memory, retain: !release && !quit && game == null); if (release || quit) CompleteStop(); Publish(MaskSnapshot.Unavailable);
                            previousScene = null; appearanceScene = null; pendingInput = null; policy.Reset(); lastError = null;
                            if (quit) break;
                            wake.WaitOne(); continue;
                        }
                        if (memory != null && (memory.Process.HasExited || memory.Process.Id != game.Id))
                        { Close(ref patch, ref memory); previousScene = null; appearanceScene = null; policy.Reset(); Publish(MaskSnapshot.Unavailable); }
                        if (generation != seenRevision)
                        {
                            if (patch != null && patch.Pending) { patch.Cancel(); if (patch.Pending) { wake.WaitOne(1); continue; } }
                            policy.Reset(); pendingInput = null; appearanceScene = null; seenRevision = generation;
                        }
                        if (loading)
                        {
                            patch?.RestoreWhenIdle();
                            Publish(MaskSnapshot.Unavailable);
                            wake.WaitOne(8);
                            continue;
                        }
                        if (memory == null) memory = new MaskMemory(game);
                        var state = memory.Snapshot();
                        if (state.Binding == null || !state.Binding.SameScene(previousScene))
                        {
                            lock (gate)
                            {
                                if (generation == revision) manualTarget = false;
                                if (pausedTarget.HasValue && (state.Binding == null || !pausedBinding.SameScene(state.Binding))) ClearPausedTarget();
                            }
                            explicitTarget = false;
                            if (pendingInput != null && (state.Binding == null || !state.Binding.SameScene(pendingInput.Binding))) pendingInput = null;
                            // Inputs captured in a previous scene never move to the next one.
                            lock (gate)
                            {
                                while (inputs.Count > 0 && (state.Binding == null || !state.Binding.SameScene(inputs.Peek().Binding))) inputs.Dequeue();
                            }
                            previousScene = state.Binding; policy.Reset();
                        }
                        Publish(state);
                        if (patch != null && patch.Pending)
                        {
                            int completion = state.Ready ? patch.Poll() : patch.Cancel();
                            var completedInput = completion == 1 ? pendingInput : null;
                            if (completion == 1) pendingInput = null;
                            if (completion == 3) throw new InvalidOperationException("The game could not construct the mask event.");
                            if (patch.Pending) { wake.WaitOne(1); continue; }
                            // Read the post-event state before selecting the next command.
                            state = memory.Snapshot(); Publish(state);
                            if (completedInput?.Applied != null && completedInput.Binding.SameScene(state.Binding))
                                completedInput.Applied(state.Count);
                        }
                        patch?.RestoreWhenIdle();
                        if (state.Paused && state.CanConfigure)
                        {
                            // Keep the selection and freeze policy; the native dispatcher still guards pause == 0.
                            wake.WaitOne(8); continue;
                        }
                        if (!state.Ready)
                        {
                            if (state.Dead) appearanceScene = null;
                            lock (gate) { inputs.Clear(); ClearPausedTarget(); if (generation == revision) manualTarget = false; }
                            pendingInput = null;
                            policy.DesiredCount(state.Count, state.Invincible, false, frozen, target, form);
                            wake.WaitOne(8); continue;
                        }
                        int direction = 0; bool manual = false, starting = false;
                        lock (gate)
                        {
                            if (generation != revision || levelLoading) continue;
                            if (startingTarget.HasValue)
                            {
                                if (state.Count == startingTarget.Value) ClearStartingTarget();
                                else
                                {
                                    startingBinding = state.Binding;
                                    direction = Math.Sign(startingTarget.Value - state.Count);
                                    starting = manual = true;
                                    policy.ManualChange();
                                }
                            }
                            if (explicitTarget && state.Count == target) { explicitTarget = false; manualTarget = false; }
                            if (!manual && pausedTarget.HasValue)
                            {
                                if (!pausedBinding.SameScene(state.Binding) || state.Count == pausedTarget.Value) ClearPausedTarget();
                                else { direction = Math.Sign(pausedTarget.Value - state.Count); manual = true; policy.ManualChange(); }
                            }
                            while (!manual && (pendingInput != null || inputs.Count > 0))
                            {
                                var input = pendingInput ?? inputs.Dequeue();
                                pendingInput = null;
                                if (!state.Binding.SameScene(input.Binding)) continue;
                                if (input.Direction > 0 ? !state.Invincible && state.Count < 3 : state.Count > 0)
                                { pendingInput = input; direction = input.Direction; manual = true; policy.ManualChange(); break; }
                            }
                        }
                        if (!manual)
                        {
                            int desired = explicitTarget ? target : policy.DesiredCount(state.Count, state.Invincible, true, frozen, target, form);
                            // Automatic downward corrections must not abort the game's post-hit timer.
                            if (!explicitTarget && state.DamagedInvulnerable && desired < state.Count) desired = state.Count;
                            if (state.Count != desired && (explicitTarget || Stopwatch.GetTimestamp() >= nextAutomatic))
                                direction = state.Count < desired ? 1 : -1;
                        }
                        if (direction != 0)
                        {
                            if (patch == null) patch = new MaskCommandPatch(memory);
                            if (!manual && !explicitTarget && direction > 0 && state.Count < 2)
                            {
                                patch.Restore(state);
                                if (patch.Pending && frozen && !form && target == 1 && state.Count == 0)
                                {
                                    appearanceScene = state.Binding;
                                    appearanceUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 2;
                                }
                            }
                            else patch.Send(state, direction, starting);
                            if (!manual && !explicitTarget) nextAutomatic = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 30;
                        }
                        else if (appearanceScene != null)
                        {
                            long now = Stopwatch.GetTimestamp();
                            if (!state.Binding.SameScene(appearanceScene)) appearanceScene = null;
                            else
                            {
                                // The old visual can disappear after the count has already recovered.
                                if (state.DamagedInvulnerable) appearanceUntil = now + Stopwatch.Frequency / 2;
                                if (now >= appearanceUntil) appearanceScene = null;
                                else if (state.Count == 1 && now >= nextAutomatic)
                                {
                                    patch.RestoreAppearance(state);
                                    nextAutomatic = now + Stopwatch.Frequency / 30;
                                }
                            }
                        }
                        patch?.RestoreWhenIdle();
                        lastError = null;
                    }
                    catch (Exception ex) when (ProcessNative.ExitedDuringAccess(game, ex)) { continue; }
                    catch (Exception ex)
                    {
                        Publish(MaskSnapshot.Unavailable); policy.Reset(); previousScene = null; appearanceScene = null;
                        pendingInput = null;
                        lock (gate) { inputs.Clear(); ClearPausedTarget(); }
                        if (lastError != ex.Message) { HelperLog.Error("Mask events", ex); lastError = ex.Message; }
                        // Keep an in-flight dispatcher owned until it has completed or been cancelled.
                        if (patch != null)
                        {
                            try { patch.Cancel(); patch.RestoreWhenIdle(); }
                            catch (Exception cancelError) { HelperLog.Error("Cancel mask event", cancelError); }
                        }
                        if (game == null || quit) { CompleteStop(ex); if (quit) break; }
                    }
                    wake.WaitOne(patch?.Pending == true ? 1 : 8);
                }
            }
            finally
            {
                try { Close(ref patch, ref memory); CompleteStop(); }
                catch (Exception ex) { CompleteStop(ex); HelperLog.Error("Restore mask dispatcher", ex); }
                wake.Dispose();
            }
        }
        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; targetProcess = null; inputs.Clear(); ClearPausedTarget(); ClearStartingTarget(); }
            wake.Set();
        }
    }
}
