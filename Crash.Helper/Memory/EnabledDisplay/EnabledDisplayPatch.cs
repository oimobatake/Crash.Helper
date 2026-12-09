using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal sealed class EnabledDisplayPatch
    {
        private const string FontName = "project:/data/mack/fonts/GeekSpeak_Outline";
        private const int TextStride = 0xf8;
        private readonly RuntimeMemory memory;
        private readonly EnabledDisplayProfile profile;
        private readonly long site;
        private readonly byte[] original;
        private long gui, context, renderer, textManager, pool, relay;
        private byte[] redirect;
        private EnabledDisplayPosition position;
        private EnabledDisplayPosition timerPosition;
        private string timerCaption;
        private float timerMargin;
        private int timerRevision;
        private long Data => relay + 4096;
        internal Process Process => memory.Process;

        private EnabledDisplayPatch(RuntimeMemory memory)
        {
            this.memory = memory;
            profile = memory.Profile.EnabledDisplay;
            site = memory.Base + profile.Call;
            original = MakeCall(site, memory.Base + profile.OriginalCall);
        }

        internal static EnabledDisplayPatch TryInstall(Process process, GameMemoryProfile profile, EnabledDisplayPosition position)
        {
            var patch = new EnabledDisplayPatch(new RuntimeMemory(process, profile));
            try
            {
                if (patch.Install(position)) return patch;
            }
            catch
            {
                patch.ReleaseUnused();
                throw;
            }
            patch.memory.Dispose();
            return null;
        }

        private bool Install(EnabledDisplayPosition newPosition)
        {
            if (memory.Number(memory.Base + memory.Number(memory.Base + 0x3c, 4) + 8, 4) != profile.Timestamp)
                throw new NotSupportedException("Enabled display requires the inspected " + memory.Profile.Name + " build.");
            // Steam can expose its module before the game's render code is ready.
            gui = memory.Number(memory.Base + memory.Profile.Loading[0]);
            if (gui == 0) return false;
            context = memory.Number(gui + 0x30);
            if (context == 0) return false;
            renderer = memory.Number(context + 0x10);
            if (renderer == 0 || memory.Number(renderer + 0x7a, 1) != 1) return false;
            textManager = memory.Number(renderer + 0x28);
            if (textManager == 0) return false;
            pool = memory.Number(textManager + 0x20);
            if (pool == 0) return false;

            RequireOriginalCall();
            if (BitConverter.ToUInt16(memory.Read(pool + 0x38, 2), 0) != TextStride)
                throw new NotSupportedException("Enabled display found an unexpected text pool layout.");

            FontBinding font = FindPoolFont() ?? FindProjectFont();
            if (font == null) return false;
            float height = BitConverter.ToSingle(memory.Read(font.Address + 0x18, 4), 0);
            if (!RuntimeMemory.Finite(height) || height < 1 || height > 250) return false;

            memory.Require(site - 8, new byte[] { 0x48, 0x8b, 0x49, 0x60, 0x0f, 0xb7, 0x51, 0x38 });
            memory.Require(site + 5, new byte[] { 0x49, 0x8b, 0x8e, 0xa0, 0x00, 0x00, 0x00 });
            memory.Require(memory.Base + profile.CreateText, new byte[] { 0x80, 0x79, 0x7a, 0x00, 0x74 });
            memory.Require(memory.Base + profile.DeleteText, new byte[] { 0x80, 0x79, 0x7a, 0x00, 0x74 });
            memory.Require(memory.Base + profile.ReplaceReference, new byte[] { 0x40, 0x53, 0x48, 0x83, 0xec, 0x20, 0x48, 0x8b, 0xd9 });
            memory.Require(memory.Base + profile.SetString, new byte[] { 0x48, 0x89, 0x5c, 0x24, 0x08, 0x57 });
            memory.Require(memory.Base + profile.SetText, new byte[] { 0x48, 0x89, 0x5c, 0x24, 0x08, 0x48, 0x89, 0x74, 0x24, 0x10 });

            relay = memory.Allocate(site);
            memory.Write(Data, EnabledDisplayCode.Data(newPosition, height));
            memory.Write(relay, EnabledDisplayCode.Build(relay, Data, memory.Base, memory.Profile,
                gui, context, renderer, textManager, pool, font.Address, font.Source, font.Index));
            memory.Protect(relay);
            var jump = MakeCall(site, relay);
            memory.WhilePaused(() =>
            {
                if (!MatchesRenderer() ||
                    memory.Number(font.Source + (font.Index >= 0 ? 0x20 : 0x28)) != font.Address) return;
                RequireOriginalCall();
                redirect = jump;
                try
                {
                    ProcessNative.WriteCode(memory.Handle, site, jump, "enabled display");
                }
                catch
                {
                    ProcessNative.WriteCode(memory.Handle, site, original, "enabled display");
                    redirect = null;
                    throw;
                }
            });
            if (redirect == null) FreeRelay();
            position = newPosition;
            return redirect != null;
        }

        private void RequireOriginalCall()
        {
            byte[] actual = memory.Read(site, original.Length);
            if (!actual.SequenceEqual(original))
                throw new InvalidOperationException($"Enabled display draw call at +0x{profile.Call:X} has changed. " +
                    $"Expected {BitConverter.ToString(original)}, found {BitConverter.ToString(actual)}.");
        }

        private sealed class FontBinding
        {
            internal readonly long Address, Source;
            internal readonly int Index;
            internal FontBinding(long address, long source, int index = -1)
            {
                Address = address;
                Source = source;
                Index = index;
            }
        }

        private bool IsMenuFont(long font)
        {
            return font != 0 && memory.Number(font) == memory.Base + profile.FontVtable &&
                Encoding.UTF8.GetString(memory.Read(memory.Number(font + 0x10), FontName.Length + 1)) == FontName + "\0";
        }

        private FontBinding FindPoolFont()
        {
            long bitset = memory.Number(pool + 0x28);
            if (bitset == 0) return null;
            long bits = memory.Number(bitset + 0x18);
            long limit = memory.Number(bitset + 0x20, 4);
            if (bits == 0 || limit == 0 || limit > 4096) return null;
            byte[] used = memory.Read(bits, (int)((limit + 7) / 8));
            int first = 0;
            for (long block = memory.Number(pool + 0x20); block != 0 && first < limit; block = memory.Number(block + 0x28))
            {
                long count = memory.Number(block + 0x20, 4);
                long entries = memory.Number(block + 0x18);
                if (count == 0 || count > 4096 || entries == 0) break;
                int end = (int)Math.Min(limit, first + count);
                byte[] slots = memory.Read(entries, (end - first) * TextStride);
                for (int index = first; index < end; index++)
                {
                    if ((used[index / 8] & (1 << (index % 8))) == 0) continue;
                    int offset = (index - first) * TextStride;
                    if (BitConverter.ToInt64(slots, offset + 0x18) != textManager) continue;
                    long font = BitConverter.ToInt64(slots, offset + 0x20);
                    if (IsMenuFont(font)) return new FontBinding(font, entries + offset, index);
                }
                first += (int)count;
            }
            return null;
        }

        private FontBinding FindProjectFont()
        {
            // Loaded GUI projects hold font handles even when their text is outside the drawing pool.
            var guards = new List<RuntimeGuard>();
            var projects = new HashSet<long> { memory.Number(gui + 0xb8) };
            foreach (long list in new[] { memory.Number(context + 0x48), memory.Number(gui + 0x80),
                memory.Number(gui + 0x88), memory.Number(gui + 0x90), memory.Number(gui + 0x98), memory.Number(gui + 0xa0) })
            {
                if (list == 0) continue;
                guards.Clear();
                foreach (long project in memory.List(list, guards, 256, false)) projects.Add(project);
            }
            var inspected = new HashSet<long>();
            foreach (long project in projects)
            {
                if (project == 0 || memory.TypeName(project) != "igGuiProject") continue;
                long assets = memory.Number(project + 0x18);
                if (assets == 0) continue;
                guards.Clear();
                foreach (long asset in memory.List(assets, guards, 2048, false))
                {
                    if (asset == 0 || !inspected.Add(asset) || memory.TypeName(asset) != "igGuiText") continue;
                    long handle = memory.Number(asset + 0x20);
                    if (handle == 0) continue;
                    long font = memory.Number(handle + 0x28);
                    if (IsMenuFont(font)) return new FontBinding(font, handle);
                }
            }
            return null;
        }

        private bool MatchesRenderer()
        {
            return memory.Number(memory.Base + memory.Profile.Loading[0]) == gui &&
                memory.Number(gui + 0x30) == context && memory.Number(context + 0x10) == renderer &&
                memory.Number(renderer + 0x28) == textManager && memory.Number(textManager + 0x20) == pool;
        }

        internal bool NeedsReplacement => !MatchesRenderer() ||
            memory.Number(Data + EnabledDisplayCode.Command, 4) == 0;

        internal void SetPosition(EnabledDisplayPosition value)
        {
            if (value == position) return;
            memory.Write(Data + EnabledDisplayCode.Corner, BitConverter.GetBytes((int)value));
            position = value;
        }

        internal void SetTimer(string caption, EnabledDisplayPosition corner)
        {
            float margin = corner == EnabledDisplayPosition.BottomRight ? 104f : corner == position ? 56f : 16f;
            if (timerCaption == caption && (caption == null || (timerPosition == corner && timerMargin == margin))) return;

            long activeAddress = Data + EnabledDisplayCode.TimerActive;
            long active = memory.Number(activeAddress);
            long inUse = memory.Number(Data + EnabledDisplayCode.TimerInUse);
            long slot = Data + EnabledDisplayCode.TimerPackets;
            while (slot == active || slot == inUse) slot += EnabledDisplayCode.TimerPacketSize;
            if (++timerRevision == 0) timerRevision++;
            memory.Write(slot, EnabledDisplayCode.TimerPacket(timerRevision, corner, margin, caption));
            memory.Write(activeAddress, BitConverter.GetBytes(slot));
            timerCaption = caption;
            timerPosition = corner;
            timerMargin = margin;
        }

        private IEnumerable<long> OwnedTexts()
        {
            long banner = memory.Number(Data + EnabledDisplayCode.Text);
            if (banner != 0) yield return banner;
            byte[] rows = memory.Read(Data + EnabledDisplayCode.TimerText,
                EnabledDisplayCode.MaxTimerRows * EnabledDisplayCode.TimerRowSize);
            for (int offset = 0; offset < rows.Length; offset += EnabledDisplayCode.TimerRowSize)
            {
                long text = BitConverter.ToInt64(rows, offset);
                if (text != 0) yield return text;
            }
        }

        internal async Task StopAsync()
        {
            try
            {
                if (!Process.HasExited)
                {
                    memory.Write(Data + EnabledDisplayCode.Command, BitConverter.GetBytes(0));
                    var wait = Stopwatch.StartNew();
                    bool removed = false;
                    while (!Process.HasExited && wait.ElapsedMilliseconds < 2000)
                    {
                        if (memory.Number(Data + EnabledDisplayCode.Busy, 4) == 0 &&
                            (!OwnedTexts().Any() || !MatchesRenderer()) && TryRestore(false))
                        {
                            removed = true;
                            break;
                        }
                        await Task.Delay(25).ConfigureAwait(false);
                    }
                    if (!removed && !Process.HasExited && !TryRestore(true))
                        throw new InvalidOperationException("The game has not finished removing the enabled display. Try again once it resumes drawing.");
                }
            }
            catch (Exception ex) when (ProcessNative.ExitedDuringAccess(Process, ex)) { }
            memory.Dispose();
        }

        private bool TryRestore(bool hidePending)
        {
            bool restored = false;
            memory.WhilePaused(() =>
            {
                // A frame that already read the enable command can still allocate text.
                if (memory.Number(Data + EnabledDisplayCode.Busy, 4) != 0) return;
                if (MatchesRenderer())
                {
                    var owned = OwnedTexts().ToArray();
                    // A stalled renderer can finish deleting the hidden object on its next draw.
                    if (hidePending)
                        foreach (long text in owned) memory.Write(text + 0xc8, new byte[] { 1 });
                    if (owned.Length != 0) return;
                }
                if (memory.Read(site, redirect.Length).SequenceEqual(redirect))
                    ProcessNative.WriteCode(memory.Handle, site, original, "enabled display");
                else
                    memory.Require(site, original);
                FreeInactiveRelay();
                restored = true;
            });
            return restored;
        }

        private void FreeInactiveRelay()
        {
            // A call just entering or leaving the relay can be outside the busy counter.
            if (memory.Number(Data + EnabledDisplayCode.Busy, 4) != 0) return;
            bool inRelay = false;
            try
            {
                ProcessNative.RelocateThreads(Process, ip =>
                {
                    inRelay |= ip >= relay && ip < Data;
                    return ip;
                });
            }
            catch (Win32Exception) { return; }
            if (!inRelay) FreeRelay();
        }

        private void ReleaseUnused()
        {
            if (redirect != null)
            {
                try { StopAsync().GetAwaiter().GetResult(); return; }
                catch (Exception ex) { HelperLog.Error("Restore enabled display after installation failure", ex); }
            }
            else if (relay != 0 && !Process.HasExited) FreeRelay();
            memory.Dispose();
        }

        private void FreeRelay()
        {
            ProcessNative.VirtualFreeEx(memory.Handle, new IntPtr(relay), UIntPtr.Zero, 0x8000);
        }

        private static byte[] MakeCall(long site, long target)
        {
            byte[] bytes = RuntimeCode.Jump(site, target);
            bytes[0] = 0xE8;
            return bytes;
        }
    }
}
