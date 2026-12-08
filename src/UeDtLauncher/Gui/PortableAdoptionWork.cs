using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher.Gui;

internal sealed partial class PortableInstallLocation
{
    [SupportedOSPlatform("linux")]
    internal static IReadOnlyList<string> InterruptedAdoptionPaths(LauncherConfig config, string configPath, string root,
        string layout, bool configuredDestination)
    {
        var settings = LinuxFileAccess.ResolveRealPath(configPath);
        var paths = AdoptionWork.Paths(config.StateRootDir, settings, root, layout).ToArray();
        if (paths.Length == 0 || configuredDestination || !Directory.Exists(root)) return paths;
        try
        {
            var work = new AdoptionWork(config.StateRootDir, settings, root, layout, createKey: false);
            if (paths.Any(work.MayHavePublished))
                return [root, .. paths.Where(path => !SafePath.IsInside(root, path, StringComparison.Ordinal))];
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            // Unverified work names can be shown to the operator but cannot authorize
            // even a manual cleanup suggestion for the entire destination.
        }
        return paths;
    }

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

        internal AdoptionWork(string stateRoot, string settings, string root, string layout, bool createKey = true)
        {
            prefix = Prefix(settings, root, layout);
            key = ReadKey(stateRoot, settings, createKey);
        }

        internal static IEnumerable<string> Paths(string stateRoot, string settings, string root, string layout)
        {
            var prefix = Prefix(settings, root, layout);
            foreach (var parent in new[] { root, Path.GetDirectoryName(root)!, stateRoot }.Distinct(StringComparer.Ordinal))
            {
                SafePath.EnsureNoReparsePoints("/", parent);
                if (!Directory.Exists(parent)) continue;
                foreach (var entry in Directory.EnumerateFileSystemEntries(parent, prefix + "*"))
                    if (LinuxAdoptionPath.IsWorkName(Path.GetFileName(entry))) yield return entry;
            }
        }

        internal string Create(string parent)
        {
            SafePath.EnsureNoReparsePoints("/", parent);
            var path = Path.Combine(parent, prefix + Guid.NewGuid().ToString("N"));
            if (MkDir(path, 0x1c0) != 0) throw new IOException("비공개 설치 작업 폴더를 만들 수 없습니다.");
            WriteMarker(path, Identity(path), publishing: false);
            RuntimeStatePersistence.FlushLinuxDirectory(parent);
            return path;
        }

        internal bool MayHavePublished(string path)
        {
            var marker = ReadMarker(path);
            return marker.Publishing || File.Exists(Path.Combine(path, ".publishing")) &&
                ReadMarker(path, ".publishing") == (marker with { Publishing = true });
        }

        internal void MarkPublishing(string path)
        {
            _ = ReadMarker(path);
            WriteMarker(path, Identity(path), publishing: true);
        }

        internal string ParkCompleted(string path, string parent)
        {
            _ = ReadMarker(path);
            LinuxAdoptionPath.RequireNoMount(path);
            SafePath.EnsureNoReparsePoints("/", parent);
            var completed = Path.Combine(parent, $".uedt-adopt-complete-{Guid.NewGuid():N}");
            LinuxFileAccess.PublishEntry(path, completed);
            RuntimeStatePersistence.FlushLinuxDirectory(parent);
            return completed;
        }

        private Owner ReadMarker(string path, string fileName = OwnerFile)
        {
            var name = Path.GetFileName(path);
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !LinuxAdoptionPath.IsWorkName(name))
                throw new IOException("런처 설치 작업 폴더를 확인할 수 없습니다. 파일을 보존했습니다.");
            var identity = Identity(path);
            using var input = LinuxFileAccess.OpenRegularRead(Path.Combine(path, fileName));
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

        private void WriteMarker(string path, LinuxFileAccess.Identity identity, bool publishing)
        {
            var owner = new Owner(path, identity.Device, identity.Inode, publishing);
            var marker = new Marker(owner, Convert.ToHexString(Proof(owner)));
            var markerPath = Path.Combine(path, publishing ? ".publishing" : OwnerFile);
            WritePrivate(markerPath, JsonSerializer.SerializeToUtf8Bytes(marker, JsonFiles.Options));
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

        private static byte[] ReadKey(string stateRoot, string settings, bool create)
        {
            var directory = SafePath.ResolveInsideChecked(stateRoot, ".adoption-ownership");
            if (create) Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            _ = Identity(directory);
            var path = SafePath.ResolveInsideChecked(directory, PortableInstallLocations.PathIdentity(settings));
            if (create && !File.Exists(path)) WritePrivate(path, RandomNumberGenerator.GetBytes(32));
            using var input = LinuxFileAccess.OpenRegularRead(path);
            var identity = LinuxFileAccess.Inspect(input.SafeFileHandle);
            if (identity.Uid != LinuxFileAccess.EffectiveUserId || (identity.Mode & 0x3f) != 0 || input.Length != 32)
                throw new IOException("런처의 작업 소유 확인 키를 읽을 수 없습니다.");
            var key = new byte[32];
            input.ReadExactly(key);
            return key;
        }

        private static void WritePrivate(string path, byte[] contents)
        {
            using (var output = new FileStream(path, PrivateWrite))
            {
                output.Write(contents);
                output.Flush(flushToDisk: true);
            }
            RuntimeStatePersistence.FlushLinuxDirectory(Path.GetDirectoryName(path)!);
        }
    }
}
