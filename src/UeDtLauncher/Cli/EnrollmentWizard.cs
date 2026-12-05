using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace UeDtLauncher;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record EnrollmentProfile(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string ServerUrl,
    [property: JsonRequired] string ProjectId,
    [property: JsonRequired] string Environment,
    [property: JsonRequired] string Channel,
    [property: JsonRequired] string Role,
    [property: JsonRequired] string SigningKeyId,
    [property: JsonRequired] string PublicKeyPem,
    [property: JsonRequired] string PublicKeySha256)
{
    internal string Validate()
    {
        if (SchemaVersion != 1 || Role is not ("general" or "developer") ||
            Role == "general" && (Environment != "prod" || Channel != "stable") ||
            !Uri.TryCreate(ServerUrl, UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https") ||
            origin.AbsolutePath != "/" || origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0 ||
            ProjectId is null || SigningKeyId is null || PublicKeyPem is null)
            throw new InvalidDataException("Invalid company enrollment profile.");
        KnownValues.ValidateReleaseTuple(LauncherBuildInfo.Platform, Environment, Channel);
        ReleaseSidecar.Segment(ProjectId);
        DeviceCredentials.ValidateIdentifier(SigningKeyId);
        var pem = PublicKeyPem.Trim();
        if (!PemEncoding.TryFind(pem, out var fields) || fields.Location.GetOffsetAndLength(pem.Length) != (0, pem.Length) ||
            !pem.AsSpan()[fields.Label].SequenceEqual("PUBLIC KEY"))
            throw new InvalidDataException("The profile must contain exactly one public key PEM.");
        using var key = ECDsa.Create();
        key.ImportFromPem(pem);
        if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7" ||
            !string.Equals(EnrollmentWizard.Digest(key.ExportSubjectPublicKeyInfo()), PublicKeySha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The profile signing key or fingerprint is invalid.");
        return RequestSignatures.Origin(origin);
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record EnrollmentSession(
    [property: JsonRequired] int SchemaVersion,
    [property: JsonRequired] string Platform,
    [property: JsonRequired] EnrollmentProfile Profile,
    [property: JsonRequired] DeviceEnrollmentBundle Bundle)
{
    public Guid? PendingId { get; init; }
    public bool Confirmed { get; init; }
}

internal sealed record EnrollmentPreparation(string RequestPath, string SessionPath, bool HasObservation, string RequestSha256);
internal sealed record EnrollmentShortcuts(string? Notice, bool ProfileConflict = false);
internal sealed record EnrollmentCompletion(bool Confirmed, string ReportPath, DoctorReport Doctor, EnrollmentShortcuts? Shortcuts)
{
    internal string? ShortcutNotice => Shortcuts?.Notice;
}

internal static class EnrollmentWizard
{
    internal const string ProfileFileName = "company-enrollment.json";
    internal const string SessionFileName = "enrollment-session.json";
    internal const string NameGuidance = "이미 등록된 이름·폐기된 이름은 다시 쓸 수 없습니다. 예를 들어 company-pc01이 있으면 company-pc01b를 쓰세요.";
    internal const string ResetConfirmation = "관리자가 아직 승인하지 않은 요청만 초기화하세요. 이전 요청을 지우고 새 이름을 쓰려면 y를 입력하세요.";
    private const int MaxInputBytes = 32 * 1024;

    internal static bool IsRegistrationProfileMissing(string launcherDirectory, string configPath) =>
        OperatingSystem.IsWindows() &&
        Path.GetFileName(configPath).Equals("launcher.config.json", StringComparison.OrdinalIgnoreCase) &&
        IsMissingFile(Path.Combine(launcherDirectory, ProfileFileName));

    internal static bool IsMissingFile(string path)
    {
        try { _ = File.GetAttributes(path); return false; }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static DoctorReport ExplainMissingProfile(DoctorReport report, string launcherDirectory, string configPath)
    {
        if (!report.Checks.Any(check => check.Name == "config" && !check.Success) ||
            !IsMissingFile(configPath) || !IsRegistrationProfileMissing(launcherDirectory, configPath)) return report;
        const string code = "enrollment-profile-missing";
        var guidance = LauncherGuidance.For(code);
        return report with { Checks = report.Checks.Select(check => check.Name == "config"
            ? check with { Code = code, Message = guidance.Message, NextAction = guidance.NextAction, ActionOwner = "admin" }
            : check).ToArray() };
    }

    [SupportedOSPlatform("windows")]
    internal static string WindowsUserConfiguration(string launcherDirectory)
    {
        var scope = Path.TrimEndingDirectorySeparator(Path.GetFullPath(launcherDirectory)).ToUpperInvariant();
        var digest = Digest(Encoding.UTF8.GetBytes(scope + "\n" + LauncherBuildInfo.Profile));
        return Path.Combine(WindowsPortableStorage.LocalDataRoot(), "profiles", digest, "launcher.config.json");
    }

    [SupportedOSPlatform("windows")]
    internal static bool IsWindowsUserConfiguration(string path, string launcherDirectory)
    {
        try { return SafePath.FileSystemComparer.Equals(path, WindowsUserConfiguration(launcherDirectory)); }
        catch (UnauthorizedAccessException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    private static void CheckWindowsTemporaryStorage()
    {
        try
        {
            using var probe = new FileStream(Path.Combine(Path.GetTempPath(), $"ue-dt-{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            probe.WriteByte(0);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new CliArgumentException("현재 사용자 계정의 TEMP 폴더에 쓸 수 없습니다. 관리자에게 이 계정의 임시 경로와 권한을 확인해 달라고 요청하세요."); }
    }

    internal static async Task<EnrollmentProfile> ReadProfileAsync(string path)
    {
        if (IsMissingFile(path))
        {
            var guidance = LauncherGuidance.For("enrollment-profile-missing");
            throw new CliArgumentException($"{guidance.Message} {guidance.NextAction}");
        }
        var profile = await ReadAsync<EnrollmentProfile>(path);
        _ = profile.Validate();
        LauncherBuildInfo.RequireEnrollmentRole(profile.Role);
        return profile;
    }

    internal static async Task<EnrollmentPreparation> PrepareAsync(string profilePath, string name, string directory, EnrollmentProfile? displayedProfile = null)
    {
        var profile = await ReadProfileAsync(profilePath);
        if (displayedProfile is not null && profile != displayedProfile) throw new InvalidDataException("The displayed enrollment profile changed.");
        var keyId = KeyId(name);
        if (OperatingSystem.IsWindows()) CheckWindowsTemporaryStorage();
        var layout = DeviceCredentials.StorageLayout("portable");
        if (CredentialStore.Exists(name, layout))
            throw new CliArgumentException("이 이름으로 저장된 Bearer 자격이 있습니다. 다른 PC 이름을 입력하세요.");
        var sessionPath = Path.Combine(Path.GetFullPath(directory), SessionFileName);
        var previousKey = IsMissingFile(sessionPath) ? FindExistingKey(name, keyId, layout) : null;
        using var sessionLock = LockSession(sessionPath);
        await FinishResetAsync(sessionPath);
        if (!File.Exists(sessionPath))
        {
            var pendingId = previousKey is null ? Guid.NewGuid() : (Guid?)null;
            var pendingName = pendingId is { } id ? PendingName(sessionPath, id) : null;
            var key = previousKey ?? DeviceCredentials.Generate(pendingName!, keyId, layout);
            try
            {
                var bundle = Program.CreateEnrollmentBundle(name, key.KeyId, key.PublicKeyPem);
                var observation = await ObserveAsync(profile.Validate(), bundle.ObservationDigest());
                await JsonFiles.WriteAsync(sessionPath, new EnrollmentSession(1, LauncherBuildInfo.Platform, profile,
                    bundle with { Observation = observation }) { PendingId = pendingId }, overwrite: false);
            }
            catch
            {
                if (pendingName is not null && IsMissingFile(sessionPath)) DeviceCredentials.Delete(pendingName, layout);
                throw;
            }
        }

        var session = await ReadSessionAsync(sessionPath);
        if (session.Profile != profile || session.Bundle.ClientId != name)
            throw new InvalidDataException("This folder contains a different enrollment. Choose a new folder.");
        var requestPath = RequestPath(sessionPath, session.Bundle);
        var requestBytes = JsonSerializer.SerializeToUtf8Bytes(session.Bundle, JsonFiles.Options);
        try { await PublishUnchangedAsync(requestPath, requestBytes); }
        catch (IOException) when (File.Exists(requestPath))
        {
            throw new CliArgumentException("출력 폴더의 기존 공개 요청을 확인하세요. 구형 요청이 있는 경우 해당 파일을 보관하고 새 폴더를 --output에 지정해 같은 PC 이름으로 다시 시작하세요.");
        }
        return new(requestPath, sessionPath, session.Bundle.Observation is not null, Digest(requestBytes));
    }

    private static DevicePublicKey? FindExistingKey(string name, string keyId, ManagedLauncherPathLayout? layout)
    {
        try { return Program.EnrollmentPublicKey(name, keyId, layout, create: false, allowLegacyName: true); }
        catch (IOException error) when (DeviceAuthenticationDiagnostics.IsMissing(error)) { return null; }
    }

    private static string PendingName(string sessionPath, Guid id)
    {
        var path = Path.GetFullPath(sessionPath);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "enroll-" + Digest(Encoding.UTF8.GetBytes(path + "\n" + id.ToString("N")))[..40];
    }

    private static string CredentialName(EnrollmentSession session, string sessionPath)
    {
        if (session.PendingId is not { } id) return session.Bundle.ClientId;
        var pending = PendingName(sessionPath, id);
        return session.Confirmed && IsMissingFile(DeviceCredentials.PathFor(pending, DeviceCredentials.StorageLayout("portable")))
            ? session.Bundle.ClientId : pending;
    }

    private static SingleInstanceLock LockSession(string sessionPath) => LockEnrollment(sessionPath + ".lock");

    private static SingleInstanceLock LockEnrollment(string lockPath)
    {
        CheckEnrollmentPath(lockPath);
        if (!SingleInstanceLock.TryAcquire(lockPath, out var lease))
            throw new CliArgumentException("등록 작업이 진행 중이거나 파일에 쓸 수 없습니다. 잠시 뒤 다시 시도하세요.");
        return lease!;
    }

    private static void CheckEnrollmentPath(string path)
    {
        var full = Path.GetFullPath(path);
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(full)!, full);
    }

    internal static string RequestPath(string sessionPath, DeviceEnrollmentBundle bundle)
    {
        var address = bundle.Observation?.Address;
        var label = address is not null && EnrollmentAddressLabel.IsIpv4(address) ? "@" + address : "";
        return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sessionPath))!, bundle.ClientId + label + ".enroll.json");
    }

    internal static async Task<EnrollmentSession> ReadSessionAsync(string path)
    {
        var session = await ReadSessionRecordAsync(path);
        RequireSessionKey(session, path);
        return session;
    }

    private static async Task<EnrollmentSession> ReadSessionRecordAsync(string path)
    {
        CheckEnrollmentPath(path);
        var session = await ReadAsync<EnrollmentSession>(path);
        if (session.SchemaVersion != 1 || session.Platform != LauncherBuildInfo.Platform || session.Profile is null || session.Bundle is null ||
            session.Bundle.ClientId is null ||
            (session.Bundle.KeyId != KeyId(session.Bundle.ClientId) && session.Bundle.KeyId != session.Bundle.ClientId) ||
            session.PendingId == Guid.Empty)
            throw new InvalidDataException("Invalid enrollment session.");
        _ = session.Profile.Validate();
        LauncherBuildInfo.RequireEnrollmentRole(session.Profile.Role);
        return session;
    }

    private static void RequireSessionKey(EnrollmentSession session, string sessionPath)
    {
        var pem = Program.EnrollmentPublicKey(CredentialName(session, sessionPath), session.Bundle.KeyId,
            DeviceCredentials.StorageLayout("portable"), create: false);
        if (session.Bundle.PublicKeyPem != pem.PublicKeyPem) throw new InvalidDataException("The session does not match the device key on this PC.");
    }

    internal static async Task ResetAsync(string profilePath, string sessionPath, string output, string displayedRequestSha256)
    {
        var profile = await ReadProfileAsync(profilePath);
        using var sessionLock = LockSession(sessionPath);
        var resume = IsMissingFile(sessionPath) && !IsMissingFile(ResetPath(sessionPath));
        var session = await ReadSessionRecordAsync(resume ? ResetPath(sessionPath) : sessionPath);
        if (session.Profile != profile || RequestDigest(session) != displayedRequestSha256) throw ChangedRequest();
        var configurationPath = Path.GetFullPath(output);
        var (config, _) = BuildConfiguration(profile, session, configurationPath);
        using var outputLock = LockEnrollment(configurationPath + ".enrollment.lock");
        if (session.Confirmed || !IsMissingFile(configurationPath)) throw ConfirmedEnrollment();
        if (resume)
        {
            await FinishResetAsync(sessionPath);
            return;
        }
        RequireSessionKey(session, sessionPath);

        var owner = Digest(JsonSerializer.SerializeToUtf8Bytes(config, JsonFiles.Options));
        var reportPath = configurationPath + ".doctor.json";
        CheckEnrollmentPath(reportPath);
        var hasReport = !IsMissingFile(reportPath);
        if (hasReport)
        {
            var report = await ReadOwnedReportAsync(reportPath, owner) ?? throw ChangedRequest();
            using var document = JsonDocument.Parse(report);
            if (!document.RootElement.TryGetProperty("confirmed", out var confirmed) || confirmed.ValueKind != JsonValueKind.False)
                throw ConfirmedEnrollment();
            if (document.RootElement.GetProperty("requestSha256").GetString() != displayedRequestSha256) throw ChangedRequest();
        }

        var requestPath = RequestPath(sessionPath, session.Bundle);
        CheckEnrollmentPath(requestPath);
        var hasRequest = !IsMissingFile(requestPath);
        if (hasRequest)
            await RequireSameBytesAsync(requestPath, JsonSerializer.SerializeToUtf8Bytes(session.Bundle, JsonFiles.Options));
        if (hasReport) File.Delete(reportPath);
        if (hasRequest) File.Delete(requestPath);
        File.Move(sessionPath, ResetPath(sessionPath));
        await FinishResetAsync(sessionPath);
    }

    private static string ResetPath(string sessionPath) => sessionPath + ".reset";

    internal static async Task<string> ReadResetDigestAsync(string sessionPath) =>
        RequestDigest(await ReadSessionRecordAsync(IsMissingFile(sessionPath) ? ResetPath(sessionPath) : sessionPath));

    private static async Task FinishResetAsync(string sessionPath)
    {
        var resetPath = ResetPath(sessionPath);
        if (IsMissingFile(resetPath)) return;
        var session = await ReadSessionRecordAsync(resetPath);
        if (session.Confirmed || !IsMissingFile(sessionPath)) throw ConfirmedEnrollment();
        if (session.PendingId is not null)
        {
            var layout = DeviceCredentials.StorageLayout("portable");
            var path = DeviceCredentials.PathFor(CredentialName(session, sessionPath), layout);
            var recovery = path + ".abandoned";
            CheckEnrollmentPath(recovery);
            if (!IsMissingFile(path))
            {
                RequireSessionKey(session, sessionPath);
                // Approval happens outside the launcher. Keep only a private recovery copy
                // in case approval was already committed but the PC could not verify it.
                File.Move(path, recovery);
            }
            else if (IsMissingFile(recovery)) throw new IOException("The pending enrollment key could not be located.");
        }
        File.Delete(resetPath);
    }

    private static CliArgumentException ConfirmedEnrollment() =>
        new("등록된 설정 또는 승인 기록이 있습니다. 기존 등록과 키는 유지했습니다.");

    internal static async Task<EnrollmentCompletion> FinishAsync(string profilePath, string sessionPath, string output,
        EnrollmentProfile? displayedProfile = null, Func<string, EnrollmentShortcuts>? finishShortcuts = null,
        string? displayedRequestSha256 = null)
    {
        var profile = await ReadProfileAsync(profilePath);
        using var sessionLock = LockSession(sessionPath);
        var session = await ReadSessionAsync(sessionPath);
        if (profile != session.Profile || displayedProfile is not null && profile != displayedProfile)
            throw new CliArgumentException("등록을 시작할 때 사용한 사내 배포 프로필과 일치하지 않습니다. 승인된 원본 프로필을 확인하세요.");
        var requestSha256 = RequestDigest(session);
        if (displayedRequestSha256 is not null && requestSha256 != displayedRequestSha256)
            throw ChangedRequest();
        var configurationPath = Path.GetFullPath(output);
        var (config, trustPath) = BuildConfiguration(profile, session, configurationPath);
        var directory = Path.GetDirectoryName(configurationPath)!;
        var configBytes = JsonSerializer.SerializeToUtf8Bytes(config, JsonFiles.Options);
        var reportPath = configurationPath + ".doctor.json";
        var owner = Digest(configBytes);
        using var outputLock = LockEnrollment(configurationPath + ".enrollment.lock");
        if (File.Exists(configurationPath)) await RequireSameBytesAsync(configurationPath, configBytes);
        var priorReport = await ReadOwnedReportAsync(reportPath, owner);
        await PublishUnchangedAsync(trustPath, Encoding.UTF8.GetBytes(profile.PublicKeyPem.Trim() + "\n"));

        var candidate = Path.Combine(directory, ".enroll-" + Guid.NewGuid().ToString("N") + ".json");
        var credential = CredentialName(session, sessionPath);
        config.Security.CredentialName = credential;
        await JsonFiles.WriteAsync(candidate, config, overwrite: false);
        DoctorReport doctor;
        try { doctor = await LauncherDoctor.RunAsync(candidate, online: true); }
        finally { File.Delete(candidate); }
        var confirmed = doctor.Checks.Any(check => check.Name == "catalog-online" && check.Success);
        var sanitized = JsonSerializer.Deserialize<JsonElement>(DiagnosticRedactor.Redact(JsonSerializer.Serialize(doctor, JsonFiles.Options)));
        if (File.Exists(configurationPath)) await RequireSameBytesAsync(configurationPath, configBytes);
        var currentReport = await ReadOwnedReportAsync(reportPath, owner);
        if (priorReport is null ? currentReport is not null : currentReport is null || !priorReport.SequenceEqual(currentReport))
            throw new IOException("The existing enrollment diagnosis changed during verification.");
        var currentSession = await ReadSessionAsync(sessionPath);
        if (currentSession.Profile != profile || RequestDigest(currentSession) != requestSha256)
            throw ChangedRequest();
        if (confirmed && !currentSession.Confirmed)
            await JsonFiles.WriteAsync(sessionPath, currentSession with { Confirmed = true });
        var layout = DeviceCredentials.StorageLayout("portable");
        var publishKey = confirmed && credential != session.Bundle.ClientId;
        if (publishKey) DeviceCredentials.PublishEnrollmentKey(credential, session.Bundle.ClientId, layout);
        await JsonFiles.WriteAsync(reportPath, new { ConfigurationSha256 = owner, RequestSha256 = requestSha256,
            Confirmed = confirmed, Doctor = sanitized }, overwrite: priorReport is not null);
        EnrollmentShortcuts? shortcuts = null;
        if (confirmed)
        {
            await PublishUnchangedAsync(configurationPath, configBytes);
            if (publishKey)
            {
                try { DeviceCredentials.Delete(credential, layout); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
            if (OperatingSystem.IsWindows())
                shortcuts = finishShortcuts is null ? CompleteWindowsShortcuts(configurationPath) : finishShortcuts(configurationPath);
        }
        return new(confirmed, reportPath, doctor, shortcuts);
    }

    private static string RequestDigest(EnrollmentSession session) =>
        Digest(JsonSerializer.SerializeToUtf8Bytes(session.Bundle, JsonFiles.Options));

    private static CliArgumentException ChangedRequest() =>
        new("표시된 등록 요청이 바뀌었습니다. 창을 닫고 다시 열어 요청 파일과 승인 대상을 확인하세요.");

    internal static async Task<string?> PreviousFailedReportPathAsync(EnrollmentSession session, string output, string requestSha256)
    {
        var path = Path.GetFullPath(output);
        var reportPath = path + ".doctor.json";
        if (!File.Exists(reportPath)) return null;
        var (config, _) = BuildConfiguration(session.Profile, session, path);
        var owner = Digest(JsonSerializer.SerializeToUtf8Bytes(config, JsonFiles.Options));
        var bytes = await ReadOwnedReportAsync(reportPath, owner);
        if (bytes is null) return null;
        using var report = JsonDocument.Parse(bytes);
        return report.RootElement.TryGetProperty("confirmed", out var confirmed) && confirmed.ValueKind == JsonValueKind.False &&
            report.RootElement.TryGetProperty("requestSha256", out var request) && request.ValueKind == JsonValueKind.String &&
            request.GetString() == requestSha256
            ? reportPath : null;
    }

    private static (LauncherConfig Config, string TrustPath) BuildConfiguration(
        EnrollmentProfile profile, EnrollmentSession session, string configurationPath)
    {
        ReleaseSidecar.Relative(Path.GetFileName(configurationPath));
        if (!Path.GetExtension(configurationPath).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
            configurationPath.EndsWith(".enroll.json", StringComparison.OrdinalIgnoreCase) ||
            configurationPath.EndsWith(".doctor.json", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(configurationPath).Equals(SessionFileName, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(configurationPath).Equals(ProfileFileName, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a separate .json file for the launcher configuration.");
        var directory = Path.GetDirectoryName(configurationPath)!;
        var trustName = "release-public-" + profile.PublicKeySha256.ToLowerInvariant() + ".pem";
        var trustPath = Path.Combine(directory, trustName);
        var config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: profile.Validate(), ProjectId: profile.ProjectId,
            Profile: profile.Role, Platform: session.Platform, DeploymentMode: "portable", CredentialName: session.Bundle.ClientId,
            SigningKeyId: profile.SigningKeyId, PublicKeyPath: trustName));
        config.Environment = profile.Environment;
        config.Channel = profile.Channel;
        LauncherConfigValidator.Validate(config);
        return (config, trustPath);
    }

    private static async Task<byte[]?> ReadOwnedReportAsync(string path, string owner)
    {
        if (!File.Exists(path)) return null;
        var bytes = await ReadBytesAsync(path, MaxInputBytes);
        using var prior = JsonDocument.Parse(bytes);
        RequireUniqueProperties(prior.RootElement);
        if (prior.RootElement.ValueKind != JsonValueKind.Object ||
            !prior.RootElement.TryGetProperty("configurationSha256", out var hash) || hash.ValueKind != JsonValueKind.String ||
            hash.GetString() != owner) throw new IOException("The existing diagnosis belongs to another configuration.");
        return bytes;
    }

    internal static EnrollmentShortcuts CompleteWindowsShortcuts(string configurationPath,
        Func<string, LauncherShortcutsResult>? create = null, string? diagnosticRoot = null, bool switchProfile = false)
    {
        LauncherShortcutsResult result;
        try { result = create?.Invoke(configurationPath) ?? Program.CreateEditionShortcuts(configurationPath, switchProfile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
        {
            result = new([], [new("launcher", "storage-failed")]);
        }

        if (result.Failures.Count == 0) return new(null);
        using var notice = new StringWriter();
        notice.WriteLine("등록을 완료했습니다. 만들지 못한 바로가기가 있습니다.");
        Program.WriteShortcutFailures(result.Failures, notice, diagnosticRoot ?? Program.ShortcutDiagnosticRoot());
        notice.WriteLine("문제를 해결한 뒤 shortcuts create --config <런처 설정 파일>로 다시 만들 수 있습니다.");
        return new(notice.ToString().TrimEnd(), result.Failures.Any(failure => failure.Code == "shortcut-profile-conflict"));
    }

    private static string KeyId(string name)
    {
        DeviceCredentials.ValidateIdentifier(name);
        ReleaseSidecar.Relative(name);
        if (name.Length > 60 || name.EndsWith('.')) throw new ArgumentException("Choose a PC name of at most 60 characters ending without a dot.");
        return name + "-key";
    }

    private static async Task<EnrollmentObservation?> ObserveAsync(string origin, string digest)
    {
        using var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(8) };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            using var response = await http.GetAsync(origin + "/api/v1/auth/challenge?enrollmentDigest=" + digest,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[2048];
            var read = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (read == bytes.Length) return null;
            var value = JsonSerializer.Deserialize<EnrollmentObservation>(bytes.AsSpan(0, read), JsonFiles.Options);
            return value is not null && value.Proof is { Length: 64 } && IPAddress.TryParse(value.Address, out var address) &&
                address.ToString() == value.Address && !IPAddress.IsLoopback(address) ? value : null;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException) { return null; }
    }

    private static async Task<T> ReadAsync<T>(string path)
    {
        using var json = JsonDocument.Parse(await ReadBytesAsync(path, MaxInputBytes));
        RequireUniqueProperties(json.RootElement);
        return json.Deserialize<T>(JsonFiles.Options) ?? throw new InvalidDataException("Missing enrollment data.");
    }

    private static void RequireUniqueProperties(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new InvalidDataException("Duplicate enrollment field.");
            RequireUniqueProperties(property.Value);
        }
    }

    private static async Task<byte[]> ReadBytesAsync(string path, int maxBytes)
    {
        var file = new FileInfo(path);
        if (file.LinkTarget is not null || (file.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException("Enrollment input must be a regular file.");
        await using var stream = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
        var buffer = new byte[maxBytes + 1];
        var count = await stream.ReadAtLeastAsync(buffer, buffer.Length, false);
        if (count > maxBytes) throw new InvalidDataException("Enrollment file exceeds the size limit.");
        return buffer[..count];
    }

    private static async Task PublishUnchangedAsync(string path, byte[] bytes)
    {
        if (!File.Exists(path))
        {
            try { await JsonFiles.WriteBytesAsync(path, bytes, overwrite: false); return; }
            catch (IOException) when (File.Exists(path)) { }
        }
        await RequireSameBytesAsync(path, bytes);
    }

    private static async Task RequireSameBytesAsync(string path, byte[] expected)
    {
        if (!(await ReadBytesAsync(path, MaxInputBytes)).SequenceEqual(expected))
            throw new IOException("An existing file belongs to a different enrollment. Choose a new path.");
    }

    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
}
