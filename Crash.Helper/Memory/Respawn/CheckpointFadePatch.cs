using System;
using System.Linq;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class CheckpointFadePatch : IDisposable
    {
        private const int NativeRespawnSetup = 0x56B060;
        private const int NativeScreenFade = 0x168560;
        private const float ShortFadeOutSeconds = 0.05f;
        private static readonly int[] Sites = { 0x499F58, 0x53175C, 0x11D90E };
        private static readonly byte[][] Original =
        {
            new byte[] { 0xE8, 0x03, 0x11, 0x0D, 0x00 },
            new byte[] { 0xE8, 0xFF, 0x6D, 0xC3, 0xFF },
            new byte[] { 0x89, 0x41, 0x70, 0x89, 0x41, 0x74 }
        };
        private readonly RuntimeMemory memory;
        private readonly long state;
        private readonly byte[][] replacement = new byte[Sites.Length][];
        private bool installed;

        internal CheckpointFadePatch(RuntimeMemory memory)
        {
            this.memory = memory;
            RequireOriginal();
            long cave = memory.Allocate(memory.Base + Sites[0]);
            state = cave + 4096;
            long phase = state + 4, owner = state + 8;
            long scene = memory.Base + 0x1A5C6E8;

            var code = new RuntimeCode(cave);
            replacement[0] = Redirect(0, code.Address, call: true);
            code.Emit(0x83, 0x79, 0x38, 0x00); // Only a new request can own the screen fade.
            code.Branch("setup", 0x0F, 0x85);
            code.Emit(0x48, 0x83, 0xEC, 0x38);
            code.Emit(0x48, 0x89, 0x4C, 0x24, 0x20);
            code.Rip(memory.Base + NativeRespawnSetup, 0xE8);
            code.Emit(0x48, 0x8B, 0x4C, 0x24, 0x20);
            code.Emit(0x48, 0x83, 0xC4, 0x38);
            code.Emit(0x83, 0x79, 0x38, 0x01); // Accepted by native setup.
            code.Branch("setupDone", 0x0F, 0x85);
            code.Emit(0x83, 0x79, 0x5C, 0x04); // Checkpoint respawn.
            code.Branch("setupDone", 0x0F, 0x85);
            code.Emit(0x80, 0xB9); code.Int(0xD0); code.Emit(0x01);
            code.Branch("setupDone", 0x0F, 0x85);
            code.RipImmediate(state, 1, 0x81, 0x3D);
            code.Branch("setupDone", 0x0F, 0x85);
            // Shorten the standard fade-out while still letting the game reach full black internally.
            code.Emit(0x81, 0xB9); code.Int(0x80); code.Int(0x3F800000);
            code.Branch("register", 0x0F, 0x85);
            code.Emit(0xC7, 0x81); code.Int(0x80); code.Emit(BitConverter.GetBytes(ShortFadeOutSeconds));
            code.Label("register");
            code.Rip(owner, 0x48, 0x89, 0x0D);
            code.Rip(scene, 0x48, 0x8B, 0x05);
            code.Rip(state + 16, 0x48, 0x89, 0x05);
            code.Rip(scene + 8, 0x48, 0x8B, 0x05);
            code.Rip(state + 24, 0x48, 0x89, 0x05);
            code.RipImmediate(phase, 1, 0xC7, 0x05);
            code.Label("setupDone");
            code.Emit(0xC3);
            code.Label("setup");
            code.Rip(memory.Base + NativeRespawnSetup, 0xE9);

            replacement[1] = Redirect(1, code.Address, call: true);
            code.Rip(owner, 0x48, 0x3B, 0x3D); // RDI owns the native fade-in request.
            code.Branch("fadeIn", 0x0F, 0x85);
            code.RipImmediate(phase, 1, 0x81, 0x3D);
            code.Branch("fadeIn", 0x0F, 0x85);
            code.RipImmediate(phase, 2, 0xC7, 0x05);
            code.Label("fadeIn");
            code.Rip(memory.Base + NativeScreenFade, 0xE9);

            replacement[2] = Redirect(2, code.Address, call: false);
            code.Emit(0x9C, 0x41, 0x52); // Preserve flags and R10 around the color write.
            code.RipImmediate(phase, 0, 0x81, 0x3D);
            code.Branch("draw", 0x0F, 0x84);
            code.Rip(memory.Base + 0x1A8FEB8, 0x4C, 0x8B, 0x15); // CGuiManager.
            code.Emit(0x4D, 0x85, 0xD2);
            code.Branch("draw", 0x0F, 0x84);
            code.Emit(0x4D, 0x3B, 0x82); code.Int(0xA8); // Only its main screen fade can be masked.
            code.Branch("draw", 0x0F, 0x85);
            code.Rip(scene, 0x4C, 0x8B, 0x15);
            code.Rip(state + 16, 0x4C, 0x3B, 0x15);
            code.Branch("clear", 0x0F, 0x85);
            code.Rip(scene + 8, 0x4C, 0x8B, 0x15);
            code.Rip(state + 24, 0x4C, 0x3B, 0x15);
            code.Branch("clear", 0x0F, 0x85);
            code.RipImmediate(phase, 2, 0x81, 0x3D);
            code.Branch("transparent", 0x0F, 0x85);
            code.Emit(0x41, 0x83, 0x78, 0x1C, 0x00); // The game's fade has reached zero.
            code.Branch("clear", 0x0F, 0x8E);
            code.Label("transparent");
            code.Emit(0x25); code.Int(0x00FFFFFF); // Clear alpha in the packed sprite color only.
            code.Branch("draw", 0xE9);
            code.Label("clear");
            code.RipImmediate(phase, 0, 0xC7, 0x05);
            code.RipImmediate(owner, 0, 0x48, 0xC7, 0x05);
            code.Label("draw");
            code.Emit(0x41, 0x5A, 0x9D);
            long drawOriginal = code.Address;
            code.Emit(Original[2]);
            code.Rip(memory.Base + Sites[2] + Original[2].Length, 0xE9);
            memory.Write(cave, code.Finish());
            memory.Protect(cave);

            memory.WhilePaused(() =>
            {
                RequireOriginal();
                memory.Write(state, BitConverter.GetBytes(1));
                long drawSite = memory.Base + Sites[2];
                ProcessNative.RelocateThreads(memory.Process, rip => rip == drawSite + 3 ? drawOriginal + 3 : rip);
                try
                {
                    for (int i = Sites.Length - 1; i >= 0; i--)
                        memory.WriteCode(memory.Base + Sites[i], replacement[i]);
                    installed = true;
                }
                catch
                {
                    memory.Write(state, new byte[32]);
                    RestoreSites(validate: false);
                    throw;
                }
            });
        }

        private byte[] Redirect(int index, long target, bool call)
        {
            byte[] bytes = RuntimeCode.Jump(memory.Base + Sites[index], target, Original[index].Length);
            if (call) bytes[0] = 0xE8;
            return bytes;
        }

        private void RequireOriginal()
        {
            for (int i = 0; i < Sites.Length; i++)
                memory.Require(memory.Base + Sites[i], Original[i]);
        }

        private void Restore(int index, bool validate)
        {
            long address = memory.Base + Sites[index];
            if (validate)
            {
                if (memory.Read(address, Original[index].Length).SequenceEqual(Original[index])) return;
                memory.Require(address, replacement[index]);
            }
            memory.WriteCode(address, Original[index]);
        }

        private void RestoreSites(bool validate)
        {
            try { Restore(0, validate); }
            finally
            {
                try { Restore(1, validate); }
                finally { Restore(2, validate); }
            }
        }

        public void Dispose()
        {
            if (!installed || memory.Process.HasExited) return;
            memory.WhilePaused(() =>
            {
                memory.Write(state, new byte[32]);
                RestoreSites(validate: true);
                installed = false;
            });
        }
    }
}
