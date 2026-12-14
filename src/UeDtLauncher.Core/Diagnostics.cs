using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

public sealed record DoctorCheck(string Name, bool Success, string Message)
{
    public string? State { get; init; }
    public string? Code { get; init; }
    public string? Subject { get; init; }
    public string? ActionOwner { get; init; }
    public string? NextAction { get; init; }
}
public sealed record LauncherUpdateCheck(DateTimeOffset? CheckedUtc, string Result, string Reason, int? HttpStatus)
{
    public LauncherUpdatePathFailure? PathFailure { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool CurrentPathCheck { get; init; }

    internal string? FormatPathFailure() => PathFailure is { } failure
        ? failure.FormatText() + (CurrentPathCheck ? " · 현재 경로 점검" : "") : null;
}
public sealed record LauncherUpdatePathFailure(string Item, string MaskedPath, string ErrorType, int HResult,
    string? UpdateDirectory)
{
    public LauncherUpdateDirectoryAccess? DirectoryAccess { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LauncherUpdateFolderFailure[]? UpdateFolders { get; init; }
    internal string FormatText() => $"보호 경로 · {Item} · {MaskedPath} · {ErrorType} (0x{HResult:X8})" +
        (UpdateDirectory is null ? "" : $" · {UpdateDirectory}") +
        (UpdateFolders is { Length: > 0 } folders ? Environment.NewLine + LauncherUpdateFolderFailure.Format(folders) :
            DirectoryAccess is { } access ? Environment.NewLine + access.FormatText() : "");
}

public sealed record LauncherUpdateWriteGrant(string Account, string Sid, int Mask, bool Inherited, bool InheritOnly)
{
    private static readonly (int Mask, string Label)[] Rights =
    [
        (0x2, "파일 만들기"), (0x4, "폴더 만들기"), (0x110, "속성 쓰기"), (0x10040, "삭제"),
        (0x40000, "권한 변경"), (0x80000, "소유권 변경"), (0x40000000, "일반 쓰기"), (0x10000000, "모든 권한")
    ];

    internal string Describe() => string.Join(", ", Rights.Where(right => (right.Mask & Mask) != 0)
        .Select(right => right.Label));
}

public sealed record LauncherUpdateFolderFailure(string Folder, string Owner, string Account,
    string Problem, LauncherUpdateWriteGrant[] Grants)
{
    internal static string Format(IEnumerable<LauncherUpdateFolderFailure> folders, string pathLabel = "폴더") =>
        string.Join("\n\n", folders.Select(folder =>
            $"{pathLabel} {folder.Folder}\n소유자 {folder.Owner}\n실행 계정 {folder.Account}\n{folder.Problem}" +
            string.Concat(folder.Grants.Select(grant =>
                $"\n  {grant.Account} ({grant.Sid}) · {grant.Describe()} (0x{grant.Mask:X8}) · " +
                (grant.Inherited ? "상속" : "명시") + (grant.InheritOnly ? " · 하위 항목에만 적용" : "")))));
}

public sealed record LauncherUpdateDirectoryAccess(string Directory, string Owner, string Account)
{
    public string? BlockingWriter { get; init; }
    public string? BlockingWriterSid { get; init; }
    public bool BlockingWriterInherited { get; init; }

    internal bool HasValidBlockingWriter => BlockingWriter is { Length: > 0 and <= 256 } &&
        BlockingWriterSid is { Length: > 4 and <= 184 } sid && sid.StartsWith("S-1-", StringComparison.Ordinal) &&
        sid[4..].Split('-').All(segment => segment.Length > 0 && segment.All(char.IsAsciiDigit));

    internal string FormatText()
    {
        var location = $"업데이트 폴더 {Directory}\n소유자 {Owner}\n현재 계정 {Account}\n";
        if (!HasValidBlockingWriter)
            return location + "관리자에게 이 계정의 쓰기 권한과 폴더 소유자를 확인하고, 다른 일반 계정이나 Everyone의 쓰기 권한을 제거해 달라고 요청하세요.";
        var quotedDirectory = "'" + Directory.Replace("'", "''", StringComparison.Ordinal) + "'";
        var remove = $"icacls {quotedDirectory} /remove:g '*{BlockingWriterSid}'";
        var example = BlockingWriterInherited
            ? $"icacls {quotedDirectory} /inheritance:d; if ($LASTEXITCODE -eq 0) {{ {remove} }}"
            : remove;
        var inheritance = BlockingWriterInherited ? " 이 예시는 상속된 권한을 이 폴더에 복사한 뒤 해당 주체의 허용 권한을 제거합니다." : "";
        return location + $"업데이트를 막은 쓰기 권한 {BlockingWriter}\n" +
            $"관리자에게 이 주체의 허용 권한을 제거해 달라고 요청하세요. 관리자 PowerShell 예시입니다.{inheritance}\n" +
            example;
    }
}

public sealed record DoctorReport(
    string GeneratedUtc,
    bool Healthy,
    string LauncherVersion,
    string OperatingSystem,
    IReadOnlyList<DoctorCheck> Checks)
{
    public string? PreparationState { get; init; }
    public string? SupportId { get; init; }
    public DoctorTarget? Target { get; init; }
    public ReleaseSelection? SelectedRelease {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LauncherUpdateCheck? LauncherUpdate { get; init; }
}

public static class LauncherDoctor
{
    public static async Task<DoctorReport> RunAsync(
        string configPath,
        bool online,
        CancellationToken cancellationToken = default,
        bool agentContext = false,
        DoctorTarget? target = null) =>
        (await RunWithConnectionAsync(configPath, online, target, cancellationToken, agentContext)).Report;

    internal static async Task<(DoctorReport Report, string? PortableOrigin)> RunWithConnectionAsync(
        string configPath,
        bool online,
        DoctorTarget? target,
        CancellationToken cancellationToken,
        bool agentContext = false,
        Action<LauncherConfig>? validateDisplay = null)
    {
        var checks = new List<DoctorCheck>();
        LauncherConfig? config = null;
        ReleaseSelection? selected=null;
        try
        {
            var display = await JsonFiles.ReadAsync<LauncherConfig>(configPath, cancellationToken);
            validateDisplay?.Invoke(display);
            if (display.IsManagedDeployment && !agentContext)
                config = ManagedClientContext.Create(display);
            else
            {
                LauncherPaths.ResolveValidatedInPlace(display, configPath, readOnly: true);
                config = display;
            }
            if (!string.IsNullOrWhiteSpace(config.Security.CredentialName)) DeviceCredentials.ValidateIdentifier(config.Security.CredentialName);
            target?.Apply(config);
            if(!config.IsManagedClientContext)LauncherConfigValidator.Validate(config);
            checks.Add(new DoctorCheck("config", true, $"schemaVersion {config.SchemaVersion}"));
        }
        catch (UnauthorizedAccessException) when (!cancellationToken.IsCancellationRequested)
        {
            config = null;
            checks.Add(DoctorPresentation.Failure("config", new ConfigurationAccessException(), "client"));
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            (validateDisplay is null || error is not CliArgumentException))
        {
            config = null;
            checks.Add(new DoctorCheck("config", false, "런처 설정을 읽거나 검증할 수 없습니다."));
        }
        if (config is not null)
        {
            if (config.IsManagedDeployment && !agentContext)
            {
                try
                {
                    target = DoctorTarget.From(config);
                    var report = await new ManagedAgentClient().DoctorAsync(online, cancellationToken, target);
                    checks[0] = DoctorPresentation.Normalize(checks[0], "client");
                    return (DoctorResponse.Merge(report, target, checks), null);
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is IOException or OperationCanceledException or InvalidOperationException)
                {
                    checks.Add(DoctorPresentation.Failure("agent", ex, "client"));
                    return (DoctorPresentation.Complete(new(DateTimeOffset.UtcNow.ToString("O"), false,
                        LauncherAssemblyVersion.Read(typeof(LauncherDoctor).Assembly), Environment.OSVersion.ToString(),
                        checks.Select(c => DoctorPresentation.Normalize(c, "client")).ToArray()) { Target = target }), null);
                }
            }
            if (config.RuntimeData?.Enabled == true)
            {
                checks.Add(new("runtime-data-policy", true, "UE per-user/per-release policy; application-specific writers may ignore UserDir. Payload rollback does not restore user data."));
                if (agentContext && config.IsManagedDeployment)
                    checks.Add(new("runtime-data-host-preflight", false, "사용자 세션의 저장 경로 쓰기 검사는 실행 직전에 수행합니다.") { State = "deferred", Subject = "user-host" });
                else
                {
                    try
                    {
                        RuntimeDataPolicy.InspectUserRootReadOnly(config);
                        checks.Add(new("runtime-data-permissions", true, "Read-only owner/permission checks passed; actual writes are checked by runtime-host at launch."));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    { checks.Add(new("runtime-data-permissions", false, "User runtime directory is unavailable or unsafe; ask the administrator to check configuration and permissions.")); }
                }
            }
            if (config.Security.AuthenticationMode == "request-signature-v1")
            {
                try
                {
                    _ = DeviceAuthenticationDiagnostics.ReadCredential(config);
                    checks.Add(new DoctorCheck("credential", true, "credential format, ownership and identity access passed"));
                }
                catch (Exception ex) when (ex is DeviceAuthenticationException or IOException or UnauthorizedAccessException)
                {
                    checks.Add(DoctorPresentation.Failure("credential", ex, agentContext ? "agent" : "client"));
                }
            }
            else
            {
                var configured = string.IsNullOrWhiteSpace(config.Security.CredentialName);
                if (!configured)
                {
                    try
                    {
                        var credential = DeviceCredentials.Inspect(config.Security.CredentialName!, DeviceCredentials.StorageLayout(config));
                        configured = credential.Ready && credential.Type == config.Security.AuthenticationMode;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
                checks.Add(new DoctorCheck("credential", configured,
                    configured ? "credential format, ownership and identity access passed" : "credential is missing, inaccessible, unsafe or has the wrong type"));
            }
            var publicKeys = config.Security.TrustedSigningKeys.Select(key => key.PublicKeyPath).ToList();
            if (publicKeys.Count == 0 && config.SchemaVersion < 3)
                publicKeys.AddRange(new[] { config.CatalogPublicKeyPath, config.ManifestPublicKeyPath }.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!));
            var keysAvailable = !config.RequireSignedManifests || publicKeys.Count > 0;
            foreach (var path in publicKeys)
            {
                try { using var key = System.Security.Cryptography.ECDsa.Create(); key.ImportFromPem(File.ReadAllText(path)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.Cryptography.CryptographicException) { keysAvailable = false; }
            }
            checks.Add(new DoctorCheck("signing-keys", keysAvailable,
                keysAvailable ? "trusted public keys are available" : "one or more trusted public keys are missing"));
            try
            {
                var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(config.StateRootDir))!);
                checks.Add(new DoctorCheck("disk-space", drive.AvailableFreeSpace > 512L * 1024 * 1024,
                    $"{drive.AvailableFreeSpace / (1024 * 1024)} MiB free"));
            }
            catch (Exception ex) { checks.Add(new DoctorCheck("disk-space", false, DiagnosticRedactor.Redact(ex.Message))); }
            if (online)
            {
                try
                {
                    using var http = SecureHttpClientFactory.Create(config);
                    var catalog = await CatalogResolver.DownloadCatalogAsync(config, http, cancellationToken: cancellationToken);
                    checks.Add(new DoctorCheck("catalog-online", true, "catalog authentication and signature validation passed"));
                    checks.Add(DoctorPresentation.ReleaseReadiness(config, catalog));
                    if(checks.Last().State=="passed")
                    {
                        var release=CatalogResolver.SelectRelease(catalog,config);
                        selected=new(config.ProjectId!,release.Environment,release.Channel,release.Platform,release.Version);
                    }
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested) { checks.Add(DoctorPresentation.Failure("catalog-online", ex, agentContext ? "agent" : "client")); }
            }
        }
        if (config?.IsManagedDeployment == false) checks.Add(new("agent", true, "로컬 모드에서는 업데이트 서비스가 필요하지 않습니다.") { State = "not-applicable", Code = "local-mode", Subject = "client" });
        if (!online) checks.Add(new("catalog-online", false, "온라인 연결은 검사하지 않았습니다.") { State = "deferred", Code = "online-not-checked", Subject = agentContext ? "agent" : "client", ActionOwner = "user", NextAction = "온라인 점검을 실행해 주세요." });
        checks = checks.Select(check => DoctorPresentation.Normalize(check, agentContext ? "agent" : "client")).ToList();
        var result = DoctorPresentation.Complete(new DoctorReport(
            DateTimeOffset.UtcNow.ToString("O"),
            checks.All(check => check.State != "failed"),
            LauncherAssemblyVersion.Read(typeof(LauncherDoctor).Assembly),
            Environment.OSVersion.ToString(),
            checks) { Target = config is null ? null : DoctorTarget.From(config),SelectedRelease=selected });
        return (result, PortableOrigin(config));
    }

    private static string? PortableOrigin(LauncherConfig? config)
    {
        if (config is null || config.IsManagedDeployment) return null;
        var url = !string.IsNullOrWhiteSpace(config.DistributionServerUrl) ? config.DistributionServerUrl :
            !string.IsNullOrWhiteSpace(config.CatalogUrl) ? config.CatalogUrl : config.ManifestUrl;
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? uri.GetComponents(UriComponents.SchemeAndServer | UriComponents.StrongPort, UriFormat.UriEscaped)
            : null;
    }
}

public static class DiagnosticsExporter
{
    public static async Task<string> ExportAsync(
        string configPath,
        string outputPath,
        CancellationToken cancellationToken = default,
        bool agentContext = false,
        bool createDirectory = true)
    {
        var display=await JsonFiles.ReadAsync<LauncherConfig>(configPath,cancellationToken);
        var config=display.IsManagedDeployment&&!agentContext?ManagedClientContext.Create(display):await LauncherPaths.LoadResolvedAsync(configPath,cancellationToken,readOnly:true);
        var doctor = await LauncherDoctor.RunAsync(configPath, online: false, cancellationToken, agentContext);
        var fullOutput = Path.GetFullPath(outputPath);
        await JsonFiles.PublishAsync(fullOutput, async (stream, token) =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            AddText(archive, "doctor.json", DiagnosticRedactor.Redact(JsonSerializer.Serialize(doctor, JsonFiles.Options)));
            AddText(archive, "config.sanitized.json", DiagnosticRedactor.Redact(config.IsManagedClientContext
                ? JsonSerializer.Serialize(config, JsonFiles.Options) : await File.ReadAllTextAsync(Path.GetFullPath(configPath), token)));
            // Client-side managed bundles include only display config and Agent diagnostics.
            if (config.IsManagedDeployment && !agentContext) return;
            AddFileIfPresent(archive, config.InstallStatePath, "state/install-state.json");
            AddFileIfPresent(archive, config.InstalledManifestPath, "state/installed-manifest.json");
            if (!Directory.Exists(config.LogDir)) return;
            foreach (var log in Directory.EnumerateFiles(config.LogDir, "launcher-*.*").OrderByDescending(File.GetLastWriteTimeUtc).Take(8))
            {
                AddText(archive, "logs/" + Path.GetFileName(log), DiagnosticRedactor.Redact(await File.ReadAllTextAsync(log, token)));
            }
        }, overwrite: false, cancellationToken, createDirectory);
        return fullOutput;
    }

    private static void AddFileIfPresent(ZipArchive archive, string source, string entryName)
    {
        if (!File.Exists(source)) return;
        AddText(archive, entryName, DiagnosticRedactor.Redact(File.ReadAllText(source)));
    }

    private static void AddText(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.SmallestSize);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}

public static class CrashReporter
{
    private static string? _logRoot;
    private static int _reporting;

    public static void Install(string logRoot)
    {
        _logRoot = Path.GetFullPath(logRoot);
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Report(args.ExceptionObject as Exception ?? new Exception("Unknown unhandled exception"), "unhandled-domain");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Report(args.Exception, "unobserved-task");
            args.SetObserved();
        };
    }

    public static string? Report(Exception exception, string source) => Report(exception, source, logRoot: null);

    public static string? Report(Exception exception, string source, string? logRoot)
    {
        if (Interlocked.Exchange(ref _reporting, 1) != 0) return null;
        try
        {
            var cause = exception.GetBaseException();
            var root = logRoot ?? _logRoot ?? LauncherSlotPaths.Default(Path.Combine(AppContext.BaseDirectory, "logs"));
            LauncherSlotPaths.CheckWrite(root);
            if (OperatingSystem.IsLinux()) LinuxFileAccess.CreatePrivateDirectory(root);
            else Directory.CreateDirectory(root);
            var path = Path.Combine(root, $"crash-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Environment.ProcessId}.json");
            var payload = new
            {
                timestampUtc = DateTimeOffset.UtcNow.ToString("O"),
                source,
                processId = Environment.ProcessId,
                launcherVersion = LauncherAssemblyVersion.Read(typeof(CrashReporter).Assembly),
                operatingSystem = Environment.OSVersion.ToString(),
                errorType = exception.GetType().FullName,
                baseHResult = cause.HResult,
                nativeError = (cause as System.ComponentModel.Win32Exception)?.NativeErrorCode,
                message = cause is InstallPathLengthException length
                    ? DiagnosticRedactor.RedactLocalPath(length.Cause)
                    : DiagnosticRedactor.Redact(exception.Message),
                exception = DiagnosticRedactor.Redact(exception.ToString()),
                stackTrace = DiagnosticRedactor.Redact(exception.StackTrace)
            };
            var json = JsonSerializer.Serialize(payload, JsonFiles.Options);
            if (OperatingSystem.IsLinux())
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                };
                using var stream = new FileStream(path, options);
                using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8);
                writer.Write(json);
            }
            else File.WriteAllText(path, json);
            return path;
        }
        catch { return null; }
        finally { Volatile.Write(ref _reporting, 0); }
    }
}
