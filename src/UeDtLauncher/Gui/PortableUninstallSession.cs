using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher.Gui;

internal enum UninstallTargetIssueKind { None, Unregistered, BrokenConfig, Managed, Error }

internal sealed record UninstallTargetIssue(UninstallTargetIssueKind Kind, string Title, string Reason, string NextSteps, string? Path);

internal sealed record UninstallPlanSnapshot(UninstallPlan? Plan, InstalledAppInventory? Apps, UninstallTargetIssue? Issue);

internal sealed record UninstallCategorySummary(string Label, int Count, long? Bytes, bool HasUnknownSize);

internal sealed record UninstallAppDisplayItem(string Project, string? Environment, string? Channel, string? Version,
    string Path, long? Bytes, bool Previous, InstalledAppStatus Status, bool WillRemove, bool KeptEvenWhenSelected, string Reason);

internal sealed record UninstallSummary(
    IReadOnlyList<UninstallCategorySummary> RemoveCategories,
    IReadOnlyList<UninstallCategorySummary> KeepCategories,
    int RemoveFileCount,
    int RemoveLockCount,
    int RemoveEmptyDirCount,
    long RemoveKnownBytes,
    bool RemoveHasUnknownSize,
    int KeepCount,
    long KeepKnownBytes,
    bool KeepHasUnknownSize,
    IReadOnlyList<UninstallAppDisplayItem> Apps,
    string DetailsText);

internal sealed class PortableUninstallSession(
    Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot> reader,
    Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome> executor,
    Func<UninstallPlan, CancellationToken, UninstallPlanSnapshot>? approvalReader = null)
{
    private CancellationTokenSource? _active;
    private long _generation;

    internal bool RemoveApps { get; private set; }
    internal bool RemoveSupportLogs { get; private set; }
    internal bool IsCalculating { get; private set; }
    internal bool IsExecuting { get; private set; }
    internal UninstallPlan? CurrentPlan { get; private set; }
    internal InstalledAppInventory? CurrentApps { get; private set; }
    internal UninstallTargetIssue? Issue { get; private set; }
    internal string? Notice { get; private set; }
    internal bool CanRemove => !IsCalculating && !IsExecuting && Issue is null && CurrentPlan is { Blocks.Length: 0 };

    internal event Action? Changed;

    internal void Cancel()
    {
        Interlocked.Increment(ref _generation);
        var pending = Interlocked.Exchange(ref _active, null);
        pending?.Cancel();
        pending?.Dispose();
        if (IsCalculating)
        {
            IsCalculating = false;
            Changed?.Invoke();
        }
    }

    internal Task SetOptionsAsync(bool removeApps, bool removeSupportLogs)
    {
        RemoveApps = removeApps;
        RemoveSupportLogs = removeSupportLogs;
        Notice = null;
        return RecalculateAsync();
    }

    internal async Task RecalculateAsync()
    {
        if (IsExecuting) return;
        var generation = Interlocked.Increment(ref _generation);
        var previous = Interlocked.Exchange(ref _active, null);
        previous?.Cancel();
        previous?.Dispose();

        var request = new CancellationTokenSource();
        _active = request;
        var options = new UninstallOptions(RemoveApps, RemoveSupportLogs);
        IsCalculating = true;
        Changed?.Invoke();

        bool IsCurrent() => Interlocked.Read(ref _generation) == generation && !request.IsCancellationRequested;

        try
        {
            var snapshot = await Task.Run(() => reader(options, request.Token), request.Token);
            if (!IsCurrent()) return;
            CurrentPlan = snapshot.Plan;
            CurrentApps = snapshot.Apps;
            Issue = snapshot.Issue;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            return;
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException)
        {
            if (!IsCurrent()) return;
            CurrentPlan = null;
            CurrentApps = null;
            Issue = new(UninstallTargetIssueKind.Error, "제거 계획을 계산할 수 없습니다.",
                error.Message, "실행 중인 작업을 닫고 경로와 접근 권한을 확인한 뒤 '다시 확인'을 눌러 주세요.", null);
        }
        finally
        {
            if (Interlocked.Read(ref _generation) == generation)
            {
                IsCalculating = false;
                if (ReferenceEquals(_active, request)) _active = null;
                Changed?.Invoke();
            }
            request.Dispose();
        }
    }

    internal async Task<PortableUninstall.UninstallOutcome?> ConfirmAndExecuteAsync(CancellationToken token = default)
    {
        if (!CanRemove || CurrentPlan is not { } approved) return null;
        var generation = Interlocked.Increment(ref _generation);
        var previous = Interlocked.Exchange(ref _active, null);
        previous?.Cancel();
        previous?.Dispose();

        IsExecuting = true;
        Notice = null;
        Changed?.Invoke();

        try
        {
            var fresh = await Task.Run(() => approvalReader is null ? reader(approved.Options, token) : approvalReader(approved, token), token);
            if (fresh.Issue is not null || fresh.Plan is null || fresh.Plan.Blocks.Length != 0 ||
                !string.Equals(fresh.Plan.Confirmation, approved.Confirmation, StringComparison.Ordinal))
            {
                CurrentPlan = fresh.Plan;
                CurrentApps = fresh.Apps;
                Issue = fresh.Issue;
                Notice = "확인하는 동안 대상 파일이나 실행 상태가 바뀌어 제거를 시작하지 않았습니다. 새로 계산된 계획을 다시 확인하세요.";
                return null;
            }

            return await Task.Run(() => executor(fresh.Plan, token), token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (PortableUninstall.Refused error)
        {
            Notice = error.Message;
            return new(Program.UninstallRefused, "시작 거부", approved.Configuration, approved.Executable, approved.PcName,
                [], [], [], null, null, null, error.Message);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException)
        {
            Notice = error.Message;
            return new(Program.UninstallRefused, "시작 거부", approved.Configuration, approved.Executable, approved.PcName,
                [], [], [], null, null, null, error.Message);
        }
        finally
        {
            if (Interlocked.Read(ref _generation) == generation)
            {
                IsExecuting = false;
                Changed?.Invoke();
            }
        }
    }

    internal static UninstallPlanSnapshot ReadSnapshot(string configuration, string executable, UninstallOptions options,
        CancellationToken token, WindowsUninstallAccount? windowsAccount = null, string? runningExecutable = null,
        Func<string?>? extraBlockProvider = null, bool checkExternalLocks = true, UninstallPlan? approved = null)
    {
        var fullConfig = Path.GetFullPath(configuration);
        var fullExecutable = Path.GetFullPath(executable);
        var root = Path.GetDirectoryName(fullExecutable)!;

        if (LauncherUpdateStartup.IsManagedRoot(root))
            return new(null, null, new(UninstallTargetIssueKind.Managed, "관리형 설치는 이 화면에서 제거할 수 없습니다.",
                "이 폴더는 관리형(MSI/Agent) 설치입니다.", "제거가 필요하면 PC 관리자에게 문의하세요.", fullExecutable));

        if (!File.Exists(fullConfig))
            return new(null, null, new(UninstallTargetIssueKind.Unregistered, "지울 등록이 없습니다.",
                "이 폴더에 연결된 등록 설정을 찾을 수 없습니다.",
                "아직 PC 등록을 하지 않았거나 이미 제거된 설치입니다. 이 폴더에 직접 보관한 파일이나 실행 중인 런처가 없다면 탐색기에서 설치 폴더를 직접 지워도 됩니다.",
                fullConfig));

        LauncherConfig? parsed;
        try
        {
            using var input = UninstallRegistrations.Open(fullConfig);
            parsed = JsonSerializer.Deserialize<LauncherConfig>(input, JsonFiles.Options);
            if (parsed is null || parsed.Security is null || string.IsNullOrWhiteSpace(parsed.DeploymentMode))
                throw new InvalidDataException("설정 필수 항목이 비어 있습니다.");
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is JsonException)
        {
            return new(null, null, new(UninstallTargetIssueKind.BrokenConfig, "등록 설정을 읽을 수 없습니다.",
                "등록 설정 파일이 손상되었거나 필수 항목이 누락되었습니다.",
                "설정 파일의 권한과 상태를 확인하거나, 실행 중인 런처를 닫은 뒤 지원 담당자에게 확인을 요청하세요.",
                fullConfig));
        }

        if (parsed.IsManagedDeployment || !string.Equals(parsed.DeploymentMode, "portable", StringComparison.OrdinalIgnoreCase))
            return new(null, null, new(UninstallTargetIssueKind.Managed, "관리형 설치는 이 화면에서 제거할 수 없습니다.",
                "선택한 등록은 관리형 배포입니다.", "제거가 필요하면 PC 관리자에게 문의하세요.", fullConfig));

        var legacyRecheck = approved is null ? null : new LegacyRecheck(approved.LegacyChecks);
        var plan = new PortableUninstall(fullConfig, fullExecutable, options, windowsAccount)
            .Read(token, legacyRecheck, approved?.ApprovedLogs);
        var apps = InstalledAppInventory.Read(fullConfig, token);

        var blocks = plan.Blocks.ToList();
        if (runningExecutable is not null && LauncherSlotPaths.Find(Path.GetDirectoryName(runningExecutable)!) is not null &&
            !plan.Entries.Any(entry => entry.Remove && entry.File?.VerifiedSlot == true &&
                SafePath.FileSystemComparer.Equals(entry.Path, runningExecutable)))
            blocks.Add(runningExecutable + " · 이 슬롯의 서명 또는 단독 사용을 확인할 수 없습니다.");
        if (extraBlockProvider?.Invoke() is { Length: > 0 } liveBlock)
            blocks.Add(liveBlock);
        if (checkExternalLocks)
        {
            foreach (var lockBlock in PortableUninstall.CheckExternalLocks(plan, skipSessionLocks: true))
                if (!blocks.Contains(lockBlock, SafePath.FileSystemComparer)) blocks.Add(lockBlock);
        }
        if (blocks.Count != plan.Blocks.Length)
            plan = plan with { Blocks = blocks.ToArray() };

        return new(plan, apps, null);
    }

    internal static string BuildFinalConfirmationMessage(UninstallPlan plan, UninstallSummary summary)
    {
        var removingApps = summary.Apps.Where(app => app.WillRemove).ToArray();
        var keptSelectedApps = summary.Apps.Where(app => app.KeptEvenWhenSelected).ToArray();
        var removingSupportLogs = plan.Options.RemoveSupportLogs && plan.Entries.Any(entry =>
            entry.Remove && entry.Kind == "file" &&
            (entry.Reason.Contains("확인·지원 로그", StringComparison.Ordinal) ||
             entry.Reason.Contains("진단", StringComparison.Ordinal)));

        var parts = new List<string> { $"승인된 파일 {summary.RemoveFileCount}개를 삭제합니다." };
        if (summary.RemoveLockCount > 0)
            parts.Add($"전용 잠금 {summary.RemoveLockCount}개는 해제 뒤 정리합니다.");
        if (removingApps.Length > 0)
            parts.Add($"선택한 3D 앱 {removingApps.Length}개의 관리 파일이 함께 삭제됩니다.");
        if (keptSelectedApps.Length > 0)
            parts.Add($"공유 등 사유로 남는 3D 앱 {keptSelectedApps.Length}개는 유지합니다.");
        else if (plan.Options.RemoveApps && removingApps.Length == 0)
            parts.Add("삭제 대상인 3D 앱이 없거나 공유 등 사유로 모두 남깁니다.");
        else if (!plan.Options.RemoveApps)
            parts.Add("설치된 3D 앱은 남깁니다.");

        if (removingSupportLogs)
            parts.Add("확인·지원 로그도 함께 삭제합니다.");
        else if (!plan.Options.RemoveSupportLogs)
            parts.Add("확인·지원 로그는 남깁니다.");
        else
            parts.Add("삭제 대상인 확인·지원 로그가 없거나 공유 등 사유로 남깁니다.");

        return string.Join(" ", parts);
    }

    internal static UninstallSummary Summarize(UninstallPlan plan, InstalledAppInventory? apps)
    {
        var removeFiles = plan.Entries.Where(entry => entry.Remove && entry.Kind is "file" or "lock").ToArray();
        var removeDirs = plan.Entries.Where(entry => entry.Remove && entry.Kind == "empty-directory").ToArray();
        var keptEntries = plan.Entries.Where(entry => !entry.Remove).ToArray();

        var removeBuckets = new Dictionary<string, (int Count, long Bytes, bool Unknown)>
        {
            ["런처 파일"] = (0, 0, false),
            ["등록 설정·키"] = (0, 0, false),
            ["로그·임시 파일"] = (0, 0, false),
            ["바로가기"] = (0, 0, false),
            ["3D 앱"] = (0, 0, false)
        };

        foreach (var entry in removeFiles)
        {
            var category = ClassifyRemove(entry);
            var current = removeBuckets[category];
            removeBuckets[category] = (current.Count + 1,
                current.Bytes + (entry.Bytes ?? 0),
                current.Unknown || !entry.Bytes.HasValue);
        }

        var removeCategories = removeBuckets
            .Where(pair => pair.Value.Count > 0)
            .Select(pair => new UninstallCategorySummary(pair.Key, pair.Value.Count,
                pair.Value.Unknown && pair.Value.Bytes == 0 ? null : pair.Value.Bytes, pair.Value.Unknown))
            .ToList();
        if (removeDirs.Length > 0)
            removeCategories.Add(new("비어 있으면 지울 폴더", removeDirs.Length, null, false));

        var keepBuckets = new Dictionary<string, (int Count, long Bytes, bool Unknown)>
        {
            ["3D 앱과 설치 기록"] = (0, 0, false),
            ["확인·지원 로그"] = (0, 0, false),
            ["그 외 남길 파일·폴더"] = (0, 0, false)
        };
        foreach (var entry in keptEntries)
        {
            var category = ClassifyKeep(entry);
            var current = keepBuckets[category];
            keepBuckets[category] = (current.Count + 1,
                current.Bytes + (entry.Bytes ?? 0),
                current.Unknown || !entry.Bytes.HasValue);
        }
        var keepCategories = keepBuckets
            .Where(pair => pair.Value.Count > 0)
            .Select(pair => new UninstallCategorySummary(pair.Key, pair.Value.Count,
                pair.Value.Unknown && pair.Value.Bytes == 0 ? null : pair.Value.Bytes, pair.Value.Unknown))
            .ToList();

        var appItems = BuildAppItems(plan, apps);
        var details = new StringBuilder();
        foreach (var entry in plan.Entries)
        {
            var action = entry.Kind == "empty-directory" ? "비면 지움"
                : entry.Kind == "lock" ? "해제 뒤 지움"
                : entry.Remove ? "지움" : "남김";
            var size = entry.Bytes is { } bytes ? FormatBytes(bytes) : "크기 확인 불가";
            details.AppendLine($"[{action}] {entry.Path}");
            details.AppendLine($"  사유: {entry.Reason} · {size}");
        }

        return new(
            removeCategories,
            keepCategories,
            removeFiles.Count(entry => entry.Kind == "file"),
            removeFiles.Count(entry => entry.Kind == "lock"),
            removeDirs.Length,
            removeFiles.Sum(entry => entry.Bytes ?? 0),
            removeFiles.Any(entry => !entry.Bytes.HasValue),
            keptEntries.Length,
            keptEntries.Sum(entry => entry.Bytes ?? 0),
            keptEntries.Any(entry => !entry.Bytes.HasValue),
            appItems,
            details.ToString().TrimEnd());
    }

    private static IReadOnlyList<UninstallAppDisplayItem> BuildAppItems(UninstallPlan plan, InstalledAppInventory? apps)
    {
        if (apps is null || apps.Folders.Count == 0) return [];
        var items = new List<UninstallAppDisplayItem>();
        foreach (var folder in apps.Folders)
        {
            var keptEntry = plan.Entries.FirstOrDefault(entry => !entry.Remove &&
                SafePath.FileSystemComparer.Equals(entry.Path, folder.Path));
            var hasRemovedInside = plan.Entries.Any(entry => entry.Remove && entry.Kind == "file" &&
                (SafePath.FileSystemComparer.Equals(entry.Path, folder.Path) ||
                 SafePath.IsInside(folder.Path, entry.Path, SafePath.FileSystemComparison)));
            var willRemove = plan.Options.RemoveApps && keptEntry is null && hasRemovedInside;
            var keptEvenWhenSelected = plan.Options.RemoveApps && !willRemove;
            var reason = keptEntry?.Reason ?? (willRemove ? "선택한 3D 앱의 관리 파일을 삭제합니다." : "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.");
            items.Add(new(folder.Project, folder.Environment, folder.Channel, folder.Version,
                folder.Path, folder.Bytes, folder.Previous, folder.Status, willRemove, keptEvenWhenSelected, reason));
        }
        return items;
    }

    private static string ClassifyRemove(UninstallEntry entry)
    {
        var reason = entry.Reason;
        if (reason.Contains("로그", StringComparison.Ordinal) || reason.Contains("캐시", StringComparison.Ordinal) ||
            reason.Contains("이어받기", StringComparison.Ordinal) || reason.Contains("임시", StringComparison.Ordinal) ||
            reason.Contains("진단", StringComparison.Ordinal))
            return "로그·임시 파일";
        if (reason.Contains("3D 앱", StringComparison.Ordinal) || reason.Contains("설치 교체 기록", StringComparison.Ordinal))
            return "3D 앱";
        if (reason.Contains("바로가기", StringComparison.Ordinal))
            return "바로가기";
        if (reason.Contains("등록", StringComparison.Ordinal) || reason.Contains("장치 키", StringComparison.Ordinal) ||
            reason.Contains("공개키", StringComparison.Ordinal) || reason.Contains("처음 설정", StringComparison.Ordinal) ||
            reason.Contains("잠금", StringComparison.Ordinal))
            return "등록 설정·키";
        return "런처 파일";
    }

    private static string ClassifyKeep(UninstallEntry entry)
    {
        var reason = entry.Reason;
        if (reason.Contains("3D 앱", StringComparison.Ordinal) || reason.Contains("앱 폴더", StringComparison.Ordinal) ||
            reason.Contains("앱과 기록", StringComparison.Ordinal))
            return "3D 앱과 설치 기록";
        if (reason.Contains("로그", StringComparison.Ordinal) || reason.Contains("진단", StringComparison.Ordinal))
            return "확인·지원 로그";
        return "그 외 남길 파일·폴더";
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes:N0} B";
        double kib = bytes / 1024.0;
        if (kib < 1024) return $"{kib:N1} KiB ({bytes:N0} B)";
        double mib = kib / 1024.0;
        if (mib < 1024) return $"{mib:N1} MiB";
        return $"{mib / 1024.0:N2} GiB";
    }
}
