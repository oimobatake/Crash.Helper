using System;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory.Respawn
{
    internal sealed class BonusCountPatch : IDisposable
    {
        private readonly RuntimeMemory memory;
        private readonly long hook, data;
        private readonly byte[] jump, original;
        private bool installed;

        internal BonusCountPatch(RuntimeMemory memory)
        {
            this.memory = memory;
            var profile = memory.Profile;
            var respawn = profile.Respawn;
            hook = memory.Base + respawn.BonusCountHook;
            original = CheckpointFadePatch.CallInstruction(respawn.BonusCountHook, respawn.BonusCountSetter);
            memory.Require(hook, original);
            long cave = memory.Allocate(hook);
            data = cave + 4096;
            jump = RuntimeCode.Jump(hook, cave);

            var code = new RuntimeCode(cave);
            code.Emit(0x50); // Preserve RAX across the instance and state checks.
            code.Rip(data, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0); code.Branch("forward", 0x0F, 0x84);
            code.Emit(0x80, 0x38, 1); code.Branch("forward", 0x0F, 0x85);
            for (int i = 1; i <= 3; i++)
            {
                code.Rip(data + i * 8, 0x48, 0x3B, 0x1D);
                code.Branch("death", 0x0F, 0x84);
            }
            code.Branch("forward", 0xE9);

            code.Label("death");
            int[] death = profile.DeathFlag;
            code.Rip(memory.Base + death[0], 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0); code.Branch("forward", 0x0F, 0x84);
            for (int i = 1; i < death.Length - 1; i++)
            {
                code.Emit(0x48, 0x8B, 0x80); code.Int(death[i]);
                code.Emit(0x48, 0x85, 0xC0); code.Branch("forward", 0x0F, 0x84);
            }
            code.Emit(0x80, 0xB8); code.Int(death[death.Length - 1]); code.Emit(1);
            code.Branch("forward", 0x0F, 0x85);
            // Set the result for this tally step. The original setter and its callbacks still run.
            code.Emit(0x45, 0x31, 0xC0);

            code.Label("forward");
            code.Emit(0x58);
            code.Rip(memory.Base + respawn.BonusCountSetter, 0xE8);
            code.Emit(RuntimeCode.Jump(code.Address, hook + original.Length));
            memory.Write(cave, code.Finish());
            memory.Protect(cave);
        }

        internal void Configure(BonusFailureTiming binding, DeathAnimationVariable bonusRound)
        {
            if (binding.Counters.Count != 3) return;
            var bytes = new byte[32];
            BitConverter.GetBytes(bonusRound.Address).CopyTo(bytes, 0);
            for (int i = 0; i < binding.Counters.Count; i++)
                BitConverter.GetBytes(binding.Counters[i]).CopyTo(bytes, 8 + i * 8);
            memory.WhilePaused(() =>
            {
                if (!memory.Matches(bonusRound.Guards) || !memory.Matches(binding.Delays.OwnerGuards) || !memory.Matches(binding.Delays.SettingGuards)) return;
                memory.Require(hook, installed ? jump : original);
                memory.Write(data, bytes);
                if (installed) return;
                installed = true;
                try { memory.WriteCode(hook, jump); }
                catch { memory.WriteCode(hook, original); installed = false; throw; }
            });
        }

        public void Dispose()
        {
            if (!installed || memory.Process.HasExited) return;
            memory.WhilePaused(() =>
            {
                if (System.Linq.Enumerable.SequenceEqual(memory.Read(hook, original.Length), original))
                { installed = false; return; }
                memory.Require(hook, jump);
                memory.Write(data, new byte[8]);
                memory.WriteCode(hook, original);
                installed = false;
            });
        }
    }
}
