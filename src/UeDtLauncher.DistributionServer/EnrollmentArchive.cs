using System.Runtime.Versioning;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class EnrollmentArchive
{
    // Test seam immediately before the source entry is moved.
    internal static readonly AsyncLocal<Action<string, string>?> BeforeMove = new();

    internal static async Task<string> MoveAsync(string path, string inboxIdentity, string identity, string digest,
        Action<string> recoveryPath)
    {
        var inboxPath = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileName(path);
        var donePath = Path.Combine(inboxPath, "done");
        var destinationName = digest + ".enroll.json";
        var destination = Path.Combine(donePath, destinationName);
        using var inbox = EnrollmentDirectory.Open(inboxPath);
        if (inbox.Identity != inboxIdentity) throw new IOException("Enrollment inbox identity changed.");
        await using var original = inbox.OpenFile(fileName, forRename: true);
        if (!await EnrollmentInputs.MatchesBundleFileAsync(original, identity, digest))
            throw new IOException("The enrollment file has changed.");
        AuthorityDisk.ReserveInitializationDirectory(inbox.Entry("done"));
        using var done = inbox.OpenChild("done");
        var archiveIdentity = done.Identity;

        BeforeMove.Value?.Invoke(donePath, path);
        RequireVisibleDirectory(donePath, archiveIdentity);
        if (OperatingSystem.IsWindows())
            AuthorityDisk.RenameWindowsHandle(original.SafeFileHandle, done.Entry(destinationName));
        else
            AuthorityDisk.Rename(inbox.Entry(fileName), done.Entry(destinationName));
        recoveryPath(destination);

        // Keep the original handle open across the move and inspect the moved entry.
        // A concurrent Linux replacement is left where the rename put it for inspection.
        if (OperatingSystem.IsLinux())
        {
            await using var moved = done.OpenFile(destinationName);
            if (!await EnrollmentInputs.MatchesBundleFileAsync(moved, identity, digest))
                throw new IOException("The moved enrollment file differs from the verified request.");
            AuthorityDisk.FlushDirectory(inbox.PathOnHandle);
            AuthorityDisk.FlushDirectory(done.PathOnHandle);
        }
        RequireVisibleDirectory(donePath, archiveIdentity);
        return destination;
    }

    internal static async Task DeleteAsync(string path, string inboxIdentity, string identity, string digest,
        Action<string> recoveryPath)
    {
        var inboxPath = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileName(path);
        using var inbox = EnrollmentDirectory.Open(inboxPath);
        if (inbox.Identity != inboxIdentity) throw new IOException("Enrollment inbox identity changed.");
        await using var original = inbox.OpenFile(fileName, forRename: true);
        if (!await EnrollmentInputs.MatchesBundleFileAsync(original, identity, digest))
            throw new IOException("The enrollment file has changed.");
        if (OperatingSystem.IsWindows())
        {
            AuthorityDisk.DeleteWindowsEnrollmentFile(original.SafeFileHandle);
            return;
        }

        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        // mkdir and open are separate on Linux. Only use a parent where another account
        // cannot replace the newly created, operator-owned entry between the two calls.
        using var fallback = CanHostQuarantine(inbox) ? null : EnrollmentDirectory.Open(Path.GetDirectoryName(inboxPath)!);
        var parent = fallback ?? inbox;
        if (fallback is not null && (!CanHostQuarantine(parent) ||
            AuthorityDisk.LinuxMountId((int)parent.Handle.DangerousGetHandle()) !=
            AuthorityDisk.LinuxMountId((int)inbox.Handle.DangerousGetHandle())))
            throw new IOException("등록 요청과 같은 마운트에 운영자 소유의 격리 폴더가 필요합니다.");
        var quarantineName = ".enrollment-delete-" + Guid.NewGuid().ToString("N");
        var quarantinePath = Path.Combine(parent.FullPath, quarantineName);
        RequireVisibleDirectory(parent.FullPath, parent.Identity);
        AuthorityDisk.ReserveInitializationDirectory(parent.Entry(quarantineName), requireNew: true);
        using var quarantine = parent.OpenChild(quarantineName);
        var quarantineMetadata = LinuxFileAccess.Inspect(quarantine.Handle);
        if (quarantineMetadata.Uid != AuthorityDisk.EffectiveUserId() || (quarantineMetadata.Mode & 0x1ff) != 0x1c0)
            throw new IOException("등록 요청 격리 폴더의 소유자 또는 권한이 바뀌었습니다.");
        var quarantineIdentity = quarantine.Identity;
        var movedPath = quarantine.Entry(fileName);
        BeforeMove.Value?.Invoke(quarantinePath, path);
        RequireVisibleDirectory(inboxPath, inboxIdentity);
        RequireVisibleDirectory(quarantinePath, quarantineIdentity);
        AuthorityDisk.Rename(inbox.Entry(fileName), movedPath);
        recoveryPath(Path.Combine(quarantinePath, fileName));
        await using var moved = quarantine.OpenFile(fileName);
        if (!await EnrollmentInputs.MatchesBundleFileAsync(moved, identity, digest))
            throw new IOException("The moved enrollment file differs from the verified request.");
        RequireVisibleDirectory(quarantinePath, quarantineIdentity);
        File.Delete(movedPath);
        AuthorityDisk.FlushDirectory(quarantine.PathOnHandle);
        RequireVisibleDirectory(quarantinePath, quarantineIdentity);
        Directory.Delete(parent.Entry(quarantineName));
        if (fallback is not null) AuthorityDisk.FlushDirectory(parent.PathOnHandle);
        AuthorityDisk.FlushDirectory(inbox.PathOnHandle);
    }

    [SupportedOSPlatform("linux")]
    private static bool CanHostQuarantine(EnrollmentDirectory directory)
    {
        var info = LinuxFileAccess.Inspect(directory.Handle);
        const uint sharedWrite = 0x12, sticky = 0x200;
        return info.Uid == AuthorityDisk.EffectiveUserId() && ((info.Mode & sharedWrite) == 0 || (info.Mode & sticky) != 0);
    }

    private static void RequireVisibleDirectory(string path, string identity)
    {
        using var visible = EnrollmentDirectory.Open(path);
        if (visible.Identity != identity) throw new IOException("The enrollment archive directory has changed.");
    }
}
