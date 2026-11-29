using System;
using System.Diagnostics;
using System.IO;

namespace Crash.Helper
{
    internal static class HelperLog
    {
        private static readonly object Sync = new object();
        private static readonly Version HelperVersion = typeof(HelperLog).Assembly.GetName().Version;
        private static string gameContext = "Game=Unknown | Stage=Unknown | State=Unknown";
        private static string lastMessage;
        private static DateTime lastWritten;

        internal static void SetGameContext(string version, string stage, string state)
        {
            string context = $"Game={version} | Stage={stage} | State={state}";
            lock (Sync) gameContext = context;
        }

        private static string Describe(string operation, Exception error) =>
            $"[Crash Helper={HelperVersion} | {gameContext}] {operation}: {error}";

        private static string FormatLine(string message) =>
            $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}" + Environment.NewLine + Environment.NewLine;

        internal static string Format(string operation, Exception error)
        {
            lock (Sync) return FormatLine(Describe(operation, error));
        }

        internal static void Error(string operation, Exception error)
        {
            lock (Sync)
            {
                string message = Describe(operation, error);
                if (message == lastMessage && DateTime.UtcNow - lastWritten < TimeSpan.FromSeconds(30)) return;
                lastMessage = message;
                lastWritten = DateTime.UtcNow;
                string line = FormatLine(message);
                try { File.AppendAllText(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "CrashHelper.log"), line); }
                catch
                {
                    try
                    {
                        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashHelper");
                        Directory.CreateDirectory(directory);
                        File.AppendAllText(Path.Combine(directory, "CrashHelper.log"), line);
                    }
                    catch { Trace.WriteLine(line); }
                }
            }
        }
    }
}
