using System.Collections.Generic;
using Crash.Helper.Controls;
using Crash.Helper.Memory;

namespace Crash.Helper
{
    internal static class HelperHotkeyActions
    {
        public static IReadOnlyList<Hotkey> Create(CrashMemory memory, DataControl data, LevelSelectorControl levels, PositionControl position, CameraControl camera, PracticeControl practice)
        {
            var hotkeys = new List<Hotkey>();
            void AddGroup(string group, params Hotkey[] actions)
            {
                foreach (var action in actions) action.Group = group;
                hotkeys.AddRange(actions);
            }

            AddGroup("Data",
                new Hotkey("Set lives to 0", KeyModifiers.None, 0, () => data.SetLives(0)),
                new Hotkey("Set lives to 99", KeyModifiers.None, 0, () => data.SetLives(99)),
                new Hotkey("Mask +1", KeyModifiers.None, 0, () => data.ChangeMasks(1)),
                new Hotkey("Mask -1", KeyModifiers.None, 0, () => data.ChangeMasks(-1)),
                new Hotkey("Freeze lives", KeyModifiers.None, 0, data.ToggleFreezeLives),
                new Hotkey("Freeze masks", KeyModifiers.None, 0, data.ToggleFreezeMasks));
            AddGroup("Level",
                new Hotkey("Level Restart", KeyModifiers.None, 0, levels.RestartSelectedLevel),
                new Hotkey("Launch Game", KeyModifiers.None, 0, levels.LaunchSelectedLevel),
                new Hotkey("Level Lock", KeyModifiers.None, 0, data.ToggleLevelLock),
                new Hotkey("Secret Level", KeyModifiers.None, 0, data.ToggleSecretLevel),
                new Hotkey("Previous level", KeyModifiers.None, 0, () => levels.MoveSelection(-1)),
                new Hotkey("Next level", KeyModifiers.None, 0, () => levels.MoveSelection(1)));
            AddGroup("Position",
                new Hotkey("Freeze X", KeyModifiers.None, 0, () => position.ToggleFreeze(0)),
                new Hotkey("Freeze Y", KeyModifiers.None, 0, () => position.ToggleFreeze(1)),
                new Hotkey("Freeze Z", KeyModifiers.None, 0, () => position.ToggleFreeze(2)),
                PositionMovement("Forward", 1, 1),
                PositionMovement("Back", 1, -1),
                PositionMovement("Left", 0, -1),
                PositionMovement("Right", 0, 1),
                PositionMovement("Up", 2, 1),
                PositionMovement("Down", 2, -1),
                new Hotkey("Position XYZ Speed x2", KeyModifiers.None, 0, () => { }) { RepeatWhileHeld = true, PositionSpeedBoost = true },
                new Hotkey("Position Save", KeyModifiers.None, 0, position.SavePosition),
                new Hotkey("Position TP", KeyModifiers.None, 0, position.Teleport) { RepeatWhileHeld = true, RepeatIntervalMilliseconds = 16 },
                new Hotkey("Toggle position input", KeyModifiers.None, 0, position.ToggleMovement));
            AddGroup("Camera",
                new Hotkey("Control XYZ", KeyModifiers.None, 0, () => camera.ToggleFreeze(false)),
                new Hotkey("Control YawPitch", KeyModifiers.None, 0, () => camera.ToggleFreeze(true)),
                CameraMovement("Forward", 1, 1),
                CameraMovement("Back", 1, -1),
                CameraMovement("Left", 0, -1),
                CameraMovement("Right", 0, 1),
                CameraMovement("Up", 2, 1),
                CameraMovement("Down", 2, -1),
                CameraMovement("Yaw (Left)", 3, 1),
                CameraMovement("Yaw (Right)", 3, -1),
                CameraMovement("Pitch (Up)", 4, -1),
                CameraMovement("Pitch (Down)", 4, 1),
                new Hotkey("XYZ Speed x2", KeyModifiers.None, 0, () => { }) { RepeatWhileHeld = true, CameraSpeedBoost = true },
                new Hotkey("Camera Save", KeyModifiers.None, 0, camera.SaveCamera),
                new Hotkey("Camera TP", KeyModifiers.None, 0, camera.Teleport) { RepeatWhileHeld = true, RepeatIntervalMilliseconds = 16 },
                new Hotkey("Follow Player", KeyModifiers.None, 0, camera.ToggleFollow),
                new Hotkey("Orbit Camera", KeyModifiers.None, 0, camera.ToggleOrbit),
                OrbitMovement(camera, "Orbit Horizontal -", 0, -1),
                OrbitMovement(camera, "Orbit Horizontal +", 0, 1),
                OrbitMovement(camera, "Orbit Vertical -", 1, -1),
                OrbitMovement(camera, "Orbit Vertical +", 1, 1),
                OrbitMovement(camera, "Zoom In", 2, -1),
                OrbitMovement(camera, "Zoom Out", 2, 1),
                new Hotkey("Toggle camera input", KeyModifiers.None, 0, camera.ToggleMovement));
            AddGroup("Practice",
                new Hotkey("Auto Level Restart", KeyModifiers.None, 0, practice.ToggleAutoLevelRestart),
                new Hotkey("Instant Respawn", KeyModifiers.None, 0, practice.ToggleInstantRespawn),
                new Hotkey("Level Timer", KeyModifiers.None, 0, practice.ToggleLevelTimer),
                new Hotkey("Disable fade write", KeyModifiers.None, 0, practice.ToggleFade));
            return hotkeys;
        }

        private static Hotkey OrbitMovement(CameraControl camera, string name, int axis, int direction) =>
            new Hotkey(name, KeyModifiers.None, 0, () => camera.StepOrbit(axis, direction))
            {
                RepeatWhileHeld = true, OrbitAxis = axis, OrbitDirection = direction
            };

        private static Hotkey CameraMovement(string name, int axis, int direction)
        {
            // Keep movement axes independent of the display order.
            return new Hotkey("Camera " + name, KeyModifiers.None, 0, () => { })
            {
                RepeatWhileHeld = true, CameraAxis = axis, CameraDirection = direction
            };
        }

        private static Hotkey PositionMovement(string name, int axis, int direction) =>
            new Hotkey("Position " + name, KeyModifiers.None, 0, () => { })
            {
                RepeatWhileHeld = true, PositionAxis = axis, PositionDirection = direction
            };
    }
}
