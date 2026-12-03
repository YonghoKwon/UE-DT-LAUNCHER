using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;

namespace UeDtLauncher;

internal static class LauncherUpdateDiagnostics
{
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
        if (error is IOException && (OperatingSystem.IsWindows()
            ? (error.HResult & 0xffff) is 39 or 112
            : (error.HResult & 0xffff) == 28))
            reason = LauncherUpdateReason.DiskFull;
        return new(DateTimeOffset.UtcNow, Outcome(reason), ReasonCode(reason), (int?)http?.StatusCode);
    }

    private static string Outcome(LauncherUpdateReason reason) => reason switch
    {
        LauncherUpdateReason.Ready => "ready",
        LauncherUpdateReason.UpToDate => "up-to-date",
        LauncherUpdateReason.Cancelled => "cancelled",
        LauncherUpdateReason.Fallback => "fallback",
        _ => "failed"
    };
    private static string ReasonCode(LauncherUpdateReason reason) =>
        JsonNamingPolicy.KebabCaseLower.ConvertName(reason.ToString());

    internal static void Write(string root, string configPath, LauncherUpdateCheck check, LauncherUpdateReason phase, Exception? error)
    {
        try
        {
            var path = LogPath(root, configPath, create: true)!;
            // Exception messages can contain absolute key and installation paths.
            RuntimeStatePersistence.Write(path, new Entry(check, ReasonCode(phase), error?.GetType().Name, error?.HResult,
                error?.InnerException?.GetType().Name, error?.InnerException?.HResult));
        }
        catch (Exception failure) when (LauncherUpdateStartup.Expected(failure)) { }
    }

    internal static LauncherUpdateCheck Read(string root, string configPath)
    {
        try
        {
            if (LogPath(root, configPath, create: false) is { } path)
            {
                using var document = RuntimeStatePersistence.ReadSnapshot(path);
                if (document is not null)
                {
                    var check = document.Deserialize<Entry>(JsonFiles.Options)?.Check;
                    if (check is { CheckedUtc: not null, Reason: not null, HttpStatus: null or >= 100 and <= 599 } &&
                        Reasons.TryGetValue(check.Reason, out var reason) && check.Result == Outcome(reason))
                        return check;
                    return new(null, "unavailable", "diagnostic-read", null);
                }
            }
            return new(null, "not-checked", "no-local-record", null);
        }
        catch (Exception error) when (LauncherUpdateStartup.Expected(error))
        {
            return new(null, "unavailable", "diagnostic-read", null);
        }
    }

    private static string? LogPath(string root, string configPath, bool create)
    {
        // Keep early failures diagnosable even when the installation tree is unsafe to write to.
        var directory = Path.Combine(Path.GetDirectoryName(LauncherUiPreferences.DefaultPath)!, "launcher-update-diagnostics");
        ProtectedCredentialFile.CheckAncestors(directory);
        if (!create && !Directory.Exists(directory)) return null;
        if (OperatingSystem.IsWindows())
        {
            if (create) WindowsPortableStorage.EnsurePrivateDirectory(directory);
        }
        else if (OperatingSystem.IsLinux() && create)
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        RuntimeDataPolicy.ValidateDirectory(directory, RuntimeIdentities.Current().Owner);

        var identity = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + "\0" + Path.GetFullPath(configPath);
        if (OperatingSystem.IsWindows()) identity = identity.ToUpperInvariant();
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        var path = Path.Combine(directory, $"{LauncherBuildInfo.Profile}-{key}.json");
        if (new FileInfo(path).LinkTarget is not null || File.Exists(path) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Launcher update log path contains a link.");
        return path;
    }
}
