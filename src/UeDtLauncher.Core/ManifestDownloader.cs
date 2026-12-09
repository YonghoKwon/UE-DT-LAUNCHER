using System.Text.Json;

namespace UeDtLauncher;

internal sealed record ManifestDocument(LauncherManifest Manifest, string Json, bool SignatureVerified = false,
    string? SignatureDocument = null);

internal static class ManifestDownloader
{
    internal static async Task<ManifestDocument> DownloadAsync(
        LauncherConfig config,
        HttpClient httpClient,
        Action<string, string, double?>? log = null,
        CancellationToken cancellationToken = default,
        TimeSpan? bodyTimeout = null)
    {
        LauncherConfigValidator.ValidateUrl(config, new Uri(config.ManifestUrl, UriKind.Absolute), "manifest");
        var json = await SecureHttpClientFactory.GetBoundedStringAsync(
            httpClient,
            config.ManifestUrl,
            config.Security.MaxManifestBytes,
            cancellationToken, bodyTimeout);
        var signature = await DetachedSignatureVerifier.ReadVerifiedDocumentAsync(json, config.ManifestSignatureUrl,
            config.ManifestPublicKeyPath, config, httpClient, cancellationToken, bodyTimeout);
        if (signature is null)
        {
            if (config.RequireSignedManifests)
            {
                throw new InvalidOperationException(
                    "requireSignedManifests is enabled, but manifestSignatureUrl or manifestPublicKeyPath is not configured.");
            }

            log?.Invoke(
                "Security",
                "WARNING: manifest signature verification skipped (no signature URL or public key configured).",
                null);
        }

        var manifest = JsonSerializer.Deserialize<LauncherManifest>(json, JsonFiles.Options)
                       ?? throw new InvalidOperationException("Remote manifest JSON was empty or invalid.");
        LauncherEngine.ValidateManifest(manifest, config);
        return new ManifestDocument(manifest, json, signature is not null, signature);
    }
}
