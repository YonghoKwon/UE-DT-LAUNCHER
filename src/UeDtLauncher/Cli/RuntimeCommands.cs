using System.Text.Json;

namespace UeDtLauncher;

public static partial class Program
{
    private static async Task<int> RunRuntimeCommandAsync(string[] args)
    {
        var action = args.FirstOrDefault() ?? "inspect";
        if (action is not ("inspect" or "recover")) throw new ArgumentException("runtime supports inspect or recover.");
        var configPath = Required(args, "--config");
        var display = await ReadClientDisplayAsync(configPath);
        var config = display.IsManagedDeployment ? ManagedClientContext.Create(display)
            : await LoadClientConfigAsync(configPath, readOnly: true);
        if (config.IsManagedDeployment || !string.IsNullOrWhiteSpace(config.DistributionServerUrl))
        {
            var version = Get(args, "--version") ?? (config.VersionPolicy == "exact" ? config.RequestedVersion : null)
                ?? throw new ArgumentException("Runtime inspection/recovery requires an exact --version.");
            var selection = new ReleaseSelection(config.ProjectId!, config.Environment, config.Channel, config.TargetPlatform, version);
            if (config.IsManagedDeployment) ManagedClientContext.Bind(config, selection); else VersionedReleasePaths.Bind(config, selection);
        }
        var confirm = Has(args, "--confirm-stopped");
        var serviceVersion = Has(args, "--service-selection") ? Get(args, "--version") ?? config.SelectedRelease?.Version ?? config.RequestedVersion
            ?? throw new ArgumentException("Service selection requires --version.") : null;
        if (serviceVersion is not null) ReleaseSidecar.Segment(serviceVersion);
        if (action == "recover" && confirm == Has(args, "--dry-run")) throw new ArgumentException("Choose --dry-run or explicit --confirm-stopped after closing every application process.");
        if (serviceVersion is not null && action != "recover") throw new ArgumentException("Service selection requires recovery.");
        RuntimeRecoveryRequest.Validate(config, confirm, serviceVersion);
        RuntimeObservation observation;
        if (config.IsManagedDeployment)
        {
            var response = await new ManagedAgentClient().SendRuntimeAsync("runtime-" + action, config, confirm: confirm, serviceVersion: serviceVersion);
            if (!response.Success || response.Runtime is null) throw new InvalidOperationException(response.Message);
            observation = response.Runtime;
        }
        else
        {
            observation = serviceVersion is not null ? RuntimeServiceState.ConfirmSelection(config, RuntimeIdentities.Current(), serviceVersion)
                : action == "recover" ? RuntimeStore.Recover(config, RuntimeIdentities.Current(), confirm) : RuntimeStore.Observe(config);
        }
        MachineStdout().WriteLine(JsonSerializer.Serialize(observation, JsonFiles.Options)); return 0;
    }

    private static async Task<int> ImportInstallAsync(string[] args)
    {
        var plan = await LegacyInstallImport.RunAsync(Required(args, "--config"), Required(args, "--destination-root"), Has(args, "--apply"));
        MachineStdout().WriteLine(JsonSerializer.Serialize(plan, JsonFiles.Options)); return 0;
    }

    private static async Task<int> RunLauncherAsync(string[] args)
    {
        using var cancel = new ConsoleCancellation();
        return await RunWithCancellationAsync(Console.Error, cancel.Token, () => RunLauncherAsync(args, cancel.Token));
    }

    private static async Task<int> RunLauncherAsync(string[] args, CancellationToken cancellationToken)
    {
        var configPath = ClientConfigPath(args);
        var repair = Has(args, "--repair");
        var noLaunch = Has(args, "--no-launch");
        var display = await ReadClientDisplayAsync(configPath, cancellationToken);
        var config = display.IsManagedDeployment ? ManagedClientContext.Create(display) : await LoadClientConfigAsync(configPath, cancellationToken);
        var portableOperations = new OperationRegistry(Path.Combine(config.StateRootDir, "operations"));
        if (Get(args, "--resume-id") is { } resumeId)
        {
            if (config.IsManagedDeployment) throw new ArgumentException("Use operation resume for managed deployments.");
            var previous = portableOperations.Inspect(resumeId, RuntimeIdentities.Current());
            if (previous.Phase is not ("Interrupted" or "Cancelled" or "Failed") || previous.Selection is null || previous.ManifestSha256 is null)
                throw new InvalidOperationException("Operation cannot be resumed.");
            config.ProjectId = previous.Selection.ProjectId; config.Environment = previous.Selection.Environment; config.Channel = previous.Selection.Channel;
            config.TargetPlatform = previous.Selection.Platform; config.VersionPolicy = "exact"; config.RequestedVersion = previous.Selection.Version;
            config.ExpectedResumeManifestSha256 = previous.ManifestSha256; config.RepairMode = previous.Command == "repair";
            config.SimpleSourceMatch = config.RepairMode ? SimpleInstallSourceMatch.Exact : SimpleInstallSourceMatch.SameTrack;
        }
        if (repair) config.RepairMode = true;
        if (noLaunch) config.LaunchAfterUpdate = false;

        if (config.IsManagedDeployment)
        {
            ReleaseSelection? selection = null;
            if (string.IsNullOrWhiteSpace(display.ManifestUrl) || !string.IsNullOrWhiteSpace(display.DistributionServerUrl) || !string.IsNullOrWhiteSpace(display.CatalogUrl) || display.VersionPolicy == "exact")
            {
                var catalogResponse = await new ManagedAgentClient().SendStreamingAsync("catalog", config.ProjectId, progress =>
                {
                    if (progress.Stage is "RateLimitWait" or CatalogResolver.BusyWaitStage) Console.WriteLine(progress.Message);
                }, cancellationToken: cancellationToken);
                catalogResponse.ThrowIfFailed();
                if (catalogResponse.Catalog is null) throw new InvalidOperationException("업데이트 서비스에서 배포 목록을 가져오지 못했습니다.");
                var release = CatalogResolver.SelectRelease(catalogResponse.Catalog, config);
                selection = new ReleaseSelection(config.ProjectId!, release.Environment, release.Channel, release.Platform, release.Version);
                ManagedClientContext.Bind(config, selection);
            }
            var operationId = Get(args, "--operation-id") ?? Guid.NewGuid().ToString("N");
            Console.WriteLine("Operation ID: " + operationId);
            var managedResponse = await new ManagedAgentClient().SendCancellableAsync(repair ? "repair" : "update", config.ProjectId,
                progress => Console.WriteLine($"[{progress.Stage}] {progress.Message}"), selection: selection, token: cancellationToken, operationId: operationId);
            PrintAgentResponse(managedResponse);
            if (!managedResponse.Success) return 1;
            if (selection is not null && managedResponse.SelectedRelease != selection) throw new InvalidDataException("Agent release mismatch.");
            if (!noLaunch)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var launch = await ManagedAppLauncher.LaunchWithObservationAsync(config, cancellationToken);
                using var supervisor = launch.Supervisor;
                if (launch.Warning is { } warning) return WriteLaunchWarning(Console.Error, warning);
                Console.WriteLine($"OK {FileLogger.Timestamp(DateTimeOffset.UtcNow)} 프로그램 시작 확인을 마쳤습니다.");
            }
            return 0;
        }

        using var configuration = config.PortableConfigGeneration?.OpenCurrent();
        config.ConfirmSimpleFiles = ConfirmSimpleFilesInConsoleAsync;
        var fileLogger = new FileLogger(config.LogDir, config, configPath, registrationDirectory: LauncherUpdateStartup.BaseDirectory);
        var reporter = new ConsoleProgressReporter();
        // Route both catalog resolution and the engine through the reporter so the CLI shows a single
        // in-place progress bar (interactive) or plain lines (redirected/service); engine console echo off.
        try
        {
            var readRetry = new DistributionReadRetry(seconds =>
                reporter.Report(DistributionReadRetry.WaitProgress(seconds)));
            await ResolveCatalogForCliAsync(config, (stage, message, percent) => reporter.Report(new LauncherProgress(stage, message, percent)),
                readRetry, cancellationToken);
            var id = Get(args, "--operation-id") ?? Guid.NewGuid().ToString("N");
            Console.WriteLine("Operation ID: " + id);
            using var operation = portableOperations.Begin(id, RuntimeIdentities.Current(), config.SelectedRelease, cancellationToken, config.RepairMode ? "repair" : "update");
            LauncherEngine? running = null;
            using var engine = new LauncherEngine(config, progress =>
            {
                if (running?.ManifestSha256 is { } digest) operation.Bind(config.SelectedRelease, digest);
                if (progress.Stage == "Download") operation.Phase("Downloading");
                else if (progress.Stage == "Apply") operation.Phase("Applying");
                reporter.Report(progress);
            }, fileLogger, echoToConsole: false, httpClient: null, readRetry);
            running = engine;
            var launchObserved = false;
            engine.SupervisorStarted = supervisor =>
            {
                launchObserved = true;
                supervisor.Dispose();
            };
            bool UserCancelled() => cancellationToken.IsCancellationRequested || operation.UserCancellationRequested;
            try
            {
                await engine.RunAsync(operation.Token);
                if (config.LaunchAfterUpdate && !launchObserved && !UserCancelled())
                    throw new InvalidOperationException("프로그램 시작을 확인하지 못했습니다.");
                operation.Finish(true);
            }
            catch (OperationCanceledException) when (UserCancelled())
            {
                operation.Finish(engine.InstallationCommitted);
                return WriteRunCancellation(Console.Error, fileLogger.CurrentLogPath);
            }
            catch (OperationCanceledException error) when (operation.Token.IsCancellationRequested)
            {
                operation.Finish(engine.InstallationCommitted, failed: true);
                throw new InvalidOperationException("설치 작업의 상태를 확인하지 못했습니다.", error);
            }
            catch (InstallPathLengthException error)
            {
                operation.Finish(engine.InstallationCommitted, failed: true);
                fileLogger.Log(LauncherLogLevel.Warning, "InstallPath", $"[{error.SupportId}] {error.Cause}",
                    operationId: error.SupportId, includeLocalPath: true);
                if (OperatingSystem.IsWindows())
                {
                    reporter.Finish();
                    Console.Error.WriteLine(Gui.PortableInstallLocation.LongInstallMessage);
                    if (!config.RepairMode && Get(args, "--resume-id") is null && error.VerifiedManifest is not null)
                    {
                        var path = Path.GetFullPath(configPath).Replace("'", "''");
                        Console.Error.WriteLine($"& .\\UeDtLauncher.exe install-location set '<짧은 폴더>' --new-install --config '{path}' | Out-Host");
                    }
                }
                throw;
            }
            catch { operation.Finish(engine.InstallationCommitted, failed: true); throw; }
            return WritePortableRunResult(Console.Out, Console.Error, config.LaunchAfterUpdate, launchObserved,
                UserCancelled(), fileLogger.CurrentLogPath, engine.LaunchWarning);
        }
        finally
        {
            reporter.Finish(); // close an open in-place bar line even if the run threw mid-download
        }
    }

    internal static async Task<int> RunWithCancellationAsync(TextWriter error, CancellationToken userToken,
        Func<Task<int>> run)
    {
        try { return await run(); }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            return WriteRunCancellation(error);
        }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or
            AgentConnectionException { InnerException: OperationCanceledException })
        {
            error.WriteLine($"TIMEOUT {FileLogger.Timestamp(DateTimeOffset.UtcNow)} 요청 응답 대기 시간이 초과되었습니다.");
            return 1;
        }
    }

    internal static int WritePortableRunResult(TextWriter output, TextWriter error, bool launchRequested,
        bool launchObserved, bool userCancelled, string logPath, RuntimeLaunchWarning? launchWarning = null)
    {
        if (launchRequested && !launchObserved)
        {
            if (userCancelled) return WriteRunCancellation(error, logPath);
            throw new InvalidOperationException("프로그램 시작을 확인하지 못했습니다.");
        }
        if (launchWarning is not null) return WriteLaunchWarning(error, launchWarning);
        output.WriteLine($"OK {FileLogger.Timestamp(DateTimeOffset.UtcNow)} " +
            (launchObserved ? "프로그램 시작 확인을 마쳤습니다." : "업데이트 확인을 마쳤습니다. 프로그램 실행을 건너뛰었습니다.") +
            $" log={logPath}");
        return 0;
    }

    private static int WriteLaunchWarning(TextWriter error, RuntimeLaunchWarning warning)
    {
        error.WriteLine($"WARN {FileLogger.Timestamp(DateTimeOffset.UtcNow)} {RuntimeLaunchWarning.Message} " +
            $"attempt={warning.AttemptId} log={warning.LogPath ?? "-"}");
        return 0;
    }

    private static int WriteRunCancellation(TextWriter error, string? logPath = null)
    {
        error.WriteLine($"CANCELLED {FileLogger.Timestamp(DateTimeOffset.UtcNow)} 작업이 취소되었습니다. log={logPath ?? "-"}");
        return 130;
    }

    private static async Task<int> RunOperationAsync(string[] args)
    {
        var action = args.FirstOrDefault() ?? "status";
        var outputPath = Get(args, "--output");
        if (action != "status" && outputPath is not null)
            throw new CliArgumentException("--output은 operation status에서 사용하세요.");
        QueryOutput? output = null;
        var id = Required(args, "--id");
        if (Get(args, "--config") is { } path)
        {
            var display = await ReadClientDisplayAsync(path);
            var config = display.IsManagedDeployment ? ManagedClientContext.Create(display) : await LoadClientConfigAsync(path, readOnly: true);
            output = PrepareQueryOutput(outputPath, path, display);
            if (!config.IsManagedDeployment)
            {
                var registry = new OperationRegistry(Path.Combine(config.StateRootDir, "operations"));
                var peer = RuntimeIdentities.Current();
                if (action == "resume") return await RunLauncherAsync(["--config", path, "--resume-id", id, "--no-launch"]);
                var status = action switch
                {
                    "status" => registry.Inspect(id, peer),
                    "cancel" => registry.Cancel(id, peer),
                    "discard" => registry.Discard(id, peer),
                    _ => throw new ArgumentException("Unknown operation action.")
                };
                await WriteQueryJsonAsync(output, status);
                return 0;
            }
        }
        else if (outputPath is not null)
            throw new CliArgumentException("결과를 저장하려면 --config로 런처 설정을 지정하세요.");
        var response = await new ManagedAgentClient(Get(args, "--endpoint")).SendOperationAsync(action, id);
        await WriteQueryJsonAsync(output, response);
        return response.Success ? 0 : 1;
    }
    private static async Task<int> RunScheduledCheckAsync(string[] args)
    {
        using var cancellation = new ConsoleCancellation();
        var result = await ScheduledChecks.RunOnceAsync(Required(args, "--config"), cancellation.Token,
            LauncherBuildInfo.Profile == "developer" ? LauncherBuildInfo.RequireClientRegistration : null);
        MachineStdout().WriteLine(JsonSerializer.Serialize(result, JsonFiles.Options)); return result.Status == "failed" ? 1 : 0;
    }

    private static async Task<int> RunServiceAsync(string[] args)
    {
        var configPath = ClientConfigPath(args);
        var once = Has(args, "--once");
        var managedConfig = await LoadClientConfigAsync(configPath);
        if (managedConfig.IsManagedDeployment)
        {
            if (!once) throw new InvalidOperationException("Managed deployment service loop is owned by UeDtLauncher.Agent. Use service --once for a manual cycle.");
            var managedResponse = await new ManagedAgentClient().SendAsync("service-run", managedConfig.ProjectId);
            PrintAgentResponse(managedResponse);
            return managedResponse.Success ? 0 : 1;
        }
        int? interval = null;
        var intervalArg = Get(args, "--interval");
        if (!string.IsNullOrWhiteSpace(intervalArg))
        {
            if (!int.TryParse(intervalArg, out var parsed) || parsed <= 0) throw new ArgumentException("--interval must be a positive number of seconds.");
            interval = parsed;
        }

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true; // shut the loop down cleanly instead of killing the process
            cts.Cancel();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            // systemd stop sends SIGTERM; the source may already be disposed on normal exit.
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        };

        return await ServiceRunner.RunAsync(configPath, interval, once, cts.Token, LauncherBuildInfo.RequireClientRegistration,
            registrationDirectory: LauncherUpdateStartup.BaseDirectory);
    }

    private static async Task<int> RollbackAsync(string[] args)
    {
        var configPath = ClientConfigPath(args);
        var display = await ReadClientDisplayAsync(configPath);
        var listOnly = Has(args, "--list");
        var requested = Get(args, "--backup");
        if (string.IsNullOrWhiteSpace(requested)) requested = null;
        if (display.IsManagedDeployment)
            return await RollbackManagedAsync(display, listOnly, requested);

        var config = await LoadClientConfigAsync(configPath, readOnly: listOnly);
        config.ConfirmSimpleFiles = ConfirmSimpleFilesInConsoleAsync;
        if (!string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            await ResolveCatalogForCliAsync(config);

        if (listOnly)
        {
            PrintRollbackList(BackupManager.ListForRollback(config));
            return 0;
        }

        FileLogger? logger = null;
        if (!await BackupManager.RestoreSelectionAsync(config, requested, message =>
            {
                Console.WriteLine("[Rollback] " + message);
                (logger ??= new FileLogger(config.LogDir, config, configPath, registrationDirectory: LauncherUpdateStartup.BaseDirectory))
                    .Log("Rollback", message);
            }))
            return MissingRollbackBackup(requested);
        Console.WriteLine("Rollback completed.");
        return 0;
    }

    private static Task<bool> ConfirmSimpleFilesInConsoleAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        Console.WriteLine("별도 파일을 발견했습니다. 아래 파일은 직전 설치 폴더에 함께 보관됩니다.");
        foreach (var path in paths) Console.WriteLine("  " + path);
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("파일 목록을 확인한 뒤 대화형 PowerShell 또는 터미널에서 다시 실행하세요.");
            return Task.FromResult(false);
        }
        Console.Write("계속 설치하려면 y를 입력하세요 [y/N] ");
        return ReadApprovalAsync();

        async Task<bool> ReadApprovalAsync()
        {
            var response = await Console.In.ReadLineAsync(token);
            return string.Equals(response?.Trim(), "y", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<int> RollbackManagedAsync(LauncherConfig display, bool listOnly, string? requested)
    {
        var config = ManagedClientContext.Create(display);
        var client = new ManagedAgentClient();
        var status = await client.SendAsync("status");
        status.ThrowIfFailed();
        if (!status.AgentCapabilities.Contains(ManagedAgentProtocol.RollbackListCapability))
            throw new InvalidOperationException("Update the Agent before using launcher rollback.");

        var target = new BackupTarget(config.Environment, config.Channel, config.TargetPlatform, config.VersionPolicy, config.RequestedVersion);
        var response = await client.SendStreamingAsync("rollback-list", config.ProjectId, _ => { }, rollbackTarget: target);
        response.ThrowIfFailed();
        if (response.SelectedRelease is { } selection &&
            (selection.ProjectId != config.ProjectId || selection.Environment != target.Environment || selection.Channel != target.Channel ||
             selection.Platform != target.Platform || (target.VersionPolicy == "exact" && selection.Version != target.RequestedVersion)))
            throw new InvalidDataException("Agent backup selection does not match the requested release.");
        var backups = response.RollbackBackups ?? throw new InvalidDataException("Agent did not return the backup list.");
        if (listOnly)
        {
            PrintRollbackList(backups);
            return 0;
        }

        var selected = backups.FirstOrDefault(backup => requested is null || backup.Id == requested);
        if (selected is null) return MissingRollbackBackup(requested);
        var restored = await client.SendStreamingAsync("rollback-backup", config.ProjectId, _ => { },
            selection: response.SelectedRelease, rollbackBackupId: selected.Id);
        restored.ThrowIfFailed();
        if (restored.SelectedRelease != response.SelectedRelease || restored.InstallationCommitted != true)
            throw new InvalidDataException("Agent did not confirm restoration of the selected release.");
        PrintAgentResponse(restored);
        return 0;
    }

    private static void PrintRollbackList(IReadOnlyList<BackupListEntry> backups)
    {
        if (backups.Count == 0)
        {
            Console.WriteLine("No backups found.");
            return;
        }
        Console.WriteLine("Available backups (newest first):");
        foreach (var backup in backups)
            Console.WriteLine($"  {backup.Id}  previous: {backup.PreviousVersion ?? "?"}  updated to: {backup.NewVersion ?? "?"}  created: {backup.CreatedAtUtc ?? "?"}");
    }

    private static int MissingRollbackBackup(string? requested)
    {
        Console.Error.WriteLine(requested is null
            ? "No backups found. Use 'rollback --list' to inspect available backups."
            : "Backup not found. Use 'rollback --list' to see available backups.");
        return 1;
    }

    private static async Task ResolveCatalogForCliAsync(LauncherConfig config, Action<string, string, double?>? log = null,
        DistributionReadRetry? readRetry = null, CancellationToken token = default)
    {
        log ??= (stage, message, percent) =>
            Console.WriteLine(percent.HasValue ? $"[{stage}] {message} ({percent:0}%)" : $"[{stage}] {message}");
        using var httpClient = SecureHttpClientFactory.Create(config, readRetry ??
            new DistributionReadRetry(seconds => log("RateLimitWait", DistributionReadRetry.WaitMessage(seconds), null)));
        await CatalogResolver.ResolveAsync(config, httpClient, log, token, forLocationEdit: false, retryUnavailable: true);
    }

}
