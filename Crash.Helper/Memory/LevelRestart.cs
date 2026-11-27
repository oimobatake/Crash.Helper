using System;
using System.Diagnostics;
using System.Text;
using Crash.Helper.Memory.Runtime;

namespace Crash.Helper.Memory
{
    internal sealed class LevelRestart : IDisposable
    {
        private const int MainUpdate = 0x169B90;
        private const int CommandManager = 0x1A5C690;
        private const int ExecuteCommand = 0x118190;
        private const int StreamingManager = 0x1AA1F68;
        private const int SecretValueOffset = 4;
        private const int CommandOffset = 16;
        private static readonly int[] StreamingIn = { StreamingManager, 0x28 };
        private static readonly int[] StreamingOut = { StreamingManager, 0x2A };
        private static readonly byte[] UpdateEntry = { 0x48, 0x89, 0x5C, 0x24, 0x08 };
        private static readonly byte[] CommandEntry = { 0x48, 0x89, 0x5C, 0x24, 0x08, 0x55, 0x56, 0x57 };

        private readonly CrashMemory game;
        private readonly Stopwatch requestAge = new Stopwatch();
        private RuntimeMemory memory;
        private long hook, data;
        private byte[] jump;
        private bool installed;

        internal LevelRestart(CrashMemory game) => this.game = game;

        internal bool CanRestart => game.ProcessHooked && game.Profile == GameMemoryProfile.Steam && !requestAge.IsRunning && !IsLoading;

        internal bool IsLoading => game.IsLoading || LoadingMemory.Read(game.LoadMap.Process, StreamingIn) || LoadingMemory.Read(game.LoadMap.Process, StreamingOut);

        internal bool FullRestart(string command, int? secretLevel)
        {
            if (!CanRestart) return false;
            var target = game.LoadMap.Process;
            if (memory != null && (memory.Process.HasExited || memory.Process.Id != target.Id)) Dispose();
            if (memory == null) Bind(target);

            var bytes = Encoding.UTF8.GetBytes(command + "\0");
            bool queued = false;
            memory.WhilePaused(() =>
            {
                if (IsLoading) return;
                if (!installed)
                {
                    memory.Require(hook, UpdateEntry);
                    try { memory.WriteCode(hook, jump); }
                    catch { memory.WriteCode(hook, UpdateEntry); throw; }
                    installed = true;
                }
                memory.Require(hook, jump);
                memory.Write(data + SecretValueOffset, BitConverter.GetBytes(secretLevel ?? -1));
                memory.Write(data + CommandOffset, bytes);
                memory.Write(data, BitConverter.GetBytes(1));
                requestAge.Restart();
                queued = true;
            });
            return queued;
        }

        private void Bind(Process target)
        {
            var runtime = new RuntimeMemory(target);
            try
            {
                long mainUpdate = runtime.Base + MainUpdate;
                runtime.Require(mainUpdate, UpdateEntry);
                runtime.Require(runtime.Base + ExecuteCommand, CommandEntry);
                long cave = runtime.Allocate(mainUpdate);
                long mailbox = cave + 4096;
                runtime.Write(cave, Build(cave, mailbox, runtime.Base));
                runtime.Protect(cave);
                jump = RuntimeCode.Jump(mainUpdate, cave);
                hook = mainUpdate;
                data = mailbox;
                memory = runtime;
            }
            catch { runtime.Dispose(); throw; }
        }

        internal void Refresh()
        {
            if (memory == null) return;
            if (memory.Process.HasExited) { Dispose(); return; }
            if (!requestAge.IsRunning) return;
            if (IsLoading || requestAge.ElapsedMilliseconds >= 2000) Stop();
        }

        internal void Stop()
        {
            if (installed && !memory.Process.HasExited)
            {
                memory.WhilePaused(() =>
                {
                    memory.Write(data, BitConverter.GetBytes(0));
                    memory.Require(hook, jump);
                    memory.WriteCode(hook, UpdateEntry);
                });
            }
            installed = false;
            requestAge.Reset();
        }

        private static byte[] Build(long cave, long data, long module)
        {
            var code = new RuntimeCode(cave);
            code.Save();
            code.RipImmediate(data, 0, 0x81, 0x3D); // cmp dword ptr [request], 0
            code.Branch("return", 0x0F, 0x84);
            code.RipImmediate(data, 0, 0xC7, 0x05);

            // Check the game's loading state again on its main update thread.
            code.Rip(module + GameMemoryProfile.Steam.Loading[0], 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            code.Emit(0x48, 0x8B, 0x80, 0xA0, 0, 0, 0, 0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            code.Emit(0x80, 0xB8, 0x2C, 0x02, 0, 0, 0);
            code.Branch("return", 0x0F, 0x85);
            code.Rip(module + StreamingManager, 0x48, 0x8B, 0x05);
            code.Emit(0x48, 0x85, 0xC0);
            code.Branch("return", 0x0F, 0x84);
            // Streaming can begin before the load screen opens and end after it closes.
            code.Emit(0xF7, 0x40, 0x28, 0xFF, 0x00, 0xFF, 0x00);
            code.Branch("return", 0x0F, 0x85);

            // Apply an unlocked secret selection only when the game accepts the restart.
            var secretOffsets = GameMemoryProfile.Steam.SecretLevel;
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
            // Use the immediate command entry so an active Level Lock cannot replace this request.
            code.Rip(module + CommandManager, 0x48, 0x8D, 0x0D);
            code.Rip(data + CommandOffset, 0x48, 0x8D, 0x15);
            code.Call(module + ExecuteCommand);
            code.Label("return");
            code.Restore();
            code.Emit(UpdateEntry);
            code.Emit(RuntimeCode.Jump(code.Address, module + MainUpdate + UpdateEntry.Length));
            return code.Finish();
        }

        public void Dispose()
        {
            Stop();
            memory?.Dispose();
            memory = null;
        }
    }
}
