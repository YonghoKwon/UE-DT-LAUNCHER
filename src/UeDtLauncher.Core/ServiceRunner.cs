namespace UeDtLauncher;

/// <summary>Read/check loop with explicit quiescence. No guessed process termination or automatic version handoff.</summary>
public static class ServiceRunner
{
    public static Task<int> RunAsync(string configPath, int? intervalSecondsOverride, bool once, CancellationToken cancellationToken) =>
        RunAsync(configPath, intervalSecondsOverride, once, cancellationToken, validateDisplay: null);

    internal static async Task<int> RunAsync(string configPath, int? intervalSecondsOverride, bool once,
        CancellationToken cancellationToken, Action<LauncherConfig>? validateDisplay, string? registrationDirectory = null)
    {
        var bootstrap = await LauncherPaths.LoadResolvedAsync(configPath, cancellationToken, false, validateDisplay);
        var logger = new FileLogger(bootstrap.LogDir, bootstrap, configPath, registrationDirectory: registrationDirectory);
        var interval = TimeSpan.FromSeconds(Math.Max(15, intervalSecondsOverride ?? bootstrap.ServiceMode?.IntervalSeconds ?? 300));
        var exit = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var config = await LauncherPaths.LoadResolvedAsync(configPath, cancellationToken, false, validateDisplay);
                await TickAsync(config, logger, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.Log("Service", DiagnosticRedactor.Redact(ex.Message)); Console.WriteLine("[Service] " + DiagnosticRedactor.Redact(ex.Message)); exit = 1; }
            if (once) break;
            try { await Task.Delay(interval, cancellationToken); } catch (OperationCanceledException) { break; }
        }
        return once ? exit : 0;
    }

    public static Task<int> RunOnceAsync(LauncherConfig config, CancellationToken token) =>
        RunOnceAsync(config, token, configPath: null, managedLogRoot: null);

    internal static async Task<int> RunOnceAsync(LauncherConfig config, CancellationToken token,
        string? configPath, string? managedLogRoot)
    {
        var logger = new FileLogger(config.LogDir, config, configPath, managedDefault: managedLogRoot);
        try { await TickAsync(config, logger, token); return 0; }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { logger.Log("Service", DiagnosticRedactor.Redact(ex.Message)); return 1; }
    }
    private static async Task TickAsync(LauncherConfig config, FileLogger logger, CancellationToken token)
    {
        var service = config.ServiceMode ?? new ServiceModeConfig();
        ValidateServiceConfig(service);
        var readRetry = new DistributionReadRetry(seconds => logger.Log("RateLimitWait", DistributionReadRetry.WaitMessage(seconds)));
        using var http = SecureHttpClientFactory.Create(config, readRetry);
        await CatalogResolver.ResolveAsync(config, http, cancellationToken: token);
        var remote = await ManifestDownloader.DownloadAsync(config, http, cancellationToken: token);
        using var serviceGate = RuntimeServiceState.Lock(config);
        using var generation = config.PortableConfigGeneration?.OpenCurrent();
        RuntimeStore.RequireQuiescent(config);
        RuntimeServiceState.RequireSelection(config, remote.Manifest.Version);
        config.LaunchAfterUpdate = false; config.RepairMode = false;
        string? backup;
        using (var engine = new LauncherEngine(config, null, logger, echoToConsole: true, httpClient: null, readRetry))
        using (var prepared = await engine.PrepareAsync(token))
        {
            if (prepared.RemoteManifest.Version != remote.Manifest.Version) throw new InvalidDataException("Service release changed during preparation.");
            backup = await engine.CommitPreparedAsync(prepared, token);
        }
        if (!service.AutoRestartApp) return;
        RuntimeServiceState.Starting(config, backup); // Durable barrier before any payload can start.
        try
        {
            // This helper runs as the same service account and owns service runtime state.
            // Do not self-call IPC while the Agent is servicing service-run.
            _ = await RuntimeLauncher.LaunchServiceAsync(config, token);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(service.StartupGraceSeconds, 0, 300)), token);
            if (RuntimeStore.Observe(config).State != RuntimeState.Running) throw new ServiceHealthCheckException("Application did not remain running.");
            if (!string.IsNullOrWhiteSpace(service.HealthCheckUrl))
            {
                using var health = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Clamp(service.HealthCheckTimeoutSeconds, 1, 900)) };
                using var response = await health.GetAsync(service.HealthCheckUrl, token);
                if (!response.IsSuccessStatusCode) throw new ServiceHealthCheckException("Health check failed; manual recovery is required.");
            }
            RuntimeServiceState.Healthy(config);
            logger.Log("Service", "Supervised service application started. Active runtimes block installation changes.");
        }
        catch
        {
            RuntimeServiceState.RecordFailure(config, backup);
            // Never restore files or restart another app while runtime status might be active/unknown.
            throw;
        }
    }

    internal static bool IsUpdateAvailable(InstallState? state, string remoteVersion) =>
        state is null || !string.Equals(state.Version, remoteVersion, StringComparison.OrdinalIgnoreCase);

    internal static void ValidateServiceConfig(ServiceModeConfig service)
    {
        if (string.IsNullOrWhiteSpace(service.HealthCheckUrl)) return;
        if (!Uri.TryCreate(service.HealthCheckUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("serviceMode.healthCheckUrl must be an absolute HTTP(S) URL.");
    }
}
internal sealed class ServiceHealthCheckException : Exception
{
    internal ServiceHealthCheckException(string message, Exception? innerException = null) : base(message, innerException) { }
}
