namespace UeDtLauncher;

public static class ProjectAssetCache
{
    private const string ProjectInfoPrefix = "/releases/_project-assets/";

    public static bool IsProjectInfoAsset(RemoteProjectAsset asset) =>
        Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri) && uri.AbsolutePath.StartsWith(ProjectInfoPrefix, StringComparison.Ordinal);

    public static string ScopedDirectory(string cacheRoot, RemoteProjectAsset asset, string profile, string project, string kind)
    {
        var origin = new Uri(asset.Url).GetLeftPart(UriPartial.Authority);
        var identity = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new[] { origin, profile, project, kind });
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(identity)).ToLowerInvariant();
        return Path.Combine(cacheRoot, "project-info", key);
    }

    public static async Task<string?> FindAsync(RemoteProjectAsset asset, string cacheRoot, CancellationToken token)
    {
        var target = Target(asset, cacheRoot);
        return target is not null && File.Exists(target) && new FileInfo(target).Length == asset.Size &&
            await Hashing.Sha256MatchesAsync(target, asset.Sha256, token) ? target : null;
    }

    public static void PruneScopedDirectory(string current)
    {
        try
        {
            LauncherSlotPaths.CheckWrite(current);
            var unused = new DirectoryInfo(Path.GetDirectoryName(current)!).EnumerateFiles()
                .Where(file => file.FullName != current && (file.Attributes & FileAttributes.ReparsePoint) == 0 &&
                    System.Text.RegularExpressions.Regex.IsMatch(file.Name, @"\A[0-9a-f]{64}\.(png|jpg)\z"))
                .OrderByDescending(file => file.LastWriteTimeUtc).Skip(1);
            foreach (var file in unused) file.Delete();
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static async Task<string?> GetAsync(RemoteProjectAsset? asset, LauncherConfig config, string cacheRoot, CancellationToken token)
    {
        if (asset is null) return null;
        try
        {
            LauncherSlotPaths.CheckWrite(cacheRoot);
            var target = Target(asset, cacheRoot);
            if (target is null) return null;
            var uri = new Uri(asset.Url); LauncherConfigValidator.ValidateUrl(config, uri, "project image");
            Directory.CreateDirectory(cacheRoot);
            if (await FindAsync(asset, cacheRoot, token) is not null) return target;
            var scratch = target + "." + Guid.NewGuid().ToString("N") + ".part";
            try
            {
                using var client = SecureHttpClientFactory.Create(config);
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
                HttpFailures.EnsureSuccess(response);
                await using var input = await response.Content.ReadAsStreamAsync(token);
                await using (var output = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write))
                {
                    var buffer = new byte[81920]; long total = 0; int read;
                    while ((read = await input.ReadAsync(buffer, token)) != 0)
                    {
                        total += read; if (total > asset.Size) throw new InvalidDataException("Image exceeds declared size.");
                        await output.WriteAsync(buffer.AsMemory(0, read), token);
                    }
                    if (total != asset.Size) throw new InvalidDataException("Image size mismatch.");
                }
                if (!await Hashing.Sha256MatchesAsync(scratch, asset.Sha256, token)) return null;
                File.Move(scratch, target, true); return target;
            }
            finally { if (File.Exists(scratch)) File.Delete(scratch); }
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or InvalidOperationException or UriFormatException or UnauthorizedAccessException) { return null; }
    }

    private static string? Target(RemoteProjectAsset asset, string cacheRoot)
    {
        if (asset.Size <= 0 || asset.Size > (IsProjectInfoAsset(asset) ? 5 : 20) * 1024 * 1024 ||
            asset.Sha256 is not { Length: 64 } ||
            !System.Text.RegularExpressions.Regex.IsMatch(asset.Sha256, @"\A[0-9a-fA-F]{64}\z") ||
            !Uri.TryCreate(asset.Url, UriKind.Absolute, out var uri)) return null;
        var extension = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
        return extension is ".png" or ".jpg" or ".jpeg" or ".webp"
            ? Path.Combine(cacheRoot, asset.Sha256.ToLowerInvariant() + extension) : null;
    }
}
