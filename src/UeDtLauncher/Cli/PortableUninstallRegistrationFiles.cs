using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UeDtLauncher;

internal sealed partial class PortableUninstall
{
    private string? pcName;
    private bool credentialDataHomeMismatch;
    private const string CredentialDataHomeNotice =
        "등록할 때와 인증키 저장 위치가 다릅니다. 두 위치의 키를 보존합니다. 등록할 때의 XDG_DATA_HOME 환경에서 제거를 다시 실행하세요.";

    private bool ReadRegistrationFiles(UninstallFile? binary)
    {
        var profile = Path.Combine(root, "company-enrollment.json");
        string? requests = null;
        if (OperatingSystem.IsLinux())
        {
            var receipt = Path.Combine(root, ".linux-enrollment.json");
            var sha = Path.Combine(root, ".linux-enrollment-launcher.sha256");
            if (PortableUninstallFiles.Attributes(receipt) is null)
            {
                if (binary is not null || !HasRecoveryReceipt()) return false;
                lockPaths.Add(Path.Combine(root, ".linux-enrollment.lock"));
                lockPaths.Add(Path.Combine(root, ".portable-install.lock"));
                removableLocks.UnionWith(lockPaths);
                return true;
            }
            using var state = UninstallRegistrations.Open(receipt);
            using var document = JsonDocument.Parse(state);
            var body = document.RootElement;
            if (body.GetProperty("schema").GetInt32() != 1 || !Paths.Equals(body.GetProperty("config").GetString(), configuration))
                return false;
            if (body.TryGetProperty("pendingReset", out var resetRecord) && resetRecord.ValueKind != JsonValueKind.Null)
                Block(receipt, "등록 초기화가 끝나지 않았습니다. 등록 작업을 마친 뒤 다시 실행하세요.");
            if (PortableUninstallFiles.Attributes(Path.Combine(root, ".portable-install-work.json")).HasValue)
                Block(root, "끝나지 않은 런처 설치 작업 기록이 있습니다.");
            if (binary is not null)
            {
                using var hashFile = UninstallRegistrations.Open(sha);
                using var reader = new StreamReader(hashFile);
                if (!binary.Sha256.Equals(reader.ReadToEnd().Trim(), StringComparison.OrdinalIgnoreCase)) return false;
            }
            pcName = body.GetProperty("pcName").GetString();
            if (config.Security.CredentialName is { } name && !Paths.Equals(pcName, name)) return false;
            if (body.TryGetProperty("dataHome", out var dataHome) &&
                (dataHome.ValueKind != JsonValueKind.String || !Paths.Equals(dataHome.GetString(), LinuxUserData.DataHome())))
            {
                credentialDataHomeMismatch = true;
                Block(receipt, CredentialDataHomeNotice);
            }
            requests = body.GetProperty("requests").GetString();
            var digest = Convert.ToHexString(SHA256.HashData(body.GetProperty("profile").GetBytesFromBase64()));
            FileEntry(profile, "설치 폴더에 보관한 등록 프로필 사본", digest: digest);
            FileEntry(sha, "기본 런처 해시 기록", order: 95);
            FileEntry(receipt, "Linux 설치·등록 기록", order: 95);
            lockPaths.Add(Path.Combine(root, ".linux-enrollment.lock"));
            lockPaths.Add(Path.Combine(root, ".portable-install.lock"));
            removableLocks.UnionWith(lockPaths);
        }
        else if (OperatingSystem.IsWindows())
        {
            var approval = Path.Combine(root, "launcher-base-approval.json");
            var pending = WindowsFirstLaunch.PendingPath(configuration);
            var completed = configuration + ".first-launch-complete.json";
            if (!Paths.Equals(configuration, (windowsAccount ?? WindowsUninstallAccount.Current()).ConfigurationFor(root))) return false;
            ReadWindowsApproval(approval);
            var otherEdition = Path.Combine(root, config.ClientProfile == "developer" ? "UeDtLauncher.exe" : "UeDtLauncher.Developer.exe");
            var sharesPreparation = PortableUninstallFiles.Attributes(otherEdition).HasValue || registrations.ReferencesExecutable(executable);
            ReadWindowsSupportFile(WindowsPortableSupportFiles.Preparation, shared: sharesPreparation);
            ReadWindowsSupportFile(WindowsPortableSupportFiles.Uninstall, shared: sharesPreparation);
            if (config.ClientProfile == "general") ReadWindowsSupportFile(WindowsPortableSupportFiles.Update, shared: false);
            requests = configuration + ".enrollment";
            FileEntry(pending, "처음 설정 대기 기록", order: 95);
            FileEntry(completed, "처음 설정 완료 기록", order: 95);
        }
        else return false;
        lockPaths.Add(configuration + ".enrollment.lock");
        removableLocks.Add(configuration + ".enrollment.lock");
        if (requests is not null && Path.IsPathFullyQualified(requests))
        {
            var session = Path.Combine(requests, EnrollmentWizard.SessionFileName);
            lockPaths.Add(session + ".lock");
            removableLocks.Add(session + ".lock");
            var reset = session + ".verified-reset";
            var activeSession = PortableUninstallFiles.Attributes(session).HasValue ? session : reset;
            if (PortableUninstallFiles.Attributes(activeSession).HasValue)
            {
                using var input = UninstallRegistrations.Open(activeSession);
                var record = JsonSerializer.Deserialize<EnrollmentSession>(input, JsonFiles.Options) ?? throw new InvalidDataException();
                if (record.Bundle.ClientId == (pcName ?? config.Security.CredentialName) && record.Profile.Role == config.ClientProfile)
                {
                    FileEntry(session, "선택한 등록 세션", order: 50, cleanupRoot: requests);
                    FileEntry(reset, "선택한 등록 초기화 잔여", cleanupRoot: requests);
                    if (registrations.OtherCount == 0 && registrations.Unknown.Count == 0)
                    {
                        var trust = Path.Combine(Path.GetDirectoryName(configuration)!,
                            "release-public-" + record.Profile.PublicKeySha256.ToLowerInvariant() + ".pem");
                        var trustHash = Convert.ToHexString(SHA256.HashData(
                            System.Text.Encoding.UTF8.GetBytes(record.Profile.PublicKeyPem.Trim() + "\n")));
                        FileEntry(trust, "이 등록의 서명 공개키 사본", order: 95, digest: trustHash);
                        if (!credentialDataHomeMismatch && record.PendingId is { } pending)
                        {
                            var name = EnrollmentWizard.PendingName(session, pending);
                            var keyPath = DeviceCredentials.PathFor(name, windowsAccount?.CredentialLayout ?? DeviceCredentials.StorageLayout("portable"));
                            AddPendingKey(keyPath, record);
                            AddPendingKey(keyPath + ".abandoned", record);
                        }
                    }
                    var expectedRequest = EnrollmentWizard.RequestPath(session, record.Bundle);
                    var expectedRequestDigest = Convert.ToHexString(SHA256.HashData(
                        JsonSerializer.SerializeToUtf8Bytes(record.Bundle, JsonFiles.Options)));
                    Enumerate(requests, 0, path =>
                    {
                        if (Paths.Equals(Path.GetFullPath(path), expectedRequest))
                            FileEntry(path, "선택한 등록의 공개 요청 사본", digest: expectedRequestDigest, cleanupRoot: requests);
                        else if (!entries.ContainsKey(path)) Keep(path, Unverified, needsLauncherFileReview: true);
                    }, launcherFiles: true);
                    if (OperatingSystem.IsWindows() && PortableUninstallFiles.Attributes(profile).HasValue)
                    {
                        using var profileInput = UninstallRegistrations.Open(profile);
                        if (JsonSerializer.Deserialize<EnrollmentProfile>(profileInput, JsonFiles.Options) == record.Profile)
                            FileEntry(profile, "설치 폴더에 보관한 등록 프로필 사본");
                    }
                }
                else Keep(session, "다른 등록의 세션입니다.");
            }
        }
        cleanupDirectories[root] = true;
        return true;
    }

    private void ReadWindowsApproval(string approval)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(approval) is null) return;
            using var input = UninstallRegistrations.Open(approval);
            using var document = JsonDocument.Parse(input);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("executable", out var target) && target.ValueKind == JsonValueKind.String &&
                Paths.Equals(target.GetString(), executable))
                FileEntry(approval, "선택한 실행 파일의 승인 기록", order: 95);
            else Keep(approval, "다른 설치 또는 소유를 확인할 수 없는 승인 기록", needsLauncherFileReview: true);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { Keep(approval, Unverified, needsLauncherFileReview: true); }
    }

    private void ReadWindowsSupportFile(string name, bool shared)
    {
        var path = Path.Combine(root, name);
        try
        {
            if (PortableUninstallFiles.Attributes(path) is null) return;
            if (shared)
            {
                Keep(path, "다른 에디션 또는 등록과 함께 쓰는 준비 도구");
                return;
            }
            var file = LogFileCleanup.ReadUninstallFile(path);
            if (WindowsPortableSupportFiles.Matches(name, file.Sha256))
                entries[path] = Entry(file, "portable ZIP과 일치하는 런처 보조 파일", 0);
            else Keep(path, "배포 ZIP과 내용이 다른 보조 파일", file.Bytes, needsLauncherFileReview: true);
        }
        catch (Exception error) when (IsSharingFailure(error))
        { entries[path] = new(path, "다른 작업에서 사용 중인 런처 보조 파일입니다.", null, true); }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { Keep(path, Unverified, needsLauncherFileReview: true); }
    }

    private void AddPendingKey(string path, EnrollmentSession enrollment)
    {
        try
        {
            if (PortableUninstallFiles.Attributes(path) is null) return;
            var plain = ProtectedCredentialFile.Read(path, managed: false);
            try
            {
                var saved = JsonSerializer.Deserialize<DevicePrivateKey>(plain, JsonFiles.Options);
                if (saved?.KeyId == enrollment.Bundle.KeyId && saved.SchemaVersion == 1)
                {
                    using var privateKey = ECDsa.Create();
                    privateKey.ImportFromPem(saved.PrivateKeyPem);
                    using var publicKey = ECDsa.Create();
                    publicKey.ImportFromPem(enrollment.Bundle.PublicKeyPem);
                    if (privateKey.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey.ExportSubjectPublicKeyInfo()))
                    {
                        FileEntry(path, "선택한 등록의 대기 또는 초기화 키", order: 80);
                        return;
                    }
                }
                Keep(path, "등록 세션과 연결되지 않은 키");
            }
            finally { CryptographicOperations.ZeroMemory(plain); }
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException)
        { Keep(path, Unverified, needsLauncherFileReview: true); }
    }

    private void ReadUpdateFiles()
    {
        var stateRoot = Path.Combine(root, "launcher-update-state");
        if (PortableUninstallFiles.Attributes(stateRoot) is null) return;
        var update = new PortableLauncherUpdate(root, LauncherBuildInfo.Platform, config.ClientProfile);
        foreach (var name in new[] { config.ClientProfile + ".lock", config.ClientProfile + ".session.lock", "storage.lock" })
            lockPaths.Add(Path.Combine(stateRoot, name));
        foreach (var name in new[] { config.ClientProfile + ".lock", config.ClientProfile + ".session.lock" })
            removableLocks.Add(Path.Combine(stateRoot, name));
        var otherProfile = config.ClientProfile == "developer" ? "general" : "developer";
        var otherState = Path.Combine(stateRoot, otherProfile + ".json");
        var shared = PortableUninstallFiles.Attributes(otherState).HasValue ||
            (OperatingSystem.IsWindows()
                ? registrations.SharesWindowsLauncherStorage(executable, windowsAccount ?? WindowsUninstallAccount.Current())
                : registrations.Unknown.Count != 0 || registrations.OtherCount != 0);
        Func<string, long, string>? legacyReader = null;
        if (OperatingSystem.IsLinux() && planLegacyModes && !shared)
        {
            legacyUpdate = new(root);
            legacyUpdate.AllowDirectory(stateRoot);
            legacyReader = legacyUpdate.ReadDocument;
        }
        var state = update.ReadState(legacyReader);
        if (state.Trial is not null || state.Pending is not null)
            Block(stateRoot, "자체 업데이트가 끝나지 않았습니다. 정상 시작과 업데이트를 완료한 뒤 다시 시도하세요.");
        var slots = new[] { state.Active, state.Previous }.OfType<LauncherUpdateSlot>()
            .Concat(state.Failures?.Select(failure => failure.Slot) ?? []).Distinct();
        var resolved = slots.Any() ? Program.LoadClientConfigAsync(configuration, readOnly: true).GetAwaiter().GetResult() : null;
        foreach (var slot in slots)
        {
            var slotExecutable = legacyReader is null ? update.Executable(slot) : update.UninstallSlotExecutable(slot);
            var slotRoot = Path.GetDirectoryName(slotExecutable)!;
            if (PortableUninstallFiles.Attributes(slotRoot) is null) continue;
            if (shared)
            {
                Keep(slotRoot, "다른 등록 또는 에디션이 사용하는지 확인할 수 없는 런처 슬롯");
                continue;
            }
            try
            {
                if (OperatingSystem.IsLinux() && legacyUpdate is not null)
                {
                    legacyUpdate.AllowDirectory(Path.GetDirectoryName(slotRoot)!);
                    legacyUpdate.AllowDirectory(slotRoot);
                }
                var inventory = update.ReadUninstallSlotManifestAsync(resolved!, slot, CancellationToken.None, legacyReader).GetAwaiter().GetResult();
                foreach (var file in inventory.Manifest.Files)
                {
                    var path = SafePath.ResolveInside(slotRoot, file.Path);
                    FileEntry(path, "서명된 런처 업데이트 슬롯 파일", order:
                        Paths.Equals(path, slotExecutable) ? 85 : 45, digest: file.Sha256,
                        cleanupRoot: slotRoot, verifiedSlot: true, legacyUpdateFile: true);
                }
                FileEntry(Path.Combine(slotRoot, "manifest.json"), "런처 업데이트 슬롯의 서명된 목록",
                    order: 88, digest: slot.ManifestHash, cleanupRoot: slotRoot, verifiedSlot: true, legacyUpdateFile: true);
                FileEntry(Path.Combine(slotRoot, "manifest.sig"), "런처 업데이트 슬롯의 서명",
                    order: 88, digest: inventory.SignatureSha256, cleanupRoot: slotRoot, verifiedSlot: true, legacyUpdateFile: true);
                Enumerate(slotRoot, 0, path => Keep(path, Unverified, needsLauncherFileReview: true), launcherFiles: true);
                cleanupDirectories[Path.Combine(root, PortableLauncherUpdate.VersionsDirectory)] = true;
            }
            catch (LauncherUninstallSlotReadException error)
            { Block(error.Path, "런처 슬롯 파일을 읽을 수 없습니다. 파일을 사용하는 프로그램을 닫고 다시 실행하세요."); }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error) || error is CryptographicException)
            { Keep(slotRoot, Unverified, needsLauncherFileReview: true); }
        }
        var profileState = Path.Combine(stateRoot, config.ClientProfile + ".json");
        if (shared)
        {
            Keep(profileState, "다른 등록과 함께 쓰는 런처 업데이트 상태");
            return;
        }
        cleanupDirectories[stateRoot] = true;
        foreach (var attempt in new[] { state.AcceptedAttempt, state.PreviousAcceptedAttempt }.OfType<string>().Distinct())
            foreach (var suffix in new[] { ".health", ".confirmed", ".window" })
                FileEntry(Path.Combine(stateRoot, attempt + suffix), "선택한 에디션의 런처 전환 기록",
                    order: 88, cleanupRoot: stateRoot, legacyUpdateFile: true);
        var freshness = Path.Combine(stateRoot, config.ClientProfile);
        if (OperatingSystem.IsLinux()) legacyUpdate?.AllowDirectory(freshness);
        if (Directory.Exists(freshness)) cleanupDirectories[freshness] = true;
        FileEntry(Path.Combine(freshness, "catalog-trust.json"), "런처 업데이트 카탈로그 상태", order: 88, cleanupRoot: freshness,
            legacyUpdateFile: true);
        var freshnessLock = Path.Combine(freshness, "catalog-trust.lock");
        lockPaths.Add(freshnessLock);
        removableLocks.UnionWith([freshnessLock, Path.Combine(stateRoot, "storage.lock")]);
        FileEntry(profileState, "선택한 에디션의 런처 업데이트 상태", order: 88, cleanupRoot: stateRoot, legacyUpdateFile: true);
        ReadLauncherTransfer(update.ExecutableName);
    }

    private void ReadLauncherTransfer(string executableName)
    {
        var prefix = Path.Combine(root, "staging", "launcher");
        var cache = Path.Combine(prefix, "transfer-" + config.TargetPlatform + "-" + config.ClientProfile);
        var payload = new[] { "launcher-build.json",
            OperatingSystem.IsWindows() ? "UeDtLauncher.exe" : "UeDtLauncher",
            OperatingSystem.IsWindows() ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.Developer" };
        if (!payload.Contains(executableName, StringComparer.Ordinal)) return;
        var names = payload.Concat(payload.Select(file => file + ".validator")).Append("manifest.json").Append("manifest.sig")
            .ToHashSet(Paths);
        if (OperatingSystem.IsLinux() && legacyUpdate is not null && Directory.Exists(cache))
        {
            legacyUpdate.AllowDirectory(Path.GetDirectoryName(prefix)!);
            legacyUpdate.AllowDirectory(prefix);
            legacyUpdate.AllowDirectory(cache);
        }
        Enumerate(cache, 0, path =>
        {
            if (!IsSha256(Path.GetFileName(path))) { Keep(path, Unverified, needsLauncherFileReview: true); return; }
            if (OperatingSystem.IsLinux()) legacyUpdate?.AllowDirectory(path);
            Enumerate(path, 0, file =>
            {
                if (names.Contains(Path.GetFileName(file))) FileEntry(file, "선택한 에디션의 전용 업데이트 전송 캐시", cleanupRoot: prefix,
                    legacyUpdateFile: true);
                else Keep(file, Unverified, needsLauncherFileReview: true);
            }, launcherFiles: true);
            cleanupDirectories[path] = true;
        }, launcherFiles: true);
        if (Directory.Exists(cache)) cleanupDirectories[cache] = true;
        if (Directory.Exists(prefix))
        {
            cleanupDirectories[prefix] = true;
            cleanupDirectories[Path.GetDirectoryName(prefix)!] = true;
        }
    }

    private void ReadLogs()
    {
        var logRoot = Resolve(config.LogDir);
        var crashRoot = LauncherUpdateStartup.CrashLogDirectory(root);
        var diagnosis = configuration + ".doctor.json";
        if (PortableUninstallFiles.Attributes(diagnosis).HasValue)
        {
            try
            {
                using var input = UninstallRegistrations.Open(diagnosis);
                using var document = JsonDocument.Parse(input);
                var owned = document.RootElement.TryGetProperty("configurationSha256", out var digest) &&
                    string.Equals(digest.GetString(), LogFileCleanup.ReadUninstallFile(configuration).Sha256, StringComparison.OrdinalIgnoreCase);
                var identity = new UninstallLogIdentity(configuration, pcName ?? config.Security.CredentialName ?? Environment.MachineName);
                var snapshot = LogFileCleanup.ReadUninstallFile(diagnosis, currentOwnerOnly: true);
                identity.Read(document.RootElement.GetRawText());
                owned = !identity.OtherRegistration && (owned || identity.MatchesRegistration);
                AddLog(diagnosis, support: true, attributable: owned, requireRegistration: true);
                if (owned && entries.TryGetValue(diagnosis, out var entry) && !entry.Remove &&
                    snapshot == LogFileCleanup.ReadUninstallFile(diagnosis, currentOwnerOnly: true))
                    entries[diagnosis] = entry with { File = snapshot };
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { Keep(diagnosis, Unverified); }
        }
        foreach (var updateDiagnostic in LauncherUpdateDiagnostics.TryExistingLogPaths(root, configuration))
        {
            if (!PortableUninstallFiles.Attributes(updateDiagnostic).HasValue) continue;
            if (!options.RemoveSupportLogs)
                Keep(updateDiagnostic, "확인·지원 로그를 기본으로 남깁니다.");
            else
                FileEntry(updateDiagnostic, "런처 업데이트 진단 기록", currentOwnerOnly: true, launcherFiles: false);
        }
        foreach (var directory in new[] { logRoot, crashRoot }.Distinct(Paths))
            Enumerate(directory, 0, path =>
            {
                if (LogFileCleanup.IsProductLogName(Path.GetFileName(path)))
                    AddLog(path, support: false, attributable: false, allowAppend: Paths.Equals(directory, logRoot) &&
                        Path.GetFileName(path).StartsWith(FileLogger.CurrentRotationStem, StringComparison.Ordinal));
                else Keep(path, "등록의 일반 로그로 확인되지 않습니다.");
            });
        var home = OperatingSystem.IsLinux() ? LinuxFileAccess.AccountHome() :
            windowsAccount?.VerificationRoot ?? windowsAccount?.ReceiptRoot ??
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var verificationRoots = OperatingSystem.IsLinux()
            ? new[] { Path.Combine(home, "uedt-update-logs"), Path.Combine(home, "uedt-private-update-logs") } : [home];
        foreach (var verificationRoot in verificationRoots)
            Enumerate(verificationRoot, 0, path =>
            {
                if (Regex.IsMatch(Path.GetFileName(path), @"\Auedt-update-[0-9a-f]{32}\z", RegexOptions.IgnoreCase))
                    AddLog(Path.Combine(path, "verify.log"), support: true, attributable: false);
            });
        if (OperatingSystem.IsLinux())
        {
            foreach (var path in Directory.EnumerateFiles("/tmp", "uedt-*.log"))
                if (Regex.IsMatch(Path.GetFileName(path),
                    @"\Auedt-(enroll-(prepare|finish|reset|doctor)-[a-z0-9_]{8}|terminal\.[A-Za-z0-9]{8}|command\.[A-Za-z0-9]{8}|linux-guide\.[A-Za-z0-9]{8}\.share)\.log\z"))
                    AddLog(path, support: true, attributable: false);
        }
    }

    private void AddLog(string path, bool support, bool attributable, bool requireRegistration = false, bool allowAppend = false)
    {
        if (!File.Exists(path) && new FileInfo(path).LinkTarget is null) return;
        if (support && !options.RemoveSupportLogs)
            Keep(path, "확인·지원 로그를 기본으로 남깁니다.");
        else
        {
            try
            {
                var identity = new UninstallLogIdentity(configuration, pcName ?? config.Security.CredentialName ?? Environment.MachineName);
                var snapshot = LogFileCleanup.ReadUninstallFile(path, currentOwnerOnly: true);
                using var input = OperatingSystem.IsLinux() ? LinuxFileAccess.OpenRegularRead(path) : File.OpenRead(path);
                if (input.Length > 16 * 1024 * 1024)
                {
                    Keep(path, "로그에 적힌 등록을 확인할 수 없습니다.");
                    return;
                }
                using var reader = new StreamReader(input);
                var content = reader.ReadToEnd();
                identity.Read(content);
                if (identity.OtherRegistration || registrations.MentionsOtherRegistration(content))
                {
                    Keep(path, "다른 등록 정보가 들어 있는 로그입니다.");
                    return;
                }
                var owned = attributable || identity.MatchesRegistration;
                if (registrations.Unknown.Count != 0 || !owned && (requireRegistration || registrations.OtherCount != 0 ||
                    registrations.Shares(Path.GetDirectoryName(path)!, includeLogs: true)))
                {
                    Keep(path, "로그를 쓰는 등록을 확인할 수 없어 남깁니다.");
                    return;
                }
                if (LogFileCleanup.ReadUninstallFile(path, currentOwnerOnly: true) != snapshot)
                {
                    Keep(path, "확인하는 동안 바뀐 로그를 남깁니다.");
                    return;
                }
                FileEntry(path, support ? "확인·지원 로그" : "일반 런처 로그", digest: snapshot.Sha256,
                    currentOwnerOnly: true, launcherFiles: false);
                if (allowAppend && entries.TryGetValue(path, out var log) && log.Remove && log.File?.AppendIdentity is not null)
                    entries[path] = log with { AcceptLogAppend = true };
            }
            catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error)) { Keep(path, Unverified); }
        }
    }
}
