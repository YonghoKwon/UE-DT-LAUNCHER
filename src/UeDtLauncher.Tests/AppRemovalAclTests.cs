using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class AppRemovalAclTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LauncherUninstallCanIncludeOwnedAppsWithInheritedModify(bool simple)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        string payload;
        if (simple)
        {
            var layout = await fixture.ConfigureSimpleApp("fixture-pc", installPath: Path.Combine(ModifiableParent(fixture.Path), "simple-app"));
            payload = fixture.InstallSimpleApp(layout, "1.0.0");
        }
        else
        {
            AllowInheritedModify(Directory.CreateDirectory(fixture.Settings().InstallDir));
            payload = await fixture.AddApp();
        }
        var saved = Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(payload)!, "Saved")).FullName, "user.log");
        File.WriteAllText(saved, "keep user data");
        var plan = fixture.Plan(apps: true);
        Assert.Contains(plan.Entries, entry => entry.Path == payload && entry.Remove);
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(payload));
        Assert.Equal("keep user data", File.ReadAllText(saved));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task WritableRecordsCannotDeleteProtectedDataWithoutOptIn(bool simple, bool includeData)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var (app, metadata, payload) = await PlaceSharedInstallation(fixture, simple);
        var saved = Path.Combine(Directory.CreateDirectory(Path.Combine(app, "Saved")).FullName, "user.log");
        var lockedDown = Directory.CreateDirectory(Path.Combine(app, "private-settings"));
        var privateFile = Path.Combine(lockedDown.FullName, "preferences.ini");
        var ownAcl = lockedDown.GetAccessControl();
        ownAcl.SetAccessRuleProtection(true, true);
        lockedDown.SetAccessControl(ownAcl);
        var denied = Path.Combine(app, "denied.dat");
        foreach (var file in new[] { saved, privateFile, denied }) File.WriteAllText(file, "user data in a forged manifest");
        var deniedFile = new FileInfo(denied);
        var deniedAcl = deniedFile.GetAccessControl();
        deniedAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinGuestsSid, null),
            FileSystemRights.Delete, AccessControlType.Deny));
        deniedFile.SetAccessControl(deniedAcl);
        var output = await RewriteRecords(fixture, metadata, simple, manifest =>
        {
            foreach (var path in new[] { saved, privateFile, denied })
                manifest.Files.Add(new()
                {
                    Path = Path.GetRelativePath(app, path).Replace('\\', '/'), Size = new FileInfo(path).Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
                });
        });
        Assert.True(output.SharedWrite);
        var plan = Reader(fixture).ReadAppRemoval("fixture", app, default);
        var target = Assert.Single(plan.Targets);
        Assert.Null(target.Block);
        foreach (var path in new[] { saved, privateFile, denied })
        {
            var item = Assert.Single(target.Items, item => item.Path == path);
            Assert.False(item.Selected(false));
            Assert.True(item.Selected(true));
        }
        Assert.True(Assert.Single(target.Items, item => item.Path == payload).Selected(false));
        var result = Reader(fixture).ApplyAppRemoval(plan, includeData);
        Assert.False(result.Incomplete);
        Assert.False(File.Exists(payload));
        if (includeData)
        {
            Assert.False(Directory.Exists(app));
            Assert.Empty(result.Remaining);
        }
        else
        {
            var retained = Assert.Single(result.Folders);
            foreach (var path in new[] { saved, privateFile, denied })
                Assert.Equal("user data in a forged manifest", File.ReadAllText(Path.Combine(retained, Path.GetRelativePath(app, path))));
        }
    }

    [Theory]
    [InlineData(false, "absolute")]
    [InlineData(false, "dotdot")]
    [InlineData(false, "stream")]
    [InlineData(true, "absolute")]
    [InlineData(true, "dotdot")]
    [InlineData(true, "stream")]
    public async Task WritableRecordsCannotAuthorizeAnAbsoluteParentOrStreamPath(bool simple, string kind)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var (app, metadata, payload) = await PlaceSharedInstallation(fixture, simple);
        var outside = Path.Combine(fixture.Path, "outside.txt");
        File.WriteAllText(outside, "outside app");
        var forged = kind switch { "absolute" => outside, "dotdot" => "folder/../user.log", _ => "payload.dat:alternate" };
        await RewriteRecords(fixture, metadata, simple, manifest => manifest.Files.Add(new()
        { Path = forged, Size = new FileInfo(outside).Length, Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outside))) }));
        var plan = Reader(fixture).ReadAppRemoval("fixture", app, default);
        Assert.Contains("경로", Assert.Single(plan.Targets).Block);
        Assert.True(Reader(fixture).ApplyAppRemoval(plan, includeData: true).Incomplete);
        Assert.True(File.Exists(payload));
        Assert.Equal("outside app", File.ReadAllText(outside));
    }

    [Fact]
    public void ElevatedAdministratorsOwnerDoesNotStandInForTheUserSid()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var path = ModifiableParent(fixture.Path);
        using var lease = new WindowsPathLease();
        var handle = lease.PinDirectoryForOwnerCheck(path);
        var actual = WindowsPathLease.ReadOwnerAndAcl(handle).Owner!;
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        using var current = WindowsIdentity.GetCurrent();
        var expected = actual.Equals(administrators) ? current.User : administrators;
        Assert.Throws<LogFileCleanup.AppRemovalOwnerException>(() =>
        {
            if (OperatingSystem.IsWindows()) _ = LogFileCleanup.RequireAppOwner(handle, expected);
        });
    }

    [SupportedOSPlatform("windows")]
    internal static string ModifiableParent(string parent)
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, "public-apps"));
        AllowInheritedModify(directory);
        return directory.FullName;
    }

    [SupportedOSPlatform("windows")]
    internal static string InstallParentWithInheritedModify(string localParent)
    {
        if (Environment.GetEnvironmentVariable("UE_DT_R14_6B_TEST_DRIVE") != "1") return ModifiableParent(localParent);
        var directory = Directory.CreateDirectory(Path.Combine(@"D:\", "uedt-r14-6b-" + Guid.NewGuid().ToString("N")));
        var inherited = false;
        foreach (FileSystemAccessRule rule in directory.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)))
            inherited |= rule.IsInherited && rule.IdentityReference is SecurityIdentifier sid &&
                sid.IsWellKnown(WellKnownSidType.AuthenticatedUserSid) &&
                (rule.FileSystemRights & FileSystemRights.Modify) == FileSystemRights.Modify;
        Assert.True(inherited);
        return directory.FullName;
    }

    [SupportedOSPlatform("windows")]
    internal static void AllowInheritedModify(DirectoryInfo directory)
    {
        var acl = directory.GetAccessControl();
        acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
            FileSystemRights.Modify, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        directory.SetAccessControl(acl);
    }

    [SupportedOSPlatform("windows")]
    private static async Task<(string App, string Metadata, string Payload)> PlaceSharedInstallation(
        PortableUninstallTests.Fixture fixture, bool simple)
    {
        await fixture.Register();
        if (simple)
        {
            var layout = await fixture.ConfigureSimpleApp("fixture-pc", installPath: Path.Combine(ModifiableParent(fixture.Path), "simple-app"));
            var payload = fixture.InstallSimpleApp(layout, "1.0.0");
            return (layout.Root, Path.Combine(layout.Root, SimpleInstallLayout.Metadata), payload);
        }
        var original = await fixture.AddApp();
        var backupRoot = Directory.CreateDirectory(Path.Combine(fixture.Metadata, "backups"));
        AllowInheritedModify(backupRoot);
        var app = backupRoot.CreateSubdirectory("20000101000001").FullName;
        var copy = Path.Combine(app, Path.GetFileName(original));
        File.Copy(original, copy);
        var metadata = Path.Combine(app, BackupManager.MetaDirName);
        Directory.CreateDirectory(metadata);
        return (app, metadata, copy);
    }

    private static async Task<UninstallFile> RewriteRecords(PortableUninstallTests.Fixture fixture, string metadata,
        bool simple, Action<LauncherManifest> change)
    {
        var app = Path.GetDirectoryName(metadata)!;
        var source = simple ? metadata : fixture.Metadata;
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(Path.Combine(source, "installed-manifest.json"));
        var state = await JsonFiles.ReadAsync<InstallState>(Path.Combine(source, "install-state.json"));
        change(manifest);
        var writable = simple ? metadata : Directory.CreateDirectory(Path.Combine(fixture.Path, "backup-proof")).FullName;
        var manifestPath = Path.Combine(writable, "installed-manifest.json");
        var statePath = Path.Combine(writable, "install-state.json");
        await JsonFiles.WriteAsync(manifestPath, manifest);
        state.ManifestSha256 = await Hashing.Sha256FileAsync(manifestPath);
        await JsonFiles.WriteAsync(statePath, state);
        if (simple)
        {
            var markerPath = Path.Combine(metadata, "identity.json");
            var marker = await JsonFiles.ReadAsync<SimpleInstallLayout.Installation>(markerPath);
            await JsonFiles.WriteAsync(markerPath, marker with
            { ManifestSha256 = state.ManifestSha256, StateSha256 = await Hashing.Sha256FileAsync(statePath) });
        }
        else await BackupManager.WriteBackupMetadataAsync(app, new BackupInfo
            { PreviousVersion = "1.0.0", NewVersion = "1.0.0", AddedPaths = [] }, manifestPath, statePath,
                includeInventoryDigest: true);
        return LogFileCleanup.ReadUninstallFile(Path.Combine(metadata, "installed-manifest.json"), appDataRoot: app);
    }

    private static PortableUninstall Reader(PortableUninstallTests.Fixture fixture) =>
        new(fixture.Configuration, fixture.Executable, new(true, false), fixture.Account);
}
