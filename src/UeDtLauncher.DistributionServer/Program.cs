using System.Text.Json;
using System.Text.RegularExpressions;
using UeDtLauncher;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;

CliErrors.ConfigureRedirectedConsole();
var reportingUsage = args.FirstOrDefault() is "overview" or "enrollment-profile" or "client";
var revocation = args.Length >= 2 && args[0] == "client" && args[1] == "revoke";
var publishDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
var crashLogRoot = OperatingSystem.IsLinux() &&
    (publishDirectory == "/dt/publish/dt-current/server-linux-x64" ||
     Regex.IsMatch(publishDirectory, @"\A/dt/publish/dt-versions/release-[a-f0-9]{64}/server-linux-x64\z"))
    ? "/dt/config/distribution-logs"
    : null;
if (args is ["log", .. var clean])
{
    Environment.ExitCode = await ServerLogCleanup.RunAsync(clean,
        crashLogRoot ?? Path.Combine(publishDirectory, "logs"));
    return;
}
try
{
var arguments = args.ToList();
if (arguments.Contains("--help"))
{
    Console.WriteLine("UeDtLauncher.DistributionServer <serve|watch|ingest directory|list|inspect id|approve id|promote|promotion inspect|promotion migrate --dry-run|--apply|reject id|retry id|token-issue client|token-revoke client|usage|cleanup> --config server.json");
    Console.WriteLine("cleanup only reports scratch data. For deletion, use retention plan followed by retention apply --plan plan.json --confirm.");
    Console.WriteLine(LogCleanupCommand.Help);
    Console.WriteLine("usage [--capacity-only] reports disk headroom and, by default, logical storage bytes and published release counts.");
    Console.WriteLine(ServerOverview.Help);
    Console.WriteLine(ServerOverview.RolloutHelp);
    Console.WriteLine(EnrollmentProfileExport.Help);
    Console.WriteLine("promote --project-id id --environment prod --channel stable --platform windows-x64 --version version --expected-revision N --reason text; promotion inspect uses the same track flags without version/revision/reason.");
    Console.WriteLine("client-key add --client id --public-key device-public.json | client-key list | client-key revoke --key-id id; append --config server.json");
    Console.WriteLine("client-enroll --from folder [--grant project:environment:channel] [--no-launcher-track] [--allow-upload] [--address-source observed|file:<csv>] [--dry-run] --config server.json");
    Console.WriteLine("client-enroll --request pc.enroll.json --address IP/CIDR [--grant project:environment:channel] [--no-launcher-track] [--allow-upload] (--dry-run | --confirm fingerprint) --config server.json");
    Console.WriteLine("client add-launcher-track [--dry-run] --config server.json: 등록 PC에 런처 트랙 일괄 추가.");
    Console.WriteLine("client add-launcher-track --plan-json | --confirm <계획 SHA-256>: 업데이트 미리보기와 확인.");
    Console.WriteLine("client-upload list | grant/revoke --client id [--client id] --dry-run or --confirm fingerprint; append --config server.json.");
    Console.WriteLine("client list [--json|--details] | stale | set-address --client id --address IP/CIDR [--dry-run]");
    Console.WriteLine("client revoke --client id[,id...] [--dry-run | --confirm] [--error-details] --config server.json: 폐기하려면 대화형 터미널에서 ID를 다시 입력하세요.");
    Console.WriteLine("token-issue client [--expires-at UTC/offset-ISO] | token-list | token-revoke-id --id management-id; client-key add also accepts --expires-at. No expiry is invented for existing credentials.");
    Console.WriteLine("backup plan/create --output new-dir/verify --backup dir; restore plan/stage --backup dir --target empty-dir/activate --target dir --confirm");
    Console.WriteLine("retention inspect/plan --jobs failed-id or --temporary processing/dir --output plan.json/apply --plan plan.json --confirm; stop serve/watch before apply.");
    Console.WriteLine("release prune|delete|purge --dry-run or --plan new.json; release prune|delete|purge --apply --plan plan.json --confirm. Preview first and stop serve/watch before applying.");
    Console.WriteLine("release format reports the current catalog schema and support for catalog schema 2.");
    Console.WriteLine("release format supports catalog schema 3 for project information.");
    Console.WriteLine(ProjectInfoCommand.Help);
    Console.WriteLine("retention-policy show | set [--project ID] [--max-releases-per-track N] [--archive-days D] | unset --project ID. Repeat set/unset with --confirm <preview confirmation> to save settings only.");
    Console.WriteLine("release intake-ftp --source <completed-ftp-folder>; release accept --upload-id id --reason text or --no-promote; append --config server.json.");
    Console.WriteLine("release accept (--source <완료-FTP-폴더> | --ftp-upload-id ID) (--reason <승격-사유> | --no-promote) --config server.json");
    Console.WriteLine("자동 반영 게시: release accept --source <완료-FTP-폴더> --no-promote --expected-release <ID> --approved-sidecar <SHA-256> [--check-published]");
    Console.WriteLine("release accept --incoming-name <정확한 incoming 폴더명> (--reason <승격-사유> | --no-promote) --config server.json");
    Console.WriteLine("console --config server.json: Korean operations menu for an interactive terminal. --error-details shows exception types only.");
    return;
}
if (arguments.FirstOrDefault() == "client-enroll")
{
    Environment.ExitCode = await ClientEnrollment.RunAsync(arguments.Skip(1).ToArray(), Console.Out, Console.Error);
    return;
}
var configIndex = arguments.IndexOf("--config");
if (reportingUsage && configIndex >= 0 && (configIndex + 1 == arguments.Count ||
    arguments[configIndex + 1].StartsWith("--", StringComparison.Ordinal) || arguments.LastIndexOf("--config") != configIndex))
    throw new ReleaseMaintenanceException(arguments[0] + "-config", "서버 설정 파일 하나를 --config로 지정하세요.");
var configPath = configIndex >= 0 ? arguments[configIndex + 1] : "/etc/ue-dt-distribution/server.json";
if (configIndex >= 0) arguments.RemoveRange(configIndex, 2);
var action = arguments.FirstOrDefault() ?? "list";
revocation = action == "client" && arguments.ElementAtOrDefault(1) == "revoke";
reportingUsage = action is "usage" or "retention-policy" or "client" or "overview" or "enrollment-profile";
if (action == "overview" && arguments.Contains("--rollout-check"))
{
    Environment.ExitCode = await ServerOverview.CheckRolloutAsync(configPath, arguments.Skip(1).ToArray(), Console.Out, Console.Error);
    return;
}
if (action == "overview" && arguments.Contains("--service-check"))
{
    Environment.ExitCode = await ServerOverview.CheckServingPublishAsync(configPath, arguments.Skip(1).ToArray(), Console.Out);
    return;
}
if (action == "retention-policy")
{
    Environment.ExitCode = await RetentionPolicy.RunAsync(configPath, arguments.Skip(1).ToArray(), Console.Out, Console.Error);
    return;
}
var settings = await JsonFiles.ReadAsync<DistributionSettings>(configPath);
if (action == "operator-app")
{
    reportingUsage = true;
    await OperatorApp.RunAsync(settings, arguments.Skip(1).ToArray());
    return;
}
if (action == "overview")
{
    Environment.ExitCode = await ServerOverview.RunAsync(settings, configPath, arguments.Skip(1).ToArray(),
        Console.Out, Console.Error, !Console.IsErrorRedirected);
    return;
}
if (action == "enrollment-profile")
{
    await EnrollmentProfileExport.RunAsync(settings, configPath, arguments.Skip(1).ToArray(), Console.Out);
    return;
}
if (action == "project-info")
{
    Environment.ExitCode = await ProjectInfoCommand.RunAsync(settings, arguments.Skip(1).ToArray(),
        Console.In, Console.Out, !Console.IsInputRedirected);
    return;
}
if (action == "console")
{
    var interactive = !Console.IsInputRedirected;
    if (OperatingSystem.IsLinux())
    {
        // Preserve canonical TTY input and plain UTF-8 output without .NET enabling the application keypad.
        using var inputStream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(0, ownsHandle: false), FileAccess.Read);
        using var outputStream = new FileStream(new Microsoft.Win32.SafeHandles.SafeFileHandle(1, ownsHandle: false), FileAccess.Write);
        using var terminalInput = new StreamReader(inputStream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        using var terminalOutput = new StreamWriter(outputStream, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        await new OperationsConsole(settings, configPath, terminalInput, terminalOutput, interactive).RunAsync();
    }
    else
    {
        await new OperationsConsole(settings, configPath, Console.In, Console.Out, interactive).RunAsync();
    }
    return;
}
if (action == "client")
{
    if (revocation && arguments.Count(flag => flag == "--error-details") == 1) arguments.Remove("--error-details");
    var command = arguments.ElementAtOrDefault(1);
    if (command == "list" && (arguments.Count == 2 || arguments.Count == 3 && arguments[2] is "--json" or "--details"))
    {
        var rows = await ClientEnrollment.ListClientsAsync(settings);
        if (arguments.ElementAtOrDefault(2) == "--json") Console.WriteLine(JsonSerializer.Serialize(rows, JsonFiles.Options));
        else if (arguments.ElementAtOrDefault(2) == "--details") ClientEnrollment.WriteClientTable(Console.Out, rows);
        else ClientEnrollment.WriteClientSummary(Console.Out, rows);
        return;
    }
    if (command == "stale" && arguments.Count == 2)
    {
        ClientEnrollment.WriteStaleClients(Console.Out, await ClientEnrollment.ListClientsAsync(settings), DateTimeOffset.UtcNow);
        return;
    }
    if (command == "add-launcher-track")
    {
        var planJson = arguments.Count == 3 && arguments[2] == "--plan-json";
        var previewOnly = planJson || arguments.Count == 3 && arguments[2] == "--dry-run";
        var plan = arguments.Count == 4 && arguments[2] == "--confirm" && ValidDigest(arguments[3]) ? arguments[3] : null;
        if (!previewOnly && plan is null && arguments.Count != 2)
            throw new ArgumentException("client add-launcher-track --help에서 옵션을 확인하세요.");
        if (!previewOnly && plan is null && Console.IsInputRedirected)
            throw new ArgumentException("일괄 추가는 대화형 터미널에서 실행하세요.");
        try
        {
            Environment.ExitCode = await ClientEnrollment.AddLauncherTrackAsync(settings,
                new OperationsConsolePrompt(Console.In, Console.Out), Console.Out, CancellationToken.None, previewOnly,
                planJson: planJson, expectedPlan: plan);
        }
        catch (EnrollmentInputException error)
        {
            foreach (var issue in error.Issues) Console.Error.WriteLine(issue);
            Environment.ExitCode = 1;
        }
        return;
    }
    var options = new Dictionary<string, string?>(StringComparer.Ordinal);
    for (var i = 2; i < arguments.Count; i++)
    {
        var flag = arguments[i];
        string? value = null;
        if (flag is "--client" or "--address")
        {
            if (i + 1 == arguments.Count || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Missing client option value.");
            value = arguments[++i];
        }
        else if (flag is not ("--dry-run" or "--confirm")) throw new ArgumentException("Invalid client option.");
        if (!options.TryAdd(flag, value)) throw new ArgumentException("Duplicate client option.");
    }
    var dry = options.ContainsKey("--dry-run");
    var confirm = options.ContainsKey("--confirm");
    var address = options.GetValueOrDefault("--address");
    if (options.GetValueOrDefault("--client") is not { } id ||
        !(command == "set-address" && address is not null && !confirm || command == "revoke" && address is null && !(dry && confirm)))
        throw new ArgumentException("client set-address 또는 client revoke --help에서 옵션을 확인하세요.");
    if (command == "revoke")
    {
        Environment.ExitCode = await ClientEnrollment.RevokeClientsAsync(settings, id,
            new OperationsConsolePrompt(Console.In, Console.Out), Console.Out, dry, !Console.IsInputRedirected, CancellationToken.None);
        return;
    }
    Console.WriteLine(JsonSerializer.Serialize(await ClientEnrollment.ChangeClientAsync(settings, command, id, address, dry), JsonFiles.Options));
    return;
}
string RequiredOption(string name)
{
    var index = arguments.IndexOf(name);
    return index >= 0 && index + 1 < arguments.Count ? arguments[index + 1] : throw new ArgumentException("Missing " + name);
}
DateTimeOffset? Expiry()
{
    if (!arguments.Contains("--expires-at")) return null;
    var text = RequiredOption("--expires-at");
    if (!DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var value) ||
        (!text.EndsWith('Z') && !System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d\d:\d\d$")))
        throw new ArgumentException("--expires-at requires an explicit UTC/offset ISO timestamp.");
    return value;
}
if (action == "client-upload")
{
    var ids = new List<string>();
    string? fingerprint = null;
    var dry = false;
    for (var index = 2; index < arguments.Count; index++)
    {
        var flag = arguments[index];
        if (flag == "--dry-run" && !dry) { dry = true; continue; }
        if (flag is not ("--client" or "--confirm") || index + 1 == arguments.Count ||
            arguments[index + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException("Invalid client-upload option.");
        var value = arguments[++index];
        if (flag == "--client") ids.Add(value);
        else if (fingerprint is null) fingerprint = value;
        else throw new ArgumentException("Duplicate confirmation.");
    }
    var verb = arguments.ElementAtOrDefault(1) ?? "";
    if (verb == "list" && (ids.Count != 0 || dry || fingerprint is not null)) throw new ArgumentException("client-upload list takes no filters.");
    var result = await ClientEnrollment.UploadGrantsAsync(settings, verb, ids.ToArray(), dry, fingerprint);
    Console.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options));
    return;
}
if (action == "promotion" && arguments.ElementAtOrDefault(1) == "migrate")
{
    if (arguments.Contains("--dry-run") == arguments.Contains("--apply")) throw new ArgumentException("Choose --dry-run or --apply.");
    try { Console.WriteLine(JsonSerializer.Serialize(ReleasePromotions.PreviewMigration(settings), JsonFiles.Options)); }
    catch (AuthorityRootException error)
    {
        Console.Error.WriteLine($"{error.Kind}: {error.Message}");
        Environment.ExitCode = 1;
    }
    return;
}
if (action is "backup" or "restore")
{
    var command = arguments.ElementAtOrDefault(1);
    object result = (action, command) switch
    {
        ("backup", "plan") => DistributionBackup.Plan(settings),
        ("backup", "create") => await DistributionBackup.CreateAsync(settings, RequiredOption("--output")),
        ("backup", "verify") => await DistributionBackup.VerifyAsync(RequiredOption("--backup")),
        ("restore", "plan") => new { Requirement = "New empty target, same origin/signer, surviving latest source, stopped processes, explicit activation", Public = false },
        ("restore", "stage") => await DistributionBackup.StageAsync(RequiredOption("--backup"), RequiredOption("--target"), settings),
        ("restore", "activate") => await DistributionBackup.ActivateAsync(RequiredOption("--target"), settings, arguments.Contains("--confirm")),
        _ => throw new ArgumentException("Use backup plan/create/verify or restore plan/stage/activate.")
    };
    Console.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options)); return;
}
if(action=="retention")
{
    string[] Values(string option) => arguments.Contains(option) ? RequiredOption(option).Split(',',StringSplitOptions.RemoveEmptyEntries) : [];
    object result=arguments.ElementAtOrDefault(1) switch
    {
        "inspect"=>RetentionMaintenance.Inspect(settings),
        "plan"=>await RetentionMaintenance.PlanAsync(settings,Values("--jobs"),Values("--temporary")),
        "apply"=>await RetentionMaintenance.ApplyAsync(settings,await JsonFiles.ReadAsync<RetentionPlan>(RequiredOption("--plan")),arguments.Contains("--confirm")),
        _=>throw new ArgumentException("Use retention inspect/plan/apply.")
    };
    if(arguments.Contains("--output"))await JsonFiles.WriteAsync(RequiredOption("--output"),result);
    Console.WriteLine(JsonSerializer.Serialize(result,JsonFiles.Options));return;
}
if(action=="cleanup" && arguments.Contains("--apply"))throw new InvalidOperationException("Use retention plan followed by retention apply --plan ... --confirm; legacy unconfirmed cleanup apply is disabled.");
ReleaseSelection Selection(bool version) => new(RequiredOption("--project-id"), RequiredOption("--environment"), RequiredOption("--channel"), RequiredOption("--platform"), version ? RequiredOption("--version") : "inspect");
if (action == "promotion" && arguments.ElementAtOrDefault(1) == "inspect" && arguments.Contains("--site-preview"))
{
    var sitePreview = new ReleasePromotions(IntakeStore.OpenExistingReadOnly(settings)).Inspect(Selection(false));
    Console.WriteLine(JsonSerializer.Serialize(sitePreview, JsonFiles.Options));
    return;
}
if (action == "release")
{
    var command = arguments.ElementAtOrDefault(1) ?? "";
    if (command == "accept")
    {
        if (arguments.Contains("--source") || arguments.Contains("--ftp-upload-id"))
        {
            Environment.ExitCode = await RunFtpAcceptanceAsync(settings, arguments.Skip(2).ToArray());
            return;
        }
        var reason = arguments.Contains("--reason") ? RequiredOption("--reason") : null;
        var exactIncoming = arguments.Contains("--incoming-name");
        if (exactIncoming && arguments.Contains("--upload-id"))
            throw new ArgumentException("Choose one intake selector.");
        Environment.ExitCode = await ReleaseAccept.RunAsync(settings,
            RequiredOption(exactIncoming ? "--incoming-name" : "--upload-id"), reason,
            arguments.Contains("--no-promote"), Console.In, Console.Out, !Console.IsInputRedirected, exactIncoming: exactIncoming);
        return;
    }
    if (command == "intake-ftp")
    {
        var submission = await FtpIntake.SubmitAsync(new IntakeStore(settings), RequiredOption("--source"), CancellationToken.None,
            path => Console.WriteLine("Intake path: " + path));
        Console.WriteLine(JsonSerializer.Serialize(submission, JsonFiles.Options));
        if (submission.PreservedAt is { } path)
        {
            var cleanup = submission.State is "failed" or "rejected"
                ? $"Use console 7 or retention plan --jobs {submission.JobId}."
                : "Review the pending FTP journal before cleanup.";
            Console.Error.WriteLine("FTP original preserved at " + path + ". " + cleanup);
            Environment.ExitCode = 1;
        }
        return;
    }
    if (command == "format")
    {
        ReleaseRetention.RejectPending(settings.Root);
        var snapshot = AuthorityStore.InspectExisting(settings.Root, validateHistory: false);
        Console.WriteLine(snapshot.Get(AuthorityArea.Catalog).GetProperty("schemaVersion").GetInt32());
        return;
    }
    if (command is not ("prune" or "delete" or "purge")) throw new ArgumentException("Use release prune, delete or purge.");
    var apply = arguments.Contains("--apply");
    var preview = arguments.Contains("--dry-run");
    var confirm = arguments.Contains("--confirm");
    var hasPlan = arguments.Contains("--plan");
    if (apply && (preview || !hasPlan || !confirm) || !apply && (confirm || (!preview && !hasPlan)))
        throw new ArgumentException("Preview with --dry-run or --plan, or apply with --apply --plan <file> --confirm.");
    object result;
    if (apply)
    {
        result = await ReleaseRetention.ApplyAsync(settings, command, ReleaseRetention.ReadPlan(RequiredOption("--plan")),
            confirm, Console.Error.WriteLine, () => RetentionPolicy.ReadSettings(configPath, settings.Root));
    }
    else
    {
        settings = RetentionPolicy.ReadSettings(configPath);
        var plan = await ReleaseRetention.PlanAsync(settings, command, command == "delete" ? Selection(true) : null);
        if (hasPlan)
        {
            await using var output = new FileStream(RequiredOption("--plan"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await JsonSerializer.SerializeAsync(output, plan, JsonFiles.Options);
        }
        result = ReleaseRetention.Preview(plan);
    }
    Console.WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options));
    return;
}
if (action is "serve" or "watch") await ReleaseRetention.RecoverAsync(settings);
if (action == "usage")
{
    if (arguments.Contains("--capacity-only")) Console.WriteLine(JsonSerializer.Serialize(StorageMaintenance.Capacity(settings), JsonFiles.Options));
    else Console.WriteLine(JsonSerializer.Serialize(StorageMaintenance.Usage(settings), JsonFiles.Options));
    return;
}
var store = new IntakeStore(settings);
using var operationLease = DistributionMaintenanceLease.Acquire(settings.Root, false);
switch (action)
{
    case "promote":
        if (!long.TryParse(RequiredOption("--expected-revision"), out var revision)) throw new ArgumentException("Invalid expected revision.");
        Console.WriteLine(JsonSerializer.Serialize(new ReleasePromotions(store).Promote(Selection(true), revision, RequiredOption("--reason")), JsonFiles.Options)); break;
    case "promotion":
        var promotion = new ReleasePromotions(store);
        Console.WriteLine(JsonSerializer.Serialize(arguments.ElementAtOrDefault(1) switch
        {
            "inspect" => (object)promotion.Inspect(Selection(false)),
            _ => throw new ArgumentException("promotion requires inspect or migrate.")
        }, JsonFiles.Options)); break;
    case "client-key":
        var keys = new DistributionDeviceKeys(store);
        switch (arguments.ElementAtOrDefault(1))
        {
            case "add":
                var publicPath = RequiredOption("--public-key");
                if (new FileInfo(publicPath).Length > 8192) throw new InvalidDataException("Public registration file exceeds limit.");
                keys.Add(RequiredOption("--client"), await JsonFiles.ReadAsync<DevicePublicKey>(publicPath), Expiry());
                Console.WriteLine("Device public key registered. Existing access policy remains unchanged."); break;
            case "list": Console.WriteLine(JsonSerializer.Serialize(keys.List().Select(k => new { k.KeyId, k.ClientId, k.Revoked, k.ExpiresAtUtc, k.Expired }), JsonFiles.Options)); break;
            case "revoke": keys.Revoke(RequiredOption("--key-id")); Console.WriteLine("Device key revoked."); break;
            default: throw new ArgumentException("client-key requires add, list or revoke.");
        }
        break;
    case "serve": await DistributionHttp.RunAsync(store); break;
    case "cleanup": Console.WriteLine(JsonSerializer.Serialize(StorageMaintenance.Cleanup(store, arguments.Contains("--apply")), JsonFiles.Options)); break;
    case "token-issue": Console.WriteLine(new DistributionTokens(store).Issue(arguments[1], Expiry())); break;
    case "token-revoke": new DistributionTokens(store).Revoke(arguments[1]); break;
    case "token-list": Console.WriteLine(JsonSerializer.Serialize(new DistributionTokens(store).List(), JsonFiles.Options)); break;
    case "token-revoke-id": new DistributionTokens(store).RevokeId(RequiredOption("--id")); break;
    case "approve": Console.WriteLine(JsonSerializer.Serialize(await new ApprovedPublisher(store).ApproveAsync(arguments[1]), JsonFiles.Options)); break;
    case "ingest": Console.WriteLine(JsonSerializer.Serialize(await store.IngestAsync(arguments[1]), JsonFiles.Options)); break;
    case "list": Console.WriteLine(JsonSerializer.Serialize(store.List(), JsonFiles.Options)); break;
    case "inspect": Console.WriteLine(JsonSerializer.Serialize(store.Get(arguments[1]), JsonFiles.Options)); break;
    case "reject": store.Reject(arguments[1]); break;
    case "retry": store.Retry(arguments[1]); break;
    case "watch":
        using (var cancel = new CancellationTokenSource())
        {
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cancel.Cancel(); };
            await UploadStatusScanner.RunAsync(store,
                error => Console.Error.WriteLine($"업로드 상태 파일을 갱신할 수 없습니다. 서버 상태 폴더를 확인하세요. ({error.GetType().Name})"),
                diagnostic => Console.Error.WriteLine($"{IntakeScanDiagnostic.ErrorType} {diagnostic.Operation} support ID {diagnostic.SupportId}"),
                cancel.Token);
        }
        break;
    default: throw new ArgumentException("Use ingest, list, inspect, reject, retry, or watch.");
}
}
catch (AuthorityRootException error) when (error.Kind == AuthorityRootKind.MissingRoot)
{
    Console.Error.WriteLine("ERROR [missing-store-root] 설정의 저장소 root가 없습니다. 서버 시작 전에 빈 root를 만들고 서비스 계정에 쓰기 권한을 부여하세요.");
    Environment.ExitCode = 1;
}
catch (AuthorityRootException error) when (error.Kind == AuthorityRootKind.MountMismatch)
{
    Console.Error.WriteLine("ERROR [authority-mount-mismatch] The authority store, initialization staging, and authority directories must share one mount.");
    Environment.ExitCode = 1;
}
catch (ReleaseMaintenanceException error)
{
    Console.Error.WriteLine($"ERROR [{error.Code}] {error.Message}");
    Environment.ExitCode = 1;
}
catch (EnrollmentInputException error) when (reportingUsage)
{
    foreach (var issue in error.Issues) Console.Error.WriteLine(issue);
    Environment.ExitCode = 1;
}
catch (IntakeOperationException error)
{
    Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
}
catch (Exception error) when (revocation)
{
    ClientEnrollment.WriteRevocationFailure(Console.Error, error, args.Contains("--error-details", StringComparer.Ordinal));
    Environment.ExitCode = 1;
}
catch(Exception error)
{
    var supportId = CliErrors.Write(Console.Error, error, args.Contains("--error-details", StringComparer.OrdinalIgnoreCase), server: true);
    if (!reportingUsage)
        CrashReporter.Report(error, "distribution-command:" + supportId, crashLogRoot);
    Environment.ExitCode=1;
}

static async Task<int> RunFtpAcceptanceAsync(DistributionSettings settings, string[] options)
{
    var parsed = new Dictionary<string, string?>(StringComparer.Ordinal);
    for (var index = 0; index < options.Length; index++)
    {
        var flag = options[index];
        string? value = null;
        if (flag is "--source" or "--ftp-upload-id" or "--reason" or "--expected-release" or "--approved-sidecar")
        {
            if (index + 1 == options.Length || options[index + 1].StartsWith("--", StringComparison.Ordinal))
                return Usage();
            value = options[++index];
        }
        else if (flag is not ("--no-promote" or "--check-published")) return Usage();
        if (!parsed.TryAdd(flag, value)) return Usage();
    }
    var source = parsed.GetValueOrDefault("--source");
    var uploadId = parsed.GetValueOrDefault("--ftp-upload-id");
    var reason = parsed.GetValueOrDefault("--reason");
    var noPromote = parsed.ContainsKey("--no-promote");
    var releaseId = parsed.GetValueOrDefault("--expected-release");
    var digest = parsed.GetValueOrDefault("--approved-sidecar");
    var checkPublished = parsed.ContainsKey("--check-published");
    if ((source is null) == (uploadId is null) || (reason is null) == !noPromote)
        return Usage();
    if ((releaseId is null) != (digest is null) || checkPublished && releaseId is null ||
        releaseId is not null && (!noPromote || source is null || !ValidDigest(digest!) ||
            !Regex.IsMatch(releaseId, @"\Aue-dt-launcher/prod/stable/(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)/(windows-x64|linux-x64)\z")))
        return Usage();
    var siteApproval = releaseId is null ? null : new ReleaseAccept.SiteIntakeApproval(releaseId, digest!);

    using var cancel = new CancellationTokenSource();
    void Cancel(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        cancel.Cancel();
    }
    Console.CancelKeyPress += Cancel;
    try
    {
        return await ReleaseAccept.RunFtpAsync(settings, source, uploadId, reason, noPromote,
            Console.In, Console.Out, !Console.IsInputRedirected, cancel.Token, siteApproval: siteApproval,
            checkPublished: checkPublished);
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
    {
        Console.WriteLine("작업을 중단했습니다.");
        Console.WriteLine("다음 할 일: 같은 FTP 폴더 또는 업로드 ID로 다시 실행해 마지막 완료 상태를 확인하세요.");
        return 1;
    }
    finally { Console.CancelKeyPress -= Cancel; }

    static int Usage()
    {
        Console.Error.WriteLine("FTP 폴더와 업로드 ID 중 하나, 승격 사유와 게시 전용 옵션 중 하나를 지정하세요.");
        Console.Error.WriteLine("다음 할 일: release accept --help에서 옵션을 확인하세요.");
        return 2;
    }
}

static bool ValidDigest(string value) => Regex.IsMatch(value, @"\A[a-f0-9]{64}\z");
