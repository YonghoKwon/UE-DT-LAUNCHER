using System.ComponentModel;
using System.Runtime.InteropServices;
using UeDtLauncher.Distribution.Authority;

namespace UeDtLauncher.Distribution;

internal static class EnrollmentArchive
{
    // Test seam at the transition from the verified file to the completed archive.
    internal static readonly AsyncLocal<Action<string, string>?> BeforePublish = new();

    internal static async Task<string> MoveAsync(string path, string inboxIdentity, string identity, string digest,
        Action<string> recoveryPath)
    {
        var inboxPath = Path.GetDirectoryName(path)!;
        var fileName = Path.GetFileName(path);
        var id = Guid.NewGuid().ToString("N");
        var donePath = Path.Combine(inboxPath, "done");
        var destinationName = digest + ".enroll.json";
        var destination = Path.Combine(donePath, destinationName);
        using var inbox = EnrollmentDirectory.Open(inboxPath);
        if (inbox.Identity != inboxIdentity) throw new IOException("Enrollment inbox identity changed.");
        await using var original = inbox.OpenFile(fileName, forRename: true);
        await RequireMatch(original, identity, digest);
        AuthorityDisk.ReserveInitializationDirectory(inbox.Entry("done"));
        using var done = inbox.OpenChild("done");

        if (OperatingSystem.IsWindows())
        {
            // The file handle denies concurrent write/delete and the directory handles pin the target path.
            BeforePublish.Value?.Invoke(donePath, path);
            AuthorityDisk.RenameWindowsHandle(original.SafeFileHandle, done.Entry(destinationName));
        }
        else
            await MoveLinuxAsync();
        return destination;

        async Task MoveLinuxAsync()
        {
            var scratchName = ".pending-" + id;
            var scratchEntry = done.Entry(scratchName);
            AuthorityDisk.ReserveInitializationDirectory(scratchEntry, exclusive: true);
            using var scratch = done.OpenChild(scratchName);
            var staged = scratch.Entry(fileName);
            var stagedPath = Path.Combine(donePath, scratchName, fileName);
            var detached = false;
            var published = false;
            try
            {
                // Take the entry out of the inbox. Verify the inode actually delivered by rename.
                AuthorityDisk.Rename(inbox.Entry(fileName), staged);
                detached = true;
                recoveryPath(stagedPath);
                await using var moved = scratch.OpenFile(fileName);
                await RequireMatch(moved, identity, digest);
                BeforePublish.Value?.Invoke(donePath, stagedPath);
                RequireVisibleDirectory(donePath, done.Identity);
                RequireVisibleDirectory(Path.GetDirectoryName(stagedPath)!, scratch.Identity);
                await RequireStagedMatch(scratch, fileName, identity, digest);
                LinkOpenFile(moved, done.Entry(destinationName));
                published = true;
                recoveryPath(destination);
                AuthorityDisk.FlushDirectory(done.PathOnHandle);
                await RequireStagedMatch(scratch, fileName, identity, digest);
                File.Delete(staged);
                detached = false;
                AuthorityDisk.FlushDirectory(inbox.PathOnHandle);
                RequireVisibleDirectory(donePath, done.Identity);
            }
            catch
            {
                if (detached && !published)
                {
                    try
                    {
                        // Restore only the originally verified inode. An unexpected file remains
                        // in the private scratch directory for the operator to inspect.
                        await RequireStagedMatch(scratch, fileName, identity, digest);
                        await RequireMatch(original, identity, digest);
                        LinkOpenFile(original, inbox.Entry(fileName));
                        recoveryPath(path);
                        await RequireStagedMatch(scratch, fileName, identity, digest);
                        File.Delete(staged);
                        detached = false;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { }
                }
                throw;
            }
            finally
            {
                // A substituted directory is outside this operation, even if it is empty.
                if (!detached && Directory.Exists(scratchEntry) &&
                    MaintenanceStorage.DirectoryIdentity(scratchEntry) == scratch.Identity)
                    Directory.Delete(scratchEntry);
            }
        }
    }

    private static async Task RequireStagedMatch(EnrollmentDirectory directory, string name, string identity, string digest)
    {
        await using var staged = directory.OpenFile(name);
        await RequireMatch(staged, identity, digest);
    }

    private static async Task RequireMatch(FileStream file, string identity, string digest)
    {
        if (!await EnrollmentInputs.MatchesBundleFileAsync(file, identity, digest))
            throw new IOException("The enrollment file has changed.");
    }

    private static void RequireVisibleDirectory(string path, string identity)
    {
        using var visible = EnrollmentDirectory.Open(path);
        if (visible.Identity != identity) throw new IOException("The enrollment archive directory has changed.");
    }

    private static void LinkOpenFile(FileStream file, string destination)
    {
        // AT_SYMLINK_FOLLOW resolves the source procfd to the held inode, not a
        // directory entry that another operator can replace between check and publication.
        const int current = -100, follow = 0x400;
        var source = FormattableString.Invariant($"/proc/self/fd/{(int)file.SafeFileHandle.DangerousGetHandle()}");
        if (LinkAt(current, source, current, destination, follow) != 0)
            throw new IOException("Cannot publish the verified enrollment file.", new Win32Exception(Marshal.GetLastPInvokeError()));
    }

    [DllImport("libc", EntryPoint = "linkat", SetLastError = true)]
    private static extern int LinkAt(int sourceDirectory, string source, int destinationDirectory, string destination, int flags);
}
