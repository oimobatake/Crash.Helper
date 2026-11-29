using System;
using System.Text;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal static class EnabledDisplayCode
    {
        internal const int Command = 0, Text = 8, Busy = 16, Corner = 20;
        private const int NativeString = 24, One = 32, ReferenceWidth = 36, ReferenceHeight = 40;
        private const int FontScale = 44, Margin = 48, BoxHeight = 52, Caption = 64;
        private static readonly byte[] Label = Encoding.UTF8.GetBytes("Crash Helper Enabled\0");

        internal static byte[] Data(EnabledDisplayPosition position, float fontHeight)
        {
            var data = new byte[Caption + Label.Length];
            BitConverter.GetBytes(1).CopyTo(data, Command);
            BitConverter.GetBytes((int)position).CopyTo(data, Corner);
            BitConverter.GetBytes(1f).CopyTo(data, One);
            BitConverter.GetBytes(1920f).CopyTo(data, ReferenceWidth);
            BitConverter.GetBytes(1080f).CopyTo(data, ReferenceHeight);
            BitConverter.GetBytes(28f / fontHeight).CopyTo(data, FontScale);
            BitConverter.GetBytes(16f).CopyTo(data, Margin);
            BitConverter.GetBytes(80f).CopyTo(data, BoxHeight);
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
            code.RipImmediate(data + Command, 0, 0x81, 0x3D);
            code.Branch("cleanup", 0x0F, 0x84);
            code.Rip(data + Text, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("show", 0x0F, 0x85);

            // Check that the engine still owns the font before taking a reference of our own.
            if (fontPoolIndex >= 0)
            {
                code.Emit(0x49, 0x8B, 0x46, 0x20, 0x48, 0x8B, 0x40, 0x28, 0x48, 0x8B, 0x40, 0x18);
                code.Emit(0x0F, 0xBA, 0xA0); code.Int((fontPoolIndex / 32) * 4); code.Emit((byte)(fontPoolIndex % 32));
                code.Branch("failed", 0x0F, 0x83);
                code.Emit(0x48, 0xB8); code.Long(fontSource);
                code.Emit(0x4C, 0x39, 0x70, 0x18);
                code.Branch("failed", 0x0F, 0x85);
            }
            else
            {
                code.Emit(0x48, 0xB8); code.Long(fontSource);
            }
            code.Emit(0x48, 0xBA); code.Long(font);
            code.Emit(0x48, 0x39, 0x50, fontPoolIndex >= 0 ? (byte)0x20 : (byte)0x28);
            code.Branch("failed", 0x0F, 0x85);
            code.Emit(0x49, 0xBA); code.Long(module + profile.FontVtable);
            code.Emit(0x4C, 0x39, 0x12);
            code.Branch("failed", 0x0F, 0x85);
            code.Call(module + profile.CreateText);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("failed", 0x0F, 0x84);
            code.Rip(data + Text, 0x48, 0x89, 0x05);

            // Assign the font with the same reference semantics as igTextManager::CreateText.
            code.Emit(0x48, 0xBA); code.Long(font);
            code.Emit(0x48, 0x8B, 0x48, 0x20, 0x48, 0x89, 0x50, 0x20);
            code.Call(module + profile.ReplaceReference);
            code.Rip(data + Text, 0x48, 0x8B, 0x05);

            // SetText needs a box and a scale to count glyphs before the first draw.
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x6C);
            code.Rip(data + BoxHeight, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x70);
            code.Rip(data + FontScale, 0xF3, 0x0F, 0x10, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x50, 0xF3, 0x0F, 0x11, 0x40, 0x54);
            code.Emit(0xC7, 0x40, 0x5C); code.Int(-1);
            code.Emit(0xC7, 0x40, 0x60); code.Int(1); // Vertical gradient from the game's button legend.
            code.Emit(0xC7, 0x40, 0x64); code.Int(-1);
            code.Emit(0xC7, 0x40, 0x68); code.Int(unchecked((int)0xFFB9B489));
            code.Emit(0xC6, 0x80); code.Int(0xc9); code.Emit(1);
            FloatField(code, 0xcc, -1);
            FloatField(code, 0xd0, 4);
            code.Emit(0xC7, 0x80); code.Int(0xd4); code.Int(unchecked((int)0xFF000000));
            FloatField(code, 0xd8, 0.01f);

            code.Rip(data + NativeString, 0x48, 0x8D, 0x0D);
            code.Rip(data + Caption, 0x48, 0x8D, 0x15);
            code.Call(module + profile.SetString);
            code.Rip(data + Text, 0x48, 0x8B, 0x0D);
            code.Rip(data + NativeString, 0x48, 0x8D, 0x15);
            code.Call(module + profile.SetText);
            code.Rip(data + NativeString, 0x48, 0x8D, 0x0D);
            code.Emit(0x31, 0xD2);
            code.Call(module + profile.SetString);
            code.Rip(data + Text, 0x48, 0x8B, 0x05);
            code.Emit(0x83, 0xB8); code.Int(0xf0); code.Emit(0);
            code.Branch("failed", 0x0F, 0x84);

            code.Label("show");
            EmitViewportLayout(code, data);
            code.Emit(0xC6, 0x80); code.Int(0xc8); code.Emit(0);
            code.Branch("done", 0xE9);
            code.Label("hide");
            code.Emit(0xC6, 0x80); code.Int(0xc8); code.Emit(1);
            code.Branch("done", 0xE9);

            code.Label("failed");
            code.RipImmediate(data + Command, 0, 0xC7, 0x05);
            code.Label("cleanup");
            code.Rip(data + Text, 0x48, 0x8B, 0x15);
            code.Emit(0x48, 0x85, 0xD2);
            code.Branch("done", 0x0F, 0x84);
            code.Emit(0x48, 0xB9); code.Long(renderer);
            code.Call(module + profile.DeleteText);
            code.Emit(0x31, 0xC0);
            code.Rip(data + Text, 0x48, 0x89, 0x05);

            code.Label("done");
            code.Rip(data + Busy, 0xF0, 0xFF, 0x0D);
            code.Restore();
            code.Emit(RuntimeCode.Jump(code.Address, module + profile.OriginalCall));
            return code.Finish();
        }

        private static void EmitViewportLayout(RuntimeCode code, long data)
        {
            // The game adds the letterbox origin when drawing. Lay out text in image-local coordinates.
            code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x86); code.Int(0xc0);
            code.Emit(0xF3, 0x41, 0x0F, 0x10, 0x8E); code.Int(0xc4);
            code.Rip(data + One, 0xF3, 0x0F, 0x58, 0x05);
            code.Rip(data + One, 0xF3, 0x0F, 0x58, 0x0D);
            code.Emit(0x0F, 0x57, 0xD2);
            code.Emit(0x0F, 0x2E, 0xC2);
            code.Branch("hide", 0x0F, 0x86);
            code.Emit(0x0F, 0x2E, 0xCA);
            code.Branch("hide", 0x0F, 0x86);
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x5E, 0x05);
            code.Rip(data + ReferenceHeight, 0xF3, 0x0F, 0x5E, 0x0D);
            code.Emit(0xF3, 0x0F, 0x5D, 0xC1);

            code.Emit(0x0F, 0x28, 0xC8, 0x0F, 0x28, 0xD0);
            code.Rip(data + ReferenceWidth, 0xF3, 0x0F, 0x59, 0x0D); // xmm1 = image width.
            code.Rip(data + ReferenceHeight, 0xF3, 0x0F, 0x59, 0x15); // xmm2 = image height.
            code.Emit(0x0F, 0x28, 0xE8);
            code.Rip(data + Margin, 0xF3, 0x0F, 0x59, 0x2D); // xmm5 = scaled margin.
            code.Emit(0xF3, 0x0F, 0x11, 0x68, 0x40);
            code.Emit(0xF3, 0x0F, 0x5C, 0xCD, 0xF3, 0x0F, 0x5C, 0xCD);
            code.Emit(0xF3, 0x0F, 0x11, 0x48, 0x6C); // The text box spans the image minus both margins.

            code.Emit(0x0F, 0x28, 0xC8);
            code.Rip(data + BoxHeight, 0xF3, 0x0F, 0x59, 0x0D); // xmm1 = text box height.
            code.Emit(0xF3, 0x0F, 0x11, 0x48, 0x70);
            code.Rip(data + FontScale, 0xF3, 0x0F, 0x59, 0x05);
            code.Emit(0xF3, 0x0F, 0x11, 0x40, 0x50, 0xF3, 0x0F, 0x11, 0x40, 0x54);

            // igFont uses 0/1 for left/right and 0/2 for top/bottom.
            code.Rip(data + Corner, 0x8B, 0x15);
            code.Emit(0x8B, 0xCA, 0x83, 0xE1, 0x01, 0x89, 0x48, 0x7C);
            code.Emit(0x83, 0xE2, 0x02, 0x89, 0x90); code.Int(0x80);
            code.Emit(0x0F, 0x28, 0xE5); // xmm4 = top margin.
            code.Emit(0x85, 0xD2);
            code.Branch("storeY", 0x0F, 0x84);
            code.Emit(0x0F, 0x28, 0xE2); // Bottom box begins at image height minus the margin and box height.
            code.Emit(0xF3, 0x0F, 0x5C, 0xE5, 0xF3, 0x0F, 0x5C, 0xE1);
            code.Label("storeY");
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
