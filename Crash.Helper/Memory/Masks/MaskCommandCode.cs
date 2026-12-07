using System;
using System.Collections.Generic;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Masks
{
    internal sealed class MaskEventProfile
    {
        internal readonly int DispatchCall, Allocate, MakeVariant, Invoke, ReleaseVariant, Release, StopTimer;
        internal readonly byte[] DispatchOriginal;
        internal readonly int TimerHandleGetter, TimerRetain, TimerRemove, TimerStopWrapper;
        internal readonly int DeltaFieldOffset, DeltaStorageOffset;

        internal MaskEventProfile(int dispatchCall, byte[] dispatchOriginal, int allocate, int makeVariant, int invoke, int releaseVariant, int release,
            int stopTimer = 0, int timerHandleGetter = 0, int timerRetain = 0, int timerRemove = 0, int timerStopWrapper = 0,
            int deltaFieldOffset = 0x38, int deltaStorageOffset = 0)
        {
            DispatchCall = dispatchCall; DispatchOriginal = dispatchOriginal;
            Allocate = allocate; MakeVariant = makeVariant; Invoke = invoke;
            ReleaseVariant = releaseVariant; Release = release; StopTimer = stopTimer;
            TimerHandleGetter = timerHandleGetter; TimerRetain = timerRetain;
            TimerRemove = timerRemove; TimerStopWrapper = timerStopWrapper;
            DeltaFieldOffset = deltaFieldOffset; DeltaStorageOffset = deltaStorageOffset;
        }
    }

    // One immutable dispatcher per process. Only its data mailbox changes between events.
    internal static class MaskCommandCode
    {
        internal const int GuardOffset = 0x100, GuardLimit = 72, MessageOffset = 0x800, VariantOffset = 0x820;
        internal const int AppearanceOnly = 3;
        internal static byte[] Build(long cave, long data, long module, int thread, MaskEventProfile profile)
        {
            var code = new List<byte>(); var labels = new Dictionary<string, int>(); var branches = new List<Tuple<int, string>>();
            Action<byte[]> emit = bytes => code.AddRange(bytes);
            Action<string> label = name => labels.Add(name, code.Count);
            Action<byte[], string> branch = (op, name) => { emit(op); branches.Add(Tuple.Create(code.Count, name)); emit(new byte[4]); };
            Action<byte[], long> rip = (op, target) => { emit(op); emit(BitConverter.GetBytes(checked((int)(target - (cave + code.Count + 4))))); };
            Action<long> call = address => { emit(new byte[] { 0x48, 0xB8 }); emit(BitConverter.GetBytes(address)); emit(new byte[] { 0xFF, 0xD0 }); };
            Action<long, int> status = (address, value) => { emit(new byte[] { 0x48, 0xB8 }); emit(BitConverter.GetBytes(address)); emit(new byte[] { 0xC7, 0x00 }); emit(BitConverter.GetBytes(value)); };
            emit(new byte[] { 0x9C, 0x50, 0x51, 0x52, 0x41, 0x50, 0x41, 0x51, 0x41, 0x52, 0x41, 0x53 });
            emit(new byte[] { 0x48, 0x81, 0xEC, 0xA8, 0, 0, 0 });
            for (int i = 0; i < 6; i++) emit(new byte[] { 0xF3, 0x0F, 0x7F, (byte)(0x44 + i * 8), 0x24, (byte)(0x20 + i * 16) });
            emit(new byte[] { 0x65, 0x81, 0x3C, 0x25, 0x48, 0, 0, 0 }); emit(BitConverter.GetBytes(thread));
            branch(new byte[] { 0x0F, 0x85 }, "restore");
            emit(new byte[] { 0xB8, 1, 0, 0, 0, 0x31, 0xC9 });
            rip(new byte[] { 0xF0, 0x0F, 0xB1, 0x0D }, data);
            branch(new byte[] { 0x0F, 0x85 }, "restore");
            rip(new byte[] { 0x44, 0x8B, 0x15 }, data + 12); // r10d: guard count
            rip(new byte[] { 0x4C, 0x8D, 0x0D }, data + GuardOffset); // r9: guard cursor
            label("guard"); emit(new byte[] { 0x45, 0x85, 0xD2 }); branch(new byte[] { 0x0F, 0x84 }, "run");
            emit(new byte[] { 0x49, 0x8B, 0x01, 0x4D, 0x8B, 0x59, 8, 0x41, 0x8B, 0x49, 16 });
            emit(new byte[] { 0x83, 0xF9, 8 }); branch(new byte[] { 0x0F, 0x84 }, "guard64");
            emit(new byte[] { 0x83, 0xF9, 4 }); branch(new byte[] { 0x0F, 0x84 }, "guard32");
            emit(new byte[] { 0x83, 0xF9, 0xFC }); branch(new byte[] { 0x0F, 0x84 }, "guardMinimum");
            emit(new byte[] { 0x83, 0xF9, 1 }); branch(new byte[] { 0x0F, 0x85 }, "changed");
            emit(new byte[] { 0x44, 0x38, 0x18 }); branch(new byte[] { 0xE9 }, "compare");
            label("guard64"); emit(new byte[] { 0x4C, 0x39, 0x18 }); branch(new byte[] { 0xE9 }, "compare");
            label("guardMinimum"); emit(new byte[] { 0x44, 0x39, 0x18 }); branch(new byte[] { 0x0F, 0x82 }, "changed"); branch(new byte[] { 0xE9 }, "nextGuard");
            label("guard32"); emit(new byte[] { 0x44, 0x39, 0x18 });
            label("compare"); branch(new byte[] { 0x0F, 0x85 }, "changed");
            label("nextGuard");
            emit(new byte[] { 0x49, 0x83, 0xC1, 24, 0x41, 0xFF, 0xCA }); branch(new byte[] { 0xE9 }, "guard");
            Action<int, int, bool> invoke = (metaOffset, methodOffset, signedDelta) =>
            {
                rip(new byte[] { 0x48, 0x8B, 0x0D }, data + metaOffset);
                rip(new byte[] { 0x48, 0x8D, 0x15 }, data + MessageOffset); call(module + profile.Allocate);
                rip(new byte[] { 0x48, 0x8B, 0x15 }, data + MessageOffset);
                emit(new byte[] { 0x48, 0x85, 0xD2 }); branch(new byte[] { 0x0F, 0x84 }, "allocationFailed");
                if (signedDelta)
                {
                    rip(new byte[] { 0x8B, 0x05 }, data + 40);
                    if (profile.DeltaStorageOffset == 0)
                        emit(new byte[] { 0x89, 0x42, (byte)profile.DeltaFieldOffset });
                    else
                    {
                        // Xbox stores authored message fields in a separate buffer.
                        emit(new byte[] { 0x4C, 0x8B, 0x82 }); emit(BitConverter.GetBytes(profile.DeltaStorageOffset));
                        emit(new byte[] { 0x4D, 0x85, 0xC0 }); branch(new byte[] { 0x0F, 0x84 }, "missingDeltaStorage");
                        emit(new byte[] { 0x41, 0x89, 0x80 }); emit(BitConverter.GetBytes(profile.DeltaFieldOffset));
                    }
                }
                rip(new byte[] { 0x48, 0x8D, 0x0D }, data + VariantOffset); call(module + profile.MakeVariant);
                rip(new byte[] { 0x48, 0x8B, 0x0D }, data + methodOffset); rip(new byte[] { 0x48, 0x8B, 0x15 }, data + 16);
                emit(new byte[] { 0x41, 0xB8, 1, 0, 0, 0 }); rip(new byte[] { 0x4C, 0x8D, 0x0D }, data + VariantOffset); call(module + profile.Invoke);
                rip(new byte[] { 0x48, 0x8D, 0x0D }, data + VariantOffset); call(module + profile.ReleaseVariant);
                rip(new byte[] { 0x48, 0x8B, 0x0D }, data + MessageOffset); call(module + profile.Release);
            };
            label("run");
            Action<string> branchIfAppearanceOnly = target =>
            {
                rip(new byte[] { 0x8B, 0x05 }, data + 8);
                emit(new byte[] { 0x83, 0xF8, AppearanceOnly });
                branch(new byte[] { 0x0F, 0x84 }, target);
            };
            branchIfAppearanceOnly("restoreAppearance");
            // Assist masks are a respawn floor, not a lower bound for explicit helper commands.
            // Restore this field before publishing completion, including allocation failures.
            rip(new byte[] { 0x48, 0x8B, 0x05 }, data + 144); emit(new byte[] { 0xC7, 0, 0, 0, 0, 0 });
            rip(new byte[] { 0x8B, 0x05 }, data + 8);
            emit(new byte[] { 0x83, 0xF8, 2 }); branch(new byte[] { 0x0F, 0x84 }, "restoreMask");
            emit(new byte[] { 0x85, 0xC0 }); branch(new byte[] { 0x0F, 0x84 }, "collect");
            rip(new byte[] { 0x8B, 0x05 }, data + 80); emit(new byte[] { 0x85, 0xC0 }); branch(new byte[] { 0x0F, 0x84 }, "decrement");
            // Stop the old expiry callback before ending invincibility.
            rip(new byte[] { 0x48, 0x8B, 0x0D }, data + 88);
            if (profile.StopTimer != 0) call(module + profile.StopTimer);
            else branch(new byte[] { 0xE8 }, "stopTimer");
            invoke(72, 64, false); // End invincibility using the game's own cleanup event.
            label("decrement");
            invoke(32, 24, true); // Signed delta: no damage animation or damage-immunity gate.
            invoke(56, 48, false); // Update the mask model and state after the decrement.
            branch(new byte[] { 0xE9 }, "success");
            label("restoreMask");
            invoke(32, 24, true);
            label("restoreAppearance");
            invoke(104, 96, false); // Ensure the mask exists without stopping the damage-immunity timer.
            invoke(120, 112, false); // Update its appearance without the full state cleanup.
            rip(new byte[] { 0x48, 0x8B, 0x05 }, data + 136); emit(new byte[] { 0x83, 0x38, 2 });
            branch(new byte[] { 0x0F, 0x82 }, "singleTint");
            invoke(168, 160, false); branch(new byte[] { 0xE9 }, "syncState");
            label("singleTint"); invoke(184, 176, false);
            label("syncState");
            branchIfAppearanceOnly("complete");
            // Mirror the refresh graph's currentState bookkeeping, without its timer-abort branch.
            // The count itself has already been changed by the signed-delta graph.
            rip(new byte[] { 0x48, 0x8B, 0x05 }, data + 136); emit(new byte[] { 0x8B, 0x10 });
            rip(new byte[] { 0x48, 0x8B, 0x05 }, data + 128); emit(new byte[] { 0x89, 0x10 });
            branch(new byte[] { 0xE9 }, "success");
            label("collect"); invoke(32, 24, false);
            Action restoreMinimum = () =>
            {
                rip(new byte[] { 0x8B, 0x15 }, data + 152);
                rip(new byte[] { 0x48, 0x8B, 0x05 }, data + 144); emit(new byte[] { 0x89, 0x10 });
            };
            label("success");
            restoreMinimum();
            label("complete");
            status(data + 4, 1); branch(new byte[] { 0xE9 }, "restore");
            label("changed"); status(data + 4, 2); branch(new byte[] { 0xE9 }, "restore");
            if (profile.DeltaStorageOffset != 0)
            {
                label("missingDeltaStorage");
                rip(new byte[] { 0x48, 0x8B, 0x0D }, data + MessageOffset); call(module + profile.Release);
            }
            label("allocationFailed");
            branchIfAppearanceOnly("reportFailure");
            restoreMinimum();
            label("reportFailure"); status(data + 4, 3);
            label("restore");
            for (int i = 0; i < 6; i++) emit(new byte[] { 0xF3, 0x0F, 0x6F, (byte)(0x44 + i * 8), 0x24, (byte)(0x20 + i * 16) });
            emit(new byte[] { 0x48, 0x81, 0xC4, 0xA8, 0, 0, 0, 0x41, 0x5B, 0x41, 0x5A, 0x41, 0x59, 0x41, 0x58, 0x5A, 0x59, 0x58, 0x9D });
            // Tail-call the original frame function with its arguments and caller's return address intact.
            long original = module + profile.DispatchCall + 5 + BitConverter.ToInt32(profile.DispatchOriginal, 1);
            emit(RuntimeCode.Jump(cave + code.Count, original));
            if (profile.StopTimer == 0)
            {
                label("stopTimer");
                emit(BuildTimerStop(cave + code.Count, module, profile));
            }
            var result = code.ToArray();
            foreach (var item in branches) BitConverter.GetBytes(labels[item.Item2] - item.Item1 - 4).CopyTo(result, item.Item1);
            return result;
        }

        private static byte[] BuildTimerStop(long address, long module, MaskEventProfile profile)
        {
            // Xbox inlines the native timer stop. The mask binding guards the missing abort callback at +0x30.
            var code = new RuntimeCode(address);
            code.Emit(0x53, 0x57, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0xF9);
            code.Emit(0x80, 0x7F, 0x4D, 0); code.Branch("clearTime", 0x0F, 0x84);
            code.Emit(0x48, 0x8D, 0x4F, 0x40); code.Call(module + profile.TimerHandleGetter);
            code.Emit(0x48, 0x8B, 0xD8, 0x48, 0x85, 0xDB); code.Branch("clearActive", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0xCB); code.Call(module + profile.TimerRetain);
            code.Emit(0x48, 0x8B, 0xCB, 0x48, 0x8B, 0xD7); code.Call(module + profile.TimerRemove);
            code.Label("clearActive"); code.Emit(0xC6, 0x47, 0x4D, 0);
            code.Emit(0x48, 0x8B, 0xCB); code.Call(module + profile.Release);
            code.Label("clearTime"); code.Emit(0xC7, 0x47, 0x50, 0, 0, 0, 0);
            code.Emit(0x48, 0x83, 0xC4, 0x28, 0x5F, 0x5B, 0xC3);
            return code.Finish();
        }
    }
}
