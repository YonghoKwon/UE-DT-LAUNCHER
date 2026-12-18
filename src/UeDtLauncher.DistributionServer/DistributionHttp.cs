using System.Net;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Http.Features;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

public static class DistributionHttp
{
    public static async Task RunAsync(IntakeStore store)
    {
        PruneOfflineProjectAssets(store);
        await using var app = CreateApplication(store);
        var scanner = Task.Run(() => UploadStatusScanner.RunAsync(store,
            error => app.Logger.LogWarning("업로드 상태 파일을 갱신할 수 없습니다. 서버 상태 폴더를 확인하세요. ({ErrorType})",
                error.GetType().Name),
            diagnostic => app.Logger.LogWarning("{ErrorType} {Operation} support ID {SupportId}",
                IntakeScanDiagnostic.ErrorType, diagnostic.Operation, diagnostic.SupportId),
            app.Lifetime.ApplicationStopping));
        await app.RunAsync(); await scanner;
    }

    private static void PruneOfflineProjectAssets(IntakeStore store)
    {
        if (!Directory.Exists(store.Authority.DataPath(ProjectImage.Directory))) return;
        DistributionMaintenanceLease lease;
        try { lease = DistributionMaintenanceLease.Acquire(store.Root, exclusive: true, create: false); }
        catch (IOException) { return; } // Active workers keep their snapshot until the next offline startup.
        using (lease)
        {
            ReleaseRetention.RejectPending(store.Root);
            store.Catalog.PruneProjectAssets(lease);
        }
    }

    public static WebApplication CreateApplication(IntakeStore store)
        =>CreateApplicationCore(store,null);
    internal sealed class TestHooks
    {
        internal Func<HttpContext, Task>? BeforeFile;
        internal TimeProvider? Clock;
        internal Action<long>? AfterCatalogSnapshotRead;
        internal Action<string>? UploadBoundary;
        internal Func<string, DeviceAuthenticationState>? CreateAuthentication;
    }
    internal static WebApplication CreateApplicationCore(IntakeStore store,TestHooks? hooks)
    {
        if (File.Exists(Path.Combine(store.Root, "restore-staged.json"))) throw new InvalidDataException("Restored root is staged; reconcile current security records before serving.");
        if (!store.Catalog.RequestSnapshot(store.Authority.ReadRequestSnapshot(includeCatalog: true)).Ready)
            throw new InvalidDataException("The configured promotion store is unready. Inspect the root offline before serving.");
        if (!Uri.TryCreate(store.Settings.ListenUrl, UriKind.Absolute, out var listen) ||
            !IPAddress.TryParse(listen.Host, out var ip) || !IPAddress.IsLoopback(ip))
            throw new InvalidDataException("Distribution API must bind to loopback behind nginx.");
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSingleton<DistributionMaintenanceLease>(_ => DistributionMaintenanceLease.Acquire(store.Root, false));
        if (store.Settings.AuthenticationMode is not ("bearer" or "request-signature-v1")) throw new InvalidDataException("Unsupported server authentication mode.");
        var publicUri = new Uri(store.Settings.PublicUrl, UriKind.Absolute);
        if (publicUri.Scheme is not ("http" or "https") || publicUri.UserInfo.Length != 0 || publicUri.AbsolutePath != "/" || publicUri.Query.Length != 0 || publicUri.Fragment.Length != 0)
            throw new InvalidDataException("PublicUrl must be a plain HTTP(S) origin.");
        var signedRequests = store.Settings.AuthenticationMode == "request-signature-v1";
        IAccessPolicyProvider provider = new FileAccessPolicyProvider(store.Settings.PolicyPath);
        if (store.Settings.HttpUploads is null) throw new InvalidDataException("Missing HTTP upload settings.");
        var uploads = store.Settings.HttpUploads.Enabled && signedRequests ? new SignedUploadSessions(store, provider, hooks?.UploadBoundary, hooks?.Clock) : null;
        if (uploads is not null)
        {
            builder.Services.AddSingleton(uploads);
            builder.Services.AddHostedService<SignedUploadRecovery>();
        }
        builder.Services.AddSingleton<AuthenticationProcessLease>(_ => new(store.Root));
        builder.Services.AddSingleton<DeviceAuthenticationState>(_ =>
        {
            var origin = RequestSignatures.Origin(publicUri);
            return hooks?.CreateAuthentication?.Invoke(origin) ?? new(origin);
        });
        // Never log request targets: the authentication challenge query and headers are not diagnostics.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.WebHost.UseUrls(store.Settings.ListenUrl);
        var app = builder.Build();
        try { _ = app.Services.GetRequiredService<DistributionMaintenanceLease>(); _ = app.Services.GetRequiredService<AuthenticationProcessLease>(); }
        catch { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); throw; }
        var authentication = app.Services.GetRequiredService<DeviceAuthenticationState>();
        var observationLimiter = new DeviceAuthenticationState(RequestSignatures.Origin(publicUri));
        app.Lifetime.ApplicationStopped.Register(observationLimiter.Dispose);
        var publisher = new ApprovedPublisher(store);
        var tokens = new DistributionTokens(store,hooks?.Clock);
        var deviceKeys = new DistributionDeviceKeys(store,hooks?.Clock);
        var assets = new PublishedAssetCache(store.Catalog.ValidateRequestReleasePath);
        var contacts = new ClientContacts(store.Root);
        var limits = new DistributionRequestLimits(store.Settings,hooks?.Clock);
        var sequences = new CatalogSequenceAllocator(store);
        app.Lifetime.ApplicationStopped.Register(() => app.Logger.LogInformation("DistributionPerformance {Metrics}",
            JsonSerializer.Serialize(DistributionPerformance.Snapshot())));
        app.Use(async (context, next) =>
        {
            using var measurement = DistributionPerformance.MeasureRequest();
            // Catalogs contain client-specific grants and a fresh anti-replay sequence, including errors.
            if (context.Request.Path == "/api/v1/catalog")
            {
                context.Response.Headers.CacheControl = "no-store";
                RolloutServiceIdentity.WriteHeader(context);
            }
            var uploadPath = context.Request.Path.StartsWithSegments("/releases/_uploads", StringComparison.OrdinalIgnoreCase);
            if (!uploadPath && context.Request.Method is not ("GET" or "HEAD")) { context.Response.StatusCode = 405; return; }
            UploadRoute? upload = null;
            string? digest = null;
            long? bodyLength = null;
            if (uploadPath)
            {
                context.Response.Headers.CacheControl = "no-store";
                if (!signedRequests) { context.Response.StatusCode = 401; return; }
                if (uploads is null) { context.Response.StatusCode = 404; return; }
                var rawUpload = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? "";
                upload = UploadProtocol.Parse(context.Request.Method, rawUpload);
                if (upload is null) { context.Response.StatusCode = 400; return; }
                var headers = context.Request.Headers;
                if (!headers.ContainsKey("Signature") || !headers.ContainsKey("Signature-Input") ||
                    !headers.ContainsKey(RequestSignatures.ChallengeHeader))
                { context.Response.StatusCode = 401; return; }
                if (headers.ContainsKey("Transfer-Encoding") || headers.ContainsKey("Content-Encoding") || headers.ContainsKey("Range"))
                { context.Response.StatusCode = 400; return; }
                if (context.Request.Method == "PUT")
                {
                    var values = headers["Content-Digest"];
                    bodyLength = context.Request.ContentLength;
                    if (bodyLength is null || values.Count != 1 || string.IsNullOrEmpty(values[0]))
                    { context.Response.StatusCode = 400; return; }
                    digest = values[0];
                    var maximum = upload.Operation == "chunks" ? UploadProtocol.ChunkBytes : UploadProtocol.MaxSidecarBytes;
                    if (bodyLength > maximum) { context.Response.StatusCode = 413; return; }
                }
                else if (context.Request.ContentLength is > 0 || headers.ContainsKey("Content-Digest"))
                { context.Response.StatusCode = 400; return; }
            }
            var address = DistributionClientAddress.Resolve(context.Connection.RemoteIpAddress,
                context.Request.Headers[DistributionClientAddress.ProxyHeader].ToArray());
            if (!limits.AllowRequest()) { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "1"; return; }
            var isDownload = context.Request.Path.Value?.Contains("/files/", StringComparison.Ordinal) == true ||
                context.Request.Path.StartsWithSegments(ProjectImageRoute.Prefix, StringComparison.Ordinal);
            using var downloadSlot = isDownload ? limits.Download() : null;
            if (isDownload && downloadSlot is null)
            { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "1"; return; }
            if (signedRequests && context.Request.Path == "/api/v1/auth/challenge")
            {
                context.Response.Headers.CacheControl = "no-store";
                if (context.Request.Method != "GET" || context.Request.Query.Count != 1 ||
                    context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding"))
                { context.Response.StatusCode = 400; return; }
                if (context.Request.Query.TryGetValue("enrollmentDigest", out var digests))
                {
                    if (digests.Count != 1 || !EnrollmentObservations.IsDigest(digests[0])) { context.Response.StatusCode = 400; return; }
                    if (address is null || IPAddress.IsLoopback(address) || address.ToString().Contains('%')) { context.Response.StatusCode = 400; return; }
                    if (!observationLimiter.AllowChallenge(address.ToString()))
                    { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "1"; return; }
                    try
                    {
                        var observation = await EnrollmentObservations.IssueAsync(store.Settings, digests[0]!, address,
                            DateTimeOffset.UtcNow, context.RequestAborted);
                        await Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(observation, JsonFiles.Options), "application/json").ExecuteAsync(context);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { context.Response.StatusCode = 503; }
                    return;
                }
                if (context.Request.Query["keyId"].Count != 1) { context.Response.StatusCode = 400; return; }
                if (address is null || !authentication.AllowChallenge(address.ToString()))
                { context.Response.StatusCode = 429; context.Response.Headers.RetryAfter = "1"; return; }
                try
                {
                    // This bounded document has a known length; do not introduce a chunked stream
                    // for the authentication handshake (also easier to diagnose through proxies).
                    await Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(new AuthChallenge(authentication.Issue(context.Request.Query["keyId"].ToString())), JsonFiles.Options), "application/json").ExecuteAsync(context);
                }
                catch (ArgumentException) { context.Response.StatusCode = 400; }
                return;
            }
            string? clientId = null;
            RequestSignatureContext? proof = null;
            long challengeDeadline = 0;
            AuthoritySnapshot authority;
            var deviceFailure = "invalid-request";
            var previous = CredentialAuthority.RequestSnapshot.Value;
            try
            {
                using var authMeasurement = DistributionPerformance.MeasureAuthentication();
                authority = store.Authority.ReadRequestSnapshot(
                    upload is null && (!signedRequests || context.Request.Path != "/internal/authorize"),
                    verifyCatalogBytes: context.Request.Path == "/api/v1/catalog");
                if (context.Request.Path == "/api/v1/catalog") hooks?.AfterCatalogSnapshotRead?.Invoke(authority.Generation);
                CredentialAuthority.RequestSnapshot.Value = authority;
                if (signedRequests)
                {
                    if (upload is null && (context.Request.ContentLength is > 0 || context.Request.Headers.ContainsKey("Transfer-Encoding")) ||
                        context.Request.Headers.Keys.Any(k => k.StartsWith("If-", StringComparison.OrdinalIgnoreCase)) || context.Request.Headers.ContainsKey("Authorization"))
                        throw new InvalidDataException("Unsupported signed request.");
                    static string Header(HttpContext c, string name)
                    {
                        var values = c.Request.Headers[name];
                        return values.Count == 1 && values[0]!.Length <= 2048 ? values[0]! : throw new InvalidDataException("Missing or duplicate authentication header.");
                    }
                    var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? context.Request.Path + context.Request.QueryString;
                    if (raw.Length > 8192 || !raw.StartsWith('/') || raw.StartsWith("//", StringComparison.Ordinal) || raw.Contains('#')) throw new InvalidDataException("Invalid request target.");
                    var target = RequestSignatures.Origin(publicUri) + raw;
                    var challenge = Header(context, RequestSignatures.ChallengeHeader);
                    var range = context.Request.Headers.ContainsKey("Range") ? Header(context, "Range") : null;
                    var input = Header(context, "Signature-Input");
                    proof = upload is null ? RequestSignatures.Parse(input, context.Request.Method, target, range is not null)
                        : RequestSignatures.ParseUpload(input, context.Request.Method, target);
                    var registered = deviceKeys.Find(proof.KeyId);
                    if (registered is null || registered.Revoked)
                    {
                        RejectDevice(context, 401, registered is null ? "key-missing" : registered.Expired ? "key-expired" : "key-revoked");
                        return;
                    }
                    var signature = Header(context, "Signature");
                    deviceFailure = "signature-mismatch";
                    var verified = upload is null ? RequestSignatures.Verify(proof, challenge, range, signature, registered.PublicKeyPem)
                        : RequestSignatures.VerifyUpload(proof, challenge, bodyLength, digest, signature, registered.PublicKeyPem);
                    if (!verified)
                    { RejectDevice(context, 401, deviceFailure); return; }
                    if (!authentication.TryValidate(challenge, proof.KeyId, out challengeDeadline))
                    { context.Response.StatusCode = 401; context.Response.Headers["X-UE-DT-Auth-Error"] = "stale-challenge"; return; }
                    clientId = registered.ClientId;
                    context.Items["request-proof"] = proof;
                }
                else
                {
                    if (publicUri.Scheme != "https") { context.Response.StatusCode = 401; context.Response.Headers["X-UE-DT-Auth-Error"] = "https-bearer-required"; return; }
                    var values = context.Request.Headers.Authorization;
                    var authorization = values.Count == 1 ? values[0]! : "";
                    clientId = authorization.StartsWith("Bearer ", StringComparison.Ordinal) ? tokens.Authenticate(authorization[7..]) : null;
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or FormatException or CryptographicException)
            {
                if (signedRequests) RejectDevice(context, 401, deviceFailure);
                else context.Response.StatusCode = 401;
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { store.Catalog.InvalidateRequestSnapshot(); AuthorityUnavailable(context, "request-snapshot", ex); return; }
            finally { CredentialAuthority.RequestSnapshot.Value = previous; }
            if (clientId is null) { context.Response.StatusCode = 401; return; }
            bool ConsumeProof()
            {
                if (proof is null) return true;
                var error = authentication.Consume(proof.KeyId, proof.Nonce, challengeDeadline);
                if (error is null) return true;
                context.Response.StatusCode = error == "auth-capacity" ? 429 : 401;
                if (error == "auth-capacity") context.Response.Headers.RetryAfter = "60";
                context.Response.Headers["X-UE-DT-Auth-Error"] = error; return false;
            }
            CompiledAccessPolicy policy;
            try { policy = await provider.LoadCompiledAsync(context.RequestAborted); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or JsonException or UnauthorizedAccessException)
            {
                DistributionPerformance.RecordPolicyUnavailable();
                AuthorityUnavailable(context, "access-policy", ex, countAuthorityFailure: false);
                return;
            }

            try
            {
                // Check after reading the policy so a just-published policy cannot bypass its pending intent.
                if (await ClientEnrollment.PendingClientStatusAsync(store.Root, clientId) is { } pendingStatus)
                {
                    context.Response.StatusCode = pendingStatus;
                    return;
                }
                var client = policy.FindClient(clientId);
                if (client is null || address is null || !client.AllowsAddress(address))
                {
                    if (signedRequests) RejectDevice(context, 403, client is null ? "client-missing" : "ip-mismatch");
                    else context.Response.StatusCode = 403;
                    return;
                }
                if (upload is not null)
                {
                    if (!ConsumeProof()) return;
                    try
                    {
                        var result = await uploads!.HandleAsync(upload, clientId, proof!.KeyId, address, client, context.Request.Body,
                            bodyLength, digest, context.RequestAborted);
                        context.Response.StatusCode = result.Code;
                        if (result.Code == 429) context.Response.Headers.RetryAfter = "1";
                        if (result.Receipt is not null)
                        {
                            var payload = JsonSerializer.Serialize(result.Receipt, JsonFiles.Options);
                            var receipt = new SignedUploadStatus(payload, publisher.Sign(UploadProtocol.Binding(proof, payload)));
                            await Results.Json(receipt, JsonFiles.Options, statusCode: result.Code).ExecuteAsync(context);
                        }
                    }
                    catch (Exception error) when (error is InvalidDataException or ArgumentException or JsonException)
                    { context.Response.StatusCode = 400; }
                    return;
                }
                if (context.Request.Path == "/api/v1/catalog")
                {
                    var query = context.Request.Query;
                    if (query.Count > 1 || (query.Count == 1 && (query["selectionPolicy"].Count != 1 || query["selectionPolicy"].ToString() != PromotionCatalog.SelectionPolicy)))
                    { context.Response.StatusCode = 400; return; }
                    var snapshot = ReadReleaseAuthority(() => store.Catalog.RequestSnapshot(authority));
                    context.Items["promotion-snapshot"] = snapshot;
                    context.Items["allowed"] = snapshot.Releases.Where(r => client.AllowsRelease(r.Metadata)).ToList();
                    context.Items["project-information"] = ReadReleaseAuthority(() => store.Catalog.ProjectInformation(authority));
                    if (!ConsumeProof()) return;
                    await next();
                    if (context.Response.StatusCode == 200)
                        contacts.Record(clientId, context.Request.Headers.UserAgent.ToString());
                    return;
                }
                var path = context.Request.Path.Value ?? "";
                var authorizationSubrequest = path == "/internal/authorize";
                if (authorizationSubrequest)
                {
                    if (signedRequests) { context.Response.StatusCode = 404; return; }
                    path = context.Request.Headers["X-Original-URI"].ToString().Split('?')[0];
                }
                if (path == ProjectImageRoute.Prefix || path.StartsWith(ProjectImageRoute.Prefix + "/", StringComparison.Ordinal))
                {
                    context.Response.Headers.CacheControl = "no-store";
                    var route = ProjectImageRoute.Parse(path);
                    if (route is null) { context.Response.StatusCode = 404; return; }
                    var allowed = ReadReleaseAuthority(() => store.Catalog.RequestSnapshot(authority)).Releases
                        .Any(release => release.Metadata.ProjectId == route.Project && client.AllowsRelease(release.Metadata));
                    if (!allowed) { context.Response.StatusCode = 403; return; }
                    if (!ConsumeProof()) return;
                    if (authorizationSubrequest) { context.Response.StatusCode = 204; return; }
                    var info = ReadReleaseAuthority(() => store.Catalog.ProjectInformation(authority)).GetValueOrDefault(route.Project)?.Current;
                    var image = info?.Hero?.FileName == route.FileName ? info.Hero :
                        info?.Thumbnail?.FileName == route.FileName ? info.Thumbnail : null;
                    if (image is null) { context.Response.StatusCode = 404; return; }
                    var stream = await image.OpenVerifiedAsync(store.Authority.DataPath(image.StoragePath), context.RequestAborted);
                    await Results.File(stream, image.ContentType, enableRangeProcessing: true).ExecuteAsync(context);
                    return;
                }
                PublishedRelease? release = null;
                if (TryGetReleaseId(path, out var releaseId))
                {
                    release = ReadReleaseAuthority(() => store.Catalog.FindForRequest(releaseId, authority));
                    if (release is null &&
                        ReadReleaseAuthority(() => store.Catalog.RetiredRequestMetadata(releaseId, authority)) is { } retired &&
                        client.AllowsRelease(retired))
                    {
                        if (ConsumeProof()) context.Response.StatusCode = authorizationSubrequest ? 204 : 404;
                        return;
                    }
                }
                if (!ConsumeProof()) return;
                if (release is null || !client.AllowsRelease(release.Metadata))
                {
                    try { store.Audit("download-denied", clientId); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { AuthorityUnavailable(context, "denial-audit", ex); return; }
                    context.Response.StatusCode = 403; return;
                }
                context.Items["release"] = release;
                await next();
            }
            catch (AuthorityStoreException error) { AuthorityUnavailable(context, "release-snapshot", error); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or JsonException or UnauthorizedAccessException)
            {
                AuthorityUnavailable(context, "request-storage", ex, countAuthorityFailure: false);
            }
        });

        void RejectDevice(HttpContext context, int status, string reason)
        {
            app.Logger.LogInformation(new EventId(4101, "DeviceAuthenticationRejected"),
                "Device authentication rejected ({ReasonCode})", reason);
            context.Response.StatusCode = status;
        }

        if(hooks?.BeforeFile is not null)app.Use(async(context,next)=>{if(context.Request.Path.Value?.Contains("/files/",StringComparison.Ordinal)==true)await hooks.BeforeFile(context);await next();});
        app.MapMethods("/api/v1/catalog", new[] { "GET", "HEAD" }, async (HttpContext context) =>
        {
            var releases = (List<PublishedRelease>)context.Items["allowed"]!;
            long sequence;
            try { sequence = await sequences.NextAsync(context.RequestAborted); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                AuthorityUnavailable(context, "catalog-sequence", ex);
                return Results.StatusCode(503);
            }
            var now = DateTimeOffset.UtcNow;
            using var catalogMeasurement=DistributionPerformance.MeasurePhase("catalog-build");
            var catalog = PromotionCatalog.Build((PromotionSnapshot)context.Items["promotion-snapshot"]!, releases,
                context.Request.Query["selectionPolicy"].ToString() == PromotionCatalog.SelectionPolicy,
                store.Settings.PublicUrl, assets, sequence, now,
                (IReadOnlyDictionary<string, ProjectInfoHistory>)context.Items["project-information"]!);
            var payload = JsonSerializer.Serialize(catalog, JsonFiles.Options);
            CatalogRequestBinding? binding = null;
            if (context.Items["request-proof"] is RequestSignatureContext proof)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
                var signature = publisher.Sign(Encoding.UTF8.GetString(RequestSignatures.BindingBytes(proof, hash)));
                binding = new(proof.KeyId, proof.Nonce, proof.Method, proof.TargetUri, hash, signature);
            }
            return Results.Bytes(JsonSerializer.SerializeToUtf8Bytes(new DistributionEnvelope(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(payload)), publisher.Sign(payload), binding), JsonFiles.Options), "application/json");
        });
        app.MapMethods("/internal/authorize", new[] { "GET", "HEAD" }, () => Results.NoContent());
        app.MapMethods("/releases/{project}/{environment}/{channel}/{version}/{platform}/{**path}", new[] { "GET", "HEAD" },
            (HttpContext context, string path) =>
            {
                var release = (PublishedRelease)context.Items["release"]!;
                if (path is not ("manifest.json" or "manifest.json.sig") && !path.StartsWith("files/", StringComparison.Ordinal))
                    return Results.NotFound();
                try
                {
                    ReleaseSidecar.Relative(path);
                    var file = SafePath.ResolveInsideChecked(release.Directory, path);
                    return File.Exists(file) ? Results.File(file, "application/octet-stream", enableRangeProcessing: true) : Results.NotFound();
                }
                catch (InvalidOperationException) { return Results.NotFound(); }
                catch (InvalidDataException) { return Results.NotFound(); }
            });
        return app;
    }
    private static T ReadReleaseAuthority<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException
            or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            throw new AuthorityStoreException("Could not read published release authority.", error);
        }
    }

    private static void AuthorityUnavailable(HttpContext context, string stage, Exception error, bool countAuthorityFailure = true)
    {
        if (countAuthorityFailure) DistributionPerformance.RecordAuthorityUnavailable();
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        var busy = AuthorityStore.IsWriterContention(error);
        if (busy) context.Response.Headers.RetryAfter = "1";
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("UeDtLauncher.Distribution.Authority");
        logger.LogWarning(new EventId(4102, "DistributionStorageUnavailable"),
            "Distribution storage unavailable ({Stage}, {Reason}, {ErrorType}, {HResult})",
            stage, busy ? "writer-contention" : "storage-error", error.GetType().Name, error.HResult);
    }

    public static bool TryGetReleaseId(string path, out string releaseId)
    {
        releaseId = "";
        if (!path.StartsWith("/releases/", StringComparison.Ordinal)) return false;
        var parts = path.Split('/', 8);
        if (parts.Length != 8 || parts[7].Length == 0) return false;
        try { for (var i = 2; i < 7; i++) ReleaseSidecar.Segment(parts[i]); }
        catch (InvalidDataException) { return false; }
        releaseId = string.Join('/', parts, 2, 5);
        return true;
    }
    private static RemoteProjectAsset? Asset(PublishedRelease release, PublishedAssetMetadata? asset, string url) =>
        asset is null ? null : new RemoteProjectAsset(url.TrimEnd('/') + "/releases/" + release.ReleaseId + "/files/" + asset.Path,
            asset.Sha256, asset.Size);
}
