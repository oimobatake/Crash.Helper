using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace Crash.Helper.Memory
{
    // Ownership is transferred only AFTER the caller has detached all entry points.
    // Keep the original process handle: a recycled PID must never identify a new owner.
    internal sealed class RetiredMemory
    {
        private static readonly object Gate = new object();
        private static readonly List<RetiredMemory> Pending = new List<RetiredMemory>();
        private static bool scheduled;
        private readonly List<long> pages = new List<long>();
        private Process process;
        private IntPtr handle;

        internal long Track(long address)
        {
            pages.Add(address);
            return address;
        }

        internal void FreeUnused(IntPtr target, long address)
        {
            if (pages.Contains(address) && ProcessNative.VirtualFreeEx(target, new IntPtr(address), UIntPtr.Zero, 0x8000))
                pages.Remove(address);
        }

        internal void Retire(Process owner, IntPtr target)
        {
            if (process != null) return;
            process = owner;
            handle = target;
            if (pages.Count == 0) { Close(); return; }
            lock (Gate)
            {
                Pending.Add(this);
                if (scheduled) return;
                scheduled = true;
                _ = CollectLaterAsync();
            }
        }

        // Replacements during a running session (e.g. a new renderer) also retire
        // pages. Coalesce them, without a permanent polling timer.
        private static async Task CollectLaterAsync()
        {
            await Task.Delay(2000).ConfigureAwait(false);
            lock (Gate)
            {
                scheduled = false;
                if (Pending.Count == 0) return;
            }
            try { await CollectAsync().ConfigureAwait(false); }
            catch (Exception ex) { HelperLog.Error("Release detached game memory", ex); }
        }

        private void Close()
        {
            ProcessNative.CloseHandle(handle);
            process.Dispose();
        }

        internal static async Task CollectAsync()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (attempt != 0) await Task.Delay(80 * attempt).ConfigureAwait(false);
                if (await Task.Run(Collect).ConfigureAwait(false)) return;
            }
            HelperLog.Error("Release inactive game memory", new InvalidOperationException(
                "Some detached pages could not be verified as unused. Keeping them until a later cleanup or game exit."));
        }

        private static bool Collect()
        {
            lock (Gate)
            {
                foreach (var group in Pending.GroupBy(item => item.process.Id).ToArray())
                {
                    var live = group.Where(item => !item.process.HasExited).ToArray();
                    if (live.Length != 0)
                    {
                        try { live[0].Release(live); }
                        catch (Exception ex) when (ProcessNative.ExitedDuringAccess(live[0].process, ex)) { }
                    }
                    foreach (var item in group)
                        if (item.pages.Count == 0 || item.process.HasExited)
                        {
                            Pending.Remove(item);
                            item.Close();
                        }
                }
                return Pending.Count == 0;
            }
        }

        private void Release(RetiredMemory[] owners)
        {
            // Each executable allocation is 64 KiB aligned. All generated code fits
            // in its first 64 KiB. Keep dependent data pages together with the code.
            var bases = new Dictionary<long, RetiredMemory>();
            foreach (var owner in owners)
                foreach (long page in owner.pages) bases.Add(page, owner);
            var eligible = new HashSet<RetiredMemory>(owners);
            void Observe(long pointer)
            {
                if (bases.TryGetValue(pointer & ~65535L, out var owner)) eligible.Remove(owner);
            }
            var scratch = new byte[32768];
            bool inspected = true;
            ProcessNative.WhilePaused(handle, process, () =>
            {
                try
                {
                    ProcessNative.RelocateThreads(process, ip =>
                    {
                        Observe(ip);
                        return ip;
                    }, sp =>
                    {
                        // A game function called by a dispatcher can return into it
                        // even when no instruction pointer is currently in that page.
                        if (inspected && eligible.Count != 0) inspected = InspectStack(sp, Observe, scratch);
                    });
                }
                catch (System.ComponentModel.Win32Exception) { return; }
                if (!inspected) return;
                foreach (var owner in eligible)
                    for (int i = owner.pages.Count - 1; i >= 0; --i)
                    {
                        var address = new IntPtr(owner.pages[i]);
                        if (!Query(address, out var region) || region.AllocationBase != address ||
                            region.Type != 0x20000 || region.State != 0x1000) continue;
                        if (ProcessNative.VirtualFreeEx(owner.handle, address, UIntPtr.Zero, 0x8000))
                            owner.pages.RemoveAt(i);
                    }
            });
        }

        private bool Query(IntPtr address, out ProcessNative.Region region)
            => ProcessNative.VirtualQueryEx(handle, address, out region,
                (UIntPtr)Marshal.SizeOf(typeof(ProcessNative.Region))) != UIntPtr.Zero;

        private bool InspectStack(long sp, Action<long> observe, byte[] scratch)
        {
            if (sp <= 0 || (sp & 7) != 0 || !Query(new IntPtr(sp), out var region)) return false;
            var allocation = region.AllocationBase;
            long limit = sp + 8 * 1024 * 1024;
            do
            {
                if (region.State != 0x1000 || (region.Protect & 0x101) != 0) return false;
                long end = region.BaseAddress.ToInt64() + (long)region.RegionSize.ToUInt64();
                if (end <= sp || end > limit) return false;
                while (sp < end)
                {
                    int size = (int)Math.Min(scratch.Length, end - sp);
                    if (!ProcessNative.ReadProcessMemory(handle, new IntPtr(sp), scratch, (UIntPtr)size, out var read)
                        || read.ToUInt64() != (ulong)size) return false;
                    for (int i = 0; i < size; i += 8)
                        observe(BitConverter.ToInt64(scratch, i));
                    sp += size;
                }
                if (!Query(new IntPtr(sp), out region)) return false;
            } while (region.AllocationBase == allocation);
            return true;
        }
    }
}
