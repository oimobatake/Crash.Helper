using System;
using System.Diagnostics;
using System.Text;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal sealed class LevelRestartProfile
    {
        internal readonly int MainUpdate, CommandManager, ExecuteCommand, StreamingManager;
        internal readonly int[] StreamingIn, StreamingOut;
        internal readonly byte[] UpdateEntry, CommandEntry;

        internal LevelRestartProfile(int mainUpdate, int commandManager, int executeCommand, int streamingManager,
            byte[] updateEntry, byte[] commandEntry)
        {
            MainUpdate = mainUpdate;
            CommandManager = commandManager;
            ExecuteCommand = executeCommand;
            StreamingManager = streamingManager;
            StreamingIn = new[] { streamingManager, 0x28 };
            StreamingOut = new[] { streamingManager, 0x2A };
            UpdateEntry = updateEntry;
            CommandEntry = commandEntry;
        }
    }

    internal sealed class LevelRestart : IDisposable
    {
        private const int SecretValueOffset = 4;
        private const int CommandOffset = 16;
        private const int ReloadCommand = 1, ExecutingCommand = 2;

        private readonly CrashMemory game;
        private readonly Stopwatch requestAge = new Stopwatch();
        private RuntimeMemory memory;
        private long hook, data;
        private byte[] jump, updateEntry;
        private bool installed;

        internal LevelRestart(CrashMemory game) => this.game = game;

        internal bool CanRestart => game.ProcessHooked && game.Profile?.Restart != null && !requestAge.IsRunning && !IsLoading;

        internal bool IsLoading => game.IsLevelLoading;

        internal bool FullRestart(string command, int? secretLevel)
            => Queue(Encoding.UTF8.GetBytes(command + "\0"), secretLevel, null);

        internal bool ExecuteAutoLevelRestart(LevelTimerStage stage, int? secretLevel)
            => stage.Instance != 0 && stage.IsPlayableStage &&
                Queue(Encoding.UTF8.GetBytes("loadmap " + stage.Map + "\0"), secretLevel, stage);

        private bool Queue(byte[] bytes, int? secretLevel, LevelTimerStage? stage)
        {
            if (!CanRestart) return false;
            var target = game.LoadMap.Process;
            if (memory != null && (memory.Process.HasExited || memory.Process.Id != target.Id)) Dispose();
            if (memory == null) Bind(target, game.Profile);

            bool queued = false;
            memory.WhilePaused(() =>
            {
                if (IsLoading) return;
                if (stage.HasValue && !stage.Value.IsSameVisit(memory.ReadLevelTimerStage())) return;
                if (!installed)
                {
                    memory.Require(hook, updateEntry);
                    installed = true;
                    try { memory.WriteCode(hook, jump); }
                    catch { memory.WriteCode(hook, updateEntry); installed = false; throw; }
                }
                memory.Require(hook, jump);
                memory.Write(data + SecretValueOffset, BitConverter.GetBytes(secretLevel ?? -1));
                memory.Write(data + CommandOffset, bytes);
                memory.Write(data, BitConverter.GetBytes(ReloadCommand));
                requestAge.Restart();
                queued = true;
            });
            return queued;
        }

        private void Bind(Process target, GameMemoryProfile profile)
        {
            var restart = profile.Restart;
            var runtime = new RuntimeMemory(target, profile);
            try
            {
                long mainUpdate = runtime.Base + restart.MainUpdate;
                runtime.Require(mainUpdate, restart.UpdateEntry);
                runtime.Require(runtime.Base + restart.ExecuteCommand, restart.CommandEntry);
                long cave = runtime.Allocate(mainUpdate, 8192);
                long mailbox = cave + 4096;
                runtime.Write(cave, Build(cave, mailbox, runtime.Base, profile));
                runtime.Protect(cave);
                jump = RuntimeCode.Jump(mainUpdate, cave, restart.UpdateEntry.Length);
                updateEntry = restart.UpdateEntry;
                hook = mainUpdate;
                data = mailbox;
                memory = runtime;
            }
            catch { runtime.Retire(); throw; }
        }

        internal void Refresh()
        {
            if (memory == null) return;
            if (memory.Process.HasExited) { Dispose(); return; }
            if (!requestAge.IsRunning) return;
            if (IsLoading || memory.Number(data, 4) == 0 || requestAge.ElapsedMilliseconds >= 2000) Stop();
        }

        internal void Stop()
        {
            if (installed && !memory.Process.HasExited)
            {
                memory.WhilePaused(() =>
                {
                    if (memory.Number(data, 4) != ExecutingCommand)
                        memory.Write(data, BitConverter.GetBytes(0));
                    if (System.Linq.Enumerable.SequenceEqual(memory.Read(hook, updateEntry.Length), updateEntry)) return;
                    memory.Require(hook, jump);
                    memory.WriteCode(hook, updateEntry);
                });
            }
            installed = false;
            requestAge.Reset();
        }

        private static byte[] Build(long cave, long data, long module, GameMemoryProfile profile)
        {
            var restart = profile.Restart;
            var loading = profile.Loading;
            var code = new RuntimeCode(cave);
            code.Save();
            code.RipImmediate(data, 0, 0x81, 0x3D); // cmp dword ptr [request], 0
            code.Branch("restore", 0x0F, 0x84);
            code.RipImmediate(data, ExecutingCommand, 0x81, 0x3D);
            code.Branch("restore", 0x0F, 0x84);

            // Check the game's loading state again on its main update thread.
            code.Rip(module + loading[0], 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x80); code.Int(loading[1]);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            code.Emit(0x80, 0xB8); code.Int(loading[2]); code.Emit(0);
            code.Branch("return", 0x0F, 0x85);
            code.Rip(module + restart.StreamingManager, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            // Streaming can begin before the load screen opens and end after it closes.
            code.Emit(0xF7, 0x40, 0x28, 0xFF, 0x00, 0xFF, 0x00);
            code.Branch("return", 0x0F, 0x85);

            // Apply an unlocked secret selection only when the game accepts the restart.
            var secretOffsets = profile.SecretLevel;
            code.Rip(data + SecretValueOffset, 0x8B, 0x05);
            code.Emit(0x83, 0xF8, 0xFF); // -1 keeps the existing Level Lock behavior.
            code.Branch("load", 0x0F, 0x84);
            code.Rip(module + secretOffsets[0], 0x48, 0x8B, 0x15);
            code.Emit(0x48, 0x85, 0xD2);
            code.Branch("load", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x92); code.Int(secretOffsets[1]);
            code.Emit(0x48, 0x85, 0xD2);
            code.Branch("load", 0x0F, 0x84);
            code.Emit(0x89, 0x82); code.Int(secretOffsets[2]);

            code.Label("load");
            code.RipImmediate(data, ExecutingCommand, 0xC7, 0x05);
            // Use the immediate command entry so an active Level Lock cannot replace this request.
            code.Rip(module + restart.CommandManager, 0x48, 0x8D, 0x0D);
            code.Rip(data + CommandOffset, 0x48, 0x8D, 0x15);
            code.Call(module + restart.ExecuteCommand);
            code.Label("return");
            code.RipImmediate(data, 0, 0xC7, 0x05);
            code.Label("restore");
            code.Restore();
            code.Emit(restart.UpdateEntry);
            code.Emit(RuntimeCode.Jump(code.Address, module + restart.MainUpdate + restart.UpdateEntry.Length));
            return code.Finish();
        }

        public void Dispose()
        {
            Stop();
            if (memory != null && !memory.Process.HasExited && memory.Number(data, 4) == ExecutingCommand)
                throw new InvalidOperationException("Waiting for a level restart to finish.");
            memory?.Retire();
            memory = null;
        }
    }
}
