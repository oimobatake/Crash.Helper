using System.Linq;

namespace Crash.Helper.Memory
{
    internal sealed class GameMemoryProfile
    {
        internal string Name { get; private set; }
        internal int ModuleSize { get; private set; }
        internal int[] Lives { get; private set; }
        internal int[] Masks { get; private set; }
        internal int[] DeathFlag { get; private set; }
        internal int[] ForcedMovementPlatform { get; private set; }
        internal int ZoneInfoSystem { get; private set; }
        internal int[] CurrentLevel { get; private set; }
        internal int[] LoadMap { get; private set; }
        internal int[] SecretLevel { get; private set; }
        internal int[] Fade { get; private set; }
        internal int[] Loading { get; private set; }
        internal int[][] Position { get; private set; }
        internal int PositionCodeOffset { get; private set; }
        internal int FadeCodeOffset { get; private set; }
        internal byte[] FadeOriginal { get; private set; }
        internal int[][] Flags { get; private set; }
        internal byte?[] LevelLockPattern { get; private set; }
        internal LevelRestartProfile Restart { get; private set; }
        internal SecretLaunchProfile LaunchSecret { get; private set; }
        internal EnabledDisplayProfile EnabledDisplay { get; private set; }
        internal Camera.CameraMemoryProfile Camera { get; private set; }
        internal int PlayerManager { get; private set; }
        internal int CameraSystem { get; private set; }
        internal int FrameClock { get; private set; }
        internal int WorldPositionGetter { get; private set; }
        internal int ActorTeleport { get; private set; }
        internal int ActorTeleportSlot { get; private set; }
        internal int[] PositionStores { get; private set; }
        internal int PhysicsStoreCall { get; private set; }
        internal Memory.Masks.MaskEventProfile MaskEvents { get; private set; }
        internal Memory.Respawn.RespawnMemoryProfile Respawn { get; private set; }
        internal bool RelativeScriptFields { get; private set; }

        internal static readonly GameMemoryProfile Steam = new GameMemoryProfile
        {
            Name = "Steam", ModuleSize = 30883840,
            EnabledDisplay = new EnabledDisplayProfile(0x5b50a076, 0xAE25B5, 0xE04B30, 0xAE6050, 0xAE7530,
                0xDF1100, 0xDCE730, 0xAF8A50, 0x16C6CF8),
            Fade = new[] { 0x01A8FEB8, 0x374 },
            Loading = new[] { 0x01A8FEB8, 0xA0, 0x22C },
            Camera = Memory.Camera.CameraMemoryProfile.Steam,
            PlayerManager = 0x1A665E8, CameraSystem = 0x1A890E0, FrameClock = 0x1A61888,
            WorldPositionGetter = 0xC003B0, ActorTeleport = 0x508EA0, ActorTeleportSlot = 0x200,
            PositionStores = new[] { 0xC0582A, 0xC05B6D, 0x12C9578 }, PhysicsStoreCall = 0x1133DE0,
            MaskEvents = new Memory.Masks.MaskEventProfile(0x169BB9, new byte[] { 0xE8, 0x32, 0x62, 0x1B, 0 },
                0xDDC490, 0xCBC2A0, 0xC988C0, 0xC5EF20, 0xDF0E10, 0xCBC740),
            Respawn = Memory.Respawn.RespawnMemoryProfile.Steam,
            PositionCodeOffset = 0x12C9578,
            FadeCodeOffset = 0x11D6EF, FadeOriginal = new byte[] { 0x0F, 0x29, 0x41, 0x10 },
            Lives = new[] { 0x01AA27C8, 0x10 },
            Masks = new[] { 0x01A69A98, 0x30, 0x1E0 },
            DeathFlag = new[] { 0x01A69A98, 0x30, 0x15C0 },
            ForcedMovementPlatform = new[] { 0x01A69A98, 0x30, 0x1A20 },
            ZoneInfoSystem = 0x1A5B690,
            CurrentLevel = new[] { 0x01A5C6E0 },
            LoadMap = new[] { 0x01A5C6D8, 0x18 },
            SecretLevel = new[] { 0x01A69A98, 0x30, 0x1740 },
            LaunchSecret = new SecretLaunchProfile(0x4E4758, new byte[]
            {
                0xE8, 0xFB, 0xF0, 0xFF, 0xFF, 0x48, 0x8B, 0x54, 0x24, 0x58, 0x48, 0x8D, 0x4C, 0x24, 0x20,
                0x33, 0xC0, 0x48, 0xC7, 0x44, 0x24, 0x30, 0x00, 0x00, 0x00, 0x00, 0x48, 0x83, 0xC2, 0x10,
                0x48, 0x89, 0x44, 0x24, 0x20, 0x48, 0x89, 0x44, 0x24, 0x28, 0xE8, 0x73, 0xF9, 0x82, 0x00
            }),
            Restart = new LevelRestartProfile(0x169B90, 0x1A5C690, 0x118190, 0x1AA1F68,
                new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08 },
                new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x55, 0x56, 0x57 }),
            Position = new[]
            {
                new[] { 0x01A5C160, 0x18, 0x8, 0x80 },
                new[] { 0x01A5C160, 0x18, 0x8, 0x84 },
                new[] { 0x01A5C160, 0x18, 0x8, 0x88 }
            },
            Flags = BuildFlags(new[] { 0x01A69A98, 0x30 },
                new[] { 0x1D20, 0x1EA0, 0x1D80, 0x1F00, 0x1E40, 0x1DE0, 0x3220, 0x3280, 0x3100, 0x30A0, 0x3160, 0x31C0 }),
            LevelLockPattern = new byte?[] { 0x41, 0x88, 0x00, 0x48, 0x85, 0xD2, 0x74, null, 0x49, 0x83, 0xC8, 0xFF }
        };

        internal static readonly GameMemoryProfile Xbox = new GameMemoryProfile
        {
            Name = "Xbox(PC)", ModuleSize = 30633984, RelativeScriptFields = true,
            EnabledDisplay = new EnabledDisplayProfile(0x682e9dfa, 0xABB3C5, 0xDF6BA0, 0xABEAC0, 0xABFD20,
                0xDDFD70, 0xDB9940, 0xAD0910, 0x16E2D48),
            Fade = new[] { 0x01AB7AE0, 0x374 },
            Loading = new[] { 0x01AB7AE0, 0xA0, 0x22C },
            Camera = Memory.Camera.CameraMemoryProfile.Xbox,
            PlayerManager = 0x1A8DCC8, CameraSystem = 0x1AB09E0, FrameClock = 0x1A8B5B0,
            WorldPositionGetter = 0xBD4E80, ActorTeleport = 0x4F6130, ActorTeleportSlot = 0x218,
            PositionStores = new[] { 0xBDAA05, 0xBDAD7C, 0x12E2818 }, PhysicsStoreCall = 0x114D180,
            MaskEvents = new Memory.Masks.MaskEventProfile(0x15BB61, new byte[] { 0xE8, 0x7A, 0xAF, 0x0E, 0 },
                0xDC8B60, 0xC940C0, 0xC6EC50, 0xC33BF0, 0xDDFB60,
                timerHandleGetter: 0x7B0C0, timerRetain: 0xDDFB50, timerRemove: 0xCB0370, timerStopWrapper: 0xC94678,
                deltaFieldOffset: 0, deltaStorageOffset: 0x10),
            Respawn = Memory.Respawn.RespawnMemoryProfile.Xbox,
            PositionCodeOffset = 0x12E2818,
            FadeCodeOffset = 0x10C47A, FadeOriginal = new byte[] { 0x0F, 0x11, 0x41, 0x10 },
            Lives = new[] { 0x01AC9C00, 0x10 },
            Masks = new[] { 0x01A93118, 0x30, 0x1B8 },
            ForcedMovementPlatform = new[] { 0x01A93118, 0x30, 0x19F8 },
            ZoneInfoSystem = 0x1A80890,
            DeathFlag = new[] { 0x01AD1288, 0x28, 0x18, 0x88, 0x40, 0x18, 0x30, 0x10 },
            CurrentLevel = new[] { 0x01A84000 },
            LoadMap = new[] { 0x01A83FF8, 0x18 },
            SecretLevel = new[] { 0x01A93118, 0x30, 0x1718 },
            LaunchSecret = new SecretLaunchProfile(0x4C9572, new byte[]
            {
                0xE8, 0xBB, 0xF1, 0xFF, 0xFF, 0x48, 0x8B, 0x54, 0x24, 0x58, 0x48, 0x8D, 0x4C, 0x24, 0x20,
                0x0F, 0x57, 0xC0, 0x33, 0xC0, 0x48, 0x83, 0xC2, 0x10, 0x48, 0x89, 0x44, 0x24, 0x30,
                0x0F, 0x11, 0x44, 0x24, 0x20, 0xE8, 0xF9, 0x0E, 0x82, 0x00
            }),
            Restart = new LevelRestartProfile(0x15BB40, 0x1A83FB0, 0x1070D0, 0x1AC9368,
                new byte[] { 0x48, 0x89, 0x4C, 0x24, 0x08 },
                new byte[] { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x48, 0x89, 0x6C, 0x24, 0x20 }),
            Position = new[]
            {
                new[] { 0x01A83B50, 0xE0, 0x80 },
                new[] { 0x01A83B50, 0xE0, 0x84 },
                new[] { 0x01A83B50, 0xE0, 0x88 }
            },
            Flags = BuildFlags(new[] { 0x01A8E348, 0x320, 0x20, 0xC8, 0x70 },
                new[] { 0x3F8, 0x578, 0x458, 0x5D8, 0x518, 0x4B8 })
                .Concat(BuildFlags(new[] { 0x01AD1288, 0x28, 0x18, 0x88, 0x40, 0x28 },
                    new[] { 0xA28, 0xA88, 0x908, 0x8A8, 0x968, 0x9C8 })).ToArray(),
            LevelLockPattern = new byte?[] { 0x41, 0x88, 0x00, 0x48, 0x85, 0xD2, 0x0F, 0x84, null, null, null, null, 0x48, 0x89, 0x5C, 0x24, 0x30 }
        };

        internal static GameMemoryProfile FromModuleSize(int size)
        {
            if (size == Steam.ModuleSize) return Steam;
            if (size == Xbox.ModuleSize) return Xbox;
            return null;
        }

        private static int[][] BuildFlags(int[] root, int[] offsets)
        {
            var result = new int[offsets.Length][];
            for (int i = 0; i < offsets.Length; i++)
            {
                result[i] = new int[root.Length + 1];
                root.CopyTo(result[i], 0);
                result[i][root.Length] = offsets[i];
            }
            return result;
        }
    }
}
