using System.ComponentModel;
using System.Diagnostics;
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

    internal sealed record Item(string Path, object Directory, object File, WindowsPathLease.FileIdentity FileId,
        long Bytes, DateTimeOffset Modified, string Generation)
    {
        internal bool SharedWrite { get; init; }
        internal bool PlainInheritance { get; init; } = true;
        internal string? SharedWriterSids { get; init; }
        internal string? WriteDeleteSids { get; init; }
        internal bool PrivateAppAccess { get; init; }
        internal string? AppendIdentity { get; init; }
    }
    internal sealed record Preview(Item[] Items, int Kept, int Skipped, string? Guard = null, Func<Preview>? Refresh = null,
        string? ReceiptDirectory = null, string[]? Notices = null)
    {
        internal int Count => Items.Length;

        internal IEnumerable<string> Lines() => Items.GroupBy(item => Path.GetDirectoryName(item.Path), Paths)
            .Select(group => $"{Display(group.Key!)} · {group.Count()}개 · {group.Sum(item => item.Bytes)} B")
            .Concat(Notices ?? [])
            .Append($"삭제 예정 {Count}개 · {Items.Sum(item => item.Bytes)} B · 보존 {Kept}개 · 건너뜀 {Skipped}개");
    }

    internal sealed record Result(int Removed, long Freed, int Kept, int Skipped, string? Log = null)
    {
        public override string ToString() => FormattableString.Invariant(
            $"OK removed={Removed} freed={Freed} kept={Kept} skipped={Skipped} log={(Log is null ? "-" : JsonSerializer.Serialize(Log))}");
    }

    internal static Preview SettingsUnavailable() => new([], 0, 1, Notices: [LogConfigurationProtection.Notice]);

    internal sealed class Inventory
    {
        private readonly Func<Item, bool>? _allowsFile;
        private readonly Func<string, string?>? _findMountNotice;
        private readonly List<Item> _items = [];
        private readonly HashSet<(string Directory, string Generation)> _blocked = [];
        private readonly HashSet<string> _notices = [];
        private int _kept, _skipped;

        internal Inventory(Func<Item, bool>? allowsFile = null, Func<string, string?>? findMountNotice = null) =>
            (_allowsFile, _findMountNotice) = (allowsFile, findMountNotice);

        internal void Add(string directory, Func<string, bool> matches, int keep, TimeSpan age, bool protectToday = false, bool checkMount = true)
        {
            var items = Read(directory, matches, checkMount);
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

        internal List<Item> Read(string directory, Func<string, bool> matches, bool checkMount = true)
        {
            var items = new List<Item>();
            try
            {
                if (MountBlocked) return items;
                if (checkMount && _findMountNotice?.Invoke(directory) is { } notice)
                {
                    Skip(notice);
                    return items;
                }
                if (!Directory.Exists(directory)) return items;
                using var bound = OpenDirectory(directory);
                foreach (var path in Directory.EnumerateFiles(directory))
                {
                    var name = Path.GetFileName(path);
                    if (!IsProductLogName(name) || !matches(name)) continue;
                    try
                    {
                        LauncherSlotPaths.CheckWrite(path);
                        using var file = bound.Open(path, delete: false);
                        var item = bound.Read(path, file);
                        if (_allowsFile is not null && !_allowsFile(item)) throw new UnauthorizedAccessException();
                        items.Add(item);
                    }
                    catch (Exception error) when (Inaccessible(error))
                    {
                        _blocked.Add((directory, Generation(path)));
                        Skip(error is BoundaryException ? $"{Display(directory)} · {error.Message}" :
                            $"{Display(directory)} · 파일 보호 또는 사용 상태를 확인하세요.");
                    }
                }
            }
            catch (DirectoryNotFoundException) { }
            catch (Exception error) when (Inaccessible(error)) { Skip(error is BoundaryException ? error.Message : null); }
            return items;
        }

        internal void Keep(int count) => _kept += count;
        internal void Skip(string? notice = null)
        {
            _skipped++;
            if (notice is not null) _notices.Add(notice);
        }
        internal bool MountBlocked => _notices.Contains(LogMountBoundary.Notice);
        internal Preview Plan(string? guard = null) => new(MountBlocked ? [] : _items.DistinctBy(item => item.Path, Paths).ToArray(), _kept, _skipped,
            guard, Notices: _notices.ToArray());
        internal void Include(IEnumerable<Item> items) => _items.AddRange(items);
        internal bool Blocked(string directory, string generation) => _blocked.Contains((directory, generation));
    }

    internal static Result Apply(Preview preview, Action<string>? beforeQuarantine = null)
    {
        var lockStarted = Stopwatch.GetTimestamp();
        using var guard = TakeGuard(preview.Guard, lockStarted);
        var removed = 0;
        var freed = 0L;
        var skipped = preview.Skipped;
        var refreshed = preview.Refresh?.Invoke();
        if (refreshed is { Count: 0, Notices: { } notices })
            foreach (var notice in notices) Console.Error.WriteLine(notice);
        var currentPlan = refreshed?.Items.ToHashSet();
        foreach (var group in preview.Items.GroupBy(item => (Path.GetDirectoryName(item.Path), item.Generation)))
        {
            var entries = group.ToArray();
            if (entries.Any(item => !IsProductLogName(Path.GetFileName(item.Path)) ||
                currentPlan is not null && !currentPlan.Contains(item)))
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
                    if (directory.Delete(entries[index], files.Handles[index], beforeQuarantine))
                    {
                        removed++;
                        freed += entries[index].Bytes;
                    }
                    else skipped++;
            }
            catch (Exception error) when (Inaccessible(error)) { skipped += entries.Length; }
        }
        var resultSummary = new Result(removed, freed, preview.Kept, skipped);
        if (preview.ReceiptDirectory is not { } receipt || preview.Count == 0 ||
            refreshed is not null && !Paths.Equals(receipt, refreshed.ReceiptDirectory)) return resultSummary;
        var log = Path.Combine(receipt, $"log-clean-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.log");
        try
        {
            if (HasProtectedComponent(receipt)) return resultSummary;
            if (OperatingSystem.IsLinux())
            {
                var ancestor = receipt;
                while (!Directory.Exists(ancestor)) ancestor = Path.GetDirectoryName(ancestor)!;
                using var bound = OpenLinuxDirectory(ancestor);
            }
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

    private static DirectoryBinding OpenDirectory(string directory) =>
        HasProtectedComponent(directory) ? throw new BoundaryException("보호 폴더의 로그는 보존합니다.") :
        OperatingSystem.IsWindows() ? new WindowsDirectory(directory) :
        OperatingSystem.IsLinux() ? new LinuxDirectory(directory) :
        throw new PlatformNotSupportedException();

    internal static string? DirectoryBoundaryReason(string directory)
    {
        if (!Directory.Exists(directory)) return null;
        try { using var bound = OpenDirectory(directory); return null; }
        catch (BoundaryException error) { return error.Message; }
        catch (Exception error) when (Inaccessible(error)) { return "로그 폴더의 소유권 또는 접근 상태를 확인하세요."; }
    }

    private abstract class DirectoryBinding : IDisposable
    {
        internal abstract SafeFileHandle Open(string path, bool delete);
        internal abstract Item Read(string path, SafeFileHandle file);
        internal abstract bool Delete(Item item, SafeFileHandle file, Action<string>? beforeQuarantine);
        public abstract void Dispose();
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsDirectory : DirectoryBinding
    {
        private readonly WindowsPathLease _lease = new();
        private readonly WindowsPathLease.FileIdentity _identity;
        private readonly SecurityIdentifier _user;
        private readonly bool _allowTrustedOwner;
        private readonly bool _appRemoval;
        private readonly bool _plainInheritance = true;

        internal WindowsDirectory(string path, bool allowTrustedOwner = false, string? appRoot = null)
        {
            using var user = WindowsIdentity.GetCurrent();
            _user = user.User ?? throw new UnauthorizedAccessException();
            _allowTrustedOwner = allowTrustedOwner;
            _appRemoval = appRoot is not null;
            try
            {
                if (appRoot is not null)
                {
                    if (Path.GetPathRoot(appRoot) is not { Length: 3 } volume ||
                        !string.Equals(new DriveInfo(volume).DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
                        throw new BoundaryException("로컬 NTFS 앱 폴더에서 다시 시도하세요.");
                    var folders = new Stack<string>();
                    for (var folder = path; !Paths.Equals(folder, appRoot); folder = Path.GetDirectoryName(folder)!)
                        folders.Push(folder);
                    var rootHandle = _lease.PinDirectoryForOwnerCheck(appRoot);
                    _ = RequireAppOwner(rootHandle, _user);
                    var volumeId = WindowsPathLease.ReadIdentity(rootHandle).Volume;
                    _identity = WindowsPathLease.ReadIdentity(rootHandle);
                    while (folders.TryPop(out var folder))
                    {
                        var handle = _lease.PinDirectoryForOwnerCheck(folder);
                        var descriptor = RequireAppOwner(handle, _user);
                        _plainInheritance &= InheritsAppPermissions(descriptor);
                        _identity = WindowsPathLease.ReadIdentity(handle);
                        if (_identity.Volume != volumeId) throw new BoundaryException("별도 볼륨의 폴더를 남깁니다.");
                    }
                    return;
                }
                _lease.PinDirectory(path);
                WindowsPortableStorage.ValidateUpdateDirectory(path, _user.Value);
                var acl = new DirectoryInfo(path).GetAccessControl(AccessControlSections.Owner);
                if (!AllowsOwner(acl.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier)) throw new UnauthorizedAccessException();
                _identity = WindowsPathLease.ReadDirectoryIdentity(path);
            }
            catch { _lease.Dispose(); throw; }
        }

        internal override SafeFileHandle Open(string path, bool delete) => WindowsPathLease.OpenBoundHandle(path, delete);

        internal override Item Read(string path, SafeFileHandle file)
        {
            if (_appRemoval)
            {
                var appDescriptor = RequireAppOwner(file, _user);
                var proof = WindowsPathLease.ReadFileStamp(file);
                if (proof.Identity.Volume != _identity.Volume) throw new BoundaryException("별도 볼륨의 파일을 남깁니다.");
                var sharedWriters = SharedWriterSids(appDescriptor, _user);
                return new(path, _identity, proof, proof.Identity, proof.Length, DateTimeOffset.FromFileTime(proof.LastWrite), Generation(path))
                {
                    SharedWrite = sharedWriters != "",
                    PlainInheritance = _plainInheritance && InheritsAppPermissions(appDescriptor),
                    SharedWriterSids = sharedWriters,
                    WriteDeleteSids = WriteDeleteSids(appDescriptor),
                    PrivateAppAccess = HasPrivateAppAccess(appDescriptor, _user)
                };
            }
            var info = new FileInfo(path);
            var acl = info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
            var security = acl.GetSecurityDescriptorBinaryForm();
            var descriptor = new RawSecurityDescriptor(security, 0);
            if (!AllowsOwner(descriptor.Owner) || descriptor.DiscretionaryAcl is null ||
                WindowsPortableStorage.BlockingUpdateGrants(descriptor.DiscretionaryAcl, _user).Any())
                throw new UnauthorizedAccessException();
            var stamp = WindowsPathLease.ReadFileStamp(file);
            return new(path, _identity, stamp, stamp.Identity, stamp.Length, DateTimeOffset.FromFileTime(stamp.LastWrite), Generation(path))
            {
                AppendIdentity = !_allowTrustedOwner && IsRotationName(info.Name)
                    ? $"{_identity}/{info.CreationTimeUtc.Ticks}/{info.Attributes}/{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(security))}"
                    : null
            };
        }

        private bool AllowsOwner(SecurityIdentifier? owner) => _allowTrustedOwner
            ? WindowsPortableStorage.IsUninstallOwner(owner, _user) : owner is not null && _user.Equals(owner);

        internal override bool Delete(Item item, SafeFileHandle file, Action<string>? beforeQuarantine)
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

    [SupportedOSPlatform("windows")]
    internal static RawSecurityDescriptor RequireAppOwner(SafeFileHandle handle, SecurityIdentifier? user = null)
    {
        using var identity = user is null ? WindowsIdentity.GetCurrent() : null;
        var descriptor = WindowsPathLease.ReadOwnerAndAcl(handle);
        var current = user ?? identity!.User;
        if (current is null || !WindowsPortableStorage.IsAppRemovalOwner(descriptor.Owner, current))
            throw new AppRemovalOwnerException();
        return descriptor;
    }

    [SupportedOSPlatform("windows")]
    private static bool InheritsAppPermissions(RawSecurityDescriptor descriptor) =>
        (descriptor.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0 && descriptor.DiscretionaryAcl is { } acl &&
        acl.OfType<QualifiedAce>().Any(ace => ace.IsInherited && ace.AceQualifier == AceQualifier.AccessAllowed) &&
        !acl.OfType<QualifiedAce>().Any(ace => !ace.IsInherited && ace.AceQualifier == AceQualifier.AccessDenied);

    [SupportedOSPlatform("windows")]
    private static string? SharedWriterSids(RawSecurityDescriptor descriptor, SecurityIdentifier user)
    {
        if (descriptor.DiscretionaryAcl is not { } acl || acl.Cast<GenericAce>().Any(ace => IsEffectiveAce(ace) && ace is not QualifiedAce))
            return null;
        var grants = WindowsPortableStorage.BlockingUpdateGrants(acl, user).Where(IsEffectiveAce).ToArray();
        return grants.All(ace => ace is CommonAce { IsCallback: false })
            ? JoinSids(grants.Select(ace => ace.SecurityIdentifier.Value)) : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? WriteDeleteSids(RawSecurityDescriptor descriptor)
    {
        const int genericAll = 0x10000000, genericWrite = 0x40000000;
        const int write = (int)FileSystemRights.WriteData | genericWrite | genericAll;
        const int delete = (int)FileSystemRights.Delete | genericAll;
        if (descriptor.DiscretionaryAcl is not { } acl || acl.Cast<GenericAce>().Any(ace => IsEffectiveAce(ace) && ace is not QualifiedAce))
            return null;
        var entries = acl.OfType<QualifiedAce>().Where(IsEffectiveAce).ToArray();
        if (entries.Any(ace => ace.AceQualifier == AceQualifier.AccessDenied && (ace.AccessMask & (write | delete)) != 0))
            return null;
        var grants = entries.OfType<CommonAce>().Where(ace => !ace.IsCallback && ace.AceQualifier == AceQualifier.AccessAllowed)
            .GroupBy(ace => ace.SecurityIdentifier.Value)
            .Where(group => group.Any(ace => (ace.AccessMask & write) != 0) && group.Any(ace => (ace.AccessMask & delete) != 0));
        return JoinSids(grants.Select(group => group.Key));
    }

    [SupportedOSPlatform("windows")]
    private static bool IsEffectiveAce(GenericAce ace) => (ace.AceFlags & AceFlags.InheritOnly) == 0;

    [SupportedOSPlatform("windows")]
    private static bool HasPrivateAppAccess(RawSecurityDescriptor descriptor, SecurityIdentifier user)
    {
        const int genericRead = unchecked((int)0x80000000);
        const int sensitive = WindowsPortableStorage.UpdateWriteMask | (int)FileSystemRights.ReadData | genericRead;
        if (descriptor.DiscretionaryAcl is not { } acl) return false;
        var entries = acl.Cast<GenericAce>().Where(IsEffectiveAce).ToArray();
        return entries.Length != 0 && entries.All(ace =>
            ace is CommonAce { AceQualifier: AceQualifier.AccessAllowed, IsCallback: false } allow &&
            ((allow.AccessMask & sensitive) == 0 || WindowsPortableStorage.IsAppRemovalOwner(allow.SecurityIdentifier, user)));
    }

    private static string JoinSids(IEnumerable<string> sids) => string.Join('|', sids.Distinct().Order(StringComparer.Ordinal));

    internal sealed class AppRemovalOwnerException() : UnauthorizedAccessException(
        "다른 Windows 계정이 소유한 앱 파일 또는 폴더입니다. 소유자를 확인해 주세요.");

    [SupportedOSPlatform("linux")]
    private sealed class LinuxDirectory : DirectoryBinding
    {
        private readonly string _path;
        private readonly SafeFileHandle _directory;
        private readonly LinuxFileAccess.Identity _identity;
        private readonly LogCleanupLinuxLease _lease;

        internal LinuxDirectory(string path, bool allowStickyDirectory = false, IReadOnlySet<string>? legacyDirectories = null)
        {
            _path = path;
            _directory = OpenLinuxDirectory(path, rejectMountedLeaf: !allowStickyDirectory,
                allowStickyLeaf: allowStickyDirectory, legacyDirectories: legacyDirectories);
            try
            {
                _identity = LinuxFileAccess.Inspect(_directory);
                _lease = new();
            }
            catch { _directory.Dispose(); throw; }
        }

        internal override SafeFileHandle Open(string path, bool delete)
        {
            var file = OpenAt(_directory, Path.GetFileName(path), NonBlocking);
            try
            {
                if (LinuxMountId(file) != LinuxMountId(_directory))
                    throw new BoundaryException("마운트된 파일은 보존합니다.");
                _lease.Acquire(file);
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        internal void CheckHeldLock(string path, SafeFileHandle handle)
        {
            if (LinuxMountId(handle) != LinuxMountId(_directory) || !LinuxFileAccess.CanWriteDirectory(_path) ||
                Read(path, handle).Bytes != 0)
                throw new BoundaryException("잠금 파일을 안전하게 정리할 수 없습니다.");
            // The uninstall still holds its ordinary exclusive flock on this writable
            // handle. Check for other open handles without releasing that flock.
            _lease.Acquire(handle, heldWritable: true);
            LogCleanupLinuxLease.Release(handle);
        }

        internal override Item Read(string path, SafeFileHandle file)
            => ReadProof(path, file, allowLegacyMode: false);

        internal Item ReadProof(string path, SafeFileHandle file, bool allowLegacyMode)
        {
            var stamp = LinuxFileAccess.InspectSnapshot(file);
            var modeMask = allowLegacyMode ? 0xf000u : 0xf012u;
            if ((stamp.Identity.Mode & modeMask) != 0x8000 || stamp.Identity.Uid != geteuid() ||
                stamp.Links != 1 || stamp.Identity.Device != _identity.Device)
                throw new UnauthorizedAccessException();
            return new(path, _identity, stamp, new(stamp.Identity.Device, stamp.Identity.Inode, 0),
                stamp.Size, DateTimeOffset.FromUnixTimeSeconds(stamp.ModifiedSeconds)
                .AddTicks(stamp.ModifiedNanoseconds / 100), Generation(path));
        }

        internal override bool Delete(Item item, SafeFileHandle file, Action<string>? beforeQuarantine)
        {
            try
            {
                var stickyTemp = _path == "/tmp";
                using var current = OpenLinuxDirectory(_path, rejectMountedLeaf: !stickyTemp, allowStickyLeaf: stickyTemp);
                if (LinuxFileAccess.Inspect(current) != _identity || Read(item.Path, file) != item ||
                    !LogCleanupLinuxLease.Held(file)) return false;
                return MoveAndDelete(_directory, item.Path, file, (LinuxFileAccess.Snapshot)item.File, beforeQuarantine);
            }
            catch (Exception error) when (Inaccessible(error)) { return false; }
        }

        public override void Dispose()
        {
            _lease.Dispose();
            _directory.Dispose();
        }
    }

    [SupportedOSPlatform("linux")]
    private static bool MoveAndDelete(SafeFileHandle parent, string path, SafeFileHandle originalHandle,
        LinuxFileAccess.Snapshot expected, Action<string>? beforeQuarantine)
    {
        var name = Path.GetFileName(path);
        var holdingName = ".uedt-log-clean-" + Guid.NewGuid().ToString("N");
        if (mkdirat(parent, holdingName, 0x1c0) != 0) return false;
        try
        {
            using var holding = OpenQuarantine(parent, holdingName);
            beforeQuarantine?.Invoke(path);
            if (renameat2(parent, name, holding, "entry", 1) != 0) return false; // RENAME_NOREPLACE
            var deleted = false;
            try
            {
                using var staged = OpenAt(holding, "entry", NonBlocking);
                var stamp = LinuxFileAccess.InspectSnapshot(staged);
                // The move changes ctime. Every other field must agree with the approved
                // snapshot and the descriptor held before the move.
                if (LinuxMountId(staged) == LinuxMountId(holding) &&
                    stamp == LinuxFileAccess.InspectSnapshot(originalHandle) &&
                    stamp with { ChangedSeconds = expected.ChangedSeconds, ChangedNanoseconds = expected.ChangedNanoseconds } == expected &&
                    LogCleanupLinuxLease.Held(originalHandle))
                    deleted = unlinkat(holding, "entry", 0) == 0;
                return deleted;
            }
            finally
            {
                if (!deleted && renameat2(holding, "entry", parent, name, 1) != 0)
                    Console.Error.WriteLine("격리 위치에 보존했습니다. " + Display(Path.Combine(Path.GetDirectoryName(path)!, holdingName, "entry")));
            }
        }
        finally { _ = unlinkat(parent, holdingName, 0x200); }
    }

    [SupportedOSPlatform("linux")]
    private static SafeFileHandle OpenQuarantine(SafeFileHandle parent, string name)
    {
        var holding = OpenAt(parent, name, DirectoryOnly);
        try
        {
            var current = LinuxFileAccess.Inspect(holding);
            if (current.Uid != geteuid() || (current.Mode & 0xfff) != 0x1c0 ||
                current.Device != LinuxFileAccess.Inspect(parent).Device || LinuxMountId(holding) != LinuxMountId(parent))
                throw new BoundaryException("계정 전용 격리 폴더를 확인할 수 없습니다.");
            return holding;
        }
        catch { holding.Dispose(); throw; }
    }

    private const int DirectoryOnly = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlocking = 0x800;

    [SupportedOSPlatform("linux")]
    private static SafeFileHandle OpenLinuxDirectory(string path, bool rejectMountedLeaf = false, bool allowStickyLeaf = false,
        IReadOnlySet<string>? legacyDirectories = null)
    {
        var current = OpenAt(null, "/", DirectoryOnly);
        try
        {
            Dictionary<int, LinuxMount>? mounts = null;
            var uid = geteuid();
            var device = LinuxFileAccess.Inspect(current).Device;
            var mount = LinuxMountId(current);
            var segments = Path.GetFullPath(path).Split('/', StringSplitOptions.RemoveEmptyEntries);
            var currentPath = "/";
            for (var index = 0; index < segments.Length; index++)
            {
                currentPath = Path.Combine(currentPath, segments[index]);
                var next = OpenAt(current, segments[index], DirectoryOnly);
                current.Dispose();
                current = next;
                var entry = LinuxFileAccess.Inspect(current);
                var nextMount = LinuxMountId(current);
                if (rejectMountedLeaf && index == segments.Length - 1 && entry.Device != device)
                    throw new BoundaryException("로그 폴더가 별도 마운트라 자동 정리하지 않음");
                if (nextMount != mount || entry.Device != device)
                {
                    mounts ??= ReadLinuxMounts();
                    if (nextMount == mount || entry.Device == device || !mounts.TryGetValue(nextMount, out var boundary) ||
                        boundary.Root != "/" || mounts.Values.Count(value => value.Device == boundary.Device) != 1)
                        throw new BoundaryException("상위 경로의 바인드 마운트 또는 공유 장치를 확인하세요.");
                    mount = nextMount;
                    device = entry.Device;
                }
                var stickyRoot = entry.Uid == 0 && (entry.Mode & 0x200) != 0;
                var approvedModePath = entry.Uid == uid && (legacyDirectories?.Contains(currentPath) ?? false);
                if (entry.Uid != 0 && entry.Uid != uid || (entry.Mode & 0x12) != 0 && !stickyRoot && !approvedModePath)
                    throw LinuxDirectoryAccessViolation(currentPath, entry, uid);
            }
            var info = LinuxFileAccess.Inspect(current);
            if ((info.Uid != uid || (info.Mode & 0x12) != 0 && !(legacyDirectories?.Contains(path) ?? false)) &&
                !(allowStickyLeaf && info.Uid == 0 && (info.Mode & 0x200) != 0))
                throw LinuxDirectoryAccessViolation(Path.GetFullPath(path), info, uid);
            return current;
        }
        catch { current.Dispose(); throw; }
    }

    [SupportedOSPlatform("linux")]
    private static BoundaryException LinuxDirectoryAccessViolation(string path, LinuxFileAccess.Identity entry, uint uid)
    {
        var modeText = Convert.ToString(entry.Mode & 0xfff, 8).PadLeft(4, '0');
        var quoted = "'" + path.Replace("'", "'\"'\"'") + "'";
        var writable = entry.Mode & 0x12;
        if (entry.Uid != uid)
        {
            return writable != 0
                ? new BoundaryException($"공유 쓰기 권한이 있는 타인 소유 폴더입니다: {path} (현재 {modeText}, 소유자 UID {entry.Uid}) · 관리자에게 그룹·기타 쓰기 권한 제거를 요청하세요.")
                : new BoundaryException($"현재 계정이 소유하지 않은 폴더입니다: {path} (현재 {modeText}, 소유자 UID {entry.Uid}) · 관리자에게 소유자와 권한 확인을 요청하세요.");
        }
        var flag = writable == 0x12 ? "go-w" : (writable & 0x10) != 0 ? "g-w" : "o-w";
        return new BoundaryException($"공유 쓰기 권한이 있는 폴더입니다: {path} (현재 {modeText}) · chmod {flag} -- {quoted}");
    }

    [SupportedOSPlatform("linux")]
    internal static void CheckLinuxReceiptDirectory(string home, string receiptRoot)
    {
        using var homeHandle = OpenLinuxDirectory(home, rejectMountedLeaf: false);
        var uid = geteuid();
        var homeDevice = LinuxFileAccess.Inspect(homeHandle).Device;
        var homeMount = LinuxMountId(homeHandle);
        var relative = Path.GetRelativePath(Path.GetFullPath(home), Path.GetFullPath(receiptRoot));
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal))
            throw new BoundaryException("제거 기록 폴더가 홈 경로 아래에 있지 않습니다: " + receiptRoot);
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = homeHandle;
        var ownsCurrent = false;
        var currentPath = Path.GetFullPath(home);
        try
        {
            foreach (var segment in segments)
            {
                currentPath = Path.Combine(currentPath, segment);
                SafeFileHandle next;
                try { next = OpenAt(current, segment, DirectoryOnly); }
                catch (FileNotFoundException) { return; }
                if (ownsCurrent) current.Dispose();
                current = next;
                ownsCurrent = true;
                var info = LinuxFileAccess.Inspect(current);
                if (info.Device != homeDevice || LinuxMountId(current) != homeMount)
                    throw new BoundaryException("제거 기록 폴더가 별도 마운트라 사용할 수 없습니다: " + currentPath);
                if (info.Uid != uid || (info.Mode & 0x12) != 0)
                    throw LinuxDirectoryAccessViolation(currentPath, info, uid);
            }
        }
        finally { if (ownsCurrent) current.Dispose(); }
    }

    [SupportedOSPlatform("linux")]
    internal static void EnsureLinuxReceiptDirectory(string home, string receiptRoot)
    {
        using var homeHandle = OpenLinuxDirectory(home, rejectMountedLeaf: false);
        var uid = geteuid();
        var homeDevice = LinuxFileAccess.Inspect(homeHandle).Device;
        var homeMount = LinuxMountId(homeHandle);
        var relative = Path.GetRelativePath(Path.GetFullPath(home), Path.GetFullPath(receiptRoot));
        if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal))
            throw new BoundaryException("제거 기록 폴더가 홈 경로 아래에 있지 않습니다: " + receiptRoot);
        var segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = homeHandle;
        var ownsCurrent = false;
        var currentPath = Path.GetFullPath(home);
        try
        {
            foreach (var segment in segments)
            {
                currentPath = Path.Combine(currentPath, segment);
                SafeFileHandle next;
                try { next = OpenAt(current, segment, DirectoryOnly); }
                catch (FileNotFoundException)
                {
                    try { LinuxFileAccess.CreateDirectory(current, segment, 0x1c0); }
                    catch (IOException) { /* Concurrent creation is validated by OpenAt below. */ }
                    next = OpenAt(current, segment, DirectoryOnly);
                }
                if (ownsCurrent) current.Dispose();
                current = next;
                ownsCurrent = true;
                var info = LinuxFileAccess.Inspect(current);
                if (info.Device != homeDevice || LinuxMountId(current) != homeMount)
                    throw new BoundaryException("제거 기록 폴더가 별도 마운트라 사용할 수 없습니다: " + currentPath);
                if (info.Uid != uid || (info.Mode & 0x12) != 0)
                    throw LinuxDirectoryAccessViolation(currentPath, info, uid);
            }
            if (!LinuxFileAccess.CanWriteDirectory(LinuxFileAccess.DirectoryHandlePath(current)))
                throw new BoundaryException("제거 기록 폴더에 쓸 수 없습니다: " + currentPath);
        }
        finally { if (ownsCurrent) current.Dispose(); }
    }

    [SupportedOSPlatform("linux")]
    internal static void EnsureLinuxBinDirectory(string home, string binDir)
    {
        using var homeHandle = OpenLinuxDirectory(home, rejectMountedLeaf: false);
        var uid = geteuid();
        var homeDevice = LinuxFileAccess.Inspect(homeHandle).Device;
        var homeMount = LinuxMountId(homeHandle);
        var relative = Path.GetRelativePath(Path.GetFullPath(home), Path.GetFullPath(binDir));
        if (relative != "bin")
            throw new BoundaryException("명령 폴더가 홈의 bin 경로가 아닙니다: " + binDir);
        SafeFileHandle binHandle;
        try { binHandle = OpenAt(homeHandle, "bin", DirectoryOnly); }
        catch (FileNotFoundException)
        {
            try { LinuxFileAccess.CreateDirectory(homeHandle, "bin", 0x1c0); }
            catch (IOException) { }
            binHandle = OpenAt(homeHandle, "bin", DirectoryOnly);
        }
        using (binHandle)
        {
            var info = LinuxFileAccess.Inspect(binHandle);
            if (info.Device != homeDevice || LinuxMountId(binHandle) != homeMount)
                throw new BoundaryException("명령 폴더가 별도 마운트라 사용할 수 없습니다: " + binDir);
            if (info.Uid != uid)
            {
                var modeText = Convert.ToString(info.Mode & 0xfff, 8).PadLeft(4, '0');
                throw new BoundaryException($"현재 계정이 소유하지 않은 명령 폴더입니다: {binDir} (현재 {modeText}, 소유자 UID {info.Uid}) · 관리자에게 소유자와 권한 확인을 요청하세요.");
            }
            // Owned ~/bin with 0775 (group-writable under umask 0002) is allowed without modifying its mode.
            // World-writable (o+w) ~/bin is rejected.
            if ((info.Mode & 0x02) != 0)
            {
                var modeText = Convert.ToString(info.Mode & 0xfff, 8).PadLeft(4, '0');
                var quoted = "'" + binDir.Replace("'", "'\"'\"'") + "'";
                throw new BoundaryException($"모든 사용자에게 쓰기가 열린 명령 폴더입니다: {binDir} (현재 {modeText}) · chmod o-w -- {quoted}");
            }
            if (!LinuxFileAccess.CanWriteDirectory(LinuxFileAccess.DirectoryHandlePath(binHandle)))
                throw new BoundaryException("명령 폴더에 쓸 수 없습니다: " + binDir);
        }
    }

    [SupportedOSPlatform("linux")]
    internal static void VerifyLinuxReceiptFile(string path, bool allowMountedParent)
    {
        var parentPath = Path.GetDirectoryName(path)!;
        using var parent = OpenLinuxDirectory(parentPath, rejectMountedLeaf: !allowMountedParent);
        using var file = OpenAt(parent, Path.GetFileName(path), NonBlocking);
        var stamp = LinuxFileAccess.InspectSnapshot(file);
        if (LinuxMountId(parent) != LinuxMountId(file) || stamp.Identity.Uid != geteuid() ||
            (stamp.Identity.Mode & 0xf000) != 0x8000 || stamp.Links != 1 || (stamp.Identity.Mode & 0x12) != 0)
            throw new BoundaryException("제거 기록 파일의 소유자, 링크 또는 권한을 확인하세요: " + path);
    }

    internal sealed class BoundaryException(string message) : IOException(message);

    internal static bool HasProtectedComponent(string path) =>
        path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part =>
            part.Equals("Saved", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("RuntimeData", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("UserDir", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("uedt-upload", StringComparison.OrdinalIgnoreCase) ||
            part.Equals("uedt-bundle", StringComparison.OrdinalIgnoreCase) ||
            part.StartsWith("uedt-tools-", StringComparison.OrdinalIgnoreCase));

    private sealed record LinuxMount(string Device, string Root);

    private static int LinuxMountId(SafeFileHandle handle)
    {
        var prefix = "mnt_id:";
        var line = File.ReadLines($"/proc/self/fdinfo/{handle.DangerousGetHandle().ToInt64()}")
            .FirstOrDefault(value => value.StartsWith(prefix, StringComparison.Ordinal));
        if (line is not null && int.TryParse(line.AsSpan(prefix.Length), out var id)) return id;
        throw new BoundaryException("마운트 정보를 확인할 수 없는 경로는 보존합니다.");
    }

    private static Dictionary<int, LinuxMount> ReadLinuxMounts() => File.ReadLines("/proc/self/mountinfo")
        .Select(line => line.Split(' ', 6)).ToDictionary(parts => int.Parse(parts[0], CultureInfo.InvariantCulture),
            parts => new LinuxMount(parts[2], parts[3]));

    private static SafeFileHandle OpenAt(SafeFileHandle? directory, string name, int flags)
    {
        var fd = openat(directory?.DangerousGetHandle().ToInt32() ?? -100, name, flags | NoFollow | CloseOnExec);
        if (fd >= 0) return new((IntPtr)fd, true);
        throw Marshal.GetLastPInvokeError() == 2 ? new FileNotFoundException() : new IOException("Cannot bind log path.",
            new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    private static IDisposable? TakeGuard(string? path, long started)
    {
        if (path is null || !OperatingSystem.IsLinux()) return null;
        var directory = OpenLinuxDirectory(path);
        try
        {
            while (!LinuxFileAccess.TryLockConfiguration(directory, exclusive: true))
            {
                var remaining = TimeSpan.FromSeconds(10) - Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero)
                    throw new BoundaryException("반영 작업이 로그 경로를 사용 중입니다. 작업이 끝나면 다시 시도하세요.");
                Thread.Sleep(remaining < TimeSpan.FromMilliseconds(100) ? remaining : TimeSpan.FromMilliseconds(100));
            }
            return directory;
        }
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
    internal static bool IsProductLogName(string name) => IsRotationName(name) || IsCrashName(name);

    [GeneratedRegex(@"\Alauncher-[0-9]{8}(?:-(?:0[1-9]|[1-9][0-9]|overflow))?\.(?:log|jsonl)\z", RegexOptions.CultureInvariant)]
    private static partial Regex RotationName();
    [GeneratedRegex(@"\Acrash-[0-9]{8}-[0-9]{6}-[1-9][0-9]*\.json\z", RegexOptions.CultureInvariant)]
    private static partial Regex CrashName();

    [DllImport("libc", SetLastError = true)] private static extern int openat(int directory, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int unlinkat(SafeFileHandle directory, string name, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int mkdirat(SafeFileHandle directory, string name, uint mode);
    [DllImport("libc", SetLastError = true)] private static extern int renameat2(SafeFileHandle originalDirectory, string original,
        SafeFileHandle destinationDirectory, string destination, uint flags);
    [DllImport("libc")] private static extern uint geteuid();
}
