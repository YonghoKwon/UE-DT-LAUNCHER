using System.Security.Cryptography;

namespace UeDtLauncher;

/// <summary>Tracks the Windows portable settings bytes used to bind an installation.</summary>
internal sealed class PortableConfigGeneration(string path, byte[] source)
{
    private readonly byte[] _digest = SHA256.HashData(source);

    internal FileStream OpenCurrent()
    {
        // Windows will refuse replacement or in-place writes while a portable installation holds this read share.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (!SHA256.HashData(stream).AsSpan().SequenceEqual(_digest))
                throw new InvalidOperationException("런처 설정이 바뀌었습니다. 설정을 다시 읽은 뒤 설치해 주세요.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
