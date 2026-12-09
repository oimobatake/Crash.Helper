using System;
using System.Collections.Generic;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class PracticeRetryCommand
    {
        internal const int ResultOffset = 4;
        internal const int PacketSize = 65536;
        private const int CheckpointStore = 16, RewardAddress = 24, RewardBits = 32;
        private const int Spawner = 40, RemoveMethod = 48, SpawnMethod = 56, Used = 64, Pending = 72;
        private const int OverrideSlot = 80, Template = 88, PreviousOverride = 96, SpawnUsed = 104, BodySlot = 112;
        private const int CountSlot = 120, CountedSlot = 128, PreviousCount = 136;
        private const int SpawnerRestoreCount = 140, SpawnerRestoreOffset = 144, SpawnerRestoreSize = 16;
        private const int AssignHandle = 0xDF0B40;

        internal readonly List<RuntimeGuard> Guards = new List<RuntimeGuard>();
        internal readonly List<CheckpointSpawnerRestore> Spawners = new List<CheckpointSpawnerRestore>();
        internal long Store, RewardSlot, Script, Remove, Spawn, UsedFlag, PendingFlag;
        internal long Override, SpawnTemplate, OriginalOverride, SpawnUsedFlag, SpawnedBodySlot;
        internal long BoxCount, BoxCounted;
        internal uint OriginalCount;
        internal uint RewardsToClear;
        internal bool Completed { get; private set; }
        internal bool Succeeded { get; private set; }

        internal void Complete(bool succeeded)
        {
            Succeeded = succeeded;
            Completed = true;
        }

        internal byte[] Pack()
        {
            var packet = new byte[PacketSize];
            BitConverter.GetBytes(Store).CopyTo(packet, CheckpointStore);
            BitConverter.GetBytes(RewardSlot).CopyTo(packet, RewardAddress);
            BitConverter.GetBytes(RewardsToClear).CopyTo(packet, RewardBits);
            BitConverter.GetBytes(Script).CopyTo(packet, Spawner);
            BitConverter.GetBytes(Remove).CopyTo(packet, RemoveMethod);
            BitConverter.GetBytes(Spawn).CopyTo(packet, SpawnMethod);
            BitConverter.GetBytes(UsedFlag).CopyTo(packet, Used);
            BitConverter.GetBytes(PendingFlag).CopyTo(packet, Pending);
            BitConverter.GetBytes(Override).CopyTo(packet, OverrideSlot);
            BitConverter.GetBytes(SpawnTemplate).CopyTo(packet, Template);
            BitConverter.GetBytes(OriginalOverride).CopyTo(packet, PreviousOverride);
            BitConverter.GetBytes(SpawnUsedFlag).CopyTo(packet, SpawnUsed);
            BitConverter.GetBytes(SpawnedBodySlot).CopyTo(packet, BodySlot);
            BitConverter.GetBytes(BoxCount).CopyTo(packet, CountSlot);
            BitConverter.GetBytes(BoxCounted).CopyTo(packet, CountedSlot);
            BitConverter.GetBytes(OriginalCount).CopyTo(packet, PreviousCount);
            int restoreOffset = PacketSize - Spawners.Count * SpawnerRestoreSize;
            if (0x100 + Guards.Count * 24 > restoreOffset)
                throw new InvalidOperationException("The checkpoint restore data exceeds the practice command buffer.");
            BitConverter.GetBytes(Spawners.Count).CopyTo(packet, SpawnerRestoreCount);
            BitConverter.GetBytes(restoreOffset).CopyTo(packet, SpawnerRestoreOffset);
            for (int i = 0; i < Spawners.Count; i++)
            {
                int start = restoreOffset + i * SpawnerRestoreSize;
                BitConverter.GetBytes(Spawners[i].Address).CopyTo(packet, start);
                BitConverter.GetBytes(Spawners[i].Flags).CopyTo(packet, start + 8);
            }
            RuntimeCode.PackGuards(packet, Guards);
            return packet;
        }

        internal static void RequireFunctions(RuntimeMemory memory)
        {
            memory.Require(memory.Base + AssignHandle, new byte[] { 0x40, 0x53, 0x56, 0x57, 0x48, 0x83, 0xEC, 0x30, 0x48, 0x8B, 0xF2 });
            memory.Require(memory.Base + memory.Profile.MaskEvents.Invoke, new byte[] { 0x4C, 0x8B, 0xDC, 0x49, 0x89, 0x6B, 0x18 });
        }

        internal static void Emit(RuntimeCode code, long data, long module, GameMemoryProfile profile)
        {
            code.Guards(data, "return");
            EmitCheckpointSpawners(code, data);
            code.Rip(data + CheckpointStore, 0x48, 0x8B, 0x0D);
            code.Emit(0x48, 0x85, 0xC9);
            code.Branch("reward", 0x0F, 0x84);
            foreach (byte offset in new byte[] { 0x10, 0x18 })
            {
                code.Rip(data + CheckpointStore, 0x48, 0x8B, 0x0D);
                code.Emit(0x48, 0x83, 0xC1, offset, 0x33, 0xD2); // Assign nullptr to the native handle.
                code.Call(module + AssignHandle);
            }

            code.Label("reward");
            code.Rip(data + RewardAddress, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("rebuildCrate", 0x0F, 0x84);
            code.Rip(data + RewardBits, 0x8B, 0x0D);
            code.Emit(0xF7, 0xD1, 0x21, 0x08); // Clear only the rewards acquired during this visit.

            code.Label("rebuildCrate");
            code.Rip(data + SpawnMethod, 0x48, 0x8B, 0x0D);
            code.Emit(0x48, 0x85, 0xC9);
            code.Branch("practiceDone", 0x0F, 0x84);
            code.Rip(data + RemoveMethod, 0x48, 0x8B, 0x0D);
            code.Emit(0x48, 0x85, 0xC9);
            code.Branch("clearFlags", 0x0F, 0x84);
            InvokeGraph(code, data, module + profile.MaskEvents.Invoke);
            code.Label("clearFlags");
            code.Rip(data + BodySlot, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x83, 0x38, 0x00);
            code.Branch("return", 0x0F, 0x85);
            foreach (int flag in new[] { Used, Pending, SpawnUsed })
            {
                code.Rip(data + flag, 0x48, 0x8B, 0x05);
                code.Emit(0xC6, 0x00, 0x00);
            }
            code.Rip(data + OverrideSlot, 0x48, 0x8B, 0x0D);
            code.Rip(data + Template, 0x48, 0x8B, 0x15);
            code.Call(module + AssignHandle);
            code.Rip(data + SpawnMethod, 0x48, 0x8B, 0x0D);
            InvokeGraph(code, data, module + profile.MaskEvents.Invoke);
            code.Rip(data + OverrideSlot, 0x48, 0x8B, 0x0D);
            code.Rip(data + PreviousOverride, 0x48, 0x8B, 0x15);
            code.Call(module + AssignHandle);
            code.Rip(data + BodySlot, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x83, 0x38, 0x00);
            code.Branch("return", 0x0F, 0x84);
            code.Rip(data + CountSlot, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("practiceDone", 0x0F, 0x84);
            code.Rip(data + CountedSlot, 0x4C, 0x8B, 0x15);
            code.Emit(0x41, 0x80, 0x3A, 0x01); // The box still contributes to the level count.
            code.Branch("practiceDone", 0x0F, 0x85);
            code.Emit(0x8B, 0x08, 0x85, 0xC9);
            code.Branch("uncount", 0x0F, 0x8E);
            code.Rip(data + PreviousCount, 0x3B, 0x0D);
            code.Branch("uncount", 0x0F, 0x85);
            code.Emit(0xFF, 0x08); // Undo one broken box if the game's graph did not already do it.
            code.Label("uncount");
            code.Emit(0x41, 0xC6, 0x02, 0x00);
            code.Label("practiceDone");
            code.RipImmediate(data + ResultOffset, 1, 0xC7, 0x05);
        }

        private static void EmitCheckpointSpawners(RuntimeCode code, long data)
        {
            code.Rip(data + SpawnerRestoreCount, 0x44, 0x8B, 0x15); // r10d = entry count
            code.Emit(0x45, 0x85, 0xD2);
            code.Branch("spawnersRestored", 0x0F, 0x84);
            code.Rip(data, 0x4C, 0x8D, 0x0D);
            code.Rip(data + SpawnerRestoreOffset, 0x8B, 0x05);
            code.Emit(0x49, 0x01, 0xC1); // r9 points to the first restore entry.
            code.Label("restoreSpawner");
            code.Emit(0x49, 0x8B, 0x01, 0x41, 0x8B, 0x49, 0x08, 0x89, 0x08);
            code.Emit(0x49, 0x83, 0xC1, SpawnerRestoreSize, 0x41, 0xFF, 0xCA);
            code.Branch("restoreSpawner", 0x0F, 0x85);
            code.Label("spawnersRestored");
        }

        private static void InvokeGraph(RuntimeCode code, long data, long invoke)
        {
            code.Rip(data + Spawner, 0x48, 0x8B, 0x15);
            code.Emit(0x45, 0x33, 0xC0, 0x45, 0x33, 0xC9);
            code.Call(invoke);
        }
    }

    internal readonly struct CheckpointSpawnerRestore
    {
        internal readonly long Address;
        internal readonly uint Flags;

        internal CheckpointSpawnerRestore(long address, uint flags)
        {
            Address = address;
            Flags = flags;
        }
    }
}
