using System;
using System.Collections.Generic;
using System.Linq;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Position
{
    // Filter entity and collision motion writes on frozen axes. Helper teleports have a scoped bypass.
    internal sealed class PositionWriteFilter : IDisposable
    {
        private readonly RuntimeMemory memory;
        private readonly long allocation, header;
        private readonly byte[][] jumps, original;
        private PlayerBinding published;
        private int publishedMask;
        private readonly byte[] packet = new byte[4096];
        private bool installed;
        private const int PhysicsStore = 2;
        private const int CodePages = 3;
        private int[] Hooks => memory.Profile.PositionStores;
        private static readonly byte[][] EntityStores = {
            new byte[] { 0xF2, 0x0F, 0x10, 2, 0xF2, 0x0F, 0x11, 0x41, 0x20, 0x8B, 0x42, 8, 0x89, 0x41, 0x28 },
            new byte[] { 0x8B, 0x44, 0x24, 0x28, 0xF2, 0x0F, 0x10, 0x44, 0x24, 0x20, 0xF2, 0x0F, 0x11, 0x43, 0x20, 0x89, 0x43, 0x28 }
        };

        internal PositionWriteFilter(RuntimeMemory memory, long dispatcher, int thread)
        {
            this.memory = memory;
            jumps = new byte[Hooks.Length][];
            var physicsStore = new RuntimeCode(Hooks[PhysicsStore]);
            physicsStore.Emit(0x0F, 0x29, 0x06);
            physicsStore.Rip(memory.Profile.PhysicsStoreCall, 0xE8);
            original = new[] { EntityStores[0], EntityStores[1], physicsStore.Finish() };
            for (int i = 0; i < Hooks.Length; i++) memory.Require(memory.Base + Hooks[i], original[i]);
            allocation = memory.Allocate(memory.Base + Hooks[0], (CodePages + 4) * 4096);
            header = allocation + CodePages * 4096;
            for (int i = 0; i < Hooks.Length; i++)
            {
                long code = allocation + i * 4096L;
                memory.Write(code, Build(code, header, memory.Base, dispatcher, thread, i)); memory.Protect(code);
                jumps[i] = RuntimeCode.Jump(memory.Base + Hooks[i], code, original[i].Length);
            }
        }

        private void Install()
        {
            if (installed) return;
            memory.WhilePaused(() =>
            {
                for (int i = 0; i < Hooks.Length; i++) memory.Require(memory.Base + Hooks[i], original[i]);
                // Preserve in-flight instruction boundaries through the relocated originals.
                ProcessNative.RelocateThreads(memory.Process, rip =>
                {
                    for (int i = 0; i < Hooks.Length; i++)
                    {
                        long offset = rip - memory.Base - Hooks[i];
                        if (offset > 0 && offset < original[i].Length) return allocation + i * 4096L + 0xF00 + offset;
                    }
                    return rip;
                });
                int count = 0;
                installed = true;
                try { for (; count < Hooks.Length; count++) memory.WriteCode(memory.Base + Hooks[count], jumps[count]); }
                catch { for (int i = 0; i <= count && i < Hooks.Length; i++) memory.WriteCode(memory.Base + Hooks[i], original[i]); installed = false; throw; }
            });
        }

        private byte[] Build(long cave, long header, long module, long dispatcher, int thread, int kind)
        {
            if (kind == PhysicsStore) return BuildPhysicsStore(cave, header, module, dispatcher, thread);
            var c = new RuntimeCode(cave); c.Save(); c.Emit(0x53);
            // Only the helper's main-thread teleport may bypass the writer filter.
            c.RipImmediate(dispatcher, 2, 0x81, 0x3D); c.Branch("beginClaim", 0x0F, 0x85);
            c.Emit(0x65, 0x81, 0x3C, 0x25, 0x48, 0, 0, 0); c.Int(thread); c.Branch("fallback", 0x0F, 0x84);
            // R11 is saved by RuntimeCode.Save. Never spin indefinitely on a preempted writer.
            c.Label("beginClaim"); c.Emit(0x41, 0xBB); c.Int(64);
            c.Label("claim");
            c.Rip(header, 0x48, 0x8B, 0x1D); c.Emit(0x48, 0x85, 0xDB); c.Branch("fallback", 0x0F, 0x84);
            if (kind == 0) c.Emit(0x49, 0x89, 0xC8); // R8 = entity; RDX = source XYZ.
            else c.Emit(0x4C, 0x8B, 0x84, 0x24, 0, 0, 0, 0, 0x48, 0x8D, 0x94, 0x24, 0x10, 1, 0, 0);
            // The saved RBX at [RSP] is the world setter's entity.
            c.Data(16, 0x4C, 0x3B, 0x05); c.Branch("entity", 0x0F, 0x84);
            c.Data(24, 0x4C, 0x3B, 0x05); c.Branch("fallback", 0x0F, 0x85);
            c.Label("entity");
            c.Emit(0x31, 0xC0); c.Rip(header + 8, 0xF0, 0x48, 0x0F, 0xB1, 0x1D); c.Branch("busy", 0x0F, 0x85);
            c.Rip(header, 0x48, 0x3B, 0x1D); c.Branch("retry", 0x0F, 0x85);
            // A slot may have been recycled between the fast rejection test and the claim.
            c.Data(16, 0x4C, 0x3B, 0x05); c.Branch("ownedEntity", 0x0F, 0x84);
            c.Data(24, 0x4C, 0x3B, 0x05); c.Branch("releaseFallback", 0x0F, 0x85);
            c.Label("ownedEntity");
            // Attached heroes keep their local animation; their unattached movement owner is filtered.
            c.Emit(0x49, 0x83, 0x78, 0x10, 0); c.Branch("releaseFallback", 0x0F, 0x85);
            c.Guards(0, "releaseFallback", true);
            for (int axis = 0; axis < 3; axis++)
            {
                c.DataImmediate(8, 1 << axis, 0xF7, 0x05); c.Branch("axis" + axis, 0x0F, 0x85);
                c.Emit(0x8B, 0x42, (byte)(axis * 4), 0x41, 0x89, 0x40, (byte)(0x20 + axis * 4));
                c.Label("axis" + axis);
            }
            c.Rip(header + 16 + kind * 8, 0xFF, 0x05);
            c.Emit(0x31, 0xC0); c.Rip(header + 8, 0x48, 0x89, 0x05);
            c.Emit(0x5B); c.Restore();
            if (kind == 0) c.Emit(0xF2, 0x0F, 0x10, 2, 0x8B, 0x42, 8);
            else c.Emit(0x8B, 0x44, 0x24, 0x28, 0xF2, 0x0F, 0x10, 0x44, 0x24, 0x20);
            c.Emit(RuntimeCode.Jump(c.Address, module + Hooks[kind] + original[kind].Length));
            c.Label("retry"); c.Emit(0x31, 0xC0); c.Rip(header + 8, 0x48, 0x89, 0x05); c.Branch("busy", 0xE9);
            c.Label("busy"); c.Emit(0xF3, 0x90, 0x41, 0xFF, 0xCB); c.Branch("claim", 0x0F, 0x85);
            c.Branch("fallback", 0xE9);
            c.Label("releaseFallback"); c.Emit(0x31, 0xC0); c.Rip(header + 8, 0x48, 0x89, 0x05);
            c.Label("fallback"); c.Emit(0x5B); c.Restore(); c.Emit(original[kind]);
            c.Emit(RuntimeCode.Jump(c.Address, module + Hooks[kind] + original[kind].Length));
            var result = c.Finish(); Array.Resize(ref result, 4096);
            original[kind].CopyTo(result, 0xF00);
            RuntimeCode.Jump(cave + 0xF00 + original[kind].Length, module + Hooks[kind] + original[kind].Length).CopyTo(result, 0xF00 + original[kind].Length);
            return result;
        }

        private byte[] BuildPhysicsStore(long cave, long header, long module, long dispatcher, int thread)
        {
            long hook = module + Hooks[PhysicsStore];
            var c = new RuntimeCode(cave);
            c.Save(); c.Emit(0x53);
            // A helper teleport must still move the collision body when editing a frozen axis.
            c.RipImmediate(dispatcher, 2, 0x81, 0x3D); c.Branch("beginClaim", 0x0F, 0x85);
            c.Emit(0x65, 0x81, 0x3C, 0x25, 0x48, 0, 0, 0); c.Int(thread); c.Branch("original", 0x0F, 0x84);
            // R11 is saved by RuntimeCode.Save. Never spin indefinitely on a preempted writer.
            c.Label("beginClaim"); c.Emit(0x41, 0xBB); c.Int(64);
            c.Label("claim");
            c.Rip(header, 0x48, 0x8B, 0x1D); c.Emit(0x48, 0x85, 0xDB); c.Branch("original", 0x0F, 0x84);
            // RSI points to the solver motion for either the player or the controlled ride.
            c.Data(32, 0x48, 0x3B, 0x35); c.Branch("body", 0x0F, 0x84);
            c.Data(40, 0x48, 0x3B, 0x35); c.Branch("original", 0x0F, 0x85);
            c.Label("body");
            c.Emit(0x31, 0xC0); c.Rip(header + 8, 0xF0, 0x48, 0x0F, 0xB1, 0x1D); c.Branch("busy", 0x0F, 0x85);
            c.Rip(header, 0x48, 0x3B, 0x1D); c.Branch("retry", 0x0F, 0x85);
            c.Data(32, 0x48, 0x3B, 0x35); c.Branch("ownedBody", 0x0F, 0x84);
            c.Data(40, 0x48, 0x3B, 0x35); c.Branch("release", 0x0F, 0x85);
            c.Label("ownedBody");
            c.Guards(0, "release", true);
            for (int axis = 0; axis < 3; axis++)
            {
                c.DataImmediate(8, 1 << axis, 0xF7, 0x05); c.Branch("physicsAxis" + axis, 0x0F, 0x84);
                // Preserve the frozen lane from the current body and the other lanes from XMM0.
                c.Emit(0x8B, 0x46, (byte)(axis * 4), 0x89, 0x44, 0x24, (byte)(0x28 + axis * 4));
                // The solver also uses this copy when updating its collision partitions.
                c.Emit(0x89, 0x45, unchecked((byte)(-0x30 + axis * 4)));
                c.Label("physicsAxis" + axis);
            }
            c.Branch("release", 0xE9);
            c.Label("busy"); c.Emit(0xF3, 0x90, 0x41, 0xFF, 0xCB); c.Branch("claim", 0x0F, 0x85);
            c.Branch("original", 0xE9);
            c.Label("retry"); c.Emit(0x31, 0xC0); c.Rip(header + 8, 0x48, 0x89, 0x05); c.Branch("busy", 0xE9);
            c.Label("release"); c.Emit(0x31, 0xC0); c.Rip(header + 8, 0x48, 0x89, 0x05);
            c.Label("original"); c.Emit(0x5B); c.Restore();
            c.Emit(RuntimeCode.Jump(c.Address, cave + 0xF00));
            var relocatedStore = new RuntimeCode(cave + 0xF00);
            relocatedStore.Emit(0x0F, 0x29, 0x06);
            relocatedStore.Rip(module + memory.Profile.PhysicsStoreCall, 0xE8);
            relocatedStore.Emit(RuntimeCode.Jump(relocatedStore.Address, hook + original[PhysicsStore].Length));
            var result = c.Finish();
            Array.Resize(ref result, 4096);
            relocatedStore.Finish().CopyTo(result, 0xF00);
            return result;
        }

        internal void Configure(PlayerBinding binding, bool[] axes)
        {
            int mask = 0; for (int i = 0; i < 3; i++) if (axes[i]) mask |= 1 << i;
            if (binding == null || !binding.Writable || mask == 0) { Dispose(); return; }
            // Player() returns the same immutable binding while all ownership guards still match.
            if (ReferenceEquals(binding, published) && publishedMask == mask) return;
            var bytes = packet;
            BitConverter.GetBytes(mask).CopyTo(bytes, 8);
            BitConverter.GetBytes(binding.Actor).CopyTo(bytes, 16); BitConverter.GetBytes(binding.Driver).CopyTo(bytes, 24);
            BitConverter.GetBytes(binding.PhysicsMotion).CopyTo(bytes, 32);
            BitConverter.GetBytes(binding.DriverPhysicsMotion).CopyTo(bytes, 40);
            RuntimeCode.PackGuards(bytes, binding.Guards);
            if (!memory.Matches(binding.Guards)) { Dispose(); return; }
            Install();
            long first = header + 4096;
            long slot = first + RuntimeCode.SelectSlot(first, memory.Number(header), memory.Number(header + 8)) * 4096L;
            memory.Write(slot, bytes); memory.Write(header, BitConverter.GetBytes(slot)); published = binding; publishedMask = mask;
        }
        internal void Clear() { if (published == null) return; memory.Write(header, new byte[8]); published = null; }
        public void Dispose()
        {
            if (!installed || memory.Process.HasExited) return;
            Clear();
            memory.WhilePaused(() =>
            {
                var restore = new bool[Hooks.Length];
                for (int i = 0; i < Hooks.Length; i++)
                {
                    long address = memory.Base + Hooks[i];
                    if (System.Linq.Enumerable.SequenceEqual(memory.Read(address, original[i].Length), original[i])) continue;
                    memory.Require(address, jumps[i]);
                    restore[i] = true;
                }
                ProcessNative.RelocateThreads(memory.Process, rip =>
                {
                    for (int i = 0; i < Hooks.Length; i++)
                        if (restore[i] && rip > memory.Base + Hooks[i] && rip < memory.Base + Hooks[i] + original[i].Length)
                            return memory.Base + Hooks[i] + original[i].Length;
                    return rip;
                });
                for (int i = 0; i < Hooks.Length; i++) if (restore[i]) memory.WriteCode(memory.Base + Hooks[i], original[i]);
                installed = false;
            });
        }
    }
}
