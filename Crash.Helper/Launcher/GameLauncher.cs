using System;
using System.Diagnostics;

namespace Crash.Helper.Launcher
{
    internal sealed class GameLauncher
    {
        private readonly HelperSettings settings;
        internal GameLauncher(HelperSettings settings) { this.settings = settings; }

        internal void Launch(GameLaunchVersion version, string levelPath)
        {
            if (version == GameLaunchVersion.XboxPc)
                XboxGameLauncher.Launch(CreateLevelArguments(levelPath));
            else
                Process.Start(CreateSteamStartInfo(levelPath));
        }

        internal static string CreateLevelArguments(string levelPath)
        {
            const string commandPrefix = "loadmap ";
            if (levelPath != null && levelPath.StartsWith(commandPrefix, StringComparison.Ordinal))
                levelPath = levelPath.Substring(commandPrefix.Length);
            return $"--overridemap {levelPath}";
        }

        internal ProcessStartInfo CreateSteamStartInfo(string levelPath)
        {
            return new ProcessStartInfo
            {
                FileName = settings.SteamPath,
                Arguments = "-applaunch 731490 " + CreateLevelArguments(levelPath),
                UseShellExecute = true
            };
        }
    }
}
