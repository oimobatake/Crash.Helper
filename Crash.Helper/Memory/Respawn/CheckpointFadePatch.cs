using System;
using System.Linq;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class RespawnMemoryProfile
    {
        internal int ScreenFade { get; private set; }
        internal int ScriptPositionSetter { get; private set; }
        internal int ScriptPositionSetterBody { get; private set; }
        internal int[] Sites { get; private set; }
        internal byte[] PositionStore { get; private set; }
        internal byte[] PositionCall { get; private set; }
        internal bool FadeOwnerInRsi { get; private set; }
        internal int EntityManager { get; private set; }
        internal int BonusCountHook { get; private set; }
        internal int BonusCountSetter { get; private set; }
        internal int BonusDelayAction { get; private set; }
        internal int TimerVtable { get; private set; }
        internal int VectorNodeVtable { get; private set; }
        internal int DynamicObjectVtable { get; private set; }
        internal int StateMachineVtable { get; private set; }
        internal int ModifierVtable { get; private set; }
        internal int ClipVtable { get; private set; }

        internal static readonly RespawnMemoryProfile Steam = new RespawnMemoryProfile
        {
            ScreenFade = 0x168560, ScriptPositionSetter = 0x45B490,
            Sites = new[] { 0x56B431, 0x53175C, 0x11D90E, 0xCBA1BD },
            PositionStore = new byte[] { 0xF3, 0x0F, 0x11, 0x64, 0x24, 0x28 },
            PositionCall = new byte[] { 0xFF, 0x54, 0x24, 0x38 },
            EntityManager = 0x1A74BF8, BonusCountHook = 0xCB56CC, BonusCountSetter = 0xCB7FA0, BonusDelayAction = 0xFAF80,
            TimerVtable = 0x17610B8, VectorNodeVtable = 0x15B0600, DynamicObjectVtable = 0x17B79F0,
            StateMachineVtable = 0x181ABD8, ModifierVtable = 0x181E498, ClipVtable = 0x181B348
        };
        internal static readonly RespawnMemoryProfile Xbox = new RespawnMemoryProfile
        {
            ScreenFade = 0x15A7D0, ScriptPositionSetter = 0xBDB570, ScriptPositionSetterBody = 0xBDB3D0,
            Sites = new[] { 0x55C1C7, 0x51F846, 0x10C639, 0xC91E8B },
            PositionStore = new byte[] { 0xF2, 0x0F, 0x11, 0x4C, 0x24, 0x20 },
            PositionCall = new byte[] { 0xFF, 0xD0 }, FadeOwnerInRsi = true,
            EntityManager = 0x1A9CC28, BonusCountHook = 0xC8CD6C, BonusCountSetter = 0xC8F670, BonusDelayAction = 0xEB970,
            TimerVtable = 0x1784370, VectorNodeVtable = 0x15C48D8,
            StateMachineVtable = 0x1845928, ModifierVtable = 0x1849218, ClipVtable = 0x1846098
        };
    }

    internal sealed class CheckpointFadePatch : IDisposable
    {
        private const float ShortFadeOutSeconds = 0.05f;
        private readonly RuntimeMemory memory;
        private readonly RespawnMemoryProfile profile;
        private readonly byte[][] original, replacement;
        private readonly long state, drawOriginal;
        private const int DeathPositionOffset = 32;
        private const int DeathPositionWritersOffset = 32;
        private const int DeathPositionWriterCount = 8;
        private const int DeathPositionBytes = DeathPositionWritersOffset + DeathPositionWriterCount * 8;
        // Each slot has an enable bit and a pending bit. Disabled slots stay zero.
        private const int Armed = 1, Pending = Armed | 2;
        private const int FlagOffset = DeathPositionOffset + DeathPositionBytes;
        private const int StateBytes = FlagOffset + 2 * sizeof(int);
        private static readonly byte[] ArmedBytes = BitConverter.GetBytes(Armed);
        private static readonly byte[] DisabledBytes = new byte[sizeof(int)];
        private long AutoRestartFlag => state + FlagOffset;
        private long DeathResetFlag => AutoRestartFlag + sizeof(int);
        private bool installed, instant;
        internal bool ObservingOnly => installed && !instant;

        internal CheckpointFadePatch(RuntimeMemory memory)
        {
            this.memory = memory;
            profile = memory.Profile.Respawn;
            original = new[]
            {
                new byte[] { 0xC7, 0x46, 0x38, 0x01, 0x00, 0x00, 0x00 }, // Accepted request: [RSI + 0x38] = 1.
                CallInstruction(profile.Sites[1], profile.ScreenFade),
                new byte[] { 0x89, 0x41, 0x70, 0x89, 0x41, 0x74 },
                profile.PositionStore
            };
            replacement = new byte[profile.Sites.Length][];
            memory.Require(memory.Base + profile.Sites[0], original[0]);
            long cave = memory.Allocate(memory.Base + profile.Sites[0]);
            state = cave + 4096;
            long phase = state + 4, owner = state + 8;
            long scene = memory.Base + memory.Profile.CurrentLevel[0] + 8;

            var code = new RuntimeCode(cave);
            // Ordinary deaths and boundary recovery enter setup through different callers.
            // Both commit the same idle-to-request transition after initializing the fade.
            replacement[0] = Redirect(0, code.Address, call: false);
            code.Emit(original[0]);
            code.Emit(0x9C, 0x50, 0x51); // Preserve flags, RAX and RCX across the inline check.
            code.Emit(0x48, 0x8B, 0xCE); // RSI is the accepted respawn component on both builds.
            code.Emit(0x83, 0x79, 0x5C, 0x04); // Checkpoint respawn.
            code.Branch("setupDone", 0x0F, 0x85);
            code.RipImmediate(state, 0, 0x81, 0x3D);
            code.Branch("setupDone", 0x0F, 0x84);
            // Never claim a checkpoint fade while loading or switching stages.
            code.Rip(memory.Base + memory.Profile.Restart.StreamingManager, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("setupDone", 0x0F, 0x84);
            code.Emit(0xF7, 0x40, 0x28); code.Int(0xFF00FF);
            code.Branch("setupDone", 0x0F, 0x85);
            var loading = memory.Profile.Loading;
            code.Rip(memory.Base + loading[0], 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("setupDone", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x80); code.Int(loading[1]);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("setupDone", 0x0F, 0x84);
            code.Emit(0x80, 0xB8); code.Int(loading[2]); code.Emit(0);
            code.Branch("setupDone", 0x0F, 0x85);
            // Reset the position writers for Instant Respawn even on a non-fading request.
            code.RipImmediate(state, 1, 0x81, 0x3D);
            code.Branch("setupFade", 0x0F, 0x85);
            code.Rip(state + DeathPositionOffset + 8, 0x48, 0x3B, 0x0D);
            code.Branch("setupFade", 0x0F, 0x85);
            for (int i = 0; i < DeathPositionWriterCount; i++)
                code.RipImmediate(DeathPositionWriter(i), 0, 0x48, 0xC7, 0x05);
            code.Label("setupFade");
            code.Emit(0x80, 0xB9); code.Int(0xD0); code.Emit(0x01);
            code.Branch("setupDone", 0x0F, 0x85);
            // Publish only to armed consumers. Never overwrite a concurrent disable.
            code.Emit(0x52, 0xBA); code.Int(Pending); // Save RDX and load the desired value.
            EmitFlag(code, AutoRestartFlag);
            EmitFlag(code, DeathResetFlag);
            code.Emit(0x5A);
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
            code.Emit(0x59, 0x58, 0x9D);
            code.Rip(memory.Base + profile.Sites[0] + original[0].Length, 0xE9);

            replacement[1] = Redirect(1, code.Address, call: true);
            code.Rip(owner, 0x48, 0x3B, profile.FadeOwnerInRsi ? (byte)0x35 : (byte)0x3D);
            code.Branch("fadeIn", 0x0F, 0x85);
            code.RipImmediate(phase, 1, 0x81, 0x3D);
            code.Branch("fadeIn", 0x0F, 0x85);
            code.RipImmediate(phase, 2, 0xC7, 0x05);
            code.Label("fadeIn");
            code.Rip(memory.Base + profile.ScreenFade, 0xE9);

            replacement[2] = Redirect(2, code.Address, call: false);
            code.Emit(0x9C, 0x41, 0x52); // Preserve flags and R10 around the color write.
            code.RipImmediate(phase, 0, 0x81, 0x3D);
            code.Branch("draw", 0x0F, 0x84);
            code.Rip(memory.Base + memory.Profile.Loading[0], 0x4C, 0x8B, 0x15); // CGuiManager.
            code.Emit(0x4D, 0x85, 0xD2);
            code.Branch("draw", 0x0F, 0x84);
            code.Emit(0x4D, 0x3B, 0x82); code.Int(0xA8); // Only its main screen fade can be masked.
            code.Branch("draw", 0x0F, 0x85);
            // A same-map reload can cancel the checkpoint before its fade-in callback.
            // The map name survives that transition, but the fade owner does not.
            code.Rip(memory.Base + memory.Profile.Restart.StreamingManager, 0x4C, 0x8B, 0x15);
            code.Emit(0x4D, 0x85, 0xD2);
            code.Branch("clear", 0x0F, 0x84);
            code.Emit(0x41, 0xF7, 0x42, 0x28, 0xFF, 0x00, 0xFF, 0x00);
            code.Branch("clear", 0x0F, 0x85);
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
            drawOriginal = code.Address;
            code.Emit(original[2]);
            code.Rip(memory.Base + profile.Sites[2] + original[2].Length, 0xE9);

            replacement[3] = Redirect(3, code.Address, call: false);
            EmitDeathPositionProtection(code, scene);
            memory.Write(cave, code.Finish());
            memory.Protect(cave);
        }

        private static void EmitFlag(RuntimeCode code, long address)
        {
            code.Emit(0xB8); code.Int(Armed);
            code.Rip(address, 0xF0, 0x0F, 0xB1, 0x15); // lock cmpxchg [rip + displacement], edx
        }

        internal void ConfigureFlags(bool autoRestart, bool deathReset)
        {
            ConfigureFlag(AutoRestartFlag, autoRestart);
            ConfigureFlag(DeathResetFlag, deathReset);
        }

        private void ConfigureFlag(long address, bool enabled)
        {
            // Reconfiguring one option must preserve a pending request for the other.
            bool armed = (memory.Number(address, sizeof(int)) & Armed) != 0;
            if (armed != enabled)
                memory.Write(address, enabled ? ArmedBytes : DisabledBytes);
        }

        internal bool TakeFlag(RuntimeMemory reader, bool autoRestart)
        {
            long address = autoRestart ? AutoRestartFlag : DeathResetFlag;
            if (reader.Number(address, sizeof(int)) != Pending) return false;
            reader.Write(address, ArmedBytes);
            return true;
        }

        internal void Install(bool instantRespawn)
        {
            if (installed) return;
            memory.WhilePaused(() =>
            {
                RequireOriginal(instantRespawn);
                instant = instantRespawn;
                memory.Write(state, BitConverter.GetBytes(instant ? 1 : 2));
                if (instant)
                {
                    long drawSite = memory.Base + profile.Sites[2];
                    ProcessNative.RelocateThreads(memory.Process, rip => rip == drawSite + 3 ? drawOriginal + 3 : rip);
                }
                installed = true;
                try
                {
                    for (int i = instant ? profile.Sites.Length - 1 : 0; i >= 0; i--)
                        memory.WriteCode(memory.Base + profile.Sites[i], replacement[i]);
                }
                catch
                {
                    memory.Write(state, new byte[StateBytes]);
                    RestoreSites(validate: false);
                    installed = false;
                    throw;
                }
            });
        }

        private long DeathPositionWriter(int index) => state + DeathPositionOffset + DeathPositionWritersOffset + index * 8;

        internal static byte[] CallInstruction(int site, int target)
        {
            var original = new RuntimeCode(site);
            original.Rip(target, 0xE8);
            return original.Finish();
        }

        private void EmitDeathPositionProtection(RuntimeCode code, long scene)
        {
            long binding = state + DeathPositionOffset;
            long nativeSet = memory.Base + profile.Sites[3] + original[3].Length;
            // Remember position accessors used before the teleport so only those scripts
            // can be prevented from undoing it. New respawn scripts retain their writes.
            code.Emit(0x9C, 0x50, 0x41, 0x52);
            code.Rip(binding, 0x48, 0x3B, 0x0D); // RCX is the actor.
            code.Branch("setPosition", 0x0F, 0x85);
            bool setterInRax = profile.ScriptPositionSetterBody != 0;
            byte setterSlot = setterInRax ? (byte)0x08 : (byte)0x50;
            code.Rip(memory.Base + profile.ScriptPositionSetter, 0x48, 0x8D, 0x05);
            code.Emit(0x48, 0x39, 0x44, 0x24, setterSlot);
            if (setterInRax)
            {
                code.Branch("setterMatched", 0x0F, 0x84);
                code.Rip(memory.Base + profile.ScriptPositionSetterBody, 0x48, 0x8D, 0x05);
                code.Emit(0x48, 0x39, 0x44, 0x24, setterSlot);
            }
            code.Branch("setPosition", 0x0F, 0x85);
            if (setterInRax) code.Label("setterMatched");
            code.Rip(scene, 0x4C, 0x8B, 0x15);
            code.Rip(binding + 16, 0x4C, 0x3B, 0x15);
            code.Branch("setPosition", 0x0F, 0x85);
            code.Rip(scene + 8, 0x4C, 0x8B, 0x15);
            code.Rip(binding + 24, 0x4C, 0x3B, 0x15);
            code.Branch("setPosition", 0x0F, 0x85);
            code.Rip(binding + 8, 0x4C, 0x8B, 0x15); // CPlayerRespawnComponent.
            code.Emit(0x4D, 0x85, 0xD2);
            code.Branch("setPosition", 0x0F, 0x84);
            code.Emit(0x41, 0x83, 0x7A, 0x5C, 0x04);
            code.Branch("setPosition", 0x0F, 0x85);
            code.Emit(0x41, 0x8B, 0x42, 0x38, 0x85, 0xC0);
            code.Branch("setPosition", 0x0F, 0x84);
            code.Emit(0x83, 0xF8, 0x06);
            code.Branch("setPosition", 0x0F, 0x87);
            code.Emit(0x48, 0x85, 0xDB);
            code.Branch("setPosition", 0x0F, 0x84);
            for (int i = 0; i < DeathPositionWriterCount; i++)
            {
                code.Rip(DeathPositionWriter(i), 0x48, 0x3B, 0x1D); // RBX is the script accessor.
                code.Branch("knownPositionWriter", 0x0F, 0x84);
            }
            code.Emit(0x83, 0xF8, 0x05);
            code.Branch("setPosition", 0x0F, 0x83);
            for (int i = 0; i < DeathPositionWriterCount; i++)
            {
                code.Emit(0x31, 0xC0);
                code.Rip(DeathPositionWriter(i), 0xF0, 0x48, 0x0F, 0xB1, 0x1D);
                code.Branch("setPosition", 0x0F, 0x84);
                code.Emit(0x48, 0x39, 0xD8);
                code.Branch("setPosition", 0x0F, 0x84);
            }
            code.Branch("setPosition", 0xE9);
            code.Label("knownPositionWriter");
            code.Emit(0x83, 0xF8, 0x05);
            code.Branch("setPosition", 0x0F, 0x82); // Phases 5 and 6 follow the teleport.
            code.Emit(0x41, 0x5A, 0x58, 0x9D);
            code.Rip(nativeSet + profile.PositionCall.Length, 0xE9);
            code.Label("setPosition");
            code.Emit(0x41, 0x5A, 0x58, 0x9D);
            code.Emit(original[3]);
            code.Rip(nativeSet, 0xE9);
        }

        internal void ClearInterruptedFade()
        {
            // Some loads never draw the main fade. Recheck under suspension before clearing ownership.
            if (memory.Number(state + 4, 4) == 0 || !LoadingMemory.Read(memory.Process, memory.Profile.Loading, memory.Base)) return;
            memory.WhilePaused(() =>
            {
                if (LoadingMemory.Read(memory.Process, memory.Profile.Loading, memory.Base))
                    memory.Write(state + 4, new byte[28]);
            });
        }

        internal void BindDeathPosition(DeathSequenceTimings binding)
        {
            memory.WhilePaused(() =>
            {
                var data = new byte[DeathPositionBytes];
                if (binding != null && binding.CheckpointRespawnComponent != 0 && memory.Matches(binding.OwnerGuards))
                {
                    BitConverter.GetBytes(binding.Actor).CopyTo(data, 0);
                    BitConverter.GetBytes(binding.CheckpointRespawnComponent).CopyTo(data, 8);
                    memory.Read(memory.Base + memory.Profile.CurrentLevel[0] + 8, 16).CopyTo(data, 16);
                }
                long address = state + DeathPositionOffset;
                // A change to another component on the same actor must retain the current writers.
                if (!memory.Read(address, DeathPositionWritersOffset).SequenceEqual(data.Take(DeathPositionWritersOffset)))
                    memory.Write(address, data);
            });
        }

        private byte[] Redirect(int index, long target, bool call)
        {
            byte[] bytes = RuntimeCode.Jump(memory.Base + profile.Sites[index], target, original[index].Length);
            if (call) bytes[0] = 0xE8;
            return bytes;
        }

        private void RequireOriginal(bool instantRespawn)
        {
            memory.Require(memory.Base + profile.Sites[0], original[0]);
            if (!instantRespawn) return;
            for (int i = 1; i < profile.Sites.Length; i++)
                memory.Require(memory.Base + profile.Sites[i], original[i]);
            memory.Require(memory.Base + profile.Sites[3] + original[3].Length, profile.PositionCall);
        }

        private void Restore(int index, bool validate)
        {
            long address = memory.Base + profile.Sites[index];
            if (validate)
            {
                if (memory.Read(address, original[index].Length).SequenceEqual(original[index])) return;
                memory.Require(address, replacement[index]);
            }
            memory.WriteCode(address, original[index]);
        }

        private void RestoreSites(bool validate)
        {
            if (!instant) { Restore(0, validate); return; }
            try { Restore(0, validate); }
            finally
            {
                try { Restore(1, validate); }
                finally
                {
                    try { Restore(2, validate); }
                    finally { Restore(3, validate); }
                }
            }
        }

        public void Dispose() => Uninstall();

        internal void Uninstall(bool preserveFlags = false)
        {
            if (!installed || memory.Process.HasExited) return;
            memory.WhilePaused(() =>
            {
                memory.Write(state, new byte[preserveFlags ? FlagOffset : StateBytes]);
                RestoreSites(validate: true);
                installed = false;
            });
        }
    }
}
