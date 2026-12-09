using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

internal enum AutomaticUpdateStatus
{
    Updated, NotInstalled, Current, Disabled, Running, RuntimeUnknown, Transition,
    InstallationChanged, RecommendationChanged, UserFiles, Service, RetryPending, Stopped, Cancelled
}

internal sealed class AutomaticUpdateDeferredException(AutomaticUpdateStatus status) : InvalidOperationException
{
    internal AutomaticUpdateStatus Status { get; } = status;
}

internal static class AutomaticUpdateLease
{
    internal static SingleInstanceLock Acquire(string path)
    {
        SafePath.EnsureNoReparsePoints(Path.GetPathRoot(path)!, path);
        return SingleInstanceLock.TryAcquire(path, out var lease, distinguishContention: true)
            ? lease!
            : throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.Transition);
    }
}

public sealed partial class LauncherEngine
{
    internal const int AutomaticUpdateAttemptLimit = 3;
    private sealed record AutomaticUpdateAttempts(int Attempts, DateTimeOffset? RetryAtUtc = null);
    private sealed record AutomaticUpdate(ReleaseSelection Recommendation, Func<bool> Enabled,
        IReadOnlyList<(LauncherConfig Config, InstallationMutationLease Lease)> Sources, ReleaseSelection? SimpleSource = null);
    private AutomaticUpdate? _automaticUpdate;
    private bool _automaticTransfer;
    private bool UsesAutomaticTransfer => _automaticUpdate is not null || _automaticTransfer;
    private TimeSpan AutomaticBodyTimeout => TimeSpan.FromSeconds(Math.Clamp(_config.HttpTimeoutSeconds, 10, 120));
    private TimeSpan? ManifestBodyTimeout => UsesAutomaticTransfer ? AutomaticBodyTimeout : null;

    // A tray observation only makes a project eligible to be checked here. The
    // current registration and installation are verified again under the leases.
    internal async Task<AutomaticUpdateStatus> RunAutomaticUpdateAsync(ReleaseSelection expected, Func<bool> enabled,
        CancellationToken token)
    {
        if (_config.IsManagedDeployment || _config.TargetPlatform != "windows-x64" ||
            _config.PortableConfigGeneration is null || string.IsNullOrWhiteSpace(_config.DistributionServerUrl) ||
            Same(expected.ProjectId, PortableLauncherUpdate.Project) ||
            _config.ProjectId != expected.ProjectId || _config.Environment != expected.Environment ||
            _config.Channel != expected.Channel || _config.TargetPlatform != expected.Platform)
            return AutomaticUpdateStatus.Disabled;

        expected.Validate();
        var sources = new List<(LauncherConfig Config, InstallationMutationLease Lease)>();
        try
        {
            using var registration = _config.PortableConfigGeneration.OpenCurrent();
            using var track = RuntimeServiceState.LockAutomatic(_config);
            if (!enabled()) return AutomaticUpdateStatus.Disabled;
            if (RuntimeServiceState.RequiresManualUpdate(_config)) return AutomaticUpdateStatus.Service;

            var attemptPath = RuntimeServiceState.AutomaticUpdateStatePath(_config, expected);
            var retry = ReadAutomaticAttempts(attemptPath);
            var count = retry.Attempts;
            if (count >= AutomaticUpdateAttemptLimit) return AutomaticUpdateStatus.Stopped;
            if (retry.RetryAtUtc > DateTimeOffset.UtcNow) return AutomaticUpdateStatus.RetryPending;

            // Persist before doing network or installation work. An interrupted process
            // still consumes an attempt and cannot enter an unbounded restart loop.
            WriteAutomaticAttempts(attemptPath, count + 1);
            _automaticUpdate = new(expected, enabled, sources);
            try
            {
                _config.VersionPolicy = "latest";
                _config.RequestedVersion = null;
                _config.RepairMode = false;
                _config.LaunchAfterUpdate = false;
                _config.ConfirmSimpleFiles = null;
                await ResolveAutomaticRecommendationAsync(_config, token);
                if (_config.SimpleLayout is { } simple)
                {
                    RequireNoAutomaticTransition(_config);
                    var installed = simple.ReadInstallation(simple.Root);
                    if (installed is null) return RestoreBudget(AutomaticUpdateStatus.NotInstalled);
                    if (installed.Release == expected) return RestoreBudget(AutomaticUpdateStatus.Current);
                    if (installed.Release with { Version = expected.Version } != expected)
                        return RestoreBudget(AutomaticUpdateStatus.InstallationChanged);
                    _automaticUpdate = _automaticUpdate with { SimpleSource = installed.Release };
                    await RunSimpleUnderServiceLockAsync(simple, token);
                }
                else
                {
                    RequireNoAutomaticTransition(_config);
                    if (await HasBoundInstallationAsync(_config, token)) return RestoreBudget(AutomaticUpdateStatus.Current);
                    var installed = false;
                    foreach (var source in AutomaticSourceConfigurations(_config))
                    {
                        token.ThrowIfCancellationRequested();
                        sources.Add((source, InstallationMutationLease.AcquireAutomatic(source)));
                        RequireNoAutomaticTransition(source);
                        installed |= await HasBoundInstallationAsync(source, token);
                    }
                    if (!installed) return RestoreBudget(AutomaticUpdateStatus.NotInstalled);
                    using var prepared = await PrepareAsync(token);
                    await CommitPreparedAsync(prepared, token);
                }
                return RestoreBudget(AutomaticUpdateStatus.Updated, 0);
            }
            catch (Exception) when (InstallationCommitted)
            {
                // An apply already committed. A later housekeeping error cannot
                // make the installation eligible to apply again.
                return AutomaticUpdateStatus.Updated;
            }
            catch (AutomaticUpdateDeferredException error) { return RestoreBudget(error.Status); }
            catch (RuntimeBlockedException error)
            {
                return RestoreBudget(error.Observation.State switch
                {
                    RuntimeState.Running => AutomaticUpdateStatus.Running,
                    RuntimeState.LaunchPending => AutomaticUpdateStatus.Transition,
                    _ => AutomaticUpdateStatus.RuntimeUnknown
                });
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return RestoreBudget(AutomaticUpdateStatus.Cancelled, AutomaticUpdateAttemptLimit);
            }
            catch (Exception error) when (MayRetryAutomaticUpdate(error, token))
            {
                if (HttpFailures.RetryAfter(error) is { } delay)
                    WriteAutomaticAttempts(attemptPath, count + 1, DateTimeOffset.UtcNow.AddSeconds(delay));
                return count + 1 < AutomaticUpdateAttemptLimit ? AutomaticUpdateStatus.RetryPending : AutomaticUpdateStatus.Stopped;
            }
            catch (Exception error) when (IsAutomaticUpdateFailure(error))
            {
                return RestoreBudget(AutomaticUpdateStatus.Stopped, AutomaticUpdateAttemptLimit);
            }

            AutomaticUpdateStatus RestoreBudget(AutomaticUpdateStatus status, int? attempts = null)
            {
                WriteAutomaticAttempts(attemptPath, attempts ?? count);
                return status;
            }
        }
        catch (AutomaticUpdateDeferredException error) { return error.Status; }
        catch (RuntimeBlockedException) { return AutomaticUpdateStatus.Service; }
        finally
        {
            foreach (var (_, lease) in sources) lease.Dispose();
            _automaticUpdate = null;
        }
    }

    private async Task ResolveAutomaticRecommendationAsync(LauncherConfig config, CancellationToken token)
    {
        try { await CatalogResolver.ResolveAsync(config, _httpClient, log: null, token, forLocationEdit: false, waitForTrust: false); }
        catch (NoPromotedReleaseException)
        { throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.RecommendationChanged); }
        catch (CatalogTrustBusyException)
        { throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.Transition); }
        if (!config.CatalogAuthenticated)
            throw new CryptographicException("An authenticated recommendation is required for automatic updates.");
        var expected = _automaticUpdate!.Recommendation;
        if (config.SelectedRelease != expected || config.AuthenticatedCatalog!.Projects
            .Where(project => Same(project.ProjectId, expected.ProjectId))
            .SelectMany(project => project.Releases)
            .Count(release => release.IsLatest && Same(release.Environment, expected.Environment) &&
                Same(release.Channel, expected.Channel) && Same(release.Platform, expected.Platform) &&
                release.AllowedClientProfiles.Contains(config.ClientProfile, StringComparer.OrdinalIgnoreCase)) != 1)
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.RecommendationChanged);
    }

    private void RequireAutomaticSignature(ManifestDocument manifest)
    {
        if (_automaticUpdate is not { Recommendation: var expected }) return;
        if (!manifest.SignatureVerified)
            throw new CryptographicException("A signed manifest is required for automatic updates.");
        if (!Same(manifest.Manifest.AppId, expected.ProjectId) || !Same(manifest.Manifest.Version, expected.Version) ||
            !Same(manifest.Manifest.Platform, expected.Platform) || !Same(manifest.Manifest.Channel, expected.Channel))
            throw new InvalidDataException("The signed manifest does not match the automatic recommendation.");
    }

    private async Task ReauthorizeAutomaticUpdateAsync(string preparedManifest, CancellationToken token)
    {
        var current = _config.CopyForSimpleWork();
        await ResolveAutomaticRecommendationAsync(current, token);
        var manifest = await ManifestDownloader.DownloadAsync(current, _httpClient, cancellationToken: token,
            bodyTimeout: ManifestBodyTimeout);
        RequireAutomaticSignature(manifest);
        if (!string.Equals(manifest.Json, preparedManifest, StringComparison.Ordinal))
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.RecommendationChanged);
        var manifestUrl = current.ManifestUrl;
        var signatureUrl = current.ManifestSignatureUrl;
        if (RuntimeServiceState.RequiresManualUpdate(_config))
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.Service);
        if (_automaticUpdate!.SimpleSource is null)
        {
            var installed = false;
            foreach (var (source, lease) in _automaticUpdate.Sources)
            {
                lease.Validate(source);
                RequireNoAutomaticTransition(source);
                installed |= await HasBoundInstallationAsync(source, token);
            }
            if (!installed) throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.InstallationChanged);
        }
        await ResolveAutomaticRecommendationAsync(current, token);
        if (current.ManifestUrl != manifestUrl || current.ManifestSignatureUrl != signatureUrl)
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.RecommendationChanged);
        if (!_automaticUpdate.Enabled()) throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.Disabled);
        token.ThrowIfCancellationRequested();
    }

    internal static bool HasAutomaticUpdateSource(LauncherConfig config)
    {
        if (!config.CatalogAuthenticated || config.SelectedRelease is not { } selection) return false;
        if (config.SimpleLayout is { } simple)
            return simple.ReadInstallation(simple.Root) is { } live && live.Release != selection;
        if (File.Exists(config.InstalledManifestPath)) return false;
        return AutomaticSourceConfigurations(config).Any(source => File.Exists(source.InstalledManifestPath));
    }

    private static IEnumerable<LauncherConfig> AutomaticSourceConfigurations(LauncherConfig target)
    {
        var selected = target.SelectedRelease!;
        var track = SafePath.ResolveInsideChecked(target.StateRootDir,
            string.Join('/', selected.ProjectId, selected.Environment, selected.Channel));
        if (!Directory.Exists(track)) yield break;
        var versions = Directory.EnumerateDirectories(track).Take(257).ToArray();
        if (versions.Length > 256) throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.InstallationChanged);
        foreach (var directory in versions)
        {
            var version = Path.GetFileName(directory);
            if (Same(version, selected.Version)) continue;
            var selection = selected with { Version = version };
            selection.Validate();
            var source = target.CopyForSimpleWork();
            VersionedReleasePaths.Bind(source, selection);
            if (File.Exists(source.InstalledManifestPath) || File.Exists(source.InstallStatePath) ||
                File.Exists(RuntimeStore.RecordPath(source)) || File.Exists(UpdateTransactionManager.JournalPath(source)) ||
                Directory.Exists(source.InstallDir))
                yield return source;
        }
    }

    private static async Task<bool> HasBoundInstallationAsync(LauncherConfig config, CancellationToken token)
    {
        SafePath.EnsureNoReparsePoints(config.StateRootDir, config.InstalledManifestPath);
        SafePath.EnsureNoReparsePoints(config.StateRootDir, config.InstallStatePath);
        if (!File.Exists(config.InstalledManifestPath) && !File.Exists(config.InstallStatePath)) return false;
        var selection = config.SelectedRelease!;
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(config.InstalledManifestPath, token);
        var state = await JsonFiles.ReadAsync<InstallState>(config.InstallStatePath, token);
        ValidateManifest(manifest);
        if (!Same(manifest.AppId, selection.ProjectId) || !Same(manifest.Version, selection.Version) ||
            !Same(manifest.Platform, selection.Platform) || !Same(manifest.Channel, selection.Channel) ||
            !Same(state.Version, selection.Version) || !Same(state.Channel, selection.Channel) ||
            !Same(state.Environment, selection.Environment) || !Same(state.Platform, selection.Platform) ||
            state.ManifestSha256 is not { Length: 64 } digest || !digest.All(char.IsAsciiHexDigit) ||
            !File.Exists(SafePath.ResolveInsideChecked(config.InstallDir, manifest.EntryPoint)))
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.InstallationChanged);
        return true;
    }

    private static void RequireNoAutomaticTransition(LauncherConfig config)
    {
        if (File.Exists(UpdateTransactionManager.JournalPath(config)))
            throw new AutomaticUpdateDeferredException(AutomaticUpdateStatus.Transition);
    }

    private static AutomaticUpdateAttempts ReadAutomaticAttempts(string path)
    {
        using var snapshot = RuntimeStatePersistence.ReadSnapshot(path);
        if (snapshot is null) return new(0);
        RuntimeStore.RequireFields(snapshot.RootElement, "attempts");
        var retry = snapshot.RootElement.Deserialize<AutomaticUpdateAttempts>(JsonFiles.Options);
        return retry is { Attempts: >= 0 and <= AutomaticUpdateAttemptLimit }
            ? retry : new(AutomaticUpdateAttemptLimit);
    }

    private static void WriteAutomaticAttempts(string path, int count, DateTimeOffset? retryAtUtc = null) =>
        RuntimeStatePersistence.WriteSnapshot(path, new AutomaticUpdateAttempts(count, retryAtUtc));

    internal static bool IsAutomaticUpdateFailure(Exception error) =>
        error is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or
        HttpRequestException or CryptographicException or JsonException or ArgumentException or FormatException or
        NotSupportedException or System.ComponentModel.Win32Exception or System.Security.SecurityException or
        System.Security.Authentication.AuthenticationException or TimeoutException;

    private static bool MayRetryAutomaticUpdate(Exception error, CancellationToken token)
    {
        if (token.IsCancellationRequested || IsAutomaticAuthorizationOrSignatureFailure(error)) return false;
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is InvalidDataException or FormatException)
                return false;
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is CatalogTimeoutException or DistributionBodyTimeoutException or OperationCanceledException or
                HttpRequestException { StatusCode: null or
                HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError })
                return true;
        return false;
    }

    private static bool IsAutomaticAuthorizationOrSignatureFailure(Exception error)
    {
        for (Exception? cause = error; cause is not null; cause = cause.InnerException)
            if (cause is UnauthorizedAccessException or System.Security.SecurityException or CryptographicException or
                System.Security.Authentication.AuthenticationException or DeviceAuthenticationException ||
                cause is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError } ||
                cause is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
                return true;
        return false;
    }

    private static bool Same(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
