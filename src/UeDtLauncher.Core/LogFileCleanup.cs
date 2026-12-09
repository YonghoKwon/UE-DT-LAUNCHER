using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal static partial class LogFileCleanup
{
    internal static readonly TimeSpan MinimumAge = TimeSpan.FromDays(1);
    private static StringComparer Paths => SafePath.FileSystemComparer;

    internal sealed record Item(string Path, object Directory, object File, long Bytes, DateTimeOffset Modified, string Generation);
    internal sealed record Preview(Item[] Items, int Kept, int Skipped, string? Guard = null, Func<Preview>? Refresh = null,
        ScratchFolder[]? Scratch = null, string? ReceiptDirectory = null, string? SharedGuard = null)
    {
        internal int Count => Items.Length + (Scratch?.Sum(folder => folder.Entries.Length) ?? 0);

        internal IEnumerable<string> Lines() => Items.GroupBy(item => Path.GetDirectoryName(item.Path), Paths)
            .Select(group => $"{Display(group.Key!)} · {group.Count()}개 · {group.Sum(item => item.Bytes)} B")
            .Concat((Scratch ?? []).Select(folder => $"{Display(folder.Path)} · {folder.Entries.Length}개 · {folder.Bytes} B"))
            .Append($"삭제 예정 {Count}개 · {Items.Sum(item => item.Bytes) + (Scratch?.Sum(folder => folder.Bytes) ?? 0)} B · 보존 {Kept}개 · 건너뜀 {Skipped}개");
    }

    internal sealed record Result(int Removed, long Freed, int Kept, int Skipped, string? Log = null)
    {
        public override string ToString() => FormattableString.Invariant(
            $"OK removed={Removed} freed={Freed} kept={Kept} skipped={Skipped} log={(Log is null ? "-" : JsonSerializer.Serialize(Log))}");
    }

    internal sealed class Inventory
    {
        private readonly Func<string, bool>? _allowsFile;
        private readonly List<Item> _items = [];
        private readonly HashSet<(string Directory, string Generation)> _blocked = [];
        private int _kept, _skipped;

        internal Inventory(Func<string, bool>? allowsFile = null) => _allowsFile = allowsFile;

        internal void Add(string directory, Func<string, bool> matches, int keep, TimeSpan age, bool protectToday = false)
        {
            var items = Read(directory, matches);
            var now = DateTimeOffset.UtcNow;
            var generations = items.GroupBy(item => item.Generation)
                .OrderByDescending(group => group.Max(item => item.Modified));
            foreach (var group in generations)
            {
                if (keep-- > 0 || _blocked.Contains((directory, group.Key)) || group.Any(item => now - item.Modified < age ||
                    protectToday && Path.GetFileName(item.Path).StartsWith($"launcher-{DateTime.Now:yyyyMMdd}", StringComparison.Ordinal)))
                    _kept += group.Count();
                else _items.AddRange(group);
            }
        }

        internal List<Item> Read(string directory, Func<string, bool> matches)
        {
            var items = new List<Item>();
            try
            {
                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    if (!matches(Path.GetFileName(path))) continue;
                    try
                    {
                        if (_allowsFile is not null && !_allowsFile(path)) throw new UnauthorizedAccessException();
                        items.Add(ReadItem(path));
                    }
                    catch (Exception error) when (Inaccessible(error))
                    {
                        _blocked.Add((directory, Generation(path)));
                        _skipped++;
                    }
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (Inaccessible(error)) { _skipped++; }
            return items;
        }

        internal void Keep(int count) => _kept += count;
        internal void Skip() => _skipped++;
        internal Preview Plan(string? guard = null) => new(_items.DistinctBy(item => item.Path, Paths).ToArray(), _kept, _skipped, guard);
        internal void Include(IEnumerable<Item> items) => _items.AddRange(items);
        internal bool Blocked(string directory, string generation) => _blocked.Contains((directory, generation));
    }

    internal static Result Apply(Preview preview)
    {
        using var guard = TakeGuard(preview.Guard);
        using var sharedGuard = TakeGuard(preview.SharedGuard, exclusive: false);
        var removed = 0;
        var freed = 0L;
        var skipped = preview.Skipped;
        var refreshed = preview.Refresh?.Invoke();
        var currentPlan = refreshed?.Items.ToHashSet();
        foreach (var group in preview.Items.GroupBy(item => (Path.GetDirectoryName(item.Path), item.Generation)))
        {
            var entries = group.ToArray();
            if (currentPlan is not null && entries.Any(item => !currentPlan.Contains(item)))
            {
                skipped += entries.Length;
                continue;
            }
            try
            {
                using var directory = OpenDirectory(Path.GetDirectoryName(entries[0].Path)!);
                using var files = new FileBatch();
                foreach (var item in entries)
                    files.Handles.Add(directory.Open(item.Path, delete: true));
                if (entries.Where((item, index) => directory.Read(item.Path, files.Handles[index]) != item).Any())
                {
                    skipped += entries.Length;
                    continue;
                }
                for (var index = 0; index < entries.Length; index++)
                    if (directory.Delete(entries[index], files.Handles[index]))
                    {
                        removed++;
                        freed += entries[index].Bytes;
                    }
                    else skipped++;
            }
            catch (Exception error) when (Inaccessible(error)) { skipped += entries.Length; }
        }
        foreach (var scratch in preview.Scratch ?? [])
        {
            if (refreshed is not null && !(refreshed.Scratch ?? []).Any(folder =>
                folder.Path == scratch.Path && folder.Entries.SequenceEqual(scratch.Entries)))
            {
                skipped += scratch.Entries.Length;
                continue;
            }
            var result = DeleteScratch(scratch);
            removed += result.Removed;
            freed += result.Freed;
            skipped += result.Skipped;
        }
        var resultSummary = new Result(removed, freed, preview.Kept, skipped);
        if (preview.ReceiptDirectory is not { } receipt || preview.Count == 0 ||
            refreshed is not null && !Paths.Equals(receipt, refreshed.ReceiptDirectory)) return resultSummary;
        var log = Path.Combine(receipt, $"log-clean-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.log");
        try
        {
            var text = string.Join(Environment.NewLine, preview.Lines().Append(resultSummary.ToString()));
            var bytes = Encoding.UTF8.GetBytes(text + Environment.NewLine);
            if (OperatingSystem.IsWindows())
            {
                using var file = WindowsPortableStorage.CreatePrivateLog(log);
                file.Write(bytes);
            }
            else ProtectedCredentialFile.Write(log, bytes, managed: false, replace: false);
            return resultSummary with { Log = log };
        }
        catch (Exception error) when (Inaccessible(error))
        {
            // Preserve the deletion result even when the receipt could not be written.
            return resultSummary;
        }
    }

    private sealed class FileBatch : IDisposable
    {
        internal List<SafeFileHandle> Handles { get; } = [];
        public void Dispose() { foreach (var file in Handles) file.Dispose(); }
    }

    private static Item ReadItem(string path)
    {
        LauncherSlotPaths.CheckWrite(path);
        using var directory = OpenDirectory(Path.GetDirectoryName(path)!);
        using var file = directory.Open(path, delete: false);
        return directory.Read(path, file);
    }

    private static DirectoryBinding OpenDirectory(string directory) =>
        OperatingSystem.IsWindows() ? new WindowsDirectory(directory) :
        OperatingSystem.IsLinux() ? new LinuxDirectory(directory) :
        throw new PlatformNotSupportedException();

    private abstract class DirectoryBinding : IDisposable
    {
        internal abstract SafeFileHandle Open(string path, bool delete);
        internal abstract Item Read(string path, SafeFileHandle file);
        internal abstract bool Delete(Item item, SafeFileHandle file);
        public abstract void Dispose();
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsDirectory : DirectoryBinding
    {
        private readonly WindowsPathLease _lease = new();
        private readonly WindowsPathLease.FileIdentity _identity;
        private readonly SecurityIdentifier _user;

        internal WindowsDirectory(string path)
        {
            using var user = WindowsIdentity.GetCurrent();
            _user = user.User ?? throw new UnauthorizedAccessException();
            try
            {
                _lease.PinDirectory(path);
                WindowsPortableStorage.ValidateUpdateDirectory(path, _user.Value);
                var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner);
                if (!_user.Equals(acl.GetOwner(typeof(SecurityIdentifier)))) throw new UnauthorizedAccessException();
                _identity = WindowsPathLease.ReadDirectoryIdentity(path);
            }
            catch { _lease.Dispose(); throw; }
        }

        internal override SafeFileHandle Open(string path, bool delete) => WindowsPathLease.OpenBoundHandle(path, delete);

        internal override Item Read(string path, SafeFileHandle file)
        {
            var acl = new FileInfo(path).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            var descriptor = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
            if (descriptor.Owner is null || !_user.Equals(descriptor.Owner) || descriptor.DiscretionaryAcl is null ||
                WindowsPortableStorage.BlockingUpdateGrants(descriptor.DiscretionaryAcl, _user).Any())
                throw new UnauthorizedAccessException();
            var stamp = WindowsPathLease.ReadFileStamp(file);
            return new(path, _identity, stamp, stamp.Length, DateTimeOffset.FromFileTime(stamp.LastWrite), Generation(path));
        }

        internal override bool Delete(Item item, SafeFileHandle file)
        {
            try
            {
                if (Read(item.Path, file) != item) return false;
                WindowsPathLease.DeleteVerifiedPath(file);
                return true;
            }
            catch (Exception error) when (Inaccessible(error)) { return false; }
        }

        public override void Dispose() => _lease.Dispose();
    }

    [SupportedOSPlatform("linux")]
    private sealed class LinuxDirectory : DirectoryBinding
    {
        private readonly string _path;
        private readonly SafeFileHandle _directory;
        private readonly LinuxFileAccess.Identity _identity;
        private readonly LogCleanupLinuxLease _lease;

        internal LinuxDirectory(string path)
        {
            _path = path;
            if (IsLinuxMount(path)) throw new UnauthorizedAccessException();
            _directory = OpenLinuxDirectory(path);
            try
            {
                _identity = LinuxFileAccess.Inspect(_directory);
                _lease = new();
            }
            catch { _directory.Dispose(); throw; }
        }

        internal override SafeFileHandle Open(string path, bool delete)
        {
            if (IsLinuxMount(path)) throw new UnauthorizedAccessException();
            var file = OpenAt(_directory, Path.GetFileName(path), NonBlocking);
            try
            {
                _lease.Acquire(file);
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        internal override Item Read(string path, SafeFileHandle file)
        {
            var stamp = LinuxFileAccess.InspectSnapshot(file);
            if ((stamp.Identity.Mode & 0xf012) != 0x8000 || stamp.Identity.Uid != geteuid() ||
                stamp.Links != 1 || stamp.Identity.Device != _identity.Device)
                throw new UnauthorizedAccessException();
            return new(path, _identity, stamp, stamp.Size, DateTimeOffset.FromUnixTimeSeconds(stamp.ModifiedSeconds)
                .AddTicks(stamp.ModifiedNanoseconds / 100), Generation(path));
        }

        internal override bool Delete(Item item, SafeFileHandle file)
        {
            try
            {
                using var current = OpenLinuxDirectory(_path);
                using var named = OpenAt(current, Path.GetFileName(item.Path), NonBlocking);
                if (LinuxFileAccess.Inspect(current) != _identity || Read(item.Path, named) != item ||
                    Read(item.Path, file) != item || !LogCleanupLinuxLease.Held(file)) return false;
                return DeleteMoved(item, file);
            }
            catch (Exception error) when (Inaccessible(error)) { return false; }
        }

        private bool DeleteMoved(Item item, SafeFileHandle file)
        {
            var original = Path.GetFileName(item.Path);
            var holdingName = ".uedt-log-clean-" + Guid.NewGuid().ToString("N");
            if (mkdirat(_directory, holdingName, 0x1c0) != 0) return false;
            try
            {
                using var holding = OpenAt(_directory, holdingName, DirectoryOnly);
                if (renameat2(_directory, original, holding, original, 1) != 0) return false; // RENAME_NOREPLACE
                var deleted = false;
                try
                {
                    using var moved = OpenAt(holding, original, NonBlocking);
                    var stillOpen = LinuxFileAccess.InspectSnapshot(file);
                    var before = (LinuxFileAccess.Snapshot)item.File;
                    // rename updates ctime. The open descriptor ties all other fields to the approved inode.
                    if (LinuxFileAccess.InspectSnapshot(moved) == stillOpen &&
                        stillOpen with { ChangedSeconds = before.ChangedSeconds, ChangedNanoseconds = before.ChangedNanoseconds } == before &&
                        LogCleanupLinuxLease.Held(file))
                        deleted = unlinkat(holding, original, 0) == 0;
                    return deleted;
                }
                finally
                {
                    if (!deleted && renameat2(holding, original, _directory, original, 1) != 0)
                        Console.Error.WriteLine("보관한 파일을 확인하세요. " + Display(Path.Combine(_path, holdingName, original)));
                }
            }
            finally { _ = unlinkat(_directory, holdingName, 0x200); } // AT_REMOVEDIR, empty directories only
        }

        public override void Dispose()
        {
            _lease.Dispose();
            _directory.Dispose();
        }
    }

    private const int DirectoryOnly = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlocking = 0x800;

    [SupportedOSPlatform("linux")]
    private static SafeFileHandle OpenLinuxDirectory(string path)
    {
        var current = OpenAt(null, "/", DirectoryOnly);
        try
        {
            var uid = geteuid();
            foreach (var segment in Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenAt(current, segment, DirectoryOnly);
                current.Dispose();
                current = next;
                var entry = LinuxFileAccess.Inspect(current);
                var stickyRoot = entry.Uid == 0 && (entry.Mode & 0x200) != 0;
                if (entry.Uid != 0 && entry.Uid != uid || (entry.Mode & 0x12) != 0 && !stickyRoot)
                    throw new UnauthorizedAccessException();
            }
            var info = LinuxFileAccess.Inspect(current);
            if (info.Uid != uid || (info.Mode & 0x12) != 0) throw new UnauthorizedAccessException();
            return current;
        }
        catch { current.Dispose(); throw; }
    }

    private static SafeFileHandle OpenAt(SafeFileHandle? directory, string name, int flags)
    {
        var fd = openat(directory?.DangerousGetHandle().ToInt32() ?? -100, name, flags | NoFollow | CloseOnExec);
        if (fd >= 0) return new((IntPtr)fd, true);
        throw Marshal.GetLastPInvokeError() == 2 ? new FileNotFoundException() : new IOException("Cannot bind log path.",
            new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    internal static IDisposable? TakeGuard(string? path, bool exclusive = true)
    {
        if (path is null || !OperatingSystem.IsLinux()) return null;
        var directory = OpenLinuxDirectory(path);
        try { LinuxFileAccess.LockConfiguration(directory, exclusive); return directory; }
        catch { directory.Dispose(); throw; }
    }

    internal static bool Inaccessible(Exception error) => error is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or ArgumentException or InvalidDataException;

    internal static string Display(string value) => new(value.Select(character => char.IsControl(character) ? '?' : character).ToArray());
    internal static bool IsWithin(string path, string root) => Paths.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(root)) ||
        path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static string Generation(string path) => IsRotationName(Path.GetFileName(path))
        ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);

    internal static bool IsRotationName(string name) => RotationName().IsMatch(name) &&
        DateOnly.TryParseExact(name.AsSpan(9, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    internal static bool IsCrashName(string name) => CrashName().IsMatch(name) &&
        DateTime.TryParseExact(name.AsSpan(6, 15), "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    [GeneratedRegex(@"\Alauncher-[0-9]{8}(?:-(?:0[1-9]|[1-9][0-9]|overflow))?\.(?:log|jsonl)\z", RegexOptions.CultureInvariant)]
    private static partial Regex RotationName();
    [GeneratedRegex(@"\Acrash-[0-9]{8}-[0-9]{6}-[1-9][0-9]*\.json\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrashName();
    [GeneratedRegex(@"\Alog-clean-[0-9]{14}-[a-f0-9]{32}\.log\z", RegexOptions.CultureInvariant)]
    internal static partial Regex ReceiptName();

    [DllImport("libc", SetLastError = true)] private static extern int openat(int directory, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int unlinkat(SafeFileHandle directory, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int mkdirat(SafeFileHandle directory, string name, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern int renameat2(SafeFileHandle originalDirectory, string original,
        SafeFileHandle destinationDirectory, string destination, uint flags);
    [DllImport("libc")] private static extern uint geteuid();
}
