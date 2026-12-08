using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    [SupportedOSPlatform("linux")]
    internal static bool HasAdoptionWork(LauncherConfig config, string configPath, string root, string layout) =>
        AdoptionWork.Paths(config.StateRootDir, LinuxFileAccess.ResolveRealPath(configPath), root, layout).Any();

    [SupportedOSPlatform("linux")]
    private sealed class AdoptionWork
    {
        private const string OwnerFile = ".owner";
        private static readonly FileStreamOptions PrivateWrite = new()
        {
            Access = FileAccess.Write, Mode = FileMode.CreateNew,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        };

        private readonly record struct Owner(string Path, ulong Device, ulong Inode, bool Publishing);
        private sealed record Marker(Owner Owner, string Proof);

        private readonly string prefix;
        private readonly byte[] key;

        internal AdoptionWork(string stateRoot, string settings, string root, string layout)
        {
            prefix = Prefix(settings, root, layout);
            key = ReadKey(stateRoot, settings);
        }

        internal static IEnumerable<string> Paths(string stateRoot, string settings, string root, string layout)
        {
            var prefix = Prefix(settings, root, layout);
            foreach (var parent in new[] { root, Path.GetDirectoryName(root)!, stateRoot }.Distinct(StringComparer.Ordinal))
            {
                SafePath.EnsureNoReparsePoints("/", parent);
                if (!Directory.Exists(parent)) continue;
                foreach (var entry in Directory.EnumerateFileSystemEntries(parent, prefix + "*"))
                    yield return entry;
            }
        }

        internal string Create(string parent, bool publishing = false)
        {
            SafePath.EnsureNoReparsePoints("/", parent);
            var path = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
            if (MkDir(path, 0x1c0) != 0) throw new IOException("비공개 설치 작업 폴더를 만들 수 없습니다.");
            WriteMarker(path, Identity(path), publishing, initial: true);
            RuntimeStatePersistence.FlushLinuxDirectory(parent);
            return path;
        }

        internal bool ValidateTree(string path)
        {
            try
            {
                var marker = ReadMarker(path);
                CheckTree(path);
                return marker.Publishing;
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            {
                throw new IOException("설치 작업 폴더의 소유 표식 또는 경로를 확인할 수 없어 파일을 보존했습니다.", error);
            }
        }

        internal void MarkPublishing(string path)
        {
            var marker = ReadMarker(path);
            if (!marker.Publishing) WriteMarker(path, Identity(path), publishing: true, initial: false);
        }

        internal void Remove(string path)
        {
            var marker = ReadMarker(path);
            CheckTree(path);

            // Isolate the private tree by name, and confirm its identity after rename.
            // No path inside the live installation is eligible for this operation.
            var isolated = marker.Path + ".cleanup";
            if (path != isolated) LinuxFileAccess.PublishEntry(path, isolated);
            if (ReadMarker(isolated) != marker)
                throw new IOException("설치 작업 폴더가 바뀌어 파일을 보존했습니다.");
            CheckTree(isolated);
            Directory.Delete(isolated, recursive: true);
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(isolated)!);
        }

        private static void CheckTree(string path)
        {
            LinuxAdoptionPath.RequireNoMount(path);
            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.TryPop(out var directory))
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    if (SafePath.IsReparsePoint(entry))
                        throw new IOException("설치 작업 폴더에 링크가 있어 파일을 보존했습니다.");
                    if (Directory.Exists(entry)) pending.Push(entry);
                }
        }

        private Owner ReadMarker(string path)
        {
            var name = Path.GetFileName(path);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !LinuxAdoptionPath.IsWorkName(name))
                throw new IOException("런처 설치 작업 폴더를 확인할 수 없습니다. 파일을 보존했습니다.");
            var identity = Identity(path);
            using var input = LinuxFileAccess.OpenRegularRead(Path.Combine(path, OwnerFile));
            var file = LinuxFileAccess.Inspect(input.SafeFileHandle);
            if (file.Uid != LinuxFileAccess.EffectiveUserId || (file.Mode & 0x3f) != 0 || input.Length > 8192)
                throw new IOException("설치 작업 폴더의 소유 표식을 확인할 수 없습니다. 파일을 보존했습니다.");
            var marker = JsonSerializer.Deserialize<Marker>(input, JsonFiles.Options);
            if (marker is null || marker.Owner.Path != LinuxAdoptionPath.OriginalWorkPath(path) ||
                marker.Owner.Device != identity.Device || marker.Owner.Inode != identity.Inode ||
                marker.Proof is not { Length: 64 } || !marker.Proof.All(Uri.IsHexDigit) ||
                !CryptographicOperations.FixedTimeEquals(Proof(marker.Owner), Convert.FromHexString(marker.Proof)))
                throw new InvalidDataException("설치 작업 폴더의 소유 표식이 일치하지 않습니다. 파일을 보존했습니다.");
            return marker.Owner;
        }

        private void WriteMarker(string path, LinuxFileAccess.Identity identity, bool publishing, bool initial)
        {
            var owner = new Owner(path, identity.Device, identity.Inode, publishing);
            var marker = new Marker(owner, Convert.ToHexString(Proof(owner)));
            var markerPath = Path.Combine(path, OwnerFile);
            WritePrivate(markerPath, JsonSerializer.SerializeToUtf8Bytes(marker, JsonFiles.Options), replace: !initial);
        }

        private byte[] Proof(Owner owner) => HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(owner, JsonFiles.Options));

        private static LinuxFileAccess.Identity Identity(string path)
        {
            SafePath.EnsureNoReparsePoints("/", path);
            var identity = LinuxFileAccess.InspectDirectory(path);
            if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0)
                throw new IOException("설치 작업 폴더가 런처의 비공개 폴더가 아닙니다. 파일을 보존했습니다.");
            return identity;
        }

        private static string Prefix(string settings, string root, string layout) => LinuxAdoptionPath.WorkPrefix +
            PortableInstallLocations.PathIdentity(JsonSerializer.Serialize(new[] { settings, root, layout }))[..16] + "-";

        private static byte[] ReadKey(string stateRoot, string settings)
        {
            var directory = SafePath.ResolveInsideChecked(stateRoot, ".adoption-ownership");
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _ = Identity(directory);
            var path = SafePath.ResolveInsideChecked(directory, PortableInstallLocations.PathIdentity(settings));
            if (!File.Exists(path)) WritePrivate(path, RandomNumberGenerator.GetBytes(32), replace: false);
            using var input = LinuxFileAccess.OpenRegularRead(path);
            var identity = LinuxFileAccess.Inspect(input.SafeFileHandle);
            if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0 || input.Length != 32)
                throw new IOException("런처의 작업 소유 확인 키를 읽을 수 없습니다.");
            var key = new byte[32];
            input.ReadExactly(key);
            return key;
        }

        private static void WritePrivate(string path, byte[] contents, bool replace)
        {
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, PrivateWrite))
                {
                    output.Write(contents);
                    output.Flush(flushToDisk: true);
                }
                if (replace) File.Move(temporary, path, overwrite: true);
                else LinuxFileAccess.PublishEntry(temporary, path);
                RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(path)!);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
