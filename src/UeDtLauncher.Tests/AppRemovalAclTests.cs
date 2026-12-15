using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Xunit;
using Xunit.Abstractions;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class AppRemovalAclTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SharedRecordWriterMustAlsoHaveWriteAndDeleteOnTheListedFile(bool simple, bool differentWriter)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        var (app, metadata, _) = await PlaceSharedInstallation(fixture, simple);
        using var current = WindowsIdentity.GetCurrent();
        const InheritanceFlags children = InheritanceFlags.ObjectInherit | InheritanceFlags.ContainerInherit;
        var authenticated = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        // The note inherits the root ACL, not the separate record directory ACL.
        var rootAcl = new DirectoryInfo(app).GetAccessControl();
        rootAcl.SetAccessRuleProtection(true, preserveInheritance: false);
        rootAcl.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.FullControl,
            children, PropagationFlags.None, AccessControlType.Allow));
        rootAcl.AddAccessRule(new FileSystemAccessRule(authenticated, FileSystemRights.ReadAndExecute,
            children, PropagationFlags.None, AccessControlType.Allow));
        if (differentWriter)
            rootAcl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null),
                FileSystemRights.Modify, children, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(app).SetAccessControl(rootAcl);
        AllowInheritedModify(new DirectoryInfo(metadata));
        var rootNotes = Path.Combine(app, "notes.txt");
        await File.WriteAllTextAsync(rootNotes, "notes at the install root");
        var stage = Directory.CreateDirectory(Path.Combine(fixture.Path, "private-stage"));
        var stageAcl = new DirectorySecurity();
        stageAcl.SetAccessRuleProtection(true, false);
        stageAcl.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.FullControl,
            children, PropagationFlags.None, AccessControlType.Allow));
        stage.SetAccessControl(stageAcl);
        var staged = Path.Combine(stage.FullName, "installed.dat");
        var installed = Path.Combine(app, Path.GetFileName(staged));
        await File.WriteAllTextAsync(staged, "managed data moved from private staging");
        File.Move(staged, installed);
        var records = await RewriteRecords(fixture, metadata, simple, manifest =>
        {
            foreach (var path in new[] { rootNotes, installed })
                manifest.Files.Add(new()
                {
                    Path = Path.GetFileName(path), Size = new FileInfo(path).Length,
                    Sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))
                });
        });
        var file = LogFileCleanup.ReadUninstallFile(rootNotes, appDataRoot: app);
        Assert.Contains(authenticated.Value, records.SharedWriterSids);
        Assert.False(file.ProtectedPermissions);
        Assert.DoesNotContain(authenticated.Value, file.WriteDeleteSids);
        var reader = Reader(fixture);
        var plan = reader.ReadAppRemoval("fixture", app, default);
        var target = Assert.Single(plan.Targets);
        Assert.Null(target.Block);
        var note = Assert.Single(target.Items, item => item.Path == rootNotes);
        Assert.False(note.Selected(includeData: false));
        Assert.True(note.Selected(includeData: true));
        var managed = Assert.Single(target.Items, item => item.Path == installed);
        Assert.True(managed.File?.PrivateAppAccess);
        Assert.True(managed.Selected(includeData: false));
        var result = Reader(fixture).ApplyAppRemoval(plan, includeData: false);
        Assert.False(result.Incomplete);
        Assert.False(File.Exists(installed));
        Assert.Equal("notes at the install root", File.ReadAllText(Path.Combine(Assert.Single(result.Folders), "notes.txt")));
    }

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
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsUninstallKeepsOnlyTheAppWithAMismatchedInventory(bool previous)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        string app, metadata, payload;
        if (previous)
        {
            (app, metadata, payload) = await PlaceSharedInstallation(fixture, simple: false);
            await RewriteRecords(fixture, metadata, simple: false, _ => { });
        }
        else
        {
            await fixture.Register();
            payload = await fixture.AddApp();
            app = Path.GetDirectoryName(payload)!;
            metadata = fixture.Metadata;
        }
        var notes = Path.Combine(app, "notes.txt");
        await File.WriteAllTextAsync(notes, "ordinary user file");
        var manifestPath = Path.Combine(metadata, "installed-manifest.json");
        var manifest = await JsonFiles.ReadAsync<LauncherManifest>(manifestPath);
        manifest.Files.Add(new() { Path = "notes.txt", Sha256 = await Hashing.Sha256FileAsync(notes), Size = new FileInfo(notes).Length });
        await JsonFiles.WriteAsync(manifestPath, manifest);

        foreach (var scope in new[] { app, null })
        {
            var plan = Reader(fixture).ReadAppRemoval("fixture", scope, default);
            Assert.Contains("일치하지 않", Assert.Single(plan.Targets, target => target.App.Path == app).Block);
        }
        Assert.Empty(fixture.Plan().Blocks);
        var uninstall = fixture.Plan(apps: true);
        Assert.Empty(uninstall.Blocks);
        Assert.Contains(uninstall.Entries, entry => entry.Path == app && !entry.Remove && entry.Reason.Contains("일치하지 않"));
        Assert.DoesNotContain(uninstall.Entries, entry => entry.Remove && SafePath.IsInside(app, entry.Path, SafePath.FileSystemComparison));
        Assert.Equal(0, fixture.Execute(uninstall));
        Assert.False(File.Exists(fixture.Executable));
        Assert.True(File.Exists(payload));
        Assert.Equal("ordinary user file", await File.ReadAllTextAsync(notes));
        Assert.Equal(!previous, File.Exists(Path.Combine(fixture.Settings().InstallDir, "fixture", "prod", "stable", "1.0.0",
            "windows-x64", Path.GetFileName(payload))));
    }

    [Fact]
    public async Task PartialRemovalRecordFrom4553c493CanFinish()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var payload = await fixture.AddApp();
        var app = Path.GetDirectoryName(payload)!;
        var manifestPath = Path.Combine(fixture.Metadata, "installed-manifest.json");
        var statePath = Path.Combine(fixture.Metadata, "install-state.json");
        var recorded = new[] { statePath, manifestPath }.Select(path => LogFileCleanup.ReadUninstallFile(path)).Select(file => new
        {
            file.Path, file.Bytes, file.Identity, file.Sha256, file.VerifiedSlot, file.MountRoot, file.CurrentOwnerOnly, file.FileId
        }).ToArray();
        var notes = Path.Combine(app, "notes.txt");
        await File.WriteAllTextAsync(notes, "leave me");
        var marker = InstalledAppRemovalState.Marker(app, fixture.Metadata, null, false);
        RuntimeStatePersistence.WriteSnapshot(marker, new
        {
            Path = app, Release = new ReleaseSelection("fixture", "prod", "stable", "windows-x64", "1.0.0"),
            DirectoryIdentity = PortableUninstallFiles.DirectoryIdentity(app), Records = recorded, Complete = false
        });
        // The previous launcher removed the payload and one metadata file before it stopped.
        File.Delete(payload);
        File.Delete(statePath);
        var plan = Reader(fixture).ReadAppRemoval("fixture", app, default);
        Assert.Null(Assert.Single(plan.Targets).Block);
        Assert.False(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete);
        Assert.False(File.Exists(manifestPath));
        Assert.True(InstalledAppRemovalState.Read(marker, app)?.Complete);
        Assert.Equal("leave me", await File.ReadAllTextAsync(notes));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdministratorsOwnedAppAndRegistrationAreAccepted(bool uninstallLauncher)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc", installPath: Path.Combine(ModifiableParent(fixture.Path), "simple-app"));
        var payload = fixture.InstallSimpleApp(layout, "1.0.0");
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        using var current = WindowsIdentity.GetCurrent();
        Assert.True(WindowsPortableStorage.IsAppRemovalOwner(current.User, current.User!));
        Assert.True(WindowsPortableStorage.IsAppRemovalOwner(administrators, current.User!));
        Assert.True(WindowsPortableStorage.IsAppRemovalOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), current.User!));
        Assert.True(WindowsPortableStorage.IsUninstallOwner(administrators, current.User!));
        Assert.True(WindowsPortableStorage.IsUninstallOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), current.User!));
        Assert.False(WindowsPortableStorage.IsAppRemovalOwner(OtherAccount(), current.User!));

        if (!TrySetOwner(layout.Root, directory: true, administrators)) return;
        if (!TrySetOwner(payload, directory: false, administrators)) return;
        if (!TrySetOwner(fixture.Configuration, directory: false, administrators)) return;

        if (uninstallLauncher)
        {
            var plan = fixture.Plan(apps: true);
            Assert.Empty(plan.Blocks);
            Assert.Contains(plan.Entries, entry => entry.Path == payload && entry.Remove);
            Assert.Equal(0, fixture.Execute(plan));
        }
        else
        {
            var plan = Reader(fixture).ReadAppRemoval("fixture", layout.Root, default);
            Assert.Null(Assert.Single(plan.Targets).Block);
            Assert.False(Reader(fixture).ApplyAppRemoval(plan, includeData: false).Incomplete);
        }
        Assert.False(File.Exists(payload));
    }

    [Fact]
    public async Task AnAddedFileThatCannotBeDeletedDoesNotBlockSimpleAppRemoval()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new PortableUninstallTests.Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc", installPath: Path.Combine(ModifiableParent(fixture.Path), "simple-app"));
        var payload = fixture.InstallSimpleApp(layout, "1.0.0");
        var log = Path.Combine(Directory.CreateDirectory(Path.Combine(layout.Root, "Saved")).FullName, "other-user.log");
        await File.WriteAllTextAsync(log, "keep this file");
        using var current = WindowsIdentity.GetCurrent();
        var other = OtherAccount();
        Assert.False(WindowsPortableStorage.IsAppRemovalOwner(other, current.User!));

        var foreignOwner = TrySetOwner(log, directory: false, other);
        var info = new FileInfo(log);
        var originalAcl = info.GetAccessControl(AccessControlSections.Access);
        if (!foreignOwner)
        {
            // An unprivileged test account cannot assign a foreign owner. Exercise the
            // same per-file retention path with an unreadable file in that case.
            var restricted = info.GetAccessControl(AccessControlSections.Access);
            restricted.AddAccessRule(new FileSystemAccessRule(current.User!, FileSystemRights.ReadData, AccessControlType.Deny));
            info.SetAccessControl(restricted);
        }
        try
        {
            var plan = Reader(fixture).ReadAppRemoval("fixture", layout.Root, default);
            var target = Assert.Single(plan.Targets);
            Assert.Null(target.Block);
            var item = Assert.Single(target.Items, entry => entry.Path == log);
            Assert.False(item.Selected(true));
            if (foreignOwner) Assert.Contains("다른 Windows 계정", item.Reason);
            var result = Reader(fixture).ApplyAppRemoval(plan, includeData: true);
            Assert.False(result.Incomplete);
            Assert.Contains(result.Remaining, entry => entry.Path == log);
            Assert.False(File.Exists(payload));
        }
        finally
        {
            if (!foreignOwner)
            {
                var restored = info.GetAccessControl(AccessControlSections.Access);
                restored.SetSecurityDescriptorBinaryForm(originalAcl.GetSecurityDescriptorBinaryForm(), AccessControlSections.Access);
                info.SetAccessControl(restored);
            }
        }
        Assert.Equal("keep this file", await File.ReadAllTextAsync(log));
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier OtherAccount() => new("S-1-5-21-100-200-300-1001");

    [SupportedOSPlatform("windows")]
    private bool TrySetOwner(string path, bool directory, SecurityIdentifier owner)
    {
        var item = directory ? (FileSystemInfo)new DirectoryInfo(path) : new FileInfo(path);
        try
        {
            if (item is DirectoryInfo folder)
            {
                var acl = folder.GetAccessControl(AccessControlSections.Owner);
                acl.SetOwner(owner);
                folder.SetAccessControl(acl);
                Assert.Equal(owner, folder.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }
            else
            {
                var file = (FileInfo)item;
                var acl = file.GetAccessControl(AccessControlSections.Owner);
                acl.SetOwner(owner);
                file.SetAccessControl(acl);
                Assert.Equal(owner, file.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
            }
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or
            System.ComponentModel.Win32Exception { NativeErrorCode: 1307 or 1314 })
        {
            output.WriteLine($"SetOwner unavailable for {owner.Value}: {error.GetType().Name}: {error.Message}");
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    internal static string ModifiableParent(string parent, string name = "public-apps")
    {
        var directory = Directory.CreateDirectory(Path.Combine(parent, name));
        AllowInheritedModify(directory);
        return directory.FullName;
    }

    [SupportedOSPlatform("windows")]
    internal static string InstallParentWithInheritedModify(string localParent, string localName = "public-apps")
    {
        if (Environment.GetEnvironmentVariable("UE_DT_R14_6B_TEST_DRIVE") != "1") return ModifiableParent(localParent, localName);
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
