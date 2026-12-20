using System;
using System.Text;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal static class EnabledDisplayCode
    {
        internal const int Command = 0, Text = 8, Busy = 16, Corner = 20;
        private const int NativeString = 24, One = 32, ReferenceWidth = 36, ReferenceHeight = 40;
        private const int FontScale = 44, Margin = 48, BoxHeight = 52, VerticalMargin = 56, Caption = 64;
        internal const int TrialFont = 88;
        private const int TimerVisibleCount = 96, TimerLoopCountSlot = 0x98;
        internal const int TimerText = 128, TimerSlotSize = 16;
        internal const int TimerActive = TimerText + TimerSlotSize * TimerDisplayPacket.MaxParts, TimerInUse = TimerActive + 8;
        private const int TimerLock = TimerInUse + 8, TimerNativeString = TimerLock + 8;
        internal const int TimerPackets = TimerNativeString + 8;
        internal const int DataSize = TimerPackets + 3 * TimerDisplayPacket.Size;
        internal const float HorizontalMargin = 16f;
        private const float BannerVerticalMargin = 24f, SingleLineHeight = 80f;
        private static readonly byte[] Label = Encoding.UTF8.GetBytes("Crash Helper Enabled\0");

        internal static byte[] Data(EnabledDisplayPosition position, float fontHeight)
        {
            var data = new byte[DataSize];
            BitConverter.GetBytes(1).CopyTo(data, Command);
            BitConverter.GetBytes((int)position).CopyTo(data, Corner);
            BitConverter.GetBytes(1f).CopyTo(data, One);
            BitConverter.GetBytes(1920f).CopyTo(data, ReferenceWidth);
            BitConverter.GetBytes(1080f).CopyTo(data, ReferenceHeight);
            BitConverter.GetBytes(28f / fontHeight).CopyTo(data, FontScale);
            BitConverter.GetBytes(HorizontalMargin).CopyTo(data, Margin);
            BitConverter.GetBytes(BannerVerticalMargin).CopyTo(data, VerticalMargin);
            BitConverter.GetBytes(SingleLineHeight).CopyTo(data, BoxHeight);
            Label.CopyTo(data, Caption);
            return data;
        }

        internal static byte[] Build(long relay, long data, long module, GameMemoryProfile game,
            long gui, long context, long renderer, long textManager, long pool,
            long font, long fontSource, int fontPoolIndex)
        {
            var profile = game.EnabledDisplay;
            var code = new RuntimeCode(relay);
            code.Save();
            code.Rip(data + Busy, 0xF0, 0xFF, 0x05);

            // The stock renderer has cleared its text buckets. R14 owns the pool it is about to draw.
            code.Emit(0x48, 0xB8); code.Long(textManager);
            code.Emit(0x49, 0x39, 0xC6);
            code.Branch("done", 0x0F, 0x85);
            code.Rip(module + game.Loading[0], 0x48, 0x8B, 0x05);
            code.Emit(0x49, 0xBA); code.Long(gui);
            code.Emit(0x4C, 0x39, 0xD0);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x48, 0x8B, 0x48, 0x30);
            code.Emit(0x49, 0xBA); code.Long(context);
            code.Emit(0x4C, 0x39, 0xD1);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x49, 0xBA); code.Long(pool);
            code.Emit(0x4D, 0x39, 0x56, 0x20);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x48, 0x8B, 0x49, 0x10);
            code.Emit(0x49, 0xBA); code.Long(renderer);
            code.Emit(0x4C, 0x39, 0xD1);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x4C, 0x39, 0x71, 0x28);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x80, 0x79, 0x7a, 1);
            code.Branch("done", 0x0F, 0x85);

            EmitLabel(code, data, module, profile, renderer, font, fontSource, fontPoolIndex, false);
            EmitTimerRows(code, data, module, profile, renderer, font);

            code.Label("done");
            code.Rip(data + Busy, 0xF0, 0xFF, 0x0D);
            code.Restore();
            code.Emit(RuntimeCode.Jump(code.Address, module + profile.OriginalCall));
            return code.Finish();
        }

        private static void EmitTimerRows(RuntimeCode code, long data, long module, EnabledDisplayProfile profile,
            long renderer, long font)
        {
            // Claim a single packet for the whole draw. Native text calls preserve R12, R13 and R15.
            code.Emit(0xB8); code.Int(1);
            code.Rip(data + TimerLock, 0x87, 0x05);
            code.Emit(0x85, 0xC0);
            code.Branch("done", 0x0F, 0x85);
            code.Emit(0x4C, 0x89, 0xA4, 0x24); code.Int(0x80);
            code.Emit(0x4C, 0x89, 0xAC, 0x24); code.Int(0x88);
            code.Emit(0x4C, 0x89, 0xBC, 0x24); code.Int(0x90);
            code.Emit(0x45, 0x31, 0xED); // r13 = null when shutting down.
            code.RipImmediate(data + Command, 0, 0x81, 0x3D);
            code.Branch("cleanupTimerRows", 0x0F, 0x84);
            code.Rip(data + TimerActive, 0x4C, 0x8B, 0x2D);
            code.Emit(0x4D, 0x85, 0xED);
            code.Branch("endTimerRows", 0x0F, 0x84);
            code.Emit(0x4C, 0x89, 0xE8);
            code.Rip(data + TimerInUse, 0x48, 0x87, 0x05);
            code.Rip(data + TimerActive, 0x4C, 0x3B, 0x2D);
            code.Branch("endTimerRows", 0x0F, 0x85);

            // Visit the current rows and hide any extras from the previous frame.
            code.Emit(0x41, 0x8B, 0x45, TimerDisplayPacket.Count);
            code.Rip(data + TimerVisibleCount, 0x8B, 0x0D);
            code.Rip(data + TimerVisibleCount, 0x89, 0x05);
            code.Emit(0x3B, 0xC1, 0x0F, 0x42, 0xC1);
            code.Branch("beginTimerRows", 0xE9);
            code.Label("cleanupTimerRows");
            code.Emit(0xB8); code.Int(TimerDisplayPacket.MaxParts);
            code.Label("beginTimerRows");
            code.Emit(0x85, 0xC0);
            code.Branch("endTimerRows", 0x0F, 0x84);
            code.Emit(0x89, 0x84, 0x24); code.Int(TimerLoopCountSlot);
            code.Rip(data + TimerText, 0x4C, 0x8D, 0x25); // r12 = current row's text slot.
            code.Emit(0x45, 0x31, 0xFF); // r15d = row index.
            code.Label("nextTimerRow");
            EmitLabel(code, data, module, profile, renderer, font, 0, -1, true);
            code.Emit(0x49, 0x83, 0xC4, TimerSlotSize, 0x41, 0xFF, 0xC7);
            code.Emit(0x44, 0x3B, 0xBC, 0x24); code.Int(TimerLoopCountSlot);
            code.Branch("nextTimerRow", 0x0F, 0x82);

            code.Label("endTimerRows");
            code.Emit(0x31, 0xC0);
            code.Rip(data + TimerInUse, 0x48, 0x89, 0x05);
            code.Rip(data + TimerLock, 0x89, 0x05);
            code.Emit(0x4C, 0x8B, 0xA4, 0x24); code.Int(0x80);
            code.Emit(0x4C, 0x8B, 0xAC, 0x24); code.Int(0x88);
            code.Emit(0x4C, 0x8B, 0xBC, 0x24); code.Int(0x90);
        }

        private static void EmitLabel(RuntimeCode code, long data, long module, EnabledDisplayProfile profile,
            long renderer, long font, long fontSource, int fontPoolIndex, bool timer)
        {
            string prefix = timer ? "timer" : "banner";
            string end = prefix + "Done", failed = prefix + "Failed", cleanup = prefix + "Cleanup";
            string show = prefix + "Show", hide = prefix + "Hide", update = prefix + "Update";
            long nativeString = data + (timer ? TimerNativeString : NativeString);
            code.RipImmediate(data + Command, 0, 0x81, 0x3D);
            code.Branch(cleanup, 0x0F, 0x84);
            if (timer)
            {
                code.Emit(0x45, 0x3B, 0x7D, TimerDisplayPacket.Count);
                code.Branch(prefix + "HideIfCreated", 0x0F, 0x83);
                // Unused log slots have no text. Hide previously visible rows without allocating new ones.
                TimerEntry(code);
                code.Emit(0x41, 0x83, 0x3A, 0);
                code.Branch(prefix + "HideIfCreated", 0x0F, 0x84);
            }
            EmitTextSlot(code, data, timer, 0);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch(timer ? update : show, 0x0F, 0x85);

            code.Emit(0x48, 0xBA); code.Long(font);
            if (timer)
            {
                // The enabled label retains the font after the original game text leaves the pool.
                code.Rip(data + Text, 0x48, 0x8B, 0x05);
                code.Emit(0x48, 0x85, 0xC0);
                code.Branch(failed, 0x0F, 0x84);
                code.Emit(0x48, 0x39, 0x50, 0x20);
                code.Branch(failed, 0x0F, 0x85);
            }
            else
            {
                // Check that the engine still owns the font before taking a reference of our own.
                if (fontPoolIndex >= 0)
                {
                    code.Emit(0x49, 0x8B, 0x46, 0x20, 0x48, 0x8B, 0x40, 0x28, 0x48, 0x8B, 0x40, 0x18);
                    code.Emit(0x0F, 0xBA, 0xA0); code.Int((fontPoolIndex / 32) * 4); code.Emit((byte)(fontPoolIndex % 32));
                    code.Branch(failed, 0x0F, 0x83);
                }
                code.Emit(0x48, 0xB8); code.Long(fontSource);
                if (fontPoolIndex >= 0)
                {
                    code.Emit(0x4C, 0x39, 0x70, 0x18);
                    code.Branch(failed, 0x0F, 0x85);
                }
                code.Emit(0x48, 0x39, 0x50, fontPoolIndex >= 0 ? (byte)0x20 : (byte)0x28);
                code.Branch(failed, 0x0F, 0x85);
            }
            code.Emit(0x49, 0xBA); code.Long(module + profile.FontVtable);
            code.Emit(0x4C, 0x39, 0x12);
            code.Branch(failed, 0x0F, 0x85);
            code.Emit(0x48, 0xB9); code.Long(renderer);
            code.Call(module + profile.CreateText);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch(failed, 0x0F, 0x84);
            EmitTextSlot(code, data, timer, 0, store: true);

            // Assign the font with the same reference semantics as igTextManager::CreateText.
            code.Emit(0x48, 0xBA); code.Long(font);
            code.Emit(0x48, 0x8B, 0x48, 0x20, 0x48, 0x89, 0x50, 0x20);
            code.Call(module + profile.ReplaceReference);
            EmitTextSlot(code, data, timer, 0);

            // SetText needs a box and a scale to count glyphs before the first draw.
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x6C);
            code.Rip(data + BoxHeight, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x70);
            code.Rip(data + FontScale, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x50, 0xF3, 0x0F, 0x11, 0x40, 0x54);
            code.Emit(0xC7, 0x40, 0x5C); code.Int(-1);
            code.Emit(0xC7, 0x40, 0x60); code.Int(1);
            code.Emit(0xC6, 0x80); code.Int(0xc9); code.Emit(1);
            code.Emit(0xC7, 0x80); code.Int(0xd4); code.Int(unchecked((int)0xFF000000));
            FloatField(code, 0xd8, 0.01f);
            if (!timer) EmitGradient(code, 0xFFFFFFFF, 0xFFB9B489, -1f, 4f);

            code.Label(update);
            if (timer)
            {
                EmitTimerStyle(code, data, module, profile, font);
                EmitViewportLayout(code, data, prefix, hide, true);
                TimerEntry(code);
                code.Emit(0x41, 0x8B, 0x4A, TimerDisplayPacket.Revision);
                code.Emit(0x41, 0x3B, 0x4C, 0x24, 8);
                code.Branch(show, 0x0F, 0x84);
                code.Emit(0x41, 0x89, 0x4C, 0x24, 8);
                code.Emit(0x41, 0x8B, 0x12, 0x4C, 0x01, 0xEA);
            }
            else code.Rip(data + Caption, 0x48, 0x8D, 0x15);
            code.Rip(nativeString, 0x48, 0x8D, 0x0D);
            code.Call(module + profile.SetString);
            EmitTextSlot(code, data, timer, 1);
            code.Rip(nativeString, 0x48, 0x8D, 0x15);
            code.Call(module + profile.SetText);
            code.Rip(nativeString, 0x48, 0x8D, 0x0D);
            code.Emit(0x31, 0xD2);
            code.Call(module + profile.SetString);
            EmitTextSlot(code, data, timer, 0);
            code.Emit(0x83, 0xB8); code.Int(0xf0); code.Emit(0);
            code.Branch(failed, 0x0F, 0x84);

            code.Label(show);
            if (!timer) EmitViewportLayout(code, data, prefix, hide, false);
            code.Emit(0xC6, 0x80); code.Int(0xc8); code.Emit(0);
            code.Branch(end, 0xE9);
            if (timer)
            {
                code.Label(prefix + "HideIfCreated");
                EmitTextSlot(code, data, timer, 0);
                code.Emit(0x48, 0x85, 0xC0);
                code.Branch(end, 0x0F, 0x84);
            }
            code.Label(hide);
            code.Emit(0xC6, 0x80); code.Int(0xc8); code.Emit(1);
            code.Branch(end, 0xE9);

            code.Label(failed);
            if (!timer) code.RipImmediate(data + Command, 0, 0xC7, 0x05);
            code.Label(cleanup);
            if (timer) { code.Emit(0x41, 0xC7, 0x44, 0x24, 8); code.Int(0); }
            EmitTextSlot(code, data, timer, 2);
            code.Emit(0x48, 0x85, 0xD2);
            code.Branch(end, 0x0F, 0x84);
            code.Emit(0x48, 0xB9); code.Long(renderer);
            code.Call(module + profile.DeleteText);
            code.Emit(0x31, 0xC0);
            EmitTextSlot(code, data, timer, 0, store: true);
            code.Label(end);
        }

        private static void EmitTextSlot(RuntimeCode code, long data, bool timer, byte register, bool store = false)
        {
            byte opcode = store ? (byte)0x89 : (byte)0x8B;
            if (timer) code.Emit(0x49, opcode, (byte)(0x04 | register << 3), 0x24);
            else code.Rip(data + Text, 0x48, opcode, (byte)(0x05 | register << 3));
        }

        private static void TimerEntry(RuntimeCode code)
        {
            // r10 = packet entry for the current text slot.
            code.Emit(0x45, 0x89, 0xFA, 0x49, 0xC1, 0xE2, 0x05);
            code.Emit(0x4F, 0x8D, 0x54, 0x15, TimerDisplayPacket.Entries);
        }

        private static void EmitTimerStyle(RuntimeCode code, long data, long module, EnabledDisplayProfile profile, long menuFont)
        {
            TimerEntry(code);
            code.Emit(0x48, 0xBA); code.Long(menuFont);
            code.Emit(0x41, 0x83, 0x7A, TimerDisplayPacket.Style, TimerDisplayPacket.TrialFont);
            code.Branch("timerFontSelected", 0x0F, 0x85);
            code.Rip(data + TrialFont, 0x48, 0x8B, 0x0D);
            code.Emit(0x48, 0x85, 0xC9);
            code.Branch("timerFontSelected", 0x0F, 0x84);
            code.Emit(0x49, 0xBB); code.Long(module + profile.FontVtable);
            code.Emit(0x4C, 0x39, 0x19);
            code.Branch("timerFontSelected", 0x0F, 0x85);
            code.Emit(0x48, 0x89, 0xCA);
            code.Label("timerFontSelected");
            code.Emit(0x48, 0x39, 0x50, 0x20);
            code.Branch("timerFontReady", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x48, 0x20, 0x48, 0x89, 0x50, 0x20);
            code.Call(module + profile.ReplaceReference);
            code.Emit(0x41, 0xC7, 0x44, 0x24, 8); code.Int(0);
            EmitTextSlot(code, data, true, 0);

            code.Label("timerFontReady");
            TimerEntry(code);
            code.Emit(0x41, 0x83, 0x7A, TimerDisplayPacket.Style, TimerDisplayPacket.ChangeLogStyle);
            code.Branch("changeLogGradient", 0x0F, 0x84);
            code.Emit(0x41, 0x83, 0x7A, TimerDisplayPacket.Style, TimerDisplayPacket.LegacyStyle);
            code.Branch("timerLegacyGradient", 0x0F, 0x84);
            EmitGradient(code, 0xFF23C1FF, 0xFF001AD8, 3f, 4f);
            code.Branch("timerGradientReady", 0xE9);
            code.Label("changeLogGradient");
            // Yellow option descriptions in GraphicsOptionsMenu.igz use the same GeekSpeak outline font.
            EmitGradient(code, 0xFF9DEFFF, 0xFF3EC5F9, 1f, 3f);
            code.Branch("timerGradientReady", 0xE9);
            code.Label("timerLegacyGradient");
            EmitGradient(code, 0xFFFFFFFF, 0xFFB9B489, -1f, 4f);
            code.Label("timerGradientReady");
        }

        private static void EmitGradient(RuntimeCode code, uint top, uint bottom, float shadowX, float shadowY)
        {
            code.Emit(0xC7, 0x40, 0x64); code.Int(unchecked((int)top));
            code.Emit(0xC7, 0x40, 0x68); code.Int(unchecked((int)bottom));
            FloatField(code, 0xcc, shadowX);
            FloatField(code, 0xd0, shadowY);
        }

        private static void EmitViewportLayout(RuntimeCode code, long data, string prefix, string hide, bool timer)
        {
            // The game adds the letterbox origin when drawing. Lay out text in image-local coordinates.
            code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x86); code.Int(0xc0);
            code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x8E); code.Int(0xc4);
            code.Rip(data + One, 0xF3, 0x0F, 0x58, 0x05);
            code.Rip(data + One, 0xF3, 0x0F, 0x58, 0x0D);
            code.Emit(0x0F, 0x57, 0xD2);
            code.Emit(0x0F, 0x2E, 0xC2);
            code.Branch(hide, 0x0F, 0x86);
            code.Emit(0x0F, 0x2E, 0xCA);
            code.Branch(hide, 0x0F, 0x86);
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x5E, 0x05);
            code.Rip(data + ReferenceHeight, 0xF3, 0x0F, 0x5E, 0x0D);
            code.Emit(0xF3, 0x0F, 0x5D, 0xC1);

            code.Emit(0x0F, 0x28, 0xC8, 0x0F, 0x28, 0xD0);
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x59, 0x0D);
            code.Rip(data + ReferenceHeight, 0xF3, 0x0F, 0x59, 0x15);
            if (timer)
            {
                TimerEntry(code);
                code.Emit(0x45, 0x8B, 0x5A, TimerDisplayPacket.Alignment);
                code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x6A, TimerDisplayPacket.X, 0xF3, 0x0F, 0x59, 0xE8);
                code.Emit(0x41, 0xF6, 0xC3, TimerDisplayPacket.RightSide);
                code.Branch("timerStoreX", 0x0F, 0x84);
                code.Emit(0xF3, 0x0F, 0x58, 0xE9);
                code.Label("timerStoreX");
                code.Emit(0xF3, 0x0F, 0x11, 0x68, 0x40);
                code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x4A, TimerDisplayPacket.Width, 0xF3, 0x0F, 0x59, 0xC8);
                code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x6A, TimerDisplayPacket.Y, 0xF3, 0x0F, 0x59, 0xE8);
                code.Emit(0x44, 0x89, 0xD9, 0x83, 0xE1, 0x03, 0x45, 0x31, 0xDB);
            }
            else
            {
                code.Rip(data + Corner, 0x44, 0x8B, 0x1D);
                code.Emit(0x0F, 0x28, 0xE8);
                code.Rip(data + Margin, 0xF3, 0x0F, 0x59, 0x2D);
                code.Emit(0xF3, 0x0F, 0x11, 0x68, 0x40);
                code.Emit(0xF3, 0x0F, 0x5C, 0xCD, 0xF3, 0x0F, 0x5C, 0xCD);
                code.Emit(0x0F, 0x28, 0xE8);
                code.Rip(data + VerticalMargin, 0xF3, 0x0F, 0x59, 0x2D);
                code.Emit(0x44, 0x89, 0xD9, 0x83, 0xE1, 0x01);
            }
            code.Emit(0xF3, 0x0F, 0x11, 0x48, 0x6C, 0x89, 0x48, 0x7C);
            code.Emit(0x0F, 0x28, 0xC8);
            code.Rip(data + BoxHeight, 0xF3, 0x0F, 0x59, 0x0D);
            code.Emit(0xF3, 0x0F, 0x11, 0x48, 0x70);

            if (timer)
            {
                code.Emit(0xF3, 0x41, 0x0F, 0x59, 0x42, TimerDisplayPacket.Height);
                code.Emit(0x48, 0x8B, 0x50, 0x20, 0xF3, 0x0F, 0x5E, 0x42, 0x18);
            }
            else code.Rip(data + FontScale, 0xF3, 0x0F, 0x59, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x50, 0xF3, 0x0F, 0x11, 0x40, 0x54);

            // igFont uses 0/2 for top/bottom.
            code.Emit(0x44, 0x89, 0xDA, 0x83, 0xE2, 0x02, 0x89, 0x90); code.Int(0x80);
            code.Emit(0x0F, 0x28, 0xE5);
            code.Emit(0x85, 0xD2);
            code.Branch(prefix + "StoreY", 0x0F, 0x84);
            code.Emit(0x0F, 0x28, 0xE2);
            code.Emit(0xF3, 0x0F, 0x5C, 0xE5, 0xF3, 0x0F, 0x5C, 0xE1);
            code.Label(prefix + "StoreY");
            code.Emit(0xF3, 0x0F, 0x11, 0x60, 0x44);
        }

        private static void FloatField(RuntimeCode code, int field, float value)
        {
            code.Emit(0xC7, 0x80);
            code.Int(field);
            code.Emit(BitConverter.GetBytes(value));
        }
    }
}
