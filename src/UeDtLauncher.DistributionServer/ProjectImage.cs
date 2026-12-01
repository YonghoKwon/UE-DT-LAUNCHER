using System.Security.Cryptography;
using SkiaSharp;

namespace UeDtLauncher.Distribution;

internal sealed record ProjectImage(string Sha256, string Extension, int Size, int Width, int Height)
{
    internal const int MaxBytes = 5 * 1024 * 1024;
    internal const int MaxDimension = 4096;
    internal const string Directory = "project-assets";
    internal string FileName => Sha256 + Extension;
    internal string StoragePath => Directory + "/" + FileName;
    internal string ContentType => Extension == ".png" ? "image/png" : "image/jpeg";

    internal static bool IsFileName(string value) =>
        value.Length == 68 && value[64..] is ".png" or ".jpg" &&
        value.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdef") < 0;

    internal bool IsValid() => Sha256 is { Length: 64 } && Extension is ".png" or ".jpg" &&
        IsFileName(FileName) && Size is > 0 and <= MaxBytes &&
        Width is > 0 and <= MaxDimension && Height is > 0 and <= MaxDimension;

    internal void Verify(string path)
    {
        using var input = Authority.AuthorityDisk.OpenReader(path);
        RequireSize(input);
        VerifyHash(SHA256.HashData(input));
        RequireSize(input);
    }

    internal async Task<FileStream> OpenVerifiedAsync(string path, CancellationToken token)
    {
        var input = Authority.AuthorityDisk.OpenReader(path);
        try
        {
            RequireSize(input);
            VerifyHash(await SHA256.HashDataAsync(input, token));
            RequireSize(input);
            input.Position = 0;
            return input;
        }
        catch
        {
            await input.DisposeAsync();
            throw;
        }
    }

    private void RequireSize(Stream input)
    {
        if (input.Length != Size) throw new InvalidDataException("Project image size does not match authority.");
    }

    private void VerifyHash(byte[] digest)
    {
        if (!string.Equals(Convert.ToHexString(digest), Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Project image hash does not match authority.");
    }
}

internal sealed record ProjectImageInput(ProjectImage Image, byte[] Bytes)
{
    internal static ProjectImageInput Read(string source)
    {
        var path = Path.GetFullPath(source);
        var volume = Path.GetPathRoot(path)!;
        path = SafePath.ResolveInsideChecked(volume, Path.GetRelativePath(volume, path));
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is <= 0 or > ProjectImage.MaxBytes)
            throw new InvalidDataException("Project image must be a regular file up to 5 MiB.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length is <= 0 or > ProjectImage.MaxBytes)
            throw new InvalidDataException("Project image must be a regular file up to 5 MiB.");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        if (input.ReadByte() != -1) throw new InvalidDataException("Project image changed while reading.");
        return Decode(bytes);
    }

    private static ProjectImageInput Decode(byte[] bytes)
    {
        var data = bytes.AsSpan();
        var png = data.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
            data.EndsWith(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 });
        var jpeg = data.StartsWith(new byte[] { 255, 216, 255 }) && data.EndsWith(new byte[] { 255, 217 });
        if (!png && !jpeg) throw new InvalidDataException("Project image must be a complete PNG or JPEG.");
        using var memory = new MemoryStream(bytes, writable: false);
        using var codec = SKCodec.Create(new SKManagedStream(memory, false));
        if (codec is null || codec.EncodedFormat != (png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg) ||
            codec.FrameCount > 1 || codec.Info.Width is <= 0 or > ProjectImage.MaxDimension ||
            codec.Info.Height is <= 0 or > ProjectImage.MaxDimension)
            throw new InvalidDataException("Project image must contain one decodable frame up to 4096 pixels per axis.");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Project image could not be fully decoded.");
        return new(new(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            png ? ".png" : ".jpg", bytes.Length, info.Width, info.Height), bytes);
    }
}
