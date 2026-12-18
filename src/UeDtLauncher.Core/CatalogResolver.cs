using System.Net;
using System.Text.Json;

namespace UeDtLauncher;

internal enum CatalogReadPhase { Authenticate, SelectionPolicy, Freshness }

public static class CatalogResolver
{
    internal const string BusyWaitStage = "CatalogBusyWait";
    private const int BusyRetries = 3;
    private static readonly TimeSpan BusyRetryBudget = TimeSpan.FromSeconds(15);

    public static Task ResolveAsync(LauncherConfig config, HttpClient httpClient, Action<string, string, double?>? log = null, CancellationToken cancellationToken = default) =>
        ResolveAsync(config, httpClient, log, cancellationToken, forLocationEdit: false);

    internal static async Task ResolveAsync(LauncherConfig config, HttpClient httpClient, Action<string, string, double?>? log,
        CancellationToken cancellationToken, bool forLocationEdit, bool retryUnavailable = false)
    {
        config.CatalogAuthenticated = false;
        config.AuthenticatedCatalog = null;
        config.SelectedRelease = null;
        if (string.IsNullOrWhiteSpace(config.CatalogUrl))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(config.DistributionServerUrl)) ValidateClientSelection(config);

        log?.Invoke("Catalog", "Downloading release catalog...", 2);
        var catalog = await DownloadCatalogAsync(config, httpClient, log, cancellationToken, retryUnavailable: retryUnavailable);
        DistributionRelease release;
        try { release = SelectRelease(catalog, config); }
        catch { config.CatalogAuthenticated = false; throw; }
        config.ManifestUrl = release.ManifestUrl;
        config.ManifestSignatureUrl = release.ManifestSignatureUrl;
        config.Channel = release.Channel;
        config.Environment = release.Environment;
        config.TargetPlatform = release.Platform;
        config.ResolvedReleaseVersion = release.Version;
        if (!string.IsNullOrWhiteSpace(config.DistributionServerUrl))
            VersionedReleasePaths.Bind(config, new ReleaseSelection(config.ProjectId!, release.Environment, release.Channel, release.Platform, release.Version),
                forLocationEdit);

        log?.Invoke("Catalog", $"Selected {config.ProjectId} {release.Version} / {release.Environment} / {release.Platform} / {release.Channel}", 4);
    }

    internal static async Task<DistributionCatalog> DownloadCatalogAsync(
        LauncherConfig config,
        HttpClient httpClient,
        Action<string, string, double?>? log = null,
        CancellationToken cancellationToken = default,
        Action<CatalogReadPhase>? onPhase = null,
        TimeProvider? timeProvider = null,
        bool recordTrust = true,
        bool retryUnavailable = false)
    {
        config.CatalogAuthenticated = false;
        config.AuthenticatedCatalog = null;
        if (string.IsNullOrWhiteSpace(config.CatalogUrl))
        {
            throw new InvalidOperationException("catalogUrl is required.");
        }

        LauncherConfigValidator.ValidateUrl(config, new Uri(config.CatalogUrl, UriKind.Absolute), "catalog");
        // A later request must not publish its sequence while an earlier response for the
        // same trust file is still in flight. Hold the cross-process lease through verification.
        var clock = timeProvider ?? TimeProvider.System;
        var trustPath = CatalogTrustManager.TrustPath(config);
        using var trustLease = trustPath is null || !recordTrust ? null :
            await CatalogTrustManager.AcquireAsync(config, trustPath, clock, cancellationToken);
        using var deadline = new CancellationTokenSource(CatalogTrustManager.ReadBudget(config), clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try
        {
            return await ReadCatalogAsync(config, httpClient, trustPath, log, onPhase, clock, linked.Token, recordTrust, retryUnavailable);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CatalogTimeoutException("Catalog 연결 또는 조회 시간이 초과됐습니다.", error,
                waitingForResponse: error is DistributionResponseHeadersTimeoutException);
        }
    }

    private static async Task<DistributionCatalog> ReadCatalogAsync(LauncherConfig config, HttpClient httpClient,
        string? trustPath, Action<string, string, double?>? log, Action<CatalogReadPhase>? onPhase, TimeProvider clock,
        CancellationToken cancellationToken, bool recordTrust, bool retryUnavailable)
    {
        var bodyTimeout = SecureHttpClientFactory.RequestTimeout(config);
        var catalogUrl = CatalogRecommendation.RequestUrl(config);
        using var response = retryUnavailable
            ? await GetCatalogWithBusyRetryAsync(httpClient, catalogUrl, log, clock, cancellationToken)
            : await httpClient.GetAsync(catalogUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        HttpFailures.EnsureSuccess(response);
        var catalogJson = await ReadBodyAsync(response, config.Security.MaxCatalogBytes, bodyTimeout, clock, cancellationToken);

        bool signatureVerified;
        onPhase?.Invoke(CatalogReadPhase.Authenticate);
        if (!string.IsNullOrWhiteSpace(config.DistributionServerUrl))
        {
            var envelope = JsonSerializer.Deserialize<DistributionEnvelope>(catalogJson, JsonFiles.Options)
                ?? throw new InvalidDataException("Missing signed distribution catalog.");
            if (config.Security.AuthenticationMode == "request-signature-v1")
            {
                if (response.RequestMessage is null || !response.RequestMessage.Options.TryGetValue(RequestSignatures.ContextKey, out var expected))
                    throw new System.Security.Cryptography.CryptographicException("The catalog request was not authenticated by this client.");
                RequestSignatures.VerifyBinding(envelope, config, expected);
            }
            catalogJson = DistributionEnvelopeVerifier.Verify(envelope, config);
            signatureVerified = true;
        }
        else if (!string.IsNullOrWhiteSpace(config.CatalogSignatureUrl))
        {
            var signatureUri = new Uri(config.CatalogSignatureUrl, UriKind.Absolute);
            LauncherConfigValidator.ValidateUrl(config, signatureUri, "signature");
            using var signature = await httpClient.GetAsync(signatureUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            HttpFailures.EnsureSuccess(signature);
            var document = (await ReadBodyAsync(signature, config.Security.MaxSignatureBytes, bodyTimeout, clock, cancellationToken)).Trim();
            signatureVerified = await DetachedSignatureVerifier.VerifyDocumentAsync(catalogJson, document,
                config.CatalogPublicKeyPath, config, cancellationToken);
        }
        else signatureVerified = false;
        if (!signatureVerified)
        {
            if (config.RequireSignedManifests)
            {
                throw new InvalidOperationException("requireSignedManifests is enabled, but catalogSignatureUrl or catalogPublicKeyPath is not configured.");
            }

            log?.Invoke("Security", "WARNING: catalog signature verification skipped (no signature URL or public key configured).", null);
        }

        var catalog = JsonSerializer.Deserialize<DistributionCatalog>(catalogJson, JsonFiles.Options)
            ?? throw new InvalidOperationException("Release catalog JSON was empty or invalid.");
        if (catalog.Projects is null || catalog.Projects.Any(project => project?.Releases is null ||
            project.Releases.Any(release => release?.AllowedClientProfiles is null)))
            throw new InvalidDataException("Release catalog projects or releases are invalid.");
        onPhase?.Invoke(CatalogReadPhase.SelectionPolicy);
        CatalogRecommendation.Validate(catalog.SelectionPolicy);
        onPhase?.Invoke(CatalogReadPhase.Freshness);
        if (trustPath is not null)
            await CatalogTrustManager.ValidateTrustAsync(config, catalog, trustPath, cancellationToken, recordTrust);
        cancellationToken.ThrowIfCancellationRequested();
        config.CatalogAuthenticated = signatureVerified;
        config.AuthenticatedCatalog = signatureVerified ? catalog : null;
        return catalog;
    }

    private static async Task<HttpResponseMessage> GetCatalogWithBusyRetryAsync(HttpClient http, string url,
        Action<string, string, double?>? log, TimeProvider clock, CancellationToken token)
    {
        var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return response;

        var started = clock.GetTimestamp();
        using var budget = new CancellationTokenSource(BusyRetryBudget, clock);
        using var retryToken = CancellationTokenSource.CreateLinkedTokenSource(token, budget.Token);
        try
        {
            for (var retry = 0; retry < BusyRetries; retry++)
            {
                using (response)
                {
                    var baseline = TimeSpan.FromSeconds(1 << retry);
                    var serverDelay = DistributionReadRetry.ReadDelay(response, clock.GetUtcNow());
                    if (serverDelay is { } minimum && minimum > baseline) baseline = minimum;
                    var delay = baseline + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 401));
                    if (delay >= BusyRetryBudget - clock.GetElapsedTime(started)) break;
                    token.ThrowIfCancellationRequested();
                    log?.Invoke(BusyWaitStage, $"서버가 잠시 바쁩니다. 약 {Math.Ceiling(delay.TotalSeconds):0}초 뒤 목록을 다시 확인합니다.", null);
                    await Task.Delay(delay, clock, retryToken.Token);
                }
                response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, retryToken.Token);
                if (response.StatusCode != HttpStatusCode.ServiceUnavailable) return response;
            }
            response.Dispose();
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !token.IsCancellationRequested) { }
        token.ThrowIfCancellationRequested();
        throw new HttpStatusFailureException("server-unavailable", HttpStatusCode.ServiceUnavailable);
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, int maxBytes, TimeSpan timeout,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        try { return await SecureHttpClientFactory.ReadBoundedStringAsync(response, maxBytes, linked.Token); }
        catch (OperationCanceledException error) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new CatalogTimeoutException("Catalog 응답 본문을 받는 시간이 초과됐습니다.", error, waitingForResponse: true);
        }
    }

    internal static DistributionRelease SelectRelease(DistributionCatalog catalog, LauncherConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.ProjectId))
        {
            throw new InvalidOperationException("projectId is required when catalogUrl is configured.");
        }

        var project = catalog.Projects.FirstOrDefault(project => string.Equals(project.ProjectId, config.ProjectId, StringComparison.OrdinalIgnoreCase));
        if (project is null)
        {
            throw new InvalidOperationException($"Project was not found in catalog: {config.ProjectId}");
        }

        var matched = project.Releases
            .Where(release => string.Equals(release.Platform, config.TargetPlatform, StringComparison.OrdinalIgnoreCase))
            .Where(release => string.Equals(release.Environment, config.Environment, StringComparison.OrdinalIgnoreCase))
            .Where(release => string.Equals(release.Channel, config.Channel, StringComparison.OrdinalIgnoreCase))
            .Where(release => release.AllowedClientProfiles.Any(profile => string.Equals(profile, config.ClientProfile, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (matched.Count == 0)
        {
            throw new InvalidOperationException(BuildNoMatchMessage(project, config));
        }

        if (string.Equals(config.VersionPolicy, "exact", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(config.RequestedVersion))
            {
                throw new InvalidOperationException("requestedVersion is required when versionPolicy is exact.");
            }

            var exact = matched.FirstOrDefault(release => string.Equals(release.Version, config.RequestedVersion, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;

            var available = string.Join(", ", matched.Select(r => r.Version).Distinct(StringComparer.OrdinalIgnoreCase));
            throw new InvalidOperationException(
                $"No release with version '{config.RequestedVersion}' for {config.ProjectId} ({config.Environment}/{config.Channel}/{config.TargetPlatform}). Available versions: {available}.");
        }

        return CatalogRecommendation.Find(catalog.SelectionPolicy, matched.OrderByDescending(release => VersionKey.Parse(release.Version)), r => r.IsLatest)
            ?? throw new NoPromotedReleaseException();
    }

    private static string BuildNoMatchMessage(DistributionProject project, LauncherConfig config)
    {
        var lines = new List<string>
        {
            $"No release in catalog matched this client.",
            $"Requested: project='{config.ProjectId}' platform='{config.TargetPlatform}' environment='{config.Environment}' channel='{config.Channel}' profile='{config.ClientProfile}'."
        };

        if (project.Releases.Count == 0)
        {
            lines.Add($"Project '{project.ProjectId}' has no releases in the catalog yet.");
            return string.Join(" ", lines);
        }

        lines.Add($"Available releases for '{project.ProjectId}' ({project.Releases.Count}):");
        foreach (var r in project.Releases)
        {
            lines.Add($"  - version={r.Version} platform={r.Platform} environment={r.Environment} channel={r.Channel} profiles=[{string.Join(",", r.AllowedClientProfiles)}] isLatest={(r.IsLatest ? "true" : "false")}");
        }

        // If some release differs from the request in exactly one dimension, point right at it —
        // this is the common "windows-64 vs windows-x64" typo case.
        foreach (var r in project.Releases)
        {
            var diffs = new List<string>();
            if (!string.Equals(r.Platform, config.TargetPlatform, StringComparison.OrdinalIgnoreCase)) diffs.Add($"platform (catalog '{r.Platform}' vs requested '{config.TargetPlatform}')");
            if (!string.Equals(r.Environment, config.Environment, StringComparison.OrdinalIgnoreCase)) diffs.Add($"environment (catalog '{r.Environment}' vs requested '{config.Environment}')");
            if (!string.Equals(r.Channel, config.Channel, StringComparison.OrdinalIgnoreCase)) diffs.Add($"channel (catalog '{r.Channel}' vs requested '{config.Channel}')");
            if (!r.AllowedClientProfiles.Any(p => string.Equals(p, config.ClientProfile, StringComparison.OrdinalIgnoreCase))) diffs.Add($"profile ('{config.ClientProfile}' not in [{string.Join(",", r.AllowedClientProfiles)}])");
            if (diffs.Count == 1)
            {
                lines.Add($"Hint: version {r.Version} matches except {diffs[0]}. These strings must match exactly.");
                break;
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    internal static void ValidateClientSelection(LauncherConfig config)
    {
        if (string.Equals(config.ClientProfile, "general", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.Equals(config.TargetPlatform, "windows-x64", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(config.TargetPlatform, "linux-x64", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("General users are allowed to use only windows-x64 or linux-x64 releases.");
            }

            if (!string.Equals(config.Environment, "prod", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("General users are allowed to use only prod releases.");
            }

            if (!string.Equals(config.Channel, "stable", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("General users are allowed to use only stable releases.");
            }

            if (!string.Equals(config.VersionPolicy, "latest", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("General users are allowed to use only latest release policy.");
            }
        }
    }

    private readonly record struct VersionKey(int Major, int Minor, int Patch, string Raw) : IComparable<VersionKey>
    {
        public static VersionKey Parse(string raw)
        {
            var cleaned = raw.Trim().TrimStart('v', 'V');
            var main = cleaned.Split('-', '+')[0];
            var parts = main.Split('.');
            return new VersionKey(ParsePart(parts, 0), ParsePart(parts, 1), ParsePart(parts, 2), raw);
        }

        public int CompareTo(VersionKey other)
        {
            var major = Major.CompareTo(other.Major);
            if (major != 0) return major;
            var minor = Minor.CompareTo(other.Minor);
            if (minor != 0) return minor;
            var patch = Patch.CompareTo(other.Patch);
            if (patch != 0) return patch;
            return string.Compare(Raw, other.Raw, StringComparison.OrdinalIgnoreCase);
        }

        private static int ParsePart(string[] parts, int index)
        {
            if (index >= parts.Length) return 0;
            return int.TryParse(parts[index], out var value) ? value : 0;
        }
    }
}
