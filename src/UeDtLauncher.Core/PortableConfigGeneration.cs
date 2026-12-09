using System.ComponentModel;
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
            if (OperatingSystem.IsLinux())
            {
                LinuxFileAccess.LockConfiguration(stream.SafeFileHandle, exclusive: false);
                RequireCurrentLinuxFile(LinuxFileAccess.ResolveRealPath(path), stream);
                if (linuxTarget is not null && physical != linuxTarget)
                    throw new IOException("설정 링크 대상이 바뀌었습니다. 설정을 다시 읽어 주세요.");
            }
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
        if (!File.Exists(path)) _ = File.GetAttributes(path); // Preserve the missing-file diagnostic.
        physical = LinuxFileAccess.ResolveRealPath(path);
        const int retryLimit = 25;
        for (var attempt = 0; attempt < retryLimit; attempt++)
        {
            var state = PortableAdoptionJournal.ReadStatus(physical);
            if (state.Pending is not null)
            {
                try
                {
                    using var recovery = PortableAdoptionJournal.Open(path, physical, create: false);
                    recovery.Recover();
                }
                catch (Exception error) when (error is UnauthorizedAccessException ||
                    error is IOException { InnerException: Win32Exception { NativeErrorCode: 11 or 13 } })
                {
                    Thread.Sleep(100);
                }
                continue;
            }

            // Settings exchange replaces intact inodes. An ordinary reader can use a
            // snapshot without a lock if no transition started while it opened the file.
            var input = LinuxFileAccess.OpenRegularRead(physical);
            try
            {
                if (LinuxFileAccess.ResolveRealPath(path) != physical)
                    throw new IOException("설정 링크 대상이 바뀌었습니다. 설정을 다시 읽어 주세요.");
                if (PortableAdoptionJournal.ReadStatus(physical) == state) return input;
            }
            catch { input.Dispose(); throw; }
            input.Dispose();
        }
        throw new IOException("런처 설정 전환이 진행 중이거나 복구 권한이 없습니다. 잠시 뒤 다시 시도하거나 전환한 계정에서 설정을 읽어 주세요.");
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
