using System.Security.Cryptography;
using System.Runtime.Versioning;

namespace UeDtLauncher;

/// <summary>Tracks and locks the portable settings bytes used to bind an installation.</summary>
internal sealed class PortableConfigGeneration(string path, byte[] source, string? linuxTarget = null)
{
    private readonly byte[] _digest = SHA256.HashData(source);
    internal string ConfigurationPath => path;
    internal string StoragePath => linuxTarget ?? path;

    internal FileStream OpenCurrent()
    {
        // Windows refuses replacement with a held read share. Linux writers cooperate on the configuration inode.
        var stream = OpenForRead(path, out var physical);
        try
        {
            if (OperatingSystem.IsLinux() && linuxTarget is not null && physical != linuxTarget)
                throw new IOException("설정 링크 대상이 바뀌었습니다. 설정을 다시 읽어 주세요.");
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

    internal static FileStream OpenForRead(string path) => OpenForRead(path, out _);

    internal static FileStream OpenForRead(string path, out string? physical)
    {
        physical = null;
        if (!OperatingSystem.IsLinux()) return File.OpenRead(path);
        if (!File.Exists(path)) return File.OpenRead(path);
        physical = LinuxFileAccess.ResolveRealPath(path);
        var directory = PortableAdoptionJournal.ProtectedDirectory(physical);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var recovery = PortableAdoptionJournal.Exists(directory)
                ? PortableAdoptionJournal.Open(path, physical, create: false) : null;
            recovery?.Recover();
            var input = OpenLinux(physical, exclusive: false);
            try
            {
                RequireCurrentLinuxFile(LinuxFileAccess.ResolveRealPath(path), input);
                // A writer may have initialized the transaction directory before we locked the inode.
                if (recovery is not null || !PortableAdoptionJournal.Exists(directory)) return input;
            }
            catch { input.Dispose(); throw; }
            input.Dispose();
        }
        throw new IOException("런처 설정 전환 상태가 바뀌었습니다. 다시 읽어 주세요.");
    }

    [SupportedOSPlatform("linux")]
    internal static FileStream OpenLinux(string path, bool exclusive)
    {
        var stream = LinuxFileAccess.OpenRegularRead(path);
        try
        {
            LinuxFileAccess.LockConfiguration(stream.SafeFileHandle, exclusive);
            RequireCurrentLinuxFile(path, stream);
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("linux")]
    internal static void RequireCurrentLinuxFile(string path, FileStream locked)
    {
        using var current = LinuxFileAccess.OpenRegularRead(path);
        var first = LinuxFileAccess.Inspect(locked.SafeFileHandle);
        var second = LinuxFileAccess.Inspect(current.SafeFileHandle);
        if (first.Device != second.Device || first.Inode != second.Inode)
            throw new IOException("런처 설정 파일이 바뀌었습니다. 다시 읽은 뒤 작업해 주세요.");
    }
}
