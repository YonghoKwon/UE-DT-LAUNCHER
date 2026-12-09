using System.Net;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace UeDtLauncher;

internal sealed class LauncherUpdateDiskSpaceException(LauncherUpdateReason reason) : IOException("Launcher update space check failed.")
{
    internal LauncherUpdateReason Reason { get; } = reason;
}

internal sealed partial class PortableLauncherUpdate
{
    private const string ValidatorSuffix = ".validator";

    private static LauncherUpdateReason? TransferSpaceFailure(string directory, long bytes, Func<string, long?>? availableBytes) =>
        (availableBytes ?? DiskSpace.AvailableBytes)(directory) is not { } available
            ? LauncherUpdateReason.DiskSpaceUnknown
            : available < bytes + bytes / 10 ? LauncherUpdateReason.DiskFull : null;

    private static void CheckTransferVolume(string cache, WindowsPathLease.FileIdentity? identity, string destination)
    {
        var mismatch = OperatingSystem.IsWindows()
            ? identity!.Value.Volume != WindowsPathLease.ReadDirectoryIdentity(destination).Volume
            : OperatingSystem.IsLinux() && LinuxFileAccess.DirectoryDevice(cache) != LinuxFileAccess.DirectoryDevice(destination);
        if (mismatch) throw new IOException("Launcher update cache and slots must use the same volume.");
    }

    private void PruneTransferCache(WindowsPathLease? paths, string cacheName, string current)
    {
        var cache = PathFor("staging", "launcher", cacheName);
        foreach (var directory in Directory.EnumerateDirectories(cache).Take(1024))
        {
            var name = Path.GetFileName(directory);
            if (name == current || name.Length != 64 || !name.All(Uri.IsHexDigit)) continue;
            PathFor("staging", "launcher", cacheName, name);
            paths?.PinDirectory(directory);
            var identity = paths is null ? (WindowsPathLease.FileIdentity?)null : WindowsPathLease.ReadDirectoryIdentity(directory);
            try { DeleteTransfer(paths, cacheName, name, identity); }
            finally { paths?.ReleaseDirectory(directory); }
        }
    }

    private void DeleteTransfer(WindowsPathLease? paths, string cacheName, string name, WindowsPathLease.FileIdentity? identity)
    {
        var directory = PathFor("staging", "launcher", cacheName, name);
        if (identity is { } expected && WindowsPathLease.ReadDirectoryIdentity(directory) != expected)
            throw new IOException("The launcher transfer cache was replaced.");
        var files = new[] { General, Developer, BuildFile };
        foreach (var file in files.Concat(files.Select(file => file + ValidatorSuffix)).Append("manifest.json").Append("manifest.sig"))
            File.Delete(PathFor("staging", "launcher", cacheName, name, file));
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) DeleteUpdateDirectory(paths, directory, identity);
    }

    private static FileStream OpenCachedFile(string path, bool write = false) => OperatingSystem.IsWindows()
        ? WindowsPathLease.OpenBoundFile(path, write: write)
        : OperatingSystem.IsLinux()
            ? LinuxFileAccess.OpenRegular(path, write, singleLink: true)
            : throw new PlatformNotSupportedException();

    private static long CachedLength(string path, long maximum)
    {
        if (!File.Exists(path)) return 0;
        using var file = OpenCachedFile(path);
        return file.Length <= maximum ? file.Length : 0;
    }

    private async Task DownloadAsync(LauncherConfig config, HttpClient client, DistributionReadRetry? testRetry,
        LauncherManifest manifest, ManifestFile file, string target, string validatorPath, CancellationToken token,
        Action<LauncherUpdateReason>? onPhase, Action<long>? onBytes, Func<string, long?>? availableBytes)
    {
        onPhase?.Invoke(LauncherUpdateReason.Download);
        var url = CheckedReleaseUrl(config, LauncherEngine.ResolveDownloadUri(config, manifest, file).AbsoluteUri,
            manifest.Version, "files/" + file.Path);
        var budget = new DistributionReadRetry.TransferBudget();
        var timeout = SecureHttpClientFactory.RequestTimeout(config);
        for (var bodyRetry = 0; CachedLength(target, file.Size) != file.Size; bodyRetry++)
        {
            try { await FetchAsync(); }
            catch (Exception error) when (budget.HasAttempt && bodyRetry + 1 < Math.Max(2, config.MaxRetryCount) &&
                IsTransferRetryable(error, target, token))
            {
                var delay = TimeSpan.FromSeconds(Math.Min(4, 1 << Math.Min(bodyRetry, 2)));
                await Task.Delay(delay, token);
            }
        }

        onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
        await using var verified = OpenCachedFile(target);
        if (verified.Length != file.Size || !HashEquals(await SHA256.HashDataAsync(verified, token), file.Sha256))
            throw new CryptographicException("Launcher file hash was not verified.");
        if (OperatingSystem.IsLinux() && file.Path != BuildFile)
            File.SetUnixFileMode(verified.SafeFileHandle, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        onBytes?.Invoke(file.Size);

        async Task FetchAsync()
        {
            var offset = CachedLength(target, file.Size);
            var savedValidator = offset > 0 ? ReadValidator(validatorPath) : null;
            if (savedValidator is null) offset = 0;

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Options.Set(DistributionReadRetry.PayloadBudget, budget);
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0)
            {
                // The existing signed request profile covers Range. Compare the server's
                // validator before appending instead of sending a conditional request header.
                request.Headers.Range = new RangeHeaderValue(offset, null);
            }

            Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellation) =>
                client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellation);
            using var response = await (testRetry is null ? SendAsync(request, token) : testRetry.SendAsync(request, SendAsync, token));
            if (offset > 0 && response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                throw ResetPartial("Launcher resume offset was rejected.");
            HttpFailures.EnsureSuccess(response);
            var validator = ResponseValidator(response);
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                if (offset == 0) throw new InvalidDataException("Unrequested launcher partial response.");
                var rangeError = LauncherEngine.ValidateResumeResponse(response, offset, file.Size, requireCompleteRange: true);
                if (rangeError is not null || savedValidator != validator)
                    throw ResetPartial(rangeError ?? "Launcher resume validator changed.");
            }
            else if (response.StatusCode == HttpStatusCode.OK) offset = 0;
            else throw new InvalidDataException("Unexpected launcher payload response status.");

            var remaining = file.Size - offset;
            if (response.Content.Headers.ContentEncoding.Count != 0 ||
                response.Content.Headers.ContentLength is { } length && length != remaining)
                throw new InvalidDataException("Launcher response encoding or length did not match the manifest.");
            if (offset == 0)
            {
                File.Delete(target);
                File.Delete(validatorPath);
                if (TransferSpaceFailure(Path.GetDirectoryName(target)!, remaining, availableBytes) is { } spaceFailure)
                    throw new LauncherUpdateDiskSpaceException(spaceFailure);
                await WriteTextAsync(validatorPath, validator, token);
            }

            using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
            idle.CancelAfter(timeout);
            await using var input = await ReadBodyAsync(() => response.Content.ReadAsStreamAsync(idle.Token), idle, token);
            await using var output = offset == 0
                ? new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1)
                : OpenCachedFile(target, write: true);
            if (output.Length != offset) throw new IOException("Launcher cache length changed.");
            if (offset > 0) output.Position = offset;
            onBytes?.Invoke(offset);
            var buffer = new byte[64 * 1024];
            while (true)
            {
                idle.CancelAfter(timeout);
                var read = await ReadBodyAsync(() => input.ReadAsync(buffer.AsMemory(), idle.Token).AsTask(), idle, token);
                if (read == 0) break;
                remaining -= read;
                if (remaining < 0)
                {
                    onPhase?.Invoke(LauncherUpdateReason.PayloadVerification);
                    throw new InvalidDataException("Launcher response exceeded the manifest size.");
                }
                await output.WriteAsync(buffer.AsMemory(0, read), token);
                onBytes?.Invoke(file.Size - remaining);
            }
            output.Flush(true);
            if (remaining != 0) throw new TransferInterruptedException("Launcher response ended before the manifest size.");
        }

        TransferInterruptedException ResetPartial(string message)
        {
            File.Delete(target);
            File.Delete(validatorPath);
            return new(message);
        }
    }

    private static string ResponseValidator(HttpResponseMessage response)
    {
        if (response.Headers.ETag is { IsWeak: false } etag) return etag.ToString();
        return response.Content.Headers.LastModified is { } modified
            ? new RangeConditionHeaderValue(modified).ToString() : response.Headers.ETag?.ToString() ?? "";
    }

    private static string? ReadValidator(string path)
    {
        if (!File.Exists(path)) return null;
        using var file = OpenCachedFile(path);
        if (file.Length > 4096) return null;
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var text = Encoding.UTF8.GetString(bytes);
        return text.Length == 0 || EntityTagHeaderValue.TryParse(text, out _) ||
            RangeConditionHeaderValue.TryParse(text, out _) ? text : null;
    }

    private static async Task<T> ReadBodyAsync<T>(Func<Task<T>> read, CancellationTokenSource idle, CancellationToken token)
    {
        try { return await read(); }
        catch (OperationCanceledException error) when (idle.IsCancellationRequested && !token.IsCancellationRequested)
        { throw new TimeoutException("Launcher response timed out.", error); }
        catch (IOException error) { throw new TransferInterruptedException("Launcher response was interrupted.", error); }
        finally { idle.CancelAfter(Timeout.InfiniteTimeSpan); }
    }

    private static bool IsTransferRetryable(Exception error, string target, CancellationToken token) =>
        !token.IsCancellationRequested && !IsTransferAuthenticationFailure(error) && (error is TransferInterruptedException ||
            error is TimeoutException && File.Exists(target) && new FileInfo(target).Length > 0 ||
            error is OperationCanceledException ||
            error is HttpRequestException { StatusCode: not HttpStatusCode.TooManyRequests } &&
                LauncherEngine.IsTransientDownloadError(error));

    private static bool IsTransferAuthenticationFailure(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is AuthenticationException || current is HttpRequestException
                {
                    HttpRequestError: HttpRequestError.SecureConnectionError
                } or HttpRequestException
                {
                    StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.ProxyAuthenticationRequired
                })
                return true;
        return false;
    }

    private static bool IsManifestIntegrityFailure(Exception error) =>
        error is not SigningKeyMismatchException { LocalKeyUnavailable: true } &&
        error is CryptographicException or InvalidDataException or JsonException or FormatException or DecoderFallbackException;

    internal static bool IsSlotIntegrityFailure(Exception error) => IsManifestIntegrityFailure(error) ||
        error is LauncherUpdateSlotInventoryException;

    private sealed class TransferInterruptedException(string message, Exception? inner = null) : IOException(message, inner);
}
