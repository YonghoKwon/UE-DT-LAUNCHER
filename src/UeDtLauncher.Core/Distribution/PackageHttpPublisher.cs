using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;

namespace UeDtLauncher;

public static class PackageHttpPublisher
{
    public static async Task<UploadStatusReceipt> SendAsync(LauncherConfig config, string id, string zipPath, string sidecarPath,
        Action<int, int>? progress = null, CancellationToken token = default)
    {
        var origin = RequestSignatures.Origin(new Uri(config.DistributionServerUrl!, UriKind.Absolute));
        var prefix = UploadProtocol.Prefix + id + "/";
        if (UploadProtocol.Parse("GET", prefix + "status") is null) throw new InvalidDataException("Invalid upload ID.");
        var (sidecar, release, count) = await PackageInputException.RunAsync(zipPath, async () =>
        {
            var document = await SidecarPackageValidator.ReadDocumentAsync(sidecarPath, token);
            var metadata = SidecarPackageValidator.Parse(document);
            if (new FileInfo(zipPath).Length != metadata.PackageSize ||
                !await Hashing.Sha256MatchesAsync(zipPath, metadata.PackageSha256, token))
                throw new InvalidDataException("저장된 ZIP의 크기 또는 SHA-256이 release.json과 다릅니다.");
            var chunkCount = (metadata.PackageSize - 1) / UploadProtocol.ChunkBytes + 1;
            if (chunkCount > UploadProtocol.MaxChunks) throw new InvalidDataException("패키지가 HTTP 전송 크기 상한을 넘습니다.");
            return (document, metadata, (int)chunkCount);
        });
        using var client = SecureHttpClientFactory.CreateForUpload(config);

        async Task<UploadStatusReceipt?> Request(HttpMethod method, string suffix, byte[]? data = null, bool allowMissing = false)
        {
            for (var attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(method, origin + prefix + suffix);
                if (data is not null)
                {
                    request.Content = new ByteArrayContent(data);
                    request.Content.Headers.ContentLength = data.LongLength;
                }
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return null;
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 5)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                    continue;
                }
                HttpFailures.EnsureSuccess(response);
                if (response.RequestMessage is not { } sent || !sent.Options.TryGetValue(RequestSignatures.ContextKey, out var proof))
                    throw new CryptographicException("Upload response lacks the request binding context.");
                var text = await SecureHttpClientFactory.ReadBoundedStringAsync(response, 4 * 1024 * 1024, token);
                var envelope = JsonSerializer.Deserialize<SignedUploadStatus>(text, JsonFiles.Options)
                    ?? throw new InvalidDataException("Missing upload response.");
                var signature = JsonSerializer.Deserialize<DetachedSignatureEnvelope>(envelope.Signature, JsonFiles.Options)
                    ?? throw new CryptographicException("Missing upload response signature.");
                if (signature.SchemaVersion != 2 || signature.Algorithm != "ECDSA-P256-SHA256")
                    throw new CryptographicException("Invalid upload signature profile.");
                var trusted = config.Security.TrustedSigningKeys.SingleOrDefault(key => key.KeyId == signature.KeyId)
                    ?? throw new SigningKeyMismatchException();
                using var verifier = DeviceAuthenticationDiagnostics.OpenPublicationKey(trusted);
                ManifestSignatureVerifier.Verify(UploadProtocol.Binding(proof, envelope.Payload), signature.Signature, verifier);
                var receipt = JsonSerializer.Deserialize<UploadStatusReceipt>(envelope.Payload, JsonFiles.Options)
                    ?? throw new InvalidDataException("Missing upload receipt.");
                if (receipt.Id != id || receipt.SidecarDigest != UploadProtocol.Digest(sidecar) || receipt.Received is null || receipt.Received.Count > count)
                    throw new InvalidDataException("Upload receipt differs from the request.");
                return receipt;
            }
        }

        var status = await Request(HttpMethod.Get, "status", allowMissing: true)
            ?? (await Request(HttpMethod.Put, "start", sidecar))!;
        var deadline = System.Diagnostics.Stopwatch.StartNew();
        async Task<UploadStatusReceipt> Poll()
        {
            if (deadline.Elapsed > TimeSpan.FromMinutes(30)) throw new TimeoutException("Upload status is still pending. Resume the saved work to query it.");
            await Task.Delay(TimeSpan.FromSeconds(1), token);
            return (await Request(HttpMethod.Get, "status"))!;
        }
        while (status.State == "preparing") status = await Poll();
        if (status.State == "receiving")
        {
            var received = new bool[count];
            var last = -1;
            foreach (var range in status.Received)
            {
                if (range is null || range.Start <= last || range.End < range.Start || range.End >= count)
                    throw new InvalidDataException("Invalid received chunk ranges.");
                Array.Fill(received, true, range.Start, range.End - range.Start + 1);
                last = range.End;
            }
            await using var source = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous);
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (received[index]) continue;
                var offset = (long)index * UploadProtocol.ChunkBytes;
                var part = new byte[(int)Math.Min(UploadProtocol.ChunkBytes, release.PackageSize - offset)];
                source.Position = offset;
                await source.ReadExactlyAsync(part, token);
                _ = await Request(HttpMethod.Put, "chunks/" + index.ToString(CultureInfo.InvariantCulture), part);
                progress?.Invoke(index + 1, count);
            }
            status = (await Request(HttpMethod.Put, "complete", []))!;
            deadline.Restart();
        }
        while (status.State is "preparing" or "verifying" or "moving" ||
            status.State == "submitted" && status.IntakeState is null or "waiting" or "validating" or "publishing")
            status = await Poll();
        return status;
    }
}
