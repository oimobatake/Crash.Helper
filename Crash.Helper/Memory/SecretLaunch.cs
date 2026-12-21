using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal sealed class SecretLaunchProfile
    {
        internal readonly int CopyCall;
        internal readonly byte[] GetterSetupAndCall;

        internal SecretLaunchProfile(int copyCall, byte[] getterSetupAndCall)
        {
            CopyCall = copyCall;
            GetterSetupAndCall = getterSetupAndCall;
        }
    }

    internal sealed class SecretLaunch
    {
        private static readonly byte[] VariantCopyEntry =
        {
            0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10,
            0x57, 0x48, 0x83, 0xEC, 0x20, 0x48, 0x83, 0x79, 0x10, 0x00
        };

        private readonly Stopwatch age = new Stopwatch();
        private string map;
        private int value;
        private GameMemoryProfile targetProfile;
        private RuntimeMemory memory;
        private long site, pending;
        private byte[] original, redirect;
        private long nextLookup, readySince;
        private bool restorePending;

        internal bool Pending => age.IsRunning;

        internal void Begin(GameMemoryProfile profile, string mapPath, int secretValue)
        {
            Stop(true);
            targetProfile = profile;
            map = mapPath.ToLowerInvariant();
            value = secretValue;
            nextLookup = 0;
            readySince = -1;
            age.Restart();
        }

        internal void Refresh(Process process, GameMemoryProfile profile, string currentMap, bool loading)
        {
            if (!Pending) return;
            if (restorePending) { Stop(); return; }
            try
            {
                long elapsed = age.ElapsedMilliseconds;
                if (elapsed >= 60000 || (memory != null && (memory.Process.HasExited || (process != null && process.Id != memory.Process.Id))))
                {
                    Stop();
                    return;
                }
                if (process == null || profile != targetProfile) return;
                if (redirect == null && elapsed >= nextLookup)
                {
                    nextLookup = elapsed + 25;
                    if (memory == null) memory = new RuntimeMemory(process, profile);
                    TryInstall();
                }

                if (redirect != null && memory.Number(pending, 4) == 0) { Stop(); return; }

                // Some maps never ask for an alternate entrance. Leave time for their startup scripts to run.
                if (loading || !string.Equals(currentMap, map, StringComparison.OrdinalIgnoreCase)) readySince = -1;
                else if (readySince < 0) readySince = elapsed;
                else if (elapsed - readySince >= 4000)
                {
                    if (redirect == null)
                        HelperLog.Error("Apply launch Secret level", new InvalidOperationException("The Secret level getter did not become ready during startup."));
                    Stop();
                }
            }
            catch (Exception ex)
            {
                if (!ProcessNative.ExitedDuringAccess(process, ex)) HelperLog.Error("Apply launch Secret level", ex);
                Stop();
            }
        }

        private bool MatchesCode(long address, byte[] expected)
        {
            var bytes = new byte[expected.Length];
            return ProcessNative.ReadProcessMemory(memory.Handle, new IntPtr(address), bytes, (UIntPtr)bytes.Length, out var count) &&
                count.ToUInt64() == (ulong)bytes.Length && bytes.SequenceEqual(expected);
        }

        private void TryInstall()
        {
            var getter = memory.Profile.LaunchSecret;
            site = memory.Base + getter.CopyCall;
            long setup = site + 5 - getter.GetterSetupAndCall.Length;
            // The main update can be ready while the getter's own code is still being initialized.
            if (!MatchesCode(setup, getter.GetterSetupAndCall)) return;
            original = getter.GetterSetupAndCall.Skip(getter.GetterSetupAndCall.Length - 5).ToArray();
            long copy = site + 5 + BitConverter.ToInt32(original, 1);
            if (!MatchesCode(copy, VariantCopyEntry)) return;
            long cave = memory.Allocate(site);
            try
            {
                pending = cave + 4096;
                memory.Write(cave, Build(cave, pending, memory.Base, memory.Profile, copy, map, value));
                memory.Protect(cave);
                var callRedirect = RuntimeCode.Jump(site, cave);
                callRedirect[0] = 0xE8;
                memory.Write(pending, BitConverter.GetBytes(1));
                memory.WhilePaused(() =>
                {
                    if (!MatchesCode(setup, getter.GetterSetupAndCall) || !MatchesCode(copy, VariantCopyEntry)) return;
                    redirect = callRedirect;
                    memory.WriteCode(site, redirect);
                });
            }
            finally
            {
                if (redirect == null) memory.Pages.FreeUnused(memory.Handle, cave);
            }
        }

        private static byte[] Build(long cave, long pending, long module, GameMemoryProfile profile,
            long originalCopy, string mapPath, int value)
        {
            var code = new RuntimeCode(cave);
            var slot = profile.SecretLevel;
            code.Emit(0x9C, 0x50, 0x41, 0x50); // Save flags, RAX and R8 before tail-calling the original copy.
            code.RipImmediate(pending, 0, 0x81, 0x3D);
            code.Branch("copy", 0x0F, 0x84);
            code.Rip(module + slot[0], 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("copy", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x80); code.Int(slot[1]);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("copy", 0x0F, 0x84);
            code.Emit(0x48, 0x8D, 0x80); code.Int(slot[2]);
            code.Emit(0x48, 0x39, 0xC2); // The getter must be reading SecretPortal_ID from this exact source.
            code.Branch("copy", 0x0F, 0x85);
            code.Emit(0x83, 0x7A, 0x04, 0x00); // Skip a source still storing an initialization pointer.
            code.Branch("copy", 0x0F, 0x85);

            code.Rip(module + profile.CurrentLevel[0], 0x4C, 0x8D, 0x05);
            var mapBytes = Encoding.UTF8.GetBytes(mapPath + "\0");
            for (int i = 0; i < mapBytes.Length; i++)
            {
                code.Emit(0x41, 0x80, 0xB8); code.Int(i); code.Emit(mapBytes[i]);
                code.Branch("copy", 0x0F, 0x85);
            }

            code.Emit(0x31, 0xC0);
            code.Rip(pending, 0x87, 0x05); // Claim the launch request once even if another thread enters the getter.
            code.Emit(0x85, 0xC0);
            code.Branch("copy", 0x0F, 0x84);
            code.Emit(0xC7, 0x02); code.Int(value);
            code.Label("copy");
            code.Emit(0x41, 0x58, 0x58, 0x9D);
            code.Emit(RuntimeCode.Jump(code.Address, originalCopy));
            return code.Finish();
        }

        internal void Stop(bool requireSuccess = false)
        {
            if (memory == null) { age.Reset(); return; }
            if (restorePending && !requireSuccess && age.ElapsedMilliseconds < nextLookup) return;
            try
            {
                if (redirect != null && !memory.Process.HasExited) memory.WhilePaused(() =>
                {
                    memory.Write(pending, BitConverter.GetBytes(0));
                    if (MatchesCode(site, original)) return;
                    memory.Require(site, redirect);
                    memory.WriteCode(site, original);
                });
            }
            catch (Exception ex) when (ProcessNative.ExitedDuringAccess(memory.Process, ex)) { }
            catch (Exception ex)
            {
                if (!restorePending) HelperLog.Error("Restore launch Secret level getter", ex);
                restorePending = true;
                nextLookup = age.ElapsedMilliseconds + 500;
                if (requireSuccess) throw;
                return;
            }
            age.Reset();
            restorePending = false;
            redirect = null;
            memory.Retire();
            memory = null;
        }
    }
}
