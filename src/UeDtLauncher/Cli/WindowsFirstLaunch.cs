using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed class WindowsFirstLaunchLocationException(string message, Exception? inner = null) : IOException(message, inner);

[SupportedOSPlatform("windows")]
internal static class WindowsFirstLaunch
{
    private const string ApprovalName = "launcher-base-approval.json";
    private const string RecommendedLocation = @"%LOCALAPPDATA%\UE-DT-Launcher\Windows";

    internal static string PendingPath(string configPath) => configPath + ".first-launch-pending.json";
    private static string CompletedPath(string configPath) => configPath + ".first-launch-complete.json";
    internal static bool IsPending(string configPath) => !EnrollmentWizard.IsMissingFile(PendingPath(configPath));
    internal static bool IsKnown(string configPath) => IsPending(configPath) || File.Exists(CompletedPath(configPath));
    internal static bool IsBase(string root, string? executable) =>
        LauncherBuildInfo.Edition == LauncherEdition.General && executable is not null &&
        SafePath.FileSystemComparer.Equals(executable, Path.Combine(root, "UeDtLauncher.exe")) &&
        LauncherSlotPaths.Find(root) is null && !LauncherUpdateStartup.IsManagedRoot(root);

    internal static void ValidateLocation(string root, string executable)
    {
        try
        {
            if (!IsBase(root, executable)) throw new IOException("실행 파일을 휴대용 기본 런처로 확인할 수 없습니다.");
            using var paths = new WindowsPathLease();
            paths.PinDirectory(root);
            using var exe = WindowsPortableStorage.OpenUpdateRegistration(executable);
            var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
            var failures = update.InspectWindowsUpdateFolders();
            if (failures.Length != 0) throw new IOException(LauncherUpdateFolderFailure.Format(failures));
            if (!update.HasNoSlotHistory()) throw new IOException("이 폴더에 기존 런처 슬롯 기록이 있습니다.");
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is System.Security.SecurityException)
        {
            throw new WindowsFirstLaunchLocationException(FormatLocationFailure(root, error.Message), error);
        }
    }

    internal static string FormatLocationFailure(string root, string reason) =>
        $"이 위치에서 처음 설정할 수 없습니다.\n설치 폴더 {root}\n{reason}\n\n" +
        $"권장 위치 {RecommendedLocation}\n탐색기의 압축 풀기 대상에 이 경로를 입력한 뒤 다시 실행하세요. " +
        "공용 장비는 관리자에게 폴더 준비를 요청하세요.";

    internal static async Task RememberProfileAsync(string configPath, string profilePath)
    {
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        var sessionPath = Path.Combine(configPath + ".enrollment", EnrollmentWizard.SessionFileName);
        if (!IsPending(configPath))
            await JsonFiles.WriteAsync(PendingPath(configPath), profilePath, overwrite: false);
        else if (EnrollmentWizard.IsMissingFile(sessionPath) && EnrollmentWizard.IsMissingFile(configPath))
            await JsonFiles.WriteAsync(PendingPath(configPath), profilePath, overwrite: true);
    }

    internal static async Task ClearRememberedProfileAsync(string configPath)
    {
        if (!IsPending(configPath)) return;
        WindowsPortableStorage.EnsurePrivateDirectory(Path.GetDirectoryName(configPath)!);
        await JsonFiles.WriteAsync(PendingPath(configPath), "", overwrite: true);
    }

    internal static string? RememberedProfile(string configPath)
    {
        if (!IsPending(configPath)) return null;
        using var input = WindowsPortableStorage.OpenUpdateRegistration(PendingPath(configPath));
        if (input.Length is <= 0 or > 32 * 1024) return null;
        var value = JsonSerializer.Deserialize<string>(input, JsonFiles.Options);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    internal static bool CanCompleteAfterUpdateCheck(string configPath, Program.UpdateCheckResult result) =>
        OperatingSystem.IsWindows() &&
        result.ExitCode == 0 &&
        result.Slot == "base" &&
        result.Doctor == "ok" &&
        IsPending(configPath);

    internal static void Complete(string configPath)
    {
        using var paths = new WindowsPathLease();
        paths.PinDirectory(Path.GetDirectoryName(configPath)!);
        using var marker = WindowsPathLease.OpenBoundHandle(PendingPath(configPath), delete: true);
        paths.RenameIntoPinnedDirectory(marker, CompletedPath(configPath));
    }

    internal static async Task VerifyAsync(string root, string executable, string configPath, CancellationToken token,
        HttpClient? testClient = null, string? buildVersion = null)
    {
        ValidateLocation(root, executable);
        var versionString = buildVersion ?? LauncherBuildInfo.Version;
        var build = versionString.Split('+', 2);
        if (build.Length != 2 || !Program.ValidUpdateBuild(build[0], build[1]) ||
            !EnrollmentWizard.IsWindowsUserConfiguration(configPath, root))
            throw new InvalidDataException("The launcher build or registration scope was invalid.");

        using var directories = new WindowsPathLease();
        directories.PinDirectory(root);
        directories.PinDirectory(Path.GetDirectoryName(configPath)!);
        using var registration = WindowsPortableStorage.OpenUpdateRegistration(configPath);
        using var exe = WindowsPortableStorage.OpenUpdateRegistration(executable);
        var config = await Program.LoadClientConfigAsync(configPath, token, readOnly: true);
        LauncherBuildInfo.RequireGuiRegistration(config);
        if (!PortableLauncherUpdate.Eligible(config) || config.TargetPlatform != LauncherBuildInfo.Platform)
            throw new InvalidDataException("The registration is ineligible for this launcher track.");

        var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
        using var paths = update.BindProtectedPaths(config, configPath);
        if (!update.TryLock(out var lease)) throw new IOException("The launcher update store is busy.");
        using var lockScope = lease;
        if (!update.HasNoSlotHistory()) throw new IOException("The launcher slot history changed.");

        var receiptPath = Path.Combine(root, ApprovalName);
        if (!EnrollmentWizard.IsMissingFile(receiptPath))
        {
            if (!MatchesApproval(executable, exe, build[0], build[1], receiptPath, versionString))
                throw new CryptographicException("The existing launcher placement record does not match.");
            return;
        }

        var published = await update.ReadPublishedExecutableAsync(config, build[0], build[1], token, testClient);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(exe, token)).ToLowerInvariant();
        if (published.Size != exe.Length || !string.Equals(published.Sha256, hash, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("The running executable does not match the published launcher hash.");
        ValidateLocation(root, executable);
        token.ThrowIfCancellationRequested();
        await JsonFiles.WriteAsync(receiptPath, new BaseApproval(1, executable, versionString, hash),
            overwrite: false, cancellationToken: token);
    }

    internal static bool MatchesApproval(string executable, string configPath, string version, string commit, string? buildVersion = null)
    {
        var root = Path.GetDirectoryName(executable)!;
        if (!EnrollmentWizard.IsWindowsUserConfiguration(configPath, root)) return false;
        using var exe = WindowsPortableStorage.OpenUpdateRegistration(executable);
        return MatchesApproval(executable, exe, version, commit, Path.Combine(root, ApprovalName), buildVersion ?? LauncherBuildInfo.Version);
    }

    private static bool MatchesApproval(string executable, FileStream exe, string version, string commit, string receiptPath, string expectedBuild)
    {
        using var receipt = WindowsPortableStorage.OpenUpdateRegistration(receiptPath);
        if (receipt.Length is 0 or > 16 * 1024) return false;
        var approval = JsonSerializer.Deserialize<BaseApproval>(receipt, JsonFiles.Options);
        return approval is { SchemaVersion: 1 } &&
            SafePath.FileSystemComparer.Equals(approval.Executable, executable) &&
            approval.Build == version + "+" + commit && approval.Build == expectedBuild &&
            string.Equals(approval.Sha256, Convert.ToHexString(SHA256.HashData(exe)), StringComparison.OrdinalIgnoreCase);
    }

    private sealed record BaseApproval(int SchemaVersion, string Executable, string Build, string Sha256);
}
