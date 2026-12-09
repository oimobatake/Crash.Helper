using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Xml;
using System.Xml.Linq;

namespace Crash.Helper
{
    [DataContract]
    public enum GameLaunchVersion
    {
        [EnumMember] Steam = 0,
        [EnumMember] XboxPc = 1
    }

    [DataContract]
    public enum EnabledDisplayPosition
    {
        [EnumMember] TopLeft,
        [EnumMember] TopRight,
        [EnumMember] BottomLeft,
        [EnumMember] BottomRight
    }

    [DataContract]
    public enum TimerDisplayPosition
    {
        [EnumMember] Left,
        [EnumMember] Right
    }

    [Flags, DataContract]
    public enum LevelTimerSplitTriggers
    {
        [EnumMember] None = 0,
        [EnumMember] PassCheckpointCrates = 1,
        [EnumMember] BreakCheckpointCrates = 2,
        [EnumMember] CollectCrystals = 4,
        [EnumMember] CollectGems = 8,
        [EnumMember] StepOnPlatforms = 16,
        [EnumMember] Teleport = 32,
        [EnumMember] Maskform = 64,
        [EnumMember] ClearTime = 128,
        [EnumMember] All = PassCheckpointCrates | BreakCheckpointCrates | CollectCrystals | CollectGems | StepOnPlatforms | Teleport | Maskform | ClearTime
    }

    [DataContract]
    public sealed class HotkeyBinding
    {
        [DataMember] public uint Key { get; set; }
        [DataMember] public KeyModifiers Modifiers { get; set; }
        // XInput button mask (GamepadButton values); zero means no controller binding.
        [DataMember] public uint Gamepad { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<HotkeyBinding> Alternatives { get; set; }

        public HotkeyBinding Clone() => new HotkeyBinding
        {
            Key = Key, Modifiers = Modifiers, Gamepad = Gamepad,
            Alternatives = Alternatives?.FindAll(binding => binding != null).ConvertAll(binding => binding.Clone())
        };

        internal bool IsAssigned => Key != 0 || Gamepad != 0;
    }

    [DataContract]
    public sealed class HelperSettings
    {
        // Steam player and camera coordinates use the engine's original units.
        public const float DefaultPositionXYZSpeed = 30f;
        public const float DefaultCameraXYZSpeed = 30f;
        public const float DefaultCameraFollowVerticalDeadzone = 60f;
        // Per-second approach rate toward the follow target. Zero moves the camera instantly.
        public const float DefaultCameraFollowSpeed = 8f;
        public const string DefaultStartupLevel = "Crash 1 - The Wumpa Islands";
        public static string FilePath => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CrashHelper_Settings.json");
        [DataMember] public string SteamPath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steam.exe");
        [DataMember] public GameLaunchVersion LaunchGameVersion { get; set; } = GameLaunchVersion.Steam;
        [DataMember] public bool HotkeysEnabled { get; set; } = true;
        [DataMember] public bool AutoUpdate { get; set; } = true;
        [DataMember] public bool LevelImageEnabled { get; set; } = true;
        [DataMember] public string StartupLevel { get; set; } = DefaultStartupLevel;
        [DataMember] public EnabledDisplayPosition EnabledDisplayPosition { get; set; }
        [DataMember] public TimerDisplayPosition LevelTimerDisplayPosition { get; set; } = TimerDisplayPosition.Right;
        [DataMember] public LevelTimerSplitTriggers LevelTimerSplit { get; set; } = LevelTimerSplitTriggers.All;
        [DataMember] private int LevelTimerSplitVersion = 2;
        [DataMember] public bool DeathReset { get; set; }
        [DataMember] public bool SingleSplitTimeDisplay { get; set; }
        [DataMember] public bool SplitsTimeOnly { get; set; }
        [DataMember] public bool SegmentTime { get; set; } = true;
        [DataMember] public bool ChangeLogEnabled { get; set; } = true;
        [DataMember] public int ChangeLogDisplayTime { get; set; } = 3;
        [DataMember] public bool ChangeLogHotkeyOnly { get; set; } = true;
        [DataMember] public TimerDisplayPosition ChangeLogDisplayPosition { get; set; } = TimerDisplayPosition.Left;
        [DataMember] public bool AdvancedControlsEnabled { get; set; }
        [DataMember] public bool CameraMoveWithPitch { get; set; } = true;
        [DataMember] public bool CameraMouseControl { get; set; }
        [DataMember] public bool CameraInvertMouseX { get; set; }
        [DataMember] public bool CameraInvertMouseY { get; set; }
        [DataMember] public float PositionXYZSpeed { get; set; } = DefaultPositionXYZSpeed;
        [DataMember] public bool ResetCameraWhenPositionTP { get; set; } = true;
        // Version 1 stores position speed and camera follow deadzone in engine units.
        [DataMember] private int TransformUnitsVersion = 1;
        [DataMember] public float CameraXYZSpeed { get; set; } = DefaultCameraXYZSpeed;
        [DataMember] public float CameraYawPitchSpeed { get; set; } = 0.03f;
        [DataMember] public float CameraMouseXSensitivity { get; set; } = 0.001f;
        [DataMember] public float CameraMouseYSensitivity { get; set; } = 0.001f;
        [DataMember] public float CameraOrbitHorizontalStep { get; set; } = 5f;
        [DataMember] public float CameraOrbitVerticalStep { get; set; } = 5f;
        [DataMember] public float CameraFollowVerticalDeadzone { get; set; } = DefaultCameraFollowVerticalDeadzone;
        [DataMember] public float CameraFollowSpeed { get; set; } = DefaultCameraFollowSpeed;
        [DataMember] public Dictionary<string, HotkeyBinding> Hotkeys { get; set; } = new Dictionary<string, HotkeyBinding>();

        public HelperSettings Clone()
        {
            var copy = new HelperSettings();
            copy.CopyFrom(this);
            return copy;
        }

        public void CopyFrom(HelperSettings source)
        {
            SteamPath = source.SteamPath;
            LaunchGameVersion = source.LaunchGameVersion;
            HotkeysEnabled = source.HotkeysEnabled;
            AdvancedControlsEnabled = source.AdvancedControlsEnabled;
            AutoUpdate = source.AutoUpdate;
            LevelImageEnabled = source.LevelImageEnabled;
            StartupLevel = source.StartupLevel;
            EnabledDisplayPosition = source.EnabledDisplayPosition;
            LevelTimerDisplayPosition = source.LevelTimerDisplayPosition;
            LevelTimerSplit = source.LevelTimerSplit;
            LevelTimerSplitVersion = source.LevelTimerSplitVersion;
            DeathReset = source.DeathReset;
            SingleSplitTimeDisplay = source.SingleSplitTimeDisplay;
            SplitsTimeOnly = source.SplitsTimeOnly;
            SegmentTime = source.SegmentTime;
            ChangeLogEnabled = source.ChangeLogEnabled;
            ChangeLogDisplayTime = source.ChangeLogDisplayTime;
            ChangeLogHotkeyOnly = source.ChangeLogHotkeyOnly;
            ChangeLogDisplayPosition = source.ChangeLogDisplayPosition;
            CameraMoveWithPitch = source.CameraMoveWithPitch;
            CameraMouseControl = source.CameraMouseControl;
            CameraInvertMouseX = source.CameraInvertMouseX;
            CameraInvertMouseY = source.CameraInvertMouseY;
            PositionXYZSpeed = source.PositionXYZSpeed;
            ResetCameraWhenPositionTP = source.ResetCameraWhenPositionTP;
            TransformUnitsVersion = source.TransformUnitsVersion;
            CameraXYZSpeed = source.CameraXYZSpeed;
            CameraYawPitchSpeed = source.CameraYawPitchSpeed;
            CameraMouseXSensitivity = source.CameraMouseXSensitivity;
            CameraMouseYSensitivity = source.CameraMouseYSensitivity;
            CameraOrbitHorizontalStep = source.CameraOrbitHorizontalStep;
            CameraOrbitVerticalStep = source.CameraOrbitVerticalStep;
            CameraFollowVerticalDeadzone = source.CameraFollowVerticalDeadzone;
            CameraFollowSpeed = source.CameraFollowSpeed;
            Hotkeys = new Dictionary<string, HotkeyBinding>();
            foreach (var entry in source.Hotkeys ?? new Dictionary<string, HotkeyBinding>())
                Hotkeys[entry.Key] = entry.Value?.Clone() ?? new HotkeyBinding();
        }

        public static HelperSettings Load()
        {
            var settings = ReadFile(out var original);
            if (original != null)
            {
                byte[] current = settings.Serialize();
                if (!XNode.DeepEquals(original.Root, ReadDocument(current).Root))
                {
                    try { WriteFile(current); }
                    catch (IOException ex) { HelperLog.Error("Clean up settings", ex); }
                    catch (UnauthorizedAccessException ex) { HelperLog.Error("Clean up settings", ex); }
                }
            }
            return settings;
        }

        private static HelperSettings ReadFile(out XDocument original)
        {
            original = null;
            if (!File.Exists(FilePath)) return new HelperSettings();
            original = ReadDocument(File.ReadAllBytes(FilePath));
            if (original.Root?.Attribute("type")?.Value != "object") throw new InvalidDataException("Settings must be a JSON object.");
            var migrated = new XElement(original.Root);
            RenameSetting(migrated, "LevelTimerPosition", nameof(LevelTimerDisplayPosition));
            RenameSetting(migrated, "LevelTimerLaps", nameof(LevelTimerSplit));
            RenameSetting(migrated, "AutoResetAfterDeath", nameof(DeathReset));
            RenameSetting(migrated, "LevelTimerResetOnDeath", nameof(DeathReset));
            RenameSetting(migrated, "SplitTimeOnly", nameof(SplitsTimeOnly));
            using (var reader = migrated.CreateReader())
            {
                var settings = (HelperSettings)new DataContractJsonSerializer(typeof(HelperSettings)).ReadObject(reader);
                if (settings == null) throw new InvalidDataException("Settings are empty.");
                if (settings.Hotkeys == null) settings.Hotkeys = new Dictionary<string, HotkeyBinding>();
                if (!Controls.LevelSelectorControl.Levels.ContainsKey(settings.StartupLevel ?? string.Empty))
                    settings.StartupLevel = DefaultStartupLevel;
                if (!IsMovementValueValid(settings.CameraXYZSpeed)) settings.CameraXYZSpeed = DefaultCameraXYZSpeed;
                if (!IsMovementValueValid(settings.PositionXYZSpeed)) settings.PositionXYZSpeed = DefaultPositionXYZSpeed;
                if (!IsMovementValueValid(settings.CameraYawPitchSpeed)) settings.CameraYawPitchSpeed = 0.03f;
                if (!IsMovementValueValid(settings.CameraMouseXSensitivity)) settings.CameraMouseXSensitivity = 0.001f;
                if (!IsMovementValueValid(settings.CameraMouseYSensitivity)) settings.CameraMouseYSensitivity = 0.001f;
                if (!IsMovementValueValid(settings.CameraOrbitHorizontalStep)) settings.CameraOrbitHorizontalStep = 5f;
                if (!IsMovementValueValid(settings.CameraOrbitVerticalStep)) settings.CameraOrbitVerticalStep = 5f;
                if (!IsMovementValueValid(settings.CameraFollowVerticalDeadzone)) settings.CameraFollowVerticalDeadzone = DefaultCameraFollowVerticalDeadzone;
                if (!IsMovementValueValid(settings.CameraFollowSpeed)) settings.CameraFollowSpeed = DefaultCameraFollowSpeed;
                if (string.IsNullOrWhiteSpace(settings.SteamPath)) settings.SteamPath = new HelperSettings().SteamPath;
                if (settings.LaunchGameVersion != GameLaunchVersion.XboxPc) settings.LaunchGameVersion = GameLaunchVersion.Steam;
                if (!Enum.IsDefined(typeof(EnabledDisplayPosition), settings.EnabledDisplayPosition))
                    settings.EnabledDisplayPosition = EnabledDisplayPosition.TopLeft;
                return settings;
            }
        }

        private static void RenameSetting(XElement root, string oldName, string newName)
        {
            var old = root.Element(oldName);
            if (old != null && root.Element(newName) == null) old.Name = newName;
        }

        private static XDocument ReadDocument(byte[] json)
        {
            using (var reader = JsonReaderWriterFactory.CreateJsonReader(json, XmlDictionaryReaderQuotas.Max))
                return XDocument.Load(reader);
        }

        public void Save() => WriteFile(Serialize());

        private byte[] Serialize()
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true, "  "))
                    new DataContractJsonSerializer(typeof(HelperSettings)).WriteObject(writer, this);
                return stream.ToArray();
            }
        }

        [OnDeserializing]
        private void InitializeDefaults(StreamingContext context)
        {
            // A file created by the Advanced Controls button can contain only its own setting.
            HotkeysEnabled = true;
            AutoUpdate = true;
            LevelImageEnabled = true;
            StartupLevel = DefaultStartupLevel;
            LevelTimerDisplayPosition = TimerDisplayPosition.Right;
            LevelTimerSplit = LevelTimerSplitTriggers.All;
            SegmentTime = true;
            ChangeLogEnabled = ChangeLogHotkeyOnly = true;
            ChangeLogDisplayTime = 3;
            CameraMoveWithPitch = true;
            TransformUnitsVersion = 0;
            PositionXYZSpeed = float.NaN;
            ResetCameraWhenPositionTP = true;
            CameraXYZSpeed = DefaultCameraXYZSpeed;
            CameraYawPitchSpeed = 0.03f;
            CameraMouseXSensitivity = CameraMouseYSensitivity = 0.001f;
            CameraOrbitHorizontalStep = CameraOrbitVerticalStep = 5f;
            CameraFollowVerticalDeadzone = float.NaN;
            CameraFollowSpeed = DefaultCameraFollowSpeed;
        }

        [OnDeserialized]
        private void UpgradeSavedSettings(StreamingContext context)
        {
            if (LevelTimerSplitVersion < 1) LevelTimerSplit |= LevelTimerSplitTriggers.Teleport | LevelTimerSplitTriggers.Maskform;
            if (LevelTimerSplitVersion < 2) LevelTimerSplit |= LevelTimerSplitTriggers.ClearTime;
            LevelTimerSplitVersion = 2;
            ChangeLogDisplayTime = Math.Max(1, Math.Min(10, ChangeLogDisplayTime));
            if (ChangeLogDisplayPosition != TimerDisplayPosition.Right) ChangeLogDisplayPosition = TimerDisplayPosition.Left;
            // Previous settings stored the four corner values. Keep the corresponding side.
            if ((int)LevelTimerDisplayPosition == (int)EnabledDisplayPosition.BottomLeft)
                LevelTimerDisplayPosition = TimerDisplayPosition.Left;
            else if (LevelTimerDisplayPosition != TimerDisplayPosition.Left)
                LevelTimerDisplayPosition = TimerDisplayPosition.Right;

            bool legacy = TransformUnitsVersion < 1;
            PositionXYZSpeed = !IsMovementValueValid(PositionXYZSpeed) ? DefaultPositionXYZSpeed : legacy ? Math.Min(1000, PositionXYZSpeed / 0.0254f) : PositionXYZSpeed;
            CameraFollowVerticalDeadzone = !IsMovementValueValid(CameraFollowVerticalDeadzone) ? DefaultCameraFollowVerticalDeadzone : legacy ? Math.Min(1000, CameraFollowVerticalDeadzone / 0.0254f) : CameraFollowVerticalDeadzone;
            // Update the previous defaults, while preserving customized values.
            if (Math.Abs(PositionXYZSpeed - 0.8f / 0.0254f) < 0.00001f) PositionXYZSpeed = DefaultPositionXYZSpeed;
            if (Math.Abs(CameraFollowVerticalDeadzone - 1.5f / 0.0254f) < 0.00001f) CameraFollowVerticalDeadzone = DefaultCameraFollowVerticalDeadzone;
            TransformUnitsVersion = 1;
        }

        public static void SaveAdvancedControls(bool enabled) => SaveSingleSetting(settings => settings.AdvancedControlsEnabled = enabled);

        private static bool IsMovementValueValid(float value) => !float.IsNaN(value) && value >= 0 && value <= 1000;

        public void SaveMovementValue(string name, float value)
        {
            if (!IsMovementValueValid(value)) throw new ArgumentOutOfRangeException(nameof(value));
            void Apply(HelperSettings settings)
            {
                switch (name)
                {
                    case nameof(CameraXYZSpeed): settings.CameraXYZSpeed = value; break;
                    case nameof(CameraYawPitchSpeed): settings.CameraYawPitchSpeed = value; break;
                    case nameof(CameraMouseXSensitivity): settings.CameraMouseXSensitivity = value; break;
                    case nameof(CameraMouseYSensitivity): settings.CameraMouseYSensitivity = value; break;
                    case nameof(CameraOrbitHorizontalStep): settings.CameraOrbitHorizontalStep = value; break;
                    case nameof(CameraOrbitVerticalStep): settings.CameraOrbitVerticalStep = value; break;
                    case nameof(PositionXYZSpeed): settings.PositionXYZSpeed = value; break;
                    case nameof(CameraFollowVerticalDeadzone): settings.CameraFollowVerticalDeadzone = value; break;
                    case nameof(CameraFollowSpeed): settings.CameraFollowSpeed = value; break;
                    default: throw new ArgumentException("Unknown movement setting.", nameof(name));
                }
            }
            SaveSingleSetting(Apply);
            Apply(this);
        }

        private static void SaveSingleSetting(Action<HelperSettings> change)
        {
            // Apply immediate edits to the saved settings, independently of any open Settings dialog.
            var saved = ReadFile(out _);
            change(saved);
            saved.Save();
        }

        private static void WriteFile(byte[] json)
        {
            string temporaryPath = FilePath + ".tmp";
            File.WriteAllBytes(temporaryPath, json);
            if (File.Exists(FilePath)) File.Replace(temporaryPath, FilePath, null);
            else File.Move(temporaryPath, FilePath);
        }

    }
}
