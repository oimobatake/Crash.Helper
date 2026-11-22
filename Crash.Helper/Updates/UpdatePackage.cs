using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;

namespace Crash.Helper.Updates
{
    [DataContract]
    internal sealed class UpdatePackage
    {
        [DataMember] internal string TargetPath;
        [DataMember] internal string Tag;
        [DataMember] internal string Sha256;
        [DataMember] internal string PreviousSha256;
        [DataMember] internal long Size;
        [DataMember] internal int ParentId;
        [DataMember] internal long ParentStartTicks;
        [DataMember(EmitDefaultValue = false)] internal string Phase;
        internal string DirectoryPath;
        internal string Id => new DirectoryInfo(DirectoryPath).Name;
        internal string PayloadPath => Path.Combine(DirectoryPath, "package.exe");
        internal string ManifestPath => Path.Combine(DirectoryPath, "update.json");
        internal string PreviousPath => Path.Combine(DirectoryPath, "previous.exe");

        internal static string Hash(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        internal void Validate(string path)
        {
            Version version;
            if (!UpdateRelease.TryVersion(Tag, out version) || new FileInfo(path).Length != Size ||
                !string.Equals(Hash(path), Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The update does not match its release size or SHA-256 digest.");
            var assembly = AssemblyName.GetAssemblyName(path);
            if (assembly.Name != "Crash.Helper" || assembly.Version != version || assembly.ProcessorArchitecture == ProcessorArchitecture.X86)
                throw new InvalidDataException("The executable identity, version or architecture does not match the release.");
        }

        internal void Save()
        {
            string temporary = ManifestPath + ".tmp";
            using (var stream = File.Create(temporary))
            {
                new DataContractJsonSerializer(typeof(UpdatePackage)).WriteObject(stream, this);
                stream.Flush(true);
            }
            MoveInPlace(temporary, ManifestPath, overwrite: true);
        }

        internal void SetPhase(string phase) { Phase = phase; Save(); }

        internal static void CopyFlushed(string source, string destination)
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output);
                output.Flush(true);
            }
        }

        internal static void MoveInPlace(string source, string destination, bool overwrite)
        {
            const uint writeThrough = 8, replaceExisting = 1;
            if (!MoveFileEx(source, destination, writeThrough | (overwrite ? replaceExisting : 0)))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveFileEx(string existingPath, string newPath, uint flags);

        internal static UpdatePackage Load(string directory)
        {
            using (var stream = new FileStream(Path.Combine(directory, "update.json"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                var package = (UpdatePackage)new DataContractJsonSerializer(typeof(UpdatePackage)).ReadObject(stream);
                if (package == null) throw new InvalidDataException("The update manifest is empty.");
                package.DirectoryPath = directory;
                return package;
            }
        }
    }
}
