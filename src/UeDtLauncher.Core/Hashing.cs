using System.Security.Cryptography;

namespace UeDtLauncher;

public static class Hashing
{
    public static async Task<string> Sha256FileAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static async Task<string> Sha256FileAsync(string path, long length, IProgress<PackageWorkProgress> progress,
        CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long count = 0;
        progress.Report(new("hash", 0, length, 0));
        int read;
        while ((read = await stream.ReadAsync(buffer, token)) != 0)
        {
            count += read;
            hash.AppendData(buffer, 0, read);
            if (count < length) progress.Report(new("hash", count, length, 0));
        }
        if (count != length) throw new InvalidDataException("해시 확인 중 ZIP 크기가 바뀌었습니다.");
        progress.Report(new("hash", length, length, 0));
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static async Task<bool> Sha256MatchesAsync(string path, string expectedSha256, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        var actual = await Sha256FileAsync(path, cancellationToken);
        return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
    }
}
