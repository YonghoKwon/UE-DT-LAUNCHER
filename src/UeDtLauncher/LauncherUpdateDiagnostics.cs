using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static class LauncherUpdateDiagnostics
{
    private const string DirectoryName = "launcher-update-diagnostics";
    private sealed record Entry(LauncherUpdateCheck Check, string Phase, string? ErrorType, int? HResult,
        string? CauseType, int? CauseHResult);
    private static readonly Dictionary<string, LauncherUpdateReason> Reasons = Enum.GetValues<LauncherUpdateReason>()
        .ToDictionary(ReasonCode, StringComparer.Ordinal);

    internal static LauncherUpdateCheck Result(LauncherUpdateReason reason, Exception? error = null)
    {
        var http = error as HttpRequestException;
        if (reason == LauncherUpdateReason.CatalogRequest &&
            (error is CryptographicException or UnauthorizedAccessException ||
                http?.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
            reason = LauncherUpdateReason.CatalogAuthentication;
        if (error is LauncherUpdateDiskSpaceException spaceFailure) reason = spaceFailure.Reason;
        else if (error is IOException && (OperatingSystem.IsWindows()
            ? (error.HResult & 0xffff) is 39 or 112
            : (error.HResult & 0xffff) == 28))
            reason = LauncherUpdateReason.DiskFull;
        return new(DateTimeOffset.UtcNow, Outcome(reason), ReasonCode(reason), (int?)http?.StatusCode)
        {
            PathFailure = error is LauncherUpdatePathException { InnerException: { } cause } path
                ? new(path.Item, MaskPath(path.Path), cause.GetType().Name, cause.HResult, path.UpdateDirectory)
                {
                    DirectoryAccess = (cause as LauncherUpdateDirectoryAccessException)?.Detail,
                    UpdateFolders = path.UpdateFolders ?? (cause is LauncherUpdateDirectoryAccessException access
                        ? [access.Folder] : null)
                }
                : null
        };
    }

    private static string Outcome(LauncherUpdateReason reason) => reason switch
    {
        LauncherUpdateReason.Ready => "ready",
        LauncherUpdateReason.UpToDate => "up-to-date",
        LauncherUpdateReason.Cancelled => "cancelled",
        LauncherUpdateReason.Fallback or LauncherUpdateReason.SlotInventoryFallback => "fallback",
        _ => "failed"
    };
    private static string ReasonCode(LauncherUpdateReason reason) =>
        JsonNamingPolicy.KebabCaseLower.ConvertName(reason.ToString());

    internal static void Write(string root, string configPath, LauncherUpdateCheck check, LauncherUpdateReason phase,
        Exception? error, LauncherConfig? config = null)
    {
        // Exception messages can contain absolute key and installation paths.
        var entry = new Entry(check, ReasonCode(phase), error?.GetType().Name, error?.HResult,
            error?.InnerException?.GetType().Name, error?.InnerException?.HResult);
        if (!TryWrite(fallback: false) && OperatingSystem.IsWindows() && config is not null) TryWrite(fallback: true);

        bool TryWrite(bool fallback)
        {
            try
            {
                RuntimeStatePersistence.Write(LogPath(root, configPath, create: true, fallback, config)!, entry);
                return true;
            }
            catch (Exception failure) when (LauncherUpdateStartup.Expected(failure)) { return false; }
        }
    }

    internal static LauncherUpdateCheck Read(string root, string configPath)
    {
        var primary = ReadOne(fallback: false);
        var fallback = OperatingSystem.IsWindows() || UseLinuxLocalDataRoot ? ReadOne(fallback: true) : null;
        if (primary?.CheckedUtc is { } primaryTime && !(fallback?.CheckedUtc > primaryTime)) return primary;
        if (fallback?.CheckedUtc is not null) return fallback;
        return primary ?? (OperatingSystem.IsWindows() ? fallback : null) ?? new(null, "not-checked", "no-local-record", null);

        LauncherUpdateCheck? ReadOne(bool fallback)
        {
            try
            {
                var path = LogPath(root, configPath, create: false, fallback);
                if (path is null) return null;
                using var document = RuntimeStatePersistence.ReadSnapshot(path);
                if (document is null) return null;
                var check = document.Deserialize<Entry>(JsonFiles.Options)?.Check;
                if (check is { CheckedUtc: not null, Reason: not null, HttpStatus: null or >= 100 and <= 599, CurrentPathCheck: false } &&
                    Reasons.TryGetValue(check.Reason, out var reason) && check.Result == Outcome(reason) &&
                    ValidPathFailure(check.PathFailure, reason))
                    return check;
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
            return new(null, "unavailable", "diagnostic-read", null);
        }
    }

    internal static bool HasReadyPortableRecord(string root, string configPath) =>
        Read(root, configPath) is { CheckedUtc: not null, Result: "ready" or "up-to-date" };

    internal static string[] TryExistingLogPaths(string root, string configPath)
    {
        var results = new List<string>(2);
        TryAdd(fallback: false);
        if (UseLinuxLocalDataRoot) TryAdd(fallback: true);
        return results.ToArray();

        void TryAdd(bool fallback)
        {
            try
            {
                var path = LogPath(root, configPath, create: false, fallback);
                if (path is not null && File.Exists(path) && !results.Contains(path, SafePath.FileSystemComparer))
                    results.Add(path);
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error)) { }
        }
    }

    internal static async Task<LauncherUpdateCheck> ReadForDoctorAsync(string root, string configPath,
        CancellationToken cancellationToken = default) =>
        (await ReadForDoctorAsync(root, configPath, verifyFirstPending: false, cancellationToken)).Check;

    internal static async Task<(LauncherUpdateCheck Check, bool FirstPendingVerified)> ReadForDoctorAsync(
        string root, string configPath, bool verifyFirstPending,
        CancellationToken cancellationToken = default)
    {
        var saved = Read(root, configPath);
        try
        {
            if (LauncherUpdateStartup.IsManagedRoot(root)) return (saved, false);
            var config = await LauncherPaths.LoadResolvedAsync(configPath, cancellationToken, readOnly: true,
                validateDisplay: OperatingSystem.IsWindows()
                    ? LauncherBuildInfo.RequireGuiRegistration : LauncherBuildInfo.RequireClientRegistration);
            if (config.TargetPlatform == LauncherBuildInfo.Platform && PortableLauncherUpdate.Eligible(config))
            {
                var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, LauncherBuildInfo.Profile);
                update.CheckProtectedPaths(config, configPath, reportFileCollisions: true);
                if (verifyFirstPending)
                    return (saved, await TryVerifyFirstPendingAsync(update, config, configPath, cancellationToken));
            }
        }
        catch (LauncherUpdatePathException error)
        {
            // Keep the write barrier when a protected namespace cannot be resolved.
            // Doctor can still report the failure by validating the current paths without writing.
            var current = Result(LauncherUpdateReason.ProtectedPath, error);
            if (current.PathFailure?.FormatText() != saved.PathFailure?.FormatText())
                return (current with { CurrentPathCheck = true }, false);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && LauncherUpdateStartup.Expected(error)) { }
        return (saved, false);
    }

    private static async Task<bool> TryVerifyFirstPendingAsync(PortableLauncherUpdate update, LauncherConfig config,
        string configPath, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            LauncherBuildInfo.RequireClientRegistration(config);
            using var paths = update.BindProtectedPaths(config, configPath);
            return await update.VerifyFirstPendingSlotAsync(config, update.ReadState(), deadline.Token);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && LauncherUpdateStartup.Expected(error))
        { return false; }
    }

    private static string MaskPath(string? path) => path is null ? "unavailable" : "masked-" + Hash(path)[..12];

    private static bool ValidPathFailure(LauncherUpdatePathFailure? detail, LauncherUpdateReason reason) =>
        detail is null || reason == LauncherUpdateReason.ProtectedPath &&
        detail.Item is "installDir" or "stateRootDir" or "logDir" or "config" or "customCaCertificatePath" or
            "catalogPublicKeyPath" or "manifestPublicKeyPath" or "selfUpdate.installDir" or "portableCredentials" or
            "managedCredentials" or "trustedSigningKeys.publicKeyPath" or "updateDirectory" &&
        detail.UpdateDirectory is null or "launcher-update-state" or "staging/launcher" or PortableLauncherUpdate.VersionsDirectory &&
        (detail.MaskedPath == "unavailable" || detail.MaskedPath is { Length: 19 } mask &&
            mask.StartsWith("masked-", StringComparison.Ordinal) && mask[7..].All(Uri.IsHexDigit)) &&
        detail.ErrorType is { Length: > 0 and <= 64 } type && type.All(char.IsAsciiLetter) &&
        (detail.UpdateFolders is null || detail.Item == "updateDirectory" &&
            detail.UpdateFolders is { Length: > 0 } && detail.UpdateFolders.All(folder =>
                folder is { Folder.Length: > 0 and <= 32767, Owner.Length: > 0 and <= 256,
                    Account.Length: > 0 and <= 256, Problem.Length: > 0 and <= 256, Grants: not null } &&
                folder.Grants.All(grant => grant is { Account.Length: > 0 and <= 256, Sid.Length: > 4 and <= 184 }))) &&
        (detail.DirectoryAccess is null || detail.Item == "updateDirectory" &&
            detail.DirectoryAccess is { Directory.Length: > 0 and <= 32767, Owner.Length: > 0 and <= 256, Account.Length: > 0 and <= 256 } access &&
            (access is { BlockingWriter: null, BlockingWriterSid: null } || access.HasValidBlockingWriter));

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static bool UseLinuxLocalDataRoot =>
        OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable(LauncherUiPreferences.DirectoryOverride) is null;

    private static string PrimaryDiagnosticsRoot()
    {
        if (!UseLinuxLocalDataRoot) return Path.GetDirectoryName(LauncherUiPreferences.DefaultPath)!;
        return OperatingSystem.IsLinux() ? LinuxUserData.LauncherRoot() : throw new PlatformNotSupportedException();
    }

    private static string? LogPath(string root, string configPath, bool create, bool fallback, LauncherConfig? config = null)
    {
        // Keep early failures diagnosable even when the installation tree is unsafe to write to.
        var owner = RuntimeIdentities.Current().Owner;
        var windowsFallback = fallback && OperatingSystem.IsWindows();
        var directory = windowsFallback
            ? Path.Combine(root, DirectoryName + "-" + Hash(owner))
            : Path.Combine(fallback ? Path.GetDirectoryName(LauncherUiPreferences.DefaultPath)! : PrimaryDiagnosticsRoot(), DirectoryName);
        if (create) LauncherSlotPaths.Writable(directory);
        ProtectedCredentialFile.CheckAncestors(directory);
        if (!create && !Directory.Exists(directory)) return null;
        if (windowsFallback)
        {
            RuntimeDataPolicy.ValidateDirectory(root, owner);
            if (create)
                PortableLauncherUpdate.CheckPathSeparation(config!, configPath, [(DirectoryName, directory)]);
        }
        if (OperatingSystem.IsWindows())
        {
            if (create) WindowsPortableStorage.EnsurePrivateDirectory(directory);
        }
        else if (OperatingSystem.IsLinux() && create)
            LinuxFileAccess.CreatePrivateDirectory(directory, exactMode: true);
        RuntimeDataPolicy.ValidateDirectory(directory, owner);

        var identity = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + "\0" + Path.GetFullPath(configPath);
        if (OperatingSystem.IsWindows()) identity = identity.ToUpperInvariant();
        var key = Hash(identity);
        var path = Path.Combine(directory, $"{LauncherBuildInfo.Profile}-{key}.json");
        if (new FileInfo(path).LinkTarget is not null || File.Exists(path) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Launcher update log path contains a link.");
        return path;
    }
}
