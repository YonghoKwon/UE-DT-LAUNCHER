using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using UeDtLauncher.Gui;
using Xunit;
using Xunit.Abstractions;

namespace UeDtLauncher.Tests;

public sealed class WindowsLongPathTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(@"C:\local\payload", @"\\?\C:\local\payload")]
    [InlineData(@"C:\", @"\\?\C:\")]
    [InlineData(@"C:\local\payload ", @"\\?\C:\local\payload")]
    [InlineData(@"\\?\C:\local\payload ", @"\\?\C:\local\payload ")]
    [InlineData(@"\\server\share\payload", @"\\?\UNC\server\share\payload")]
    [InlineData(@"\\?\UNC\server\share\payload", @"\\?\UNC\server\share\payload")]
    [InlineData(@"\\?\C:\local\payload", @"\\?\C:\local\payload")]
    [InlineData(@"\\.\C:\local\payload", @"\\.\C:\local\payload")]
    [InlineData(@"C:/local/folder/../payload", @"\\?\C:\local\payload")]
    public void Win32PathConversion(string path, string expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, SafePath.ToWindowsExtendedPath(path));
    }

    [Fact]
    public void Win32PathConversionResolvesRelativePathsBeforeAddingPrefix()
    {
        if (!OperatingSystem.IsWindows()) return;
        var expected = Path.Combine(Directory.GetCurrentDirectory(), "payload");
        Assert.Equal(@"\\?\" + expected, SafePath.ToWindowsExtendedPath(@"subfolder\..\payload"));
    }

    [Fact]
    public async Task PortableUninstallRemovesOver400CharResumeCacheFilesAndEmptyDirs()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture(pathSuffix: new string('p', 84));
        var cache = await CreateResumeCache(fixture);
        var partial = Path.Combine(cache, new string('c', 64) + ".partial");
        var record = Path.Combine(cache, "resume.json");
        File.WriteAllText(partial, "resume data");
        Assert.True(partial.Length >= 400, $"Expected a path of at least 400 characters, got {partial.Length}.");
        output.WriteLine($"Resume partial length: {partial.Length} UTF-16 code units");

        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => entry.Remove && entry.Path == partial);
        Assert.Contains(plan.Entries, entry => entry.Remove && entry.Path == record);

        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(partial));
        Assert.False(File.Exists(record));
        Assert.False(Directory.Exists(cache));
        Assert.False(Directory.Exists(Path.GetDirectoryName(cache)));
    }

    [Fact]
    public async Task PortableUninstallPreservesLongJunctionAndItsTarget()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture(pathSuffix: new string('p', 84));
        var cache = await CreateResumeCache(fixture);
        var target = Directory.CreateDirectory(Path.Combine(fixture.Path, "outside")).FullName;
        var sentinel = Path.Combine(target, "keep.txt");
        File.WriteAllText(sentinel, "outside");
        var temporaryJunction = Path.Combine(fixture.Path, "junction");
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{temporaryJunction}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await process.StandardError.ReadToEndAsync());
        var junction = Path.Combine(cache, new string('a', 64) + ".partial");
        Directory.Move(temporaryJunction, junction);
        Assert.True(junction.Length >= 400);
        var symbolic = Path.Combine(cache, new string('d', 64) + ".partial");
        try
        {
            var symbolicCreated = true;
            try { File.CreateSymbolicLink(symbolic, sentinel); }
            catch (IOException error) when ((error.HResult & 0xffff) == 1314) { symbolicCreated = false; }
            output.WriteLine(symbolicCreated ? "Long junction and symbolic link created." :
                "Long junction created. The account lacked symbolic link creation privileges (Win32 1314).");
            File.WriteAllText(fixture.Configuration + ".doctor.json", "{");
            Assert.True(File.Exists(fixture.Configuration + ".doctor.json"));

            var plan = fixture.Plan();
            Assert.Empty(plan.Blocks);
            Assert.Contains(plan.Entries, entry => !entry.Remove && entry.Path == junction);
            if (symbolicCreated) Assert.Contains(plan.Entries, entry => !entry.Remove && entry.Path == symbolic);

            Assert.Equal(0, fixture.Execute(plan));
            Assert.True(File.GetAttributes(junction).HasFlag(FileAttributes.ReparsePoint));
            if (symbolicCreated) Assert.True(File.GetAttributes(symbolic).HasFlag(FileAttributes.ReparsePoint));
            Assert.Equal("outside", File.ReadAllText(sentinel));
            using var receipt = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(fixture.Account.ReceiptRoot, "*.json").Single()));
            var unverified = receipt.RootElement.GetProperty("unverifiedLauncherPaths").EnumerateArray()
                .Select(path => path.GetString()).ToArray();
            Assert.Contains(junction, unverified);
            if (symbolicCreated) Assert.Contains(symbolic, unverified);
            Assert.DoesNotContain(fixture.Configuration + ".doctor.json", unverified);
        }
        finally
        {
            File.Delete(symbolic);
            if (Directory.Exists(junction)) Directory.Delete(SafePath.ToWindowsExtendedPath(junction));
        }
    }

    [Fact]
    public void LogCleanupRemovesAnExpiredLogAtALongPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var dir = Directory.CreateDirectory(Path.Combine(fixture.Path, new string('a', 170), new string('b', 160))).FullName;
        var log = Path.Combine(dir, "launcher-20200101.log");
        File.WriteAllText(log, "expired");
        using var identity = WindowsIdentity.GetCurrent();
        var directoryInfo = new DirectoryInfo(dir);
        var logInfo = new FileInfo(log);
        output.WriteLine($"Directory and log initially owned by current user: {IsCurrentOwner(directoryInfo.GetAccessControl())}, {IsCurrentOwner(logInfo.GetAccessControl())}.");
        PortableUninstallTests.Fixture.SetCurrentOwner(dir, log);
        Assert.True(IsCurrentOwner(directoryInfo.GetAccessControl()));
        Assert.True(IsCurrentOwner(logInfo.GetAccessControl()));
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddDays(-10));
        Assert.True(log.Length >= 400);
        var inventory = new LogFileCleanup.Inventory();
        inventory.Add(dir, _ => true, keep: 0, TimeSpan.FromDays(1));

        var preview = inventory.Plan();
        Assert.Equal(log, Assert.Single(preview.Items).Path);
        Assert.Equal(1, LogFileCleanup.Apply(preview).Removed);
        Assert.False(File.Exists(log));

        bool IsCurrentOwner(FileSystemSecurity security) =>
            identity.User!.Equals(security.GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public void PortableUpdateStorageValidatesAndProtectsLongPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var dir = Path.Combine(fixture.Path, new string('a', 170), new string('b', 160));
        WindowsPortableStorage.EnsurePrivateDirectory(dir);
        using var identity = WindowsIdentity.GetCurrent();
        WindowsPortableStorage.ValidateUpdateDirectory(dir, identity.User!.Value);
        var path = Path.Combine(dir, "record.json");
        using (WindowsPortableStorage.CreatePrivateLog(path)) { }
        WindowsPortableStorage.RepairOwnedFile(path, requireProtectedAcl: true);
        Assert.Equal(dir, WindowsPathLease.ResolveExistingPath(dir));
        Assert.NotNull(WindowsPathLease.InspectPathIdentity(path));
    }

    [Fact]
    public void InstallLocationProbeCreatesAndRemovesOnlyItsLongDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var root = Directory.CreateDirectory(Path.Combine(fixture.Path, new string('a', 170))).FullName;
        var nested = Path.Combine(root, new string('b', 170));
        Assert.True(nested.Length >= 400);
        PortableInstallLocation.ProbeInstallDirectory(root, nested);
        Assert.True(Directory.Exists(root));
        Assert.False(Directory.Exists(nested));
    }

    [Fact]
    public void ReadsThePublishedShortcutMarkerAndReplacesARuntimeSnapshotAtLongPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var root = Directory.CreateDirectory(Path.Combine(fixture.Path, new string('a', 170), new string('b', 160))).FullName;
        var executable = Path.Combine(root, "UeDtLauncher.exe");
        File.Copy(ConsoleStreamsTests.Launcher, executable);
        Assert.True(WindowsIntegration.ReadConfigBoundShortcutSupport(executable));

        var snapshot = Path.Combine(root, "runtime-state.json");
        RuntimeStatePersistence.WriteSnapshot(snapshot, "first");
        using var old = RuntimeStatePersistence.ReadSnapshot(snapshot);
        RuntimeStatePersistence.WriteSnapshot(snapshot, "second");
        using var current = RuntimeStatePersistence.ReadSnapshot(snapshot);
        Assert.Equal("first", old!.RootElement.GetString());
        Assert.Equal("second", current!.RootElement.GetString());
    }

    private static async Task<string> CreateResumeCache(PortableUninstallTests.Fixture fixture)
    {
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");
        var release = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "1.0.0");
        var owner = RuntimeIdentities.Current().Owner;
        var digest = new string('b', 64);
        var cache = Path.Combine(layout.StateDirectory, "resume-cache", "v3",
            ResumeCache.Digest(owner + "\0" + release.ReleaseId), digest);
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "resume.json"), JsonSerializer.Serialize(
            new ResumeRecord(3, release.ReleaseId, digest, owner, "", 1024), JsonFiles.Options));
        return cache;
    }
}
