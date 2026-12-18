using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace UeDtLauncher;

internal sealed partial class PortableUninstall
{
    private const string HelperCommand = "--portable-uninstall-worker";
    internal sealed record Handoff(string Configuration, string Executable, UninstallOptions Options, string Confirmation,
        string Report, bool ShowUi = false, string? PcName = null, Dictionary<string, LegacyManifestCheck>? LegacyChecks = null,
        Dictionary<string, UninstallFile>? ApprovedLogs = null);
    private sealed record RetainedPath(string Path, ulong Device, ulong Inode, uint Kind);
    private sealed record Receipt(string Status, string Configuration, string Executable, string[] Removed, string[] Remaining,
        string[] Kept, string? HelperDirectory, string? DiagnosisSha256, RetainedPath[]? Retained = null, string? Reason = null,
        UninstallFile[]? RecoveryFiles = null, string? HelperSha256 = null, string[]? UnverifiedLauncherPaths = null);
    internal sealed record UninstallOutcome(int ExitCode, string Status, string Configuration, string Executable, string? PcName,
        string[] Removed, string[] Remaining, string[] Kept, string? ReportPath, string? HelperDirectory, long? HelperBytes,
        string? Reason, bool ReceiptSaved = true, string[]? UnverifiedKept = null);
    internal sealed class Refused(string detail) : IOException(detail);

    internal static int Start(UninstallPlan approved, CancellationToken token, WindowsUninstallAccount? windowsAccount = null)
    {
        if (OperatingSystem.IsWindows()) CleanStaleHelpers(windowsAccount);
        var current = new PortableUninstall(approved.Configuration, approved.Executable, approved.Options, windowsAccount);
        var plan = current.Recheck(approved.Confirmation, token, new(approved.LegacyChecks));
        var receiptRoot = AccountReceiptRoot(windowsAccount);
        if (string.IsNullOrEmpty(receiptRoot) ||
            SafePath.IsInside(current.root, receiptRoot, SafePath.FileSystemComparison) || Paths.Equals(current.root, receiptRoot))
            throw new IOException("삭제 대상 밖에 제거 기록을 만들 수 없습니다.");
        if (OperatingSystem.IsLinux())
            LogFileCleanup.EnsureLinuxReceiptDirectory(LinuxFileAccess.AccountHome(), receiptRoot);

        current.CheckDirectories(plan, new HashSet<string>(Paths), checkAccess: false);
        if (OperatingSystem.IsWindows() &&
            Gui.LauncherGuiInstance.RequestUninstallClose(approved.Configuration, approved.Executable, token))
            UninstallProcesses.WaitForLauncherController(approved.Executable, token);
        UninstallProcesses.RequireLauncherStopped(approved.Executable);
        using (current.AcquireLocks(existingOnly: true)) { }
        using var adjusted = OperatingSystem.IsLinux() ? current.legacyUpdate?.Apply(plan, current.removableLocks) : null;
        if (OperatingSystem.IsLinux() && current.legacyUpdate is { Repairs.Count: > 0 })
        {
            current = new PortableUninstall(approved.Configuration, approved.Executable, approved.Options, windowsAccount,
                planLegacyModes: false);
            var secured = current.Read(token);
            if (secured.Blocks.Length != 0 || !plan.LockPaths.SequenceEqual(secured.LockPaths, Paths) ||
                !plan.Entries.Select(RemovalSelection).SequenceEqual(secured.Entries.Select(RemovalSelection)))
                throw new Refused("제거 경로 또는 내용이 바뀌었습니다. --plan을 다시 실행하세요. " + approved.Configuration);
            plan = secured;
        }
        var unavailable = current.Preflight(plan);
        if (OperatingSystem.IsWindows()) WindowsPortableStorage.EnsurePrivateDirectory(receiptRoot);
        if (OperatingSystem.IsWindows() && plan.Entries.FirstOrDefault(entry => entry.Remove &&
            Paths.Equals(entry.Path, Environment.ProcessPath))?.File is { } running)
            return WindowsHandoff(plan, running, receiptRoot, token, showUi: false);

        // A Linux process can continue executing its mapped image after unlink.
        // Move its working directory outside the target before holding any leases.
        if (OperatingSystem.IsLinux()) Directory.SetCurrentDirectory(receiptRoot);
        using var leases = current.AcquireLocks(existingOnly: false);
        current.CheckBoundConfiguration(plan);
        UninstallProcesses.RequireLauncherStopped(plan.Executable);
        var report = Path.Combine(receiptRoot, "uedt-uninstall-" + Guid.NewGuid().ToString("N") + ".json");
        WritePending(report, plan, null);
        if (OperatingSystem.IsLinux()) adjusted?.Commit();
        return current.Apply(plan, report, null, leases, unavailable, out _, out _);
    }

    private static (string Path, string Kind, bool Remove, long? Bytes, string? Hash, WindowsPathLease.FileIdentity? Id)
        RemovalSelection(UninstallEntry entry) => (entry.Path, entry.Kind, entry.Remove, entry.Bytes, entry.File?.Sha256, entry.File?.FileId);

    internal static string[] CheckExternalLocks(UninstallPlan plan, bool skipSessionLocks)
    {
        var blocked = new List<string>();
        var candidates = plan.LockPaths.Length > 0
            ? plan.LockPaths
            : plan.Entries.Where(e => e.Kind == "lock").Select(e => e.Path).ToArray();
        foreach (var path in candidates)
        {
            if (skipSessionLocks && Path.GetFileName(path) is ("general.session.lock" or "developer.session.lock"))
                continue;
            try
            {
                var attrs = PortableUninstallFiles.Attributes(path);
                if (attrs is null) continue;
                if ((attrs.Value & FileAttributes.Directory) != 0)
                {
                    blocked.Add($"설치 작업 잠금 경로가 올바르지 않습니다. {path}");
                    continue;
                }
                using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                blocked.Add($"설치·업데이트 또는 등록 작업이 진행 중입니다. 작업이 끝난 뒤 다시 확인하세요. {path}");
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                blocked.Add($"잠금 상태를 확인할 수 없습니다. {path}");
            }
        }
        return blocked.ToArray();
    }

    [SupportedOSPlatform("windows")]
    internal static UninstallOutcome StartFromGui(UninstallPlan approved, CancellationToken token,
        WindowsUninstallAccount? windowsAccount = null, string? currentHelperDirectory = null, bool legacyRechecked = false)
    {
        CleanStaleHelpers(windowsAccount);
        var current = new PortableUninstall(approved.Configuration, approved.Executable, approved.Options, windowsAccount);
        var plan = current.Recheck(approved.Confirmation, token, new(approved.LegacyChecks, ReuseVerified: legacyRechecked),
            approved.ApprovedLogs);
        var receiptRoot = AccountReceiptRoot(windowsAccount);
        if (string.IsNullOrEmpty(receiptRoot) ||
            SafePath.IsInside(current.root, receiptRoot, SafePath.FileSystemComparison) || Paths.Equals(current.root, receiptRoot))
            throw new IOException("삭제 대상 밖에 제거 기록을 만들 수 없습니다.");

        WindowsPortableStorage.EnsurePrivateDirectory(receiptRoot);
        if (plan.Entries.FirstOrDefault(entry => entry.Remove &&
            Paths.Equals(entry.Path, Environment.ProcessPath))?.File is { } running)
        {
            var exit = WindowsHandoff(plan, running, receiptRoot, token, showUi: true);
            return new(exit, "진행 중", plan.Configuration, plan.Executable, plan.PcName, [], [], [], null, null, null, null);
        }

        current.CheckDirectories(plan, new HashSet<string>(Paths), checkAccess: false);
        if (Gui.LauncherGuiInstance.RequestUninstallClose(approved.Configuration, approved.Executable, token))
            UninstallProcesses.WaitForLauncherController(approved.Executable, token);
        UninstallProcesses.RequireLauncherStopped(approved.Executable);
        using (current.AcquireLocks(existingOnly: true)) { }
        var unavailable = current.Preflight(plan);
        using var leases = current.AcquireLocks(existingOnly: false);
        current.CheckBoundConfiguration(plan);
        UninstallProcesses.RequireLauncherStopped(plan.Executable);
        var report = Path.Combine(receiptRoot, "uedt-uninstall-" + Guid.NewGuid().ToString("N") + ".json");
        var helperDir = currentHelperDirectory ?? CurrentHelperDirectory(receiptRoot);
        var helperSha = TryReadOwnHelperSha(helperDir);
        WritePending(report, plan, helperDir, helperSha);
        var code = current.Apply(plan, report, helperDir, leases, unavailable, out var receipt, out var receiptSaved, helperSha);
        return OutcomeFromReceipt(code, plan.PcName, report, receipt, receiptSaved);
    }

    private HashSet<string> Preflight(UninstallPlan plan)
    {
        var unavailable = new HashSet<string>(Paths);
        var required = new List<string>();
        foreach (var entry in plan.Entries.Where(entry => entry.Remove && entry.Kind == "file"))
        {
            try
            {
                if (entry.File is { } file && LogFileCleanup.CanDeleteUninstallFile(file)) continue;
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
            unavailable.Add(entry.Path);
            if (entry.Order >= 40) required.Add(entry.Path);
        }
        if (required.Count != 0)
            throw new Refused("재시도에 필요한 파일을 지울 권한이 없거나 사용 중입니다. 관련 작업을 닫고 다시 계획을 확인하세요. " +
                string.Join(Environment.NewLine, required));
        CheckDirectories(plan, unavailable, checkAccess: true);
        return unavailable;
    }

    private void CheckDirectories(UninstallPlan plan, HashSet<string> unavailable, bool checkAccess)
    {
        var cwd = Environment.CurrentDirectory;
        if (Paths.Equals(root, cwd) || SafePath.IsInside(root, cwd, SafePath.FileSystemComparison))
            throw DirectoryRefused(root);
        var removing = plan.Entries.Where(entry => entry.Remove && !unavailable.Contains(entry.Path) && entry.Kind != "empty-directory")
            .Select(entry => entry.Path).ToHashSet(Paths);
        var emptied = new HashSet<string>(Paths);
        foreach (var (path, proof) in cleanupIdentities.OrderByDescending(pair => pair.Key.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(path).All(entry => removing.Contains(entry) || emptied.Contains(entry)))
                    continue;
                if (Paths.Equals(path, cwd) || SafePath.IsInside(path, cwd, SafePath.FileSystemComparison))
                    throw new IOException("현재 작업 폴더입니다.");
                if (checkAccess) PortableUninstallFiles.CheckDirectoryDeletion(path, proof.Identity, proof.MountRoot, proof.AppRoot);
                emptied.Add(path);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                throw DirectoryRefused(path);
            }
        }
    }

    private static Refused DirectoryRefused(string path) =>
        new("이 폴더를 열어 둔 터미널·프로그램을 닫거나 다른 폴더로 이동한 뒤 다시 실행하세요. " + path);

    private UninstallPlan Recheck(string confirmation, CancellationToken token, LegacyRecheck legacyRecheck,
        IReadOnlyDictionary<string, UninstallFile>? approvedLogs = null)
    {
        var plan = Read(token, legacyRecheck, approvedLogs);
        if (plan.Blocks.Length != 0 || !string.Equals(plan.Confirmation, confirmation, StringComparison.Ordinal))
            throw new Refused("제거 계획이 바뀌었거나 작업이 진행 중입니다. --plan을 다시 실행하세요. " + configuration);
        return plan;
    }

    private void CheckBoundConfiguration(UninstallPlan plan)
    {
        var expected = plan.Entries.Single(entry => Paths.Equals(entry.Path, configuration)).File;
        if (LogFileCleanup.ReadUninstallFile(configuration, mountRoot: expected?.MountRoot,
                currentOwnerOnly: expected?.CurrentOwnerOnly == true) != expected)
            throw new Refused("등록 설정이 바뀌었습니다. --plan으로 다시 확인하세요. " + configuration);
    }

    private LockSet AcquireLocks(bool existingOnly)
    {
        var leases = new LockSet();
        try
        {
            var linuxParents = new Dictionary<string, SafeFileHandle>(Paths);
            if (OperatingSystem.IsLinux() && !existingOnly)
                foreach (var path in lockPaths.Order(Paths))
                {
                    try
                    {
                        if (PortableUninstallFiles.Attributes(path) is not null ||
                            PortableUninstallFiles.Attributes(Path.GetDirectoryName(path)!) is null) continue;
                        var parent = LogFileCleanup.BindLinuxUninstallLockParent(path, MountRootFor(path));
                        linuxParents.Add(path, parent);
                        leases.Add(parent);
                    }
                    catch (LogFileCleanup.BoundaryException error) { throw new Refused(error.Message); }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                    { throw LockRefused(path); }
                }
            if (!existingOnly)
                leases.Add(OperatingSystem.IsLinux() ? PortableConfigGeneration.OpenLinux(configuration, exclusive: true) :
                    new FileStream(configuration, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            foreach (var path in lockPaths.Order(Paths))
            {
                FileAttributes? attributes;
                try { attributes = PortableUninstallFiles.Attributes(path); }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { throw LockRefused(path); }
                if (attributes is null && (existingOnly ||
                    PortableUninstallFiles.Attributes(Path.GetDirectoryName(path)!) is null)) continue;
                if (attributes is { } kind && (kind & FileAttributes.Directory) != 0)
                    throw new IOException("설치 작업 잠금 경로가 올바르지 않습니다.");
                try { LogFileCleanup.CheckUninstallMount(MountRootFor(path), path); }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { throw LockRefused(path); }
                if (existingOnly)
                {
                    try
                    {
                        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                        leases.Add(held);
                        if (OperatingSystem.IsLinux()) _ = LockSet.ReadLinuxLock(held);
                    }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { throw LockRefused(path); }
                    continue;
                }
                FileStream stream;
                var autoDelete = OperatingSystem.IsWindows() && !attributes.HasValue && transientWindowsAppLocks.Contains(path);
                try
                {
                    if (!attributes.HasValue && OperatingSystem.IsLinux())
                    {
                        if (!linuxParents.TryGetValue(path, out var parent)) throw LockRefused(path);
                        stream = LinuxFileAccess.CreateEmptyUninstallLock(parent, Path.GetFileName(path));
                        leases.Add(stream);
                        leases.RecordCreatedLinux(path, parent, stream);
                        if (!LinuxFileAccess.TryLockConfiguration(stream.SafeFileHandle, exclusive: true)) throw LockRefused(path);
                    }
                    else if (autoDelete)
                    {
                        using var parent = new WindowsPathLease();
                        parent.PinDirectory(Path.GetDirectoryName(path)!);
                        stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                            bufferSize: 1, FileOptions.DeleteOnClose);
                        leases.Add(stream);
                        leases.RecordAutomaticCleanup(path);
                    }
                    else
                    {
                        stream = new FileStream(path, attributes.HasValue ? FileMode.Open : FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
                        leases.Add(stream);
                    }
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { throw LockRefused(path); }
                if (stream.Length != 0) throw new Refused("런처의 빈 잠금 파일을 확인할 수 없습니다. " + path);
                if (OperatingSystem.IsLinux())
                {
                    try { _ = LockSet.ReadLinuxLock(stream); }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { throw LockRefused(path); }
                }
                var removable = removableLocks.Contains(path);
                var mountRoot = MountRootFor(path);
                if (OperatingSystem.IsLinux() && (!attributes.HasValue || removable))
                {
                    try
                    {
                        if (attributes.HasValue) leases.Record(path, stream, created: false, removable, mountRoot);
                        LogFileCleanup.CheckHeldLinuxUninstallLock(path, stream.SafeFileHandle, mountRoot);
                    }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
                    { throw new Refused("제거 잠금 파일을 정리할 수 없습니다. 파일 권한과 사용 중인 프로세스를 확인하세요. " + path); }
                }
                else if (!autoDelete) leases.Record(path, stream, created: !attributes.HasValue, removable, mountRoot);
            }
            foreach (var app in InstalledAppInventory.Read(configuration).Folders.Where(app => app.Status != InstalledAppStatus.FolderMissing))
            {
                var stateRoot = app.SwapJournal is { } swap ? Path.GetDirectoryName(swap)! : app.Metadata!;
                RequireAppStopped(app, app.Metadata!, stateRoot, scanAppExecutables: OperatingSystem.IsWindows() && options.RemoveApps);
            }
            return leases;
        }
        catch { leases.Dispose(); throw; }
    }

    private static Refused LockRefused(string path) =>
        new("잠금 권한을 확인하고 등록·설치·업데이트 작업이 끝난 뒤 다시 실행하세요. " + path);

    private sealed class LockSet : IDisposable
    {
        private readonly Stack<IDisposable> leases = new();
        private readonly List<(string Path, WindowsPathLease.FileIdentity Identity, bool Created, bool Removable, string? MountRoot)> known = [];
        private readonly List<(string Path, SafeFileHandle Parent, FileStream Stream, LinuxFileAccess.Snapshot Snapshot)> createdLinux = [];
        private readonly List<string> automaticCleanup = [];
        private bool finished;
        internal void Add(IDisposable lease) => leases.Push(lease);
        internal void RecordAutomaticCleanup(string path) => automaticCleanup.Add(path);

        [SupportedOSPlatform("linux")]
        internal void RecordCreatedLinux(string path, SafeFileHandle parent, FileStream stream) =>
            createdLinux.Add((path, parent, stream, LinuxFileAccess.InspectSnapshot(stream.SafeFileHandle)));

        internal void Record(string path, FileStream stream, bool created, bool removable, string? mountRoot)
        {
            if (!created && !removable) return;
            var identity = OperatingSystem.IsWindows() ? WindowsPathLease.ReadFileStamp(stream.SafeFileHandle).Identity :
                OperatingSystem.IsLinux() ? ReadLinuxLock(stream) : throw new PlatformNotSupportedException();
            known.Add((path, identity, created, removable, mountRoot));
        }

        [SupportedOSPlatform("linux")]
        internal static WindowsPathLease.FileIdentity ReadLinuxLock(FileStream stream)
        {
            var stamp = LinuxFileAccess.InspectSnapshot(stream.SafeFileHandle);
            if (stamp.Links != 1 || (stamp.Identity.Mode & 0xf000) != 0x8000 || stamp.Identity.Uid != LinuxFileAccess.EffectiveUserId)
                throw new IOException("등록 잠금 파일을 확인할 수 없습니다.");
            return new(stamp.Identity.Device, stamp.Identity.Inode, 0);
        }

        internal void Finish(bool completed, List<string> removed, List<string> remaining)
        {
            if (finished) return;
            finished = true;
            if (OperatingSystem.IsLinux())
                foreach (var target in createdLinux)
                {
                    try
                    {
                        if (target.Snapshot.Size != 0 || LinuxFileAccess.InspectSnapshot(target.Stream.SafeFileHandle) != target.Snapshot)
                            throw LockRefused(target.Path);
                        LinuxFileAccess.UnlinkVerifiedFile(target.Parent, Path.GetFileName(target.Path), target.Stream);
                        removed.Add(target.Path);
                    }
                    catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { remaining.Add(target.Path); }
                }
            while (leases.TryPop(out var lease)) lease.Dispose();
            foreach (var path in automaticCleanup)
            {
                try
                {
                    if (PortableUninstallFiles.Attributes(path) is null) { removed.Add(path); continue; }
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
                remaining.Add(path);
            }
            foreach (var target in known.Where(item => item.Created || completed && item.Removable))
            {
                try
                {
                    var file = LogFileCleanup.ReadUninstallFile(target.Path, mountRoot: target.MountRoot);
                    if (file.FileId == target.Identity && file.Bytes == 0 && LogFileCleanup.DeleteUninstallFile(file))
                    {
                        removed.Add(target.Path);
                        continue;
                    }
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
                remaining.Add(target.Path);
            }
        }

        public void Dispose()
        {
            var remaining = new List<string>();
            Finish(completed: false, [], remaining);
            foreach (var path in remaining) Console.Error.WriteLine("정리하지 못한 임시 잠금 · " + path);
        }
    }

    private int Apply(UninstallPlan plan, string report, string? helperDirectory, LockSet leases, HashSet<string> unavailable,
        out Receipt result, out bool receiptSaved, string? helperSha256 = null)
    {
        var removed = new List<string>();
        var remaining = unavailable.Order(Paths).ToList();
        var files = plan.Entries.Where(entry => entry.Remove && entry.Kind == "file").ToArray();
        foreach (var entry in files.Where(entry => !Paths.Equals(entry.Path, configuration)))
            TryRemove(entry);
        leases.Finish(remaining.Count == 0, removed, remaining);
        TryRemove(files.Single(entry => Paths.Equals(entry.Path, configuration)));

        void TryRemove(UninstallEntry entry)
        {
            if (unavailable.Contains(entry.Path)) return;
            if (remaining.Count != 0 && entry.Order > 0)
            {
                remaining.Add(entry.Path);
                return;
            }
            try
            {
                if (entry.File is not null && LogFileCleanup.DeleteUninstallFile(entry.File)) removed.Add(entry.Path);
                else remaining.Add(entry.Path);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { remaining.Add(entry.Path); }
        }
        foreach (var (directory, proof) in cleanupIdentities.OrderByDescending(pair => pair.Key.Length))
        {
            try
            {
                PortableUninstallFiles.DeleteEmptyDirectory(directory, proof.Identity, proof.MountRoot, proof.AppRoot);
                if (PortableUninstallFiles.Attributes(directory) is null) removed.Add(directory);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
            {
                try
                {
                    if (PortableUninstallFiles.DirectoryIdentity(directory, proof.MountRoot) == proof.Identity &&
                        !Directory.EnumerateFileSystemEntries(directory).Any())
                        Console.Error.WriteLine("빈 폴더 남음 · 직접 지워도 됩니다 · " + directory);
                    else Console.Error.WriteLine("변경된 폴더 남김 · " + directory);
                }
                catch (Exception checkError) when (PortableUninstallFiles.IsBoundaryError(checkError))
                { Console.Error.WriteLine("확인할 수 없는 폴더 남김 · " + directory); }
            }
        }
        var status = remaining.Count == 0 ? "완료" : "일부 남음";
        var unverifiedLauncherPaths = plan.Entries
            .Where(entry => !entry.Remove && entry.NeedsLauncherFileReview)
            .Select(entry => entry.Path)
            .ToArray();
        result = new Receipt(status, plan.Configuration, plan.Executable, removed.ToArray(), remaining.ToArray(),
            plan.Entries.Where(entry => !entry.Remove || entry.Kind == "empty-directory" && Directory.Exists(entry.Path))
                .Select(entry => entry.Path).ToArray(), helperDirectory,
            FindPreservedDiagnosis(plan), CaptureRetained(plan), RecoveryFiles: remaining.Contains(configuration, Paths)
                ? files.Where(entry => remaining.Contains(entry.Path, Paths)).Select(entry => entry.File).OfType<UninstallFile>().ToArray()
                : null, HelperSha256: helperSha256,
            UnverifiedLauncherPaths: unverifiedLauncherPaths.Length > 0 ? unverifiedLauncherPaths : null);
        receiptSaved = false;
        try
        {
            WriteReceipt(report, result, replace: true);
            receiptSaved = true;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { Console.Error.WriteLine($"최종 제거 기록을 저장하지 못했습니다. 진행 중 기록과 아래 경로를 확인하세요. {report}"); }
        foreach (var path in removed) Console.Error.WriteLine($"지움 · {path}");
        foreach (var path in remaining) Console.Error.WriteLine($"남음 · {path}");
        if (remaining.Count != 0)
            Console.Error.WriteLine("남은 파일을 쓰는 프로그램을 닫고 같은 설정으로 제거 계획부터 다시 실행하세요.");
        if (unverifiedLauncherPaths.Length != 0)
        {
            Console.Error.WriteLine($"주의 · 확인하지 못해 남긴 항목 {unverifiedLauncherPaths.Length}개가 있습니다.");
            foreach (var path in unverifiedLauncherPaths) Console.Error.WriteLine($"확인 필요 · {path}");
        }
        if (receiptSaved) Console.Error.WriteLine($"{status} · 제거 기록 {report}");
        if (helperDirectory is not null) Console.Error.WriteLine($"실행이 끝난 뒤 임시 사본을 정리할 수 있습니다. {helperDirectory}");
        return remaining.Count == 0 && receiptSaved ? 0 : Program.UninstallPartial;
    }

    private static void WritePending(string report, UninstallPlan plan, string? helperDirectory, string? helperSha256 = null)
    {
        var receipt = new Receipt("진행 중", plan.Configuration, plan.Executable, [],
            plan.Entries.Where(entry => entry.Remove).Select(entry => entry.Path).ToArray(),
            plan.Entries.Where(entry => !entry.Remove).Select(entry => entry.Path).ToArray(), helperDirectory, null,
            HelperSha256: helperSha256);
        WriteReceipt(report, receipt, replace: false);
    }

    private static string? FindPreservedDiagnosis(UninstallPlan plan) =>
        plan.Entries.FirstOrDefault(entry => !entry.Remove && Paths.Equals(entry.Path, plan.Configuration + ".doctor.json"))?.File?.Sha256;

    private static RetainedPath[]? CaptureRetained(UninstallPlan plan)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var installation = Path.GetDirectoryName(plan.Executable)!;
        var retained = new List<RetainedPath>();
        foreach (var entry in plan.Entries.Where(entry => (!entry.Remove || entry.Kind == "empty-directory") &&
                     Paths.Equals(Path.GetDirectoryName(entry.Path), installation)))
        {
            try
            {
                if (PortableUninstallFiles.Attributes(entry.Path).HasValue &&
                    LinuxFileAccess.InspectPathIdentity(entry.Path) is { } identity &&
                    (identity.Mode & 0xf000) is 0x4000 or 0x8000)
                    retained.Add(new(entry.Path, identity.Device, identity.Inode, identity.Mode & 0xf000));
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        }
        return retained.ToArray();
    }

    private bool HasRecoveryReceipt()
    {
        var receiptRoot = AccountReceiptRoot(windowsAccount);
        return ReadReceipts(receiptRoot).Any(receipt => receipt.Status == "일부 남음" &&
            Paths.Equals(receipt.Configuration, configuration) && Paths.Equals(receipt.Executable, executable) &&
            receipt.Removed.Contains(executable, Paths) && receipt.Remaining.Contains(configuration, Paths) &&
            receipt.RecoveryFiles is { } files && files.Any(file => Paths.Equals(file.Path, configuration)) &&
            files.All(RecoveryFileUnchanged));
    }

    private static bool RecoveryFileUnchanged(UninstallFile file)
    {
        try { return LogFileCleanup.ReadUninstallFile(file.Path, file.VerifiedSlot, file.MountRoot, file.CurrentOwnerOnly, file.AppDataRoot) == file; }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return false; }
    }

    internal static bool IsPreservedDiagnosis(string configuration, string digest)
    {
        var receiptRoot = AccountReceiptRoot(null);
        return ReadReceipts(receiptRoot).Any(receipt => receipt.Status == "완료" &&
            Paths.Equals(receipt.Configuration, configuration) && receipt.DiagnosisSha256 == digest &&
            receipt.Kept.Contains(configuration + ".doctor.json", Paths));
    }

    private static string AccountReceiptRoot(WindowsUninstallAccount? account) =>
        OperatingSystem.IsLinux() ? Path.Combine(LinuxFileAccess.AccountHome(), ".uedt-uninstall") :
        OperatingSystem.IsWindows() ? (account ?? WindowsUninstallAccount.Current()).ReceiptRoot : "";

    private static IEnumerable<Receipt> ReadReceipts(string receiptRoot)
    {
        if (!Path.IsPathFullyQualified(receiptRoot)) yield break;
        var roots = OperatingSystem.IsLinux()
            ? new[] { (Path: receiptRoot, LegacyHome: false), (Path: LinuxFileAccess.AccountHome(), LegacyHome: true) }
            : new[] { (Path: receiptRoot, LegacyHome: false) };
        foreach (var rootEntry in roots)
        {
            if (!Path.IsPathFullyQualified(rootEntry.Path)) continue;
            string[] paths;
            try { paths = Directory.GetFiles(rootEntry.Path, "uedt-uninstall-*.json"); }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { continue; }
            foreach (var path in paths)
            {
                Receipt? receipt;
                try
                {
                    if (OperatingSystem.IsLinux())
                        LogFileCleanup.VerifyLinuxReceiptFile(path, allowMountedParent: rootEntry.LegacyHome);
                    else
                        _ = LogFileCleanup.ReadUninstallFile(path);
                    using var input = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
                    if (input.Length > 64 * 1024 * 1024) continue;
                    receipt = JsonSerializer.Deserialize<Receipt>(input, JsonFiles.Options);
                }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { continue; }
                if (receipt is { Removed: not null, Remaining: not null, Kept: not null }) yield return receipt;
            }
        }
    }

    private static void WriteReceipt(string report, Receipt receipt, bool replace)
    {
        var folder = Path.GetDirectoryName(report)!;
        _ = PortableUninstallFiles.DirectoryIdentity(folder);
        var temporary = report + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = OperatingSystem.IsWindows() ? WindowsPortableStorage.CreatePrivateLog(temporary) :
                OperatingSystem.IsLinux() ? new FileStream(temporary, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew, Access = FileAccess.Write,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                }) : throw new PlatformNotSupportedException())
            {
                JsonSerializer.Serialize(output, receipt, JsonFiles.Options);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, report, overwrite: replace);
            if (OperatingSystem.IsLinux()) RuntimeStatePersistence.FlushLinuxDirectory(folder);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    [SupportedOSPlatform("windows")]
    private static int WindowsHandoff(UninstallPlan plan, UninstallFile running, string receiptRoot, CancellationToken token, bool showUi)
    {
        var name = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
        var report = Path.Combine(receiptRoot, name + ".json");
        var privateDirectory = Path.Combine(receiptRoot, name);
        WindowsPortableStorage.EnsurePrivateDirectory(privateDirectory);
        var helper = Path.Combine(privateDirectory, Path.GetFileName(running.Path));
        try
        {
            return StartWindowsWorker(plan, running, name, report, privateDirectory, helper, token, showUi);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            CleanupOrRecordFailedHelper(plan, running, report, privateDirectory, helper);
            throw new Refused("임시 런처를 시작하거나 결과 창을 준비하지 못했습니다. 다음 경로를 확인하세요. " + privateDirectory);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CleanupOrRecordFailedHelper(UninstallPlan plan, UninstallFile running, string report,
        string privateDirectory, string helper)
    {
        try
        {
            if (File.Exists(helper))
            {
                var file = LogFileCleanup.ReadUninstallFile(helper);
                if (string.Equals(file.Sha256, running.Sha256, StringComparison.OrdinalIgnoreCase))
                    LogFileCleanup.DeleteUninstallFile(file);
            }
            if (Directory.Exists(privateDirectory))
            {
                var identity = PortableUninstallFiles.DirectoryIdentity(privateDirectory);
                PortableUninstallFiles.DeleteEmptyDirectory(privateDirectory, identity);
            }
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        if (File.Exists(report))
        {
            try { RecordWorkerRefusal(report, "임시 런처에 확정 신호를 전달하지 못했습니다."); }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        }
        else if (File.Exists(helper))
        {
            try
            {
                var failed = new Receipt("시작 거부", plan.Configuration, plan.Executable, [], [], [],
                    privateDirectory, null, Reason: "임시 런처 시작 또는 결과 창 준비 실패", HelperSha256: running.Sha256);
                WriteReceipt(report, failed, replace: false);
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        }
    }

    [SupportedOSPlatform("windows")]
    private static int StartWindowsWorker(UninstallPlan plan, UninstallFile running, string name, string report,
        string privateDirectory, string helper, CancellationToken token, bool showUi)
    {
        File.Copy(running.Path, helper, overwrite: false);
        if (LogFileCleanup.ReadUninstallFile(helper).Sha256 != running.Sha256)
            throw new IOException("임시 런처 사본을 확인하지 못했습니다. " + privateDirectory);
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var start = new ProcessStartInfo(helper) { UseShellExecute = false, WorkingDirectory = privateDirectory };
        start.ArgumentList.Add(HelperCommand);
        start.ArgumentList.Add(name);
        using var child = Process.Start(start) ?? throw new IOException("임시 런처를 시작하지 못했습니다.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var caller) || caller != child.Id)
            throw new IOException("임시 런처의 연결을 확인하지 못했습니다.");
        var handoff = new Handoff(plan.Configuration, plan.Executable, plan.Options, plan.Confirmation, report, showUi, plan.PcName,
            plan.LegacyChecks.Count == 0 ? null : plan.LegacyChecks, showUi ? plan.ApprovedLogs : null);
        using var output = new StreamWriter(pipe, leaveOpen: true);
        output.WriteLine(JsonSerializer.Serialize(handoff));
        output.Flush();
        var acknowledgement = new byte[1];
        if (pipe.ReadAsync(acknowledgement, timeout.Token).AsTask().GetAwaiter().GetResult() != 1 || acknowledgement[0] != 1)
            throw new IOException("임시 런처가 제거 계획을 확인하지 못했습니다.");
        WritePending(report, plan, privateDirectory, running.Sha256);
        pipe.WriteByte(1);
        pipe.Flush();
        Console.Error.WriteLine($"정리를 이어서 진행 중 · 제거 기록 {report}");
        return Program.UninstallHandedOff;
    }

    [SupportedOSPlatform("windows")]
    internal static bool TryRunWorker(string[] args, out int exit)
    {
        exit = Program.UninstallRefused;
        if (args is not [HelperCommand, var name] || !name.StartsWith("uedt-uninstall-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(name["uedt-uninstall-".Length..], "N", out _)) return false;
        string? committedReport = null;
        try
        {
            var own = Path.GetFullPath(Environment.ProcessPath!);
            var directory = Path.Combine(AccountReceiptRoot(null), name);
            if (!Paths.Equals(directory, Path.GetDirectoryName(own))) return true;
            WindowsPortableStorage.EnsurePrivateDirectory(directory, create: false);
            using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
            pipe.Connect(10_000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var caller)) return true;
            using var parent = Process.GetProcessById((int)caller);
            using var reader = new StreamReader(pipe, leaveOpen: true);
            var handoff = JsonSerializer.Deserialize<Handoff>(reader.ReadLine() ?? "") ?? throw new InvalidDataException();
            var source = parent.MainModule?.FileName;
            var ownFile = LogFileCleanup.ReadUninstallFile(own);
            if (source is null || !Paths.Equals(handoff.Report, directory + ".json") ||
                LogFileCleanup.ReadUninstallFile(source).Sha256 != ownFile.Sha256)
                return true;
            if (handoff.ShowUi)
            {
                // For GUI handoff, do NOT acknowledge until the Avalonia Result Window is actually open.
                var committed = false;
                exit = Gui.PortableUninstallUi.RunWorkerWindow(handoff, directory, ownFile.Bytes,
                    onWindowOpened: () =>
                    {
                        pipe.WriteByte(1);
                        pipe.Flush();
                        using var commitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                        var commitBuf = new byte[1];
                        if (pipe.ReadAsync(commitBuf, commitTimeout.Token).AsTask().GetAwaiter().GetResult() != 1 || commitBuf[0] != 1)
                            return false;
                        committed = true;
                        committedReport = handoff.Report;
                        return true;
                    },
                    execute: () => ExecuteWorker(handoff, parent, source, directory, ownFile.Sha256));
                if (!committed) exit = Program.UninstallRefused;
                return true;
            }
            pipe.WriteByte(1);
            pipe.Flush();
            AttachUninstallConsole((uint)caller);
            if (reader.Read() != 1) return true;
            committedReport = handoff.Report;
            var outcome = ExecuteWorker(handoff, parent, source, directory, ownFile.Sha256);
            exit = outcome.ExitCode;
            return true;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException or OperationCanceledException)
        {
            if (committedReport is not null)
            {
                try
                {
                    RecordWorkerRefusal(committedReport,
                        error is Refused refusal ? refusal.Message : "인계 뒤 경로 또는 파일 상태를 확인할 수 없습니다.");
                }
                catch (Exception receiptError) when (PortableUninstallFiles.IsBoundaryError(receiptError)) { }
                Console.Error.WriteLine($"제거를 끝내지 못했습니다. 남은 경로와 다시 실행할 설정을 확인하세요. {committedReport}");
            }
            return true;
        }
    }

    [SupportedOSPlatform("windows")]
    private static UninstallOutcome ExecuteWorker(Handoff handoff, Process parent, string source, string directory, string helperSha256)
    {
        var pcName = handoff.PcName;
        long? helperBytes = TryDirectorySize(directory);
        try
        {
            if (!parent.WaitForExit(30_000)) throw new Refused("원래 런처의 종료를 기다리다 중단했습니다.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            CleanStaleHelpers();
            if (handoff.ShowUi)
            {
                if (Gui.LauncherGuiInstance.RequestUninstallClose(handoff.Configuration, handoff.Executable, timeout.Token))
                    UninstallProcesses.WaitForLauncherController(handoff.Executable, timeout.Token);
                else
                    UninstallProcesses.WaitForLauncherController(handoff.Executable, timeout.Token);
            }
            var execution = new PortableUninstall(handoff.Configuration, handoff.Executable, handoff.Options);
            var legacyChecks = handoff.LegacyChecks is { } verified ? new Dictionary<string, LegacyManifestCheck>(verified, Paths) : new(Paths);
            var approvedLogs = handoff.ApprovedLogs is { } logs ? new Dictionary<string, UninstallFile>(logs, Paths) : null;
            var approved = execution.Recheck(handoff.Confirmation, timeout.Token, new(legacyChecks, ReuseVerified: true), approvedLogs);
            pcName = approved.PcName;
            if (!approved.Entries.Any(entry => entry.Remove && Paths.Equals(entry.Path, source)))
                throw new Refused("인계한 실행 파일을 확인할 수 없습니다.");
            UninstallProcesses.RequireLauncherStopped(approved.Executable);
            var unavailable = execution.Preflight(approved);
            using var locks = execution.AcquireLocks(existingOnly: false);
            execution.CheckBoundConfiguration(approved);
            UninstallProcesses.RequireLauncherStopped(approved.Executable);
            var exit = execution.Apply(approved, handoff.Report, directory, locks, unavailable, out var receipt, out var receiptSaved, helperSha256);
            return OutcomeFromReceipt(exit, pcName, handoff.Report, receipt, receiptSaved);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException or OperationCanceledException)
        {
            var reason = error is Refused refusal ? refusal.Message : "인계 뒤 경로 또는 파일 상태를 확인할 수 없습니다.";
            try { RecordWorkerRefusal(handoff.Report, reason); }
            catch (Exception receiptError) when (PortableUninstallFiles.IsBoundaryError(receiptError)) { }
            Console.Error.WriteLine($"제거를 끝내지 못했습니다. 남은 경로와 다시 실행할 설정을 확인하세요. {handoff.Report}");
            return new(Program.UninstallRefused, "시작 거부", handoff.Configuration, handoff.Executable, pcName,
                [], [], [], handoff.Report, directory, helperBytes, reason);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static int CleanStaleHelpers(WindowsUninstallAccount? windowsAccount = null)
    {
        var receiptRoot = AccountReceiptRoot(windowsAccount);
        if (!Path.IsPathFullyQualified(receiptRoot) || !Directory.Exists(receiptRoot)) return 0;
        var ownDirectory = Environment.ProcessPath is { } processPath ? Path.GetDirectoryName(Path.GetFullPath(processPath)) : null;
        string[] paths;
        try { paths = Directory.GetFiles(receiptRoot, "uedt-uninstall-*.json"); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return 0; }
        var cleaned = 0;
        foreach (var path in paths)
        {
            try
            {
                var stem = Path.GetFileNameWithoutExtension(path);
                if (!stem.StartsWith("uedt-uninstall-", StringComparison.Ordinal) ||
                    !Guid.TryParseExact(stem["uedt-uninstall-".Length..], "N", out _)) continue;
                if (new FileInfo(path).Length > 64 * 1024 * 1024) continue;
                _ = LogFileCleanup.ReadUninstallFile(path);
                Receipt? receipt;
                using (var input = File.OpenRead(path))
                {
                    if (input.Length > 64 * 1024 * 1024) continue;
                    receipt = JsonSerializer.Deserialize<Receipt>(input, JsonFiles.Options);
                }
                if (receipt is null || receipt.Status is not ("완료" or "일부 남음" or "시작 거부") ||
                    receipt.HelperDirectory is not { Length: > 0 } helperDirectory ||
                    receipt.HelperSha256 is not { Length: 64 } expectedSha || !expectedSha.All(Uri.IsHexDigit)) continue;
                var expectedDirectory = Path.Combine(receiptRoot, stem);
                if (!Paths.Equals(helperDirectory, expectedDirectory) ||
                    (ownDirectory is not null && Paths.Equals(helperDirectory, ownDirectory))) continue;
                var executableName = Path.GetFileName(receipt.Executable);
                if (executableName is not ("UeDtLauncher.exe" or "UeDtLauncher.Developer.exe")) continue;
                if (PortableUninstallFiles.Attributes(helperDirectory) is not { } dirAttrs ||
                    (dirAttrs & FileAttributes.Directory) == 0) continue;
                var dirIdentity = PortableUninstallFiles.DirectoryIdentity(helperDirectory);
                var helperPath = Path.Combine(helperDirectory, executableName);
                if (PortableUninstallFiles.Attributes(helperPath) is not { } fileAttrs ||
                    (fileAttrs & FileAttributes.Directory) != 0) continue;
                var helperFile = LogFileCleanup.ReadUninstallFile(helperPath);
                if (!string.Equals(helperFile.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase)) continue;
                if (!LogFileCleanup.DeleteUninstallFile(helperFile)) continue;
                cleaned++;
                try { PortableUninstallFiles.DeleteEmptyDirectory(helperDirectory, dirIdentity); }
                catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { }
        }
        return cleaned;
    }

    private static string? CurrentHelperDirectory(string receiptRoot)
    {
        if (Environment.ProcessPath is not { } own) return null;
        var directory = Path.GetDirectoryName(Path.GetFullPath(own));
        if (directory is null) return null;
        var name = Path.GetFileName(directory);
        return Paths.Equals(Path.GetDirectoryName(directory), receiptRoot) &&
            name.StartsWith("uedt-uninstall-", StringComparison.Ordinal) &&
            Guid.TryParseExact(name["uedt-uninstall-".Length..], "N", out _)
            ? directory : null;
    }

    private static string? TryReadOwnHelperSha(string? helperDirectory)
    {
        if (helperDirectory is null || Environment.ProcessPath is not { } own) return null;
        try { return LogFileCleanup.ReadUninstallFile(own).Sha256; }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return null; }
    }

    private static long? TryDirectorySize(string? directory)
    {
        if (directory is null || !Directory.Exists(directory)) return null;
        try
        {
            long total = 0;
            foreach (var file in Directory.EnumerateFiles(directory))
                total += new FileInfo(file).Length;
            return total;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { return null; }
    }

    private static UninstallOutcome OutcomeFromReceipt(int exitCode, string? pcName, string report, Receipt receipt, bool receiptSaved = true) =>
        new(exitCode, receipt.Status, receipt.Configuration, receipt.Executable, pcName,
            receipt.Removed, receipt.Remaining, receipt.Kept, receiptSaved ? report : null, receipt.HelperDirectory,
            TryDirectorySize(receipt.HelperDirectory), receipt.Reason, receiptSaved, receipt.UnverifiedLauncherPaths);

    internal static void RecordWorkerRefusal(string report, string reason)
    {
        Receipt? result;
        using (var input = File.OpenRead(report))
            result = JsonSerializer.Deserialize<Receipt>(input, JsonFiles.Options);
        if (result is { Status: "진행 중", Removed.Length: 0 })
            WriteReceipt(report, result with { Status = "시작 거부", Reason = reason }, replace: true);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint process);

    [SupportedOSPlatform("windows")]
    private static void AttachUninstallConsole(uint parent)
    {
        _ = AttachConsole(parent);
        CliErrors.ConfigureWindowsConsole();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint process);
}
