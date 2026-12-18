using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

public enum LauncherLogLevel { Debug, Information, Warning, Error, Critical }

public sealed record StructuredLauncherLog(
    string TimestampUtc,
    string Level,
    string EventId,
    string OperationId,
    string Stage,
    string Message,
    string? ProjectId,
    string? Version,
    double? DurationMs,
    string? ErrorType);

/// <summary>Daily human and JSONL logs with bounded retention and central redaction.</summary>
public sealed class FileLogger
{
    private const long MaxFileBytes = 10L * 1024 * 1024;
    private const long MaxDirectoryBytes = 200L * 1024 * 1024;
    private readonly string _logDir;
    private readonly object _gate = new();
    private readonly int _keepDays;

    public FileLogger(string logDir, int keepDays = 30) : this(logDir, null, null, keepDays) { }

    internal FileLogger(string logDir, LauncherConfig? config, string? configPath, int keepDays = 30,
        string? managedDefault = null, string? registrationDirectory = null)
    {
        LauncherSlotPaths.CheckWrite(logDir);
        _logDir = Path.GetFullPath(logDir);
        _keepDays = Math.Max(1, keepDays);
        if (OperatingSystem.IsLinux())
            LinuxFileAccess.CreatePrivateDirectory(_logDir);
        else Directory.CreateDirectory(_logDir);
        if (config is null || string.IsNullOrWhiteSpace(configPath)) return;
        try
        {
            if (LauncherLogPaths.IsDefaultLogDirectory(_logDir, configPath, managedDefault))
            {
                // The managed UI has its own fixed sink. A managed service, in
                // contrast, uses the actual configured LogDir and layout default.
                if (config is { IsManagedDeployment: true })
                {
                    if (string.IsNullOrWhiteSpace(config.LogDir)) return;
                    var configured = LauncherPaths.ResolveConfigRelative(configPath, config.LogDir);
                    if (!LauncherLogPaths.IsDefaultLogDirectory(configured, configPath) &&
                        !LauncherLogPaths.IsDefaultLogDirectory(configured, configPath, managedDefault)) return;
                }
                PruneOldLogs(config, configPath, registrationDirectory);
            }
        }
        catch (Exception error) when (LogFileCleanup.Inaccessible(error)) { }
    }

    public string CurrentLogPath => ResolveCurrentPath("log");
    public string CurrentJsonLogPath => ResolveCurrentPath("jsonl");

    public void Log(string stage, string message) => Log(LauncherLogLevel.Information, stage, message);

    public void Log(
        LauncherLogLevel level,
        string stage,
        string message,
        string? eventId = null,
        string? operationId = null,
        string? projectId = null,
        string? version = null,
        double? durationMs = null,
        Exception? exception = null,
        bool includeLocalPath = false)
    {
        var safeStage = DiagnosticRedactor.Redact(stage);
        var safeMessage = includeLocalPath ? DiagnosticRedactor.RedactLocalPath(message) : DiagnosticRedactor.Redact(message);
        var timestamp = DateTimeOffset.UtcNow;
        var record = new StructuredLauncherLog(
            timestamp.ToString("O"),
            level.ToString(),
            eventId ?? safeStage.ToLowerInvariant().Replace(' ', '-'),
            operationId ?? Guid.NewGuid().ToString("N"),
            safeStage,
            safeMessage,
            DiagnosticRedactor.RedactNullable(projectId),
            DiagnosticRedactor.RedactNullable(version),
            durationMs,
            exception?.GetType().Name);
        var human = $"{Timestamp(timestamp)} [{level}] [{safeStage}] {safeMessage}{Environment.NewLine}";
        var json = JsonSerializer.Serialize(record, JsonFiles.Options) + Environment.NewLine;
        lock (_gate)
        {
            TryAppend(CurrentLogPath, human);
            TryAppend(CurrentJsonLogPath, json);
        }
    }

    public static string Timestamp(DateTimeOffset instant) => FormattableString.Invariant(
        $"{instant.ToLocalTime():O} UTC={instant.ToUniversalTime():O}");

    internal static string CurrentRotationStem => $"launcher-{DateTime.Now:yyyyMMdd}";

    private string ResolveCurrentPath(string extension)
    {
        var stem = CurrentRotationStem;
        var primary = Path.Combine(_logDir, $"{stem}.{extension}");
        if (!File.Exists(primary) || new FileInfo(primary).Length < MaxFileBytes) return primary;
        for (var index = 1; index < 100; index++)
        {
            var candidate = Path.Combine(_logDir, $"{stem}-{index:00}.{extension}");
            if (!File.Exists(candidate) || new FileInfo(candidate).Length < MaxFileBytes) return candidate;
        }
        return Path.Combine(_logDir, $"{stem}-overflow.{extension}");
    }

    private static void TryAppend(string path, string text)
    {
        try
        {
            LauncherSlotPaths.CheckWrite(path);
            if (OperatingSystem.IsLinux())
            {
                using var file = new FileStream(path, new FileStreamOptions
                {
                    Mode = FileMode.Append, Access = FileAccess.Write, Share = FileShare.Read,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                });
                using var writer = new StreamWriter(file);
                writer.Write(text);
            }
            else File.AppendAllText(path, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void PruneOldLogs(LauncherConfig config, string configPath, string? registrationDirectory)
    {
        try
        {
            var cutoff = DateTime.Now.Date.AddDays(-_keepDays);
            var current = new[] { CurrentLogPath, CurrentJsonLogPath }.Select(Path.GetFileNameWithoutExtension)
                .ToHashSet(StringComparer.Ordinal);
            var candidates = Directory.EnumerateFiles(_logDir, "launcher-*.*")
                .Where(path => LogFileCleanup.IsRotationName(Path.GetFileName(path)))
                .Select(path => new FileInfo(path)).ToArray();
            if (candidates.All(file => file.LastWriteTime >= cutoff) &&
                candidates.Sum(file => file.Length) <= MaxDirectoryBytes) return;
            var scope = new LauncherLogPaths(config, configPath, registrationDirectory: registrationDirectory);
            if (scope.ConfigurationNotice is { } unavailable)
            {
                Console.Error.WriteLine(unavailable);
                return;
            }
            if (scope.FindMountNotice(_logDir) is { } notice)
            {
                Console.Error.WriteLine(notice);
                return;
            }
            if (!scope.AllowsDirectory(_logDir)) return;
            var inventory = new LogFileCleanup.Inventory(scope.AllowsFile, scope.FindMountNotice);
            var files = inventory.Read(_logDir, LogFileCleanup.IsRotationName);
            var total = candidates.Sum(file => file.Length);
            foreach (var generation in files.GroupBy(file => file.Generation).OrderBy(group => group.Max(file => file.Modified)))
            {
                if (current.Contains(generation.Key) || inventory.Blocked(_logDir, generation.Key)) continue;
                if (generation.Any(file => file.Modified.LocalDateTime >= cutoff) && total <= MaxDirectoryBytes) continue;
                inventory.Include(generation);
                total -= generation.Sum(file => file.Bytes);
            }
            var plan = inventory.Plan();
            if (inventory.MountBlocked) Console.Error.WriteLine(LogMountBoundary.Notice);
            else _ = LogFileCleanup.Apply(plan with
            {
                Refresh = () =>
                {
                    var latest = new LauncherLogPaths(config, configPath, registrationDirectory: registrationDirectory);
                    if (latest.ConfigurationNotice is not null) return LogFileCleanup.SettingsUnavailable();
                    if (latest.FindMountNotice(_logDir) is { } changed) return new([], 0, 0, Notices: [changed]);
                    return plan with { Items = latest.AllowsDirectory(_logDir) ? plan.Items.Where(latest.AllowsFile).ToArray() : [] };
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

public static partial class DiagnosticRedactor
{
    private static readonly JsonSerializerOptions CompactJson = new(JsonFiles.Options) { WriteIndented = false };

    public static string Redact(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value ?? string.Empty;
        // Redact string values before serializing complete JSON, so a header inside a
        // message cannot consume closing quotes or adjacent envelope fields.
        if (value.TrimStart().StartsWith('{') || value.TrimStart().StartsWith('['))
        {
            try
            {
                var node = JsonNode.Parse(value);
                RedactNode(node);
                return node!.ToJsonString(value.Contains('\n') || value.Contains('\r') ? JsonFiles.Options : CompactJson);
            }
            catch (JsonException) { }
        }
        return RedactText(value);
    }

    private static void RedactNode(JsonNode? node)
    {
        if (node is JsonObject obj)
            foreach (var pair in obj.ToArray())
            {
                if (SensitiveNamePattern().IsMatch(pair.Key))
                    obj[pair.Key] = "<redacted>";
                else if (pair.Value is JsonValue scalar && scalar.TryGetValue<string>(out var text))
                    obj[pair.Key] = Redact(text);
                else RedactNode(pair.Value);
            }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                if (array[i] is JsonValue scalar && scalar.TryGetValue<string>(out var text)) array[i] = Redact(text);
                else RedactNode(array[i]);
    }

    internal static string RedactLocalPath(string value) => RedactText(value, includeLocalPath: true);

    private static string RedactText(string value, bool includeLocalPath = false)
    {
        var result = BearerPattern().Replace(value, "$1<redacted>");
        result = AuthHeaderPattern().Replace(result, "$1<redacted>");
        result = PrivatePemPattern().Replace(result, "<redacted-private-key>");
        result = UrlUserInfoPattern().Replace(result, "$1<redacted>@");
        result = SensitiveJsonPattern().Replace(result, "$1\"<redacted>\"");
        result = SensitiveAssignmentPattern().Replace(result, "$1<redacted>");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!includeLocalPath && !string.IsNullOrWhiteSpace(profile) && Path.GetPathRoot(profile) != profile)
        {
            result = result.Replace(JsonSerializer.Serialize(profile)[1..^1], "<user-profile>", StringComparison.OrdinalIgnoreCase);
            result = result.Replace(profile, "<user-profile>", StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    public static string? RedactNullable(string? value) => value is null ? null : Redact(value);

    [GeneratedRegex("(?i)(authorization\\s*[:=]\\s*bearer\\s+|bearer\\s+)[A-Za-z0-9._~+/=-]+")]
    private static partial Regex BearerPattern();
    [GeneratedRegex("(?i)((?:https?|wss?)://)[^/@\\s]+@")]
    private static partial Regex UrlUserInfoPattern();
    [GeneratedRegex("(?i)(\"(?:token|password|passcode|authorization|privateKeyPem|challenge|signature|signature-input)\"\\s*:\\s*)(?:\"(?:\\\\.|[^\"\\\\])*\"|(?:-?[0-9]+(?:\\.[0-9]+)?(?:e[+-]?[0-9]+)?|true|false|null)(?![\\w.+-]))")]
    private static partial Regex SensitiveJsonPattern();
    [GeneratedRegex("(?im)((?:authorization|signature(?:-input)?|x-ue-dt-challenge)\\s*[:=]\\s*)[^\\r\\n]+")]
    private static partial Regex AuthHeaderPattern();
    [GeneratedRegex("-----BEGIN (?<kind>(?:[A-Z0-9]+ )*PRIVATE KEY)-----[\\s\\S]*?(?:-----END \\k<kind>-----|\\z)")]
    private static partial Regex PrivatePemPattern();
    [GeneratedRegex("(?i)(\\b(?:token|password|passcode|privateKeyPem|challenge|authorization)\\s*[:=]\\s*)(?:\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'|[^\\s,;]+)")]
    private static partial Regex SensitiveAssignmentPattern();
    [GeneratedRegex(@"(?i)\A(?:token|password|passcode|authorization|privateKeyPem|challenge|signature|signature-input)\z")]
    private static partial Regex SensitiveNamePattern();
}
