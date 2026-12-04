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

        // Linux renames directory entries, so verify what was moved before unlinking it.
        var quarantineName = ".enrollment-delete-" + Guid.NewGuid().ToString("N");
        var quarantinePath = Path.Combine(inboxPath, quarantineName);
        AuthorityDisk.ReserveInitializationDirectory(inbox.Entry(quarantineName), requireNew: true);
        using var quarantine = inbox.OpenChild(quarantineName);
        var quarantineIdentity = quarantine.Identity;
        var movedPath = quarantine.Entry(fileName);
        BeforeMove.Value?.Invoke(quarantinePath, path);
        RequireVisibleDirectory(quarantinePath, quarantineIdentity);
        AuthorityDisk.Rename(inbox.Entry(fileName), movedPath);
        recoveryPath(Path.Combine(quarantinePath, fileName));
        await using var moved = quarantine.OpenFile(fileName);
        if (!await EnrollmentInputs.MatchesBundleFileAsync(moved, identity, digest))
            throw new IOException("The moved enrollment file differs from the verified request.");
        File.Delete(movedPath);
        AuthorityDisk.FlushDirectory(quarantine.PathOnHandle);
        RequireVisibleDirectory(quarantinePath, quarantineIdentity);
        Directory.Delete(inbox.Entry(quarantineName));
        AuthorityDisk.FlushDirectory(inbox.PathOnHandle);
    }

    private static void RequireVisibleDirectory(string path, string identity)
    {
        using var visible = EnrollmentDirectory.Open(path);
        if (visible.Identity != identity) throw new IOException("The enrollment archive directory has changed.");
    }
}
