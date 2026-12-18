using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

[Collection(ProcessAndStorageCollection.Name)]
public sealed class PortableUninstallTests
{
    [Fact]
    public async Task ReinstalledSimpleAppAndRetiredUserNoteAreBothPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        fixture.InstallSimpleApp(layout, "1.0.0");
        const string note = "operator notes";
        await File.WriteAllTextAsync(Path.Combine(layout.Root, "notes.txt"), note);
        fixture.InstallSimpleApp(layout, "2.0.0");
        fixture.InstallSimpleApp(layout, "3.0.0");

        var preserved = Assert.Single(Directory.EnumerateDirectories(fixture.Path, "simple-app.preserved-*"));
        var notePath = Path.Combine(preserved, "notes.txt");
        Assert.Equal(0, fixture.Execute(fixture.Plan(apps: true)));
        Assert.False(File.Exists(SimpleInstallLayout.ManifestPath(preserved)));
        Assert.Equal(note, await File.ReadAllTextAsync(notePath));

        await fixture.Register();
        layout = await fixture.ConfigureSimpleApp("fixture-reenrolled");
        var app = fixture.InstallSimpleApp(layout, "3.0.0");
        Assert.True(File.Exists(Path.Combine(layout.StateDirectory, "runtime-state.json")));
        var appHash = Hash(app);
        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        Assert.Equal(0, fixture.Execute(plan));
        Assert.Equal(note, await File.ReadAllTextAsync(notePath));
        Assert.Equal(appHash, Hash(app));
        Assert.False(File.Exists(fixture.Executable));
    }

    [Fact]
    public async Task UnfinishedSwapAloneRefusesEvenWithoutCurrentApp()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var layout = await fixture.ConfigureSimpleApp("fixture-pc");
        var journal = new SimpleFolderSwap.Journal(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            HadLive: false, Live: null, HadPrevious: false, Previous: null, Rollback: false, Committed: false);
        await JsonFiles.WriteAsync(layout.JournalPath, journal);
        Assert.False(Directory.Exists(layout.Root));
        var before = Snapshot(fixture.Path);
        var plan = fixture.Plan();
        Assert.Contains(plan.Blocks, block => block.Contains(layout.Root, StringComparison.OrdinalIgnoreCase));
        Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(plan));
        Assert.Equal(before, Snapshot(fixture.Path));
    }

    [Fact]
    public async Task AcceptedTrialHasAConfigurationBoundShutdownReceiver()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var preferences = Path.Combine(fixture.Path, "ui-preferences.json");
        var attempt = Guid.NewGuid().ToString("N");
        using var trial = UeDtLauncher.Gui.LauncherGuiInstance.TryReserve(preferences, LauncherEdition.General, attempt, fixture.Configuration);
        Assert.NotNull(trial);
        var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        trial.SetUninstallCloseHandler(() => requested.TrySetResult());
        var name = UeDtLauncher.Gui.LauncherGuiInstance.UninstallEndpoint(preferences, LauncherEdition.General, fixture.Configuration, attempt);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await client.ConnectAsync(timeout.Token);
        await client.WriteAsync(new byte[] { 1 }, timeout.Token);
        await requested.Task.WaitAsync(timeout.Token);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task PlannedPathsAndActualFileRemovalAreEqual(bool apps, bool logs)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var diagnosis = await fixture.AddDiagnosis("fixture-pc");
        var before = Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories).ToHashSet(SafePath.FileSystemComparer);
        var plan = fixture.Plan(apps, logs);
        var approved = plan.Entries.Where(entry => entry.Remove && entry.Kind == "file")
            .Select(entry => entry.Path).ToHashSet(SafePath.FileSystemComparer);
        Assert.Equal(apps, approved.Contains(app));
        Assert.Equal(logs, approved.Contains(diagnosis));
        Assert.Equal(0, fixture.Execute(plan));
        var after = Directory.GetFiles(fixture.Path, "*", SearchOption.AllDirectories);
        Assert.Equal(approved.Order(SafePath.FileSystemComparer), before.Except(after, SafePath.FileSystemComparer).Order(SafePath.FileSystemComparer));
    }

    [Fact]
    public async Task InstallationWorkingDirectoryRefusesBeforeAnyDeletion()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        Directory.CreateDirectory(Path.Combine(fixture.Launcher, "launcher-update-state"));
        var staging = Path.Combine(fixture.Launcher, "staging");
        Directory.CreateDirectory(Path.Combine(staging, "launcher", "transfer-windows-x64-general"));
        var plan = fixture.Plan();
        Assert.Contains(plan.Entries, entry => entry.Path == staging && entry.Kind == "empty-directory");
        var before = Snapshot(fixture.Path);
        var previous = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(fixture.Launcher);
            var error = Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(plan));
            Assert.Contains(fixture.Launcher, error.Message);
            Assert.Contains("터미널", error.Message);
            Assert.Equal(before, Snapshot(fixture.Path));
        }
        finally { Directory.SetCurrentDirectory(previous); }
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(Directory.Exists(fixture.Launcher));
    }

    [Fact]
    public async Task UserFilesAloneDoNotPreventSecondRemovalButPartialRecordsDo()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var userFile = Path.Combine(Path.GetDirectoryName(app)!, "custom.txt");
        File.WriteAllText(userFile, "user");
        Assert.Equal(0, fixture.Execute(fixture.Plan(apps: true)));
        await fixture.Register();
        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => entry.Path == Path.GetDirectoryName(app) && !entry.Remove);
        var record = Path.Combine(fixture.Metadata, "install-state.json");
        await JsonFiles.WriteAsync(record, new InstallState());
        var incomplete = fixture.Plan();
        Assert.NotEmpty(incomplete.Blocks);
        File.Delete(record);
        Assert.Equal(0, fixture.Execute(fixture.Plan()));
        Assert.Equal("user", File.ReadAllText(userFile));
    }

    [Fact]
    public async Task UnfinishedInstallationJournalRefusesWithoutChangingFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        _ = await fixture.AddApp();
        await JsonFiles.WriteAsync(Path.Combine(fixture.Metadata, "transaction.json"),
            new { Status = UpdateTransactionStatus.Applying });
        var snapshot = Snapshot(fixture.Path);
        var plan = fixture.Plan(apps: true);
        Assert.NotEmpty(plan.Blocks);
        Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(plan));
        Assert.Equal(snapshot, Snapshot(fixture.Path));
    }

    [Fact]
    public async Task PostHandoffRefusalLeavesAReasonAndNoRemovedPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        WindowsPortableStorage.EnsurePrivateDirectory(fixture.Account.ReceiptRoot);
        var report = Path.Combine(fixture.Account.ReceiptRoot, "outcome.json");
        await JsonFiles.WriteAsync(report, new
        {
            Status = "진행 중", fixture.Configuration, fixture.Executable,
            Removed = Array.Empty<string>(), Remaining = new[] { fixture.Executable }, Kept = Array.Empty<string>()
        });
        PortableUninstall.RecordWorkerRefusal(report, "후보 파일이 바뀌었습니다.");
        using var document = JsonDocument.Parse(File.ReadAllText(report));
        Assert.Equal("시작 거부", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("후보 파일이 바뀌었습니다.", document.RootElement.GetProperty("reason").GetString());
        Assert.Empty(document.RootElement.GetProperty("removed").EnumerateArray());
        Assert.Equal(fixture.Executable, document.RootElement.GetProperty("remaining")[0].GetString());
    }

    [Fact]
    public async Task DifferentRegistrationMatchesOnlyCompleteNameAndPath()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var other = Path.Combine(fixture.Launcher, "other.json");
        var settings = fixture.Settings();
        settings.Security.CredentialName = "PC1";
        await JsonFiles.WriteAsync(other, settings);
        var catalog = new UninstallRegistrations(fixture.Configuration, fixture.Launcher, fixture.Account);
        catalog.Discover();
        Assert.True(catalog.MentionsOtherRegistration("PC1 " + other));
        Assert.False(catalog.MentionsOtherRegistration("PC10 " + other + ".bak"));
    }

    [Theory]
    [InlineData("manifest.json")]
    [InlineData("manifest.sig")]
    public async Task UnreadableSlotDocumentRefusesEvenFromTheBase(string lockedDocument)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var key = Path.Combine(fixture.Path, "trust.pem");
        using (var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256)) File.WriteAllText(key, signing.ExportSubjectPublicKeyInfoPem());
        var settings = fixture.Settings();
        settings.Security = LauncherConfigurationTemplates.Distribution(new(ServerUrl: settings.DistributionServerUrl!,
            DeploymentMode: "portable", CredentialName: "fixture-pc", PublicKeyPath: key)).Security;
        settings.RequireSignedManifests = true;
        await JsonFiles.WriteAsync(fixture.Configuration, settings);
        var listHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("{}"))).ToLowerInvariant();
        var update = new PortableLauncherUpdate(fixture.Launcher, "windows-x64", "general");
        var slot = new LauncherUpdateSlot("1.2.2", listHash, settings.DistributionServerUrl!);
        var folder = Path.GetDirectoryName(update.Executable(slot))!;
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), "{}");
        File.WriteAllText(Path.Combine(folder, "manifest.sig"), "not read while locked");
        update.Save(new LauncherUpdateState(Active: slot));
        var path = Path.Combine(folder, lockedDocument);
        var snapshot = Snapshot(fixture.Path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var plan = fixture.Plan();
            Assert.Contains(plan.Blocks, block => block.Contains(path, StringComparison.OrdinalIgnoreCase));
            Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(plan));
        }
        Assert.Equal(snapshot, Snapshot(fixture.Path));
    }

    [Theory]
    [InlineData("general", false)]
    [InlineData("general", true)]
    [InlineData("developer", false)]
    public async Task ProfilesAndOldApprovalAllowCompleteZipCleanup(string profile, bool oldApproval)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture(profile);
        await fixture.Register();
        var prepare = fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var update = profile == "general" ? fixture.AddSupportScript(WindowsPortableSupportFiles.Update) : null;
        if (oldApproval) await JsonFiles.WriteAsync(Path.Combine(fixture.Launcher, "launcher-base-approval.json"),
            new { SchemaVersion = 1, Executable = fixture.Executable, Sha256 = new string('a', 64) });
        var before = Snapshot(fixture.Path);
        var plan = fixture.Plan();
        Assert.Equal(before, Snapshot(fixture.Path));
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => entry.Path == prepare && entry.Remove);
        if (update is not null) Assert.Contains(plan.Entries, entry => entry.Path == update && entry.Remove);
        Assert.Contains(plan.Entries, entry => entry.Path == fixture.Launcher && entry.Kind == "empty-directory");
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(Directory.Exists(fixture.Launcher));
        Assert.False(File.Exists(fixture.Configuration));
        Assert.All(plan.Entries.Where(entry => entry.Remove && entry.Kind == "file"), entry => Assert.False(File.Exists(entry.Path)));
        Assert.False(File.Exists(fixture.Configuration + ".enrollment.lock"));
    }

    [Theory]
    [InlineData("general")]
    [InlineData("developer")]
    public async Task FirstGuiConfirmationRemovesLauncherAfterItsLogsGrow(string profile)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture(profile, baseDirectory: System.IO.Path.GetTempPath());
        await fixture.Register();
        var log = new FileLogger(fixture.Settings().LogDir);
        log.Log("Test", "Before confirmation");
        Fixture.SetCurrentOwner(fixture.Settings().LogDir, log.CurrentLogPath);
        Fixture.SetCurrentOwner(fixture.Settings().LogDir, log.CurrentJsonLogPath);

        UninstallPlanSnapshot Snapshot(UninstallOptions options, CancellationToken token, UninstallPlan? approved = null) =>
            PortableUninstallSession.ReadSnapshot(fixture.Configuration, fixture.Executable, options, token,
                fixture.Account, approved: approved);
        var session = new PortableUninstallSession(
            (options, token) => Snapshot(options, token),
            (plan, token) => OperatingSystem.IsWindows()
                ? PortableUninstall.StartFromGui(plan, token, fixture.Account)
                : throw new PlatformNotSupportedException(),
            (plan, token) => Snapshot(plan.Options, token, plan));
        await session.RecalculateAsync();
        Assert.True(session.CanRemove, session.Issue?.Reason ?? string.Join(", ", session.CurrentPlan?.Blocks ?? []));
        Assert.Contains(session.CurrentPlan!.Entries, entry => entry.Path == log.CurrentLogPath && entry.Remove);

        log.Log("Test", "While the confirmation window is open");
        var humanPath = log.CurrentLogPath;
        var jsonPath = log.CurrentJsonLogPath;
        var result = await session.ConfirmAndExecuteAsync();
        Assert.NotNull(result);
        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(fixture.Executable));
        Assert.False(File.Exists(humanPath));
        Assert.False(File.Exists(jsonPath));
    }

    [Theory]
    [InlineData("general", "new")]
    [InlineData("general", "missing")]
    [InlineData("general", "link")]
    [InlineData("general", "renamed")]
    [InlineData("general", "rewrite")]
    [InlineData("general", "keep")]
    [InlineData("general", "non-log")]
    [InlineData("developer", "new")]
    [InlineData("developer", "missing")]
    [InlineData("developer", "link")]
    [InlineData("developer", "renamed")]
    [InlineData("developer", "rewrite")]
    [InlineData("developer", "keep")]
    [InlineData("developer", "non-log")]
    public async Task GuiConfirmationStillStopsWhenTheRemovalScopeChanges(string profile, string change)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture(profile, baseDirectory: System.IO.Path.GetTempPath());
        await fixture.Register();
        var logger = new FileLogger(fixture.Settings().LogDir);
        logger.Log("Test", "Initial record");
        var log = logger.CurrentLogPath;
        Fixture.SetCurrentOwner(fixture.Settings().LogDir, log);
        Fixture.SetCurrentOwner(fixture.Settings().LogDir, logger.CurrentJsonLogPath);

        UninstallPlanSnapshot Snapshot(UninstallOptions options, CancellationToken token, UninstallPlan? approved = null) =>
            PortableUninstallSession.ReadSnapshot(fixture.Configuration, fixture.Executable, options, token,
                fixture.Account, approved: approved);
        var session = new PortableUninstallSession(
            (options, token) => Snapshot(options, token),
            (_, _) => throw new InvalidOperationException("Changed plan reached execution."),
            (plan, token) => Snapshot(plan.Options, token, plan));
        await session.RecalculateAsync();
        Assert.True(session.CanRemove);
        Assert.Contains(session.CurrentPlan!.Entries, entry => entry.Path == log && entry.Remove);

        var anotherLog = Path.Combine(fixture.Settings().LogDir, "launcher-20000101.log");
        switch (change)
        {
            case "new":
                File.Copy(log, anotherLog);
                Fixture.SetCurrentOwner(fixture.Settings().LogDir, anotherLog);
                break;
            case "missing":
                File.Delete(log);
                break;
            case "link":
                var outside = Path.Combine(fixture.Path, "other.txt");
                File.Move(log, outside);
                Assert.True(CreateHardLink(log, outside, IntPtr.Zero));
                break;
            case "renamed":
                File.Move(log, anotherLog);
                break;
            case "rewrite":
                File.WriteAllText(log, new string('x', (int)new FileInfo(log).Length) + "more");
                break;
            case "keep":
                File.AppendAllText(log, "pcName=another-pc\n");
                break;
            case "non-log":
                File.AppendAllText(fixture.Executable, "changed");
                break;
        }
        Assert.Null(await session.ConfirmAndExecuteAsync());
        Assert.Contains("새로 계산된 계획", session.Notice);
        Assert.True(File.Exists(fixture.Executable));
    }

    [Fact]
    public async Task DefaultsAndIndependentOptionsProtectUserDataAndForeignLogs()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var user = Path.Combine(Path.GetDirectoryName(app)!, "custom.txt");
        File.WriteAllText(user, "user data");
        var diagnosis = await fixture.AddDiagnosis("fixture-pc");
        var foreign = await fixture.AddVerifyLog("another-pc");
        var oldOwn = await fixture.AddVerifyLog("fixture-pc");
        var modified = fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        File.AppendAllText(modified, "\n# custom");
        var plain = fixture.Plan();
        Assert.Empty(plain.Blocks); // The imported-style fixture has never written a runtime record.
        Assert.DoesNotContain(plain.Entries, entry => entry.Path == app && entry.Remove);
        Assert.Contains(plain.Entries, entry => entry.Path == diagnosis && !entry.Remove);
        var apps = fixture.Plan(apps: true);
        Assert.Contains(apps.Entries, entry => entry.Path == app && entry.Remove);
        Assert.Contains(apps.Entries, entry => entry.Path == diagnosis && !entry.Remove);
        var support = fixture.Plan(logs: true);
        Assert.DoesNotContain(support.Entries, entry => entry.Path == app && entry.Remove);
        Assert.Contains(support.Entries, entry => entry.Path == diagnosis && entry.Remove);
        Assert.Contains(support.Entries, entry => entry.Path == foreign && !entry.Remove);
        Assert.Contains(support.Entries, entry => entry.Path == oldOwn && entry.Remove);
        Assert.Equal(0, fixture.Execute(support));
        Assert.True(File.Exists(app));
        Assert.True(File.Exists(user));
        Assert.True(File.Exists(modified));
        Assert.True(File.Exists(foreign));
        Assert.False(File.Exists(diagnosis));
        Assert.False(File.Exists(oldOwn));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherRegistrationsTrackProtectsCurrentAndPreviousAppDuringUninstall(bool versioned)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var settings = fixture.Settings();
        var other = fixture.Settings();
        other.InstallDir = Path.Combine(fixture.Path, "other-apps");
        other.StateRootDir = Path.Combine(fixture.Path, "other-state");
        other.LogDir = Path.Combine(fixture.Path, "other-logs");
        other.Security.CredentialName = "other-pc";
        string current;
        string? previous = null;
        if (versioned)
        {
            current = await fixture.AddApp();
            other.PortableInstallLayouts = new()
            {
                [PortableInstallLocations.ShortKey("fixture", "prod", "stable", "windows-x64")] = settings.InstallDir
            };
        }
        else
        {
            var layout = await fixture.ConfigureSimpleApp("fixture-pc");
            fixture.InstallSimpleApp(layout, "1.0.0");
            current = fixture.InstallSimpleApp(layout, "1.1.0");
            previous = Path.Combine(layout.Previous, Path.GetFileName(current));
            other.PortableInstallLocations = new()
            {
                [PortableInstallLocations.TrackSimpleKey("fixture", "prod", "stable", "windows-x64")] =
                    new(layout.Root, Guid.Empty.ToString("N"))
            };
        }
        var otherConfig = Path.Combine(Path.GetDirectoryName(fixture.Configuration)!, "other-config.json");
        await JsonFiles.WriteAsync(otherConfig, other);
        var plan = fixture.Plan(apps: true);
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => Path.GetDirectoryName(current) == entry.Path && !entry.Remove && entry.Reason.Contains("공유"));
        if (previous is not null)
            Assert.Contains(plan.Entries, entry => Path.GetDirectoryName(previous) == entry.Path && !entry.Remove && entry.Reason.Contains("공유"));
        Assert.Equal(0, fixture.Execute(plan));
        Assert.True(File.Exists(current));
        if (previous is not null) Assert.True(File.Exists(previous));
        Assert.True(File.Exists(otherConfig));
        Assert.False(File.Exists(fixture.Configuration));
    }

    [Fact]
    public async Task DifferentVersionedTrackUnderSameRootDoesNotProtectUnrelatedApp()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var payload = await fixture.AddApp();
        var other = fixture.Settings();
        var sharedRoot = other.InstallDir;
        other.InstallDir = Path.Combine(fixture.Path, "other-apps");
        other.StateRootDir = Path.Combine(fixture.Path, "other-state");
        other.LogDir = Path.Combine(fixture.Path, "other-logs");
        other.Security.CredentialName = "other-pc";
        other.PortableInstallLayouts = new()
        {
            [PortableInstallLocations.ShortKey("fixture", "dev", "stable", "windows-x64")] = sharedRoot
        };
        var otherConfig = Path.Combine(Path.GetDirectoryName(fixture.Configuration)!, "other-config.json");
        await JsonFiles.WriteAsync(otherConfig, other);
        var plan = fixture.Plan(apps: true);
        Assert.Empty(plan.Blocks);
        Assert.Contains(plan.Entries, entry => entry.Path == payload && entry.Remove);
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(payload));
        Assert.True(File.Exists(otherConfig));
    }

    [Fact]
    public async Task OtherEditionAndSharedPathsAndKeysRemain()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var key = Path.Combine(fixture.Account.DataRoot, "credentials", "fixture-pc.keycred");
        Directory.CreateDirectory(Path.GetDirectoryName(key)!);
        File.WriteAllText(key, "isolated fixture key");
        var otherBinary = Path.Combine(fixture.Launcher, "UeDtLauncher.Developer.exe");
        File.WriteAllText(otherBinary, "other edition");
        var prepare = fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var otherConfig = EnrollmentWizard.WindowsUserConfiguration(fixture.Launcher, fixture.Account.DataRoot, "developer");
        var registration = fixture.Settings();
        registration.ClientProfile = "developer";
        await JsonFiles.WriteAsync(otherConfig, registration);
        var before = new[] { app, key, otherBinary, prepare, otherConfig }.ToDictionary(path => path, Hash);
        var appTree = Snapshot(fixture.Settings().InstallDir);
        var stateTree = Snapshot(fixture.Settings().StateRootDir);
        var otherProfile = Snapshot(Path.GetDirectoryName(otherConfig)!);
        var plan = fixture.Plan(apps: true, logs: true);
        Assert.Empty(plan.Blocks);
        Assert.DoesNotContain(plan.Entries, entry => entry.Remove && before.ContainsKey(entry.Path));
        Assert.Equal(0, fixture.Execute(plan));
        Assert.Equal(before, before.Keys.ToDictionary(path => path, Hash));
        Assert.Equal(appTree, Snapshot(fixture.Settings().InstallDir));
        Assert.Equal(stateTree, Snapshot(fixture.Settings().StateRootDir));
        Assert.Equal(otherProfile, Snapshot(Path.GetDirectoryName(otherConfig)!));
    }

    [Fact]
    public async Task PlanChangesAndRequiredFileLockRefuseWithoutChanges()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var prepare = fixture.AddSupportScript(WindowsPortableSupportFiles.Preparation);
        var planned = fixture.Plan();
        Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(planned with { Confirmation = "wrong" }));
        File.AppendAllText(prepare, "\n# changed after approval");
        var changed = Snapshot(fixture.Path);
        Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(planned));
        Assert.Equal(changed, Snapshot(fixture.Path));
        using var held = File.Open(fixture.Configuration, FileMode.Open, FileAccess.Read, FileShare.Read);
        var blocked = Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(fixture.Plan()));
        Assert.Contains(fixture.Configuration, blocked.Message);
        Assert.Equal(changed, Snapshot(fixture.Path));
    }

    [Fact]
    public async Task LockedOptionalFileKeepsRuntimeRecordsAndRetryCompletes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var manifest = Path.Combine(fixture.Metadata, "installed-manifest.json");
        var state = Path.Combine(fixture.Metadata, "install-state.json");
        using (File.Open(app, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var blocked = fixture.Plan(apps: true);
            Assert.Contains(blocked.Entries, entry => entry.Path == app && entry.Remove);
            Assert.Equal(Program.UninstallPartial, fixture.Execute(blocked));
            Assert.True(File.Exists(manifest));
            Assert.True(File.Exists(state));
            Assert.True(File.Exists(fixture.Configuration));
            Assert.True(File.Exists(fixture.Executable));
        }
        Assert.Equal(0, fixture.Execute(fixture.Plan(apps: true)));
        Assert.False(File.Exists(app));
        Assert.False(File.Exists(manifest));
    }

    [Fact]
    public async Task SessionLockReleaseDoesNotInvalidateApprovalAndActiveWorkRefuses()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var updateState = Directory.CreateDirectory(Path.Combine(fixture.Launcher, "launcher-update-state")).FullName;
        var session = Path.Combine(updateState, "general.session.lock");
        UninstallPlan locked;
        using (File.Open(session, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            locked = fixture.Plan();
            Assert.Contains(locked.Entries, entry => entry.Path == session && entry.Kind == "lock");
            var error = Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(locked));
            Assert.Contains(session, error.Message);
            Assert.True(File.Exists(fixture.Executable));
        }
        Assert.Equal(locked.Confirmation, fixture.Plan().Confirmation);
        Assert.Equal(0, fixture.Execute(locked));
        Assert.False(File.Exists(session));
    }

    [Fact]
    public async Task UnresponsiveLauncherWithoutClosePipePreventsAnyDeletion()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        File.Copy(WindowsPing(), fixture.Executable, overwrite: true);
        using var process = StartPing(fixture.Executable, fixture.Path);
        var plan = fixture.Plan();
        var before = Snapshot(fixture.Path);
        var error = Assert.Throws<PortableUninstall.Refused>(() => fixture.Execute(plan));
        Assert.Contains(fixture.Executable, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Snapshot(fixture.Path));
        Assert.True(process.WaitForExit(15_000));
    }

    [Fact]
    public async Task LiveImportedAppIsRefusedAndWrongProjectManifestIsPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp(appId: "different-app", executableSource: WindowsPing());
        using (var process = StartPing(app, fixture.Path))
        {
            Assert.NotEmpty(fixture.Plan().Blocks);
            Assert.True(process.WaitForExit(15_000));
        }
        var stopped = fixture.Plan(apps: true);
        Assert.Empty(stopped.Blocks);
        Assert.DoesNotContain(stopped.Entries, entry => entry.Path == app && entry.Remove);
        Assert.Contains(stopped.Entries, entry => entry.Path == fixture.Metadata && !entry.Remove);
    }

    [Fact]
    public async Task JunctionAndHardLinkLeaveTheWholeExternalTreeIntact()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var appFolder = Path.GetDirectoryName(app)!;
        var outside = Directory.CreateDirectory(Path.Combine(fixture.Path, "protected")).FullName;
        var externalFile = Path.Combine(outside, "outside.txt");
        File.WriteAllText(externalFile, "external");
        var hardlink = Path.Combine(appFolder, "hardlink.txt");
        Assert.True(CreateHardLink(hardlink, externalFile, IntPtr.Zero));
        var symbolic = Path.Combine(appFolder, "symbolic.txt");
        var managedLinks = new List<string> { hardlink };
        try
        {
            File.CreateSymbolicLink(symbolic, externalFile);
            managedLinks.Add(symbolic);
        }
        catch (IOException error) when ((error.HResult & 0xffff) == 1314)
        {
            // A standard account without Developer Mode cannot create file symlinks.
            // The junction exercises the same Windows reparse-point barrier.
        }
        var junction = Path.Combine(appFolder, "junction");
        using (var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{junction}\" \"{outside}\"")
               { UseShellExecute = false, CreateNoWindow = true })!)
        {
            Assert.True(process.WaitForExit(10_000));
            Assert.Equal(0, process.ExitCode);
        }
        var outsideBefore = Snapshot(outside);
        try
        {
            await fixture.AddManagedPaths(appFolder, [.. managedLinks, Path.Combine(junction, "outside.txt")]);
            var plan = fixture.Plan(apps: true);
            Assert.DoesNotContain(plan.Entries, entry => entry.Remove &&
                (entry.Path == hardlink || entry.Path == symbolic || entry.Path == junction || entry.Path.StartsWith(junction + "\\", StringComparison.Ordinal)));
            Assert.Equal(0, fixture.Execute(plan));
            Assert.True(File.Exists(hardlink));
            Assert.Equal(outsideBefore, Snapshot(outside));
        }
        finally { if (Directory.Exists(junction)) Directory.Delete(junction); }
    }

    [Fact]
    public void LinuxUninstallChecksMountBoundaryOnPlanningAndBeforeDelete()
    {
        if (!OperatingSystem.IsLinux()) return;
        var leaf = Path.Combine("/dev/shm", "uninstall-mount-test");
        Assert.Throws<LogFileCleanup.BoundaryException>(() => LogFileCleanup.ReadUninstallFile(leaf, mountRoot: "/"));
        var captured = new UninstallFile(leaf, 0, "", "", false, "/", false, default);
        Assert.Throws<LogFileCleanup.BoundaryException>(() => LogFileCleanup.DeleteUninstallFile(captured));
    }

    [Fact]
    public void WindowsRemovalOwnerAllowsAdministratorsButRejectsAnotherUser()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var user = WindowsIdentity.GetCurrent();
        Assert.True(WindowsPortableStorage.IsUninstallOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), user.User!));
        Assert.False(WindowsPortableStorage.IsUninstallOwner(new SecurityIdentifier("S-1-5-21-5-6-7-2222"), user.User!));
        Assert.True(Program.IsReadOnlyUninstall(["--powershell", "--cli", "uninstall", "--plan"]));
    }

    [Fact]
    public async Task ShortcutToSettingsOutsideTheInstallDiscoversSharedPaths()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var desktop = Directory.CreateDirectory(Path.Combine(fixture.Path, "desktop")).FullName;
        var alternate = Directory.CreateDirectory(Path.Combine(fixture.Path, "alternate")).FullName;
        var alternateConfig = Path.Combine(alternate, "other.json");
        var app = Path.Combine(fixture.Path, "app");
        var state = Path.Combine(fixture.Path, "state");
        await JsonFiles.WriteAsync(alternateConfig, new LauncherConfig
        {
            InstallDir = app, StateRootDir = state,
            Security = new LauncherSecurityConfig { CredentialName = "shared-test-key" }
        });
        var selected = Path.Combine(fixture.Path, "launcher.config.json");
        var executable = Path.Combine(fixture.Path, "UeDtLauncher.exe");
        var shortcut = Path.Combine(desktop, "DT Launcher 이전 42cd4c471658490aba2685b01f7d60b2.lnk");
        SaveShortcut(shortcut, executable, alternateConfig);

        var known = new UninstallRegistrations(selected, fixture.Path);
        known.ReadShortcuts(desktop, recursive: false);

        Assert.True(known.Shares(app));
        Assert.True(known.Shares(state));
        Assert.True(known.SharesCredential("shared-test-key"));
        Assert.True(known.ReferencesExecutable(executable));
        Assert.Equal(alternateConfig, Assert.Single(known.Shortcuts).Configuration);
        Assert.True(File.Exists(shortcut));
    }

    [Fact]
    public void FileChangedAfterApprovalIsPreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Path, "launcher.json");
        File.WriteAllText(path, "approved");
        var file = LogFileCleanup.ReadUninstallFile(path);
        File.WriteAllText(path, "modified");
        Assert.False(LogFileCleanup.DeleteUninstallFile(file));
        Assert.Equal("modified", File.ReadAllText(path));
    }

    [SupportedOSPlatform("windows")]
    private static void SaveShortcut(string path, string executable, string config)
    {
        using var link = new WindowsShellLink
        {
            TargetPath = executable,
            WorkingDirectory = Path.GetDirectoryName(config)!,
            Arguments = "shortcut-gui --config " + NativeProcessFamily.QuoteWindows(config),
            Description = "UE-DT Launcher per-user shortcut"
        };
        link.Save(path);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    [Theory]
    [InlineData("172.20.0.5", false, false)]
    [InlineData("172.20.0.5", true, true)]
    [InlineData(null, false, false)]
    [InlineData(null, true, true)]
    public async Task EnrollmentRequestFileMatchingSessionIsRemoved(string? observedAddress, bool removeApps, bool removeSupportLogs)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var app = await fixture.AddApp();
        var diagnosis = await fixture.AddDiagnosis("fixture-pc");
        var (requests, requestPath) = await fixture.AddEnrollmentSession("fixture-pc", observedAddress);
        Assert.Equal(observedAddress is null ? "fixture-pc.enroll.json" : $"fixture-pc@{observedAddress}.enroll.json",
            Path.GetFileName(requestPath));

        var plan = fixture.Plan(removeApps, removeSupportLogs);
        Assert.Empty(plan.Blocks);
        var entry = Assert.Single(plan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, requestPath));
        Assert.True(entry.Remove);
        Assert.False(entry.NeedsLauncherFileReview);
        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(requestPath));
        Assert.False(Directory.Exists(requests));
        Assert.Equal(!removeApps, File.Exists(app));
        Assert.Equal(!removeSupportLogs, File.Exists(diagnosis));
    }

    [Theory]
    [InlineData("172.20.0.5", "client")]
    [InlineData("172.20.0.5", "key")]
    [InlineData("172.20.0.5", "pubkey")]
    [InlineData("172.20.0.5", "created")]
    [InlineData("172.20.0.5", "observation")]
    [InlineData("172.20.0.5", "corrupt")]
    [InlineData(null, "client")]
    [InlineData(null, "key")]
    [InlineData(null, "pubkey")]
    [InlineData(null, "created")]
    [InlineData(null, "corrupt")]
    public async Task EnrollmentRequestFileWithMismatchedOrUnreadableContentIsPreserved(string? observedAddress, string tamper)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var (requests, requestPath) = await fixture.AddEnrollmentSession("fixture-pc", observedAddress);
        if (tamper == "corrupt")
            await File.WriteAllTextAsync(requestPath, "{ not valid json");
        else
        {
            var bundle = await JsonFiles.ReadAsync<DeviceEnrollmentBundle>(requestPath);
            using var otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var changed = tamper switch
            {
                "client" => bundle with { ClientId = "other-pc" },
                "key" => bundle with { KeyId = "other-key-id" },
                "pubkey" => bundle with { PublicKeyPem = otherKey.ExportSubjectPublicKeyInfoPem() },
                "created" => bundle with { CreatedAtUtc = bundle.CreatedAtUtc.AddSeconds(1) },
                "observation" => bundle with { Observation = bundle.Observation! with { Proof = "tampered-proof" } },
                _ => throw new ArgumentOutOfRangeException(nameof(tamper))
            };
            await JsonFiles.WriteAsync(requestPath, changed);
        }
        var originalHash = Hash(requestPath);

        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        var entry = Assert.Single(plan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, requestPath));
        Assert.False(entry.Remove);
        Assert.True(entry.NeedsLauncherFileReview);
        Assert.Equal(0, fixture.Execute(plan));
        Assert.True(File.Exists(requestPath));
        Assert.Equal(originalHash, Hash(requestPath));
        Assert.True(Directory.Exists(requests));
    }

    [Fact]
    public async Task LauncherUpdateDiagnosticsRemovalRespectsSupportLogsAndReenrollment()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        var prefsDir = Directory.CreateDirectory(Path.Combine(fixture.Path, "ui-prefs")).FullName;
        var previousPrefs = Environment.GetEnvironmentVariable(UeDtLauncher.Gui.LauncherUiPreferences.DirectoryOverride);
        Environment.SetEnvironmentVariable(UeDtLauncher.Gui.LauncherUiPreferences.DirectoryOverride, prefsDir);
        try
        {
            await fixture.Register();
            var otherRoot = Directory.CreateDirectory(Path.Combine(fixture.Path, "other-launcher")).FullName;
            var otherConfig = Path.Combine(fixture.Path, "other-pc.json");
            LauncherUpdateDiagnostics.Write(fixture.Launcher, fixture.Configuration,
                LauncherUpdateDiagnostics.Result(LauncherUpdateReason.UpToDate), LauncherUpdateReason.UpToDate, null);
            LauncherUpdateDiagnostics.Write(otherRoot, otherConfig,
                LauncherUpdateDiagnostics.Result(LauncherUpdateReason.UpToDate), LauncherUpdateReason.UpToDate, null);

            var ownDiag = Assert.Single(LauncherUpdateDiagnostics.TryExistingLogPaths(fixture.Launcher, fixture.Configuration));
            var otherDiag = Assert.Single(LauncherUpdateDiagnostics.TryExistingLogPaths(otherRoot, otherConfig));
            Assert.NotEqual(ownDiag, otherDiag);
            Fixture.SetCurrentOwner(Path.GetDirectoryName(ownDiag)!, ownDiag);
            Fixture.SetCurrentOwner(Path.GetDirectoryName(otherDiag)!, otherDiag);

            var keepPlan = fixture.Plan(apps: false, logs: false);
            Assert.Empty(keepPlan.Blocks);
            Assert.False(Assert.Single(keepPlan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, ownDiag)).Remove);
            Assert.DoesNotContain(keepPlan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, otherDiag));

            var removePlan = fixture.Plan(apps: false, logs: true);
            Assert.Empty(removePlan.Blocks);
            Assert.True(Assert.Single(removePlan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, ownDiag)).Remove);
            Assert.DoesNotContain(removePlan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, otherDiag));
            Assert.Equal(0, fixture.Execute(removePlan));
            Assert.False(File.Exists(ownDiag));
            Assert.True(File.Exists(otherDiag));

            await fixture.Register();
            var afterReenroll = LauncherUpdateDiagnostics.Read(fixture.Launcher, fixture.Configuration);
            Assert.Equal("not-checked", afterReenroll.Result);
            Assert.Equal("no-local-record", afterReenroll.Reason);
            Assert.Null(afterReenroll.CheckedUtc);
        }
        finally
        {
            Environment.SetEnvironmentVariable(UeDtLauncher.Gui.LauncherUiPreferences.DirectoryOverride, previousPrefs);
        }
    }

    [Fact]
    public async Task OtherPcRequestAndUserFilesInEnrollmentFolderArePreserved()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new Fixture();
        await fixture.Register();
        var (requests, requestPath) = await fixture.AddEnrollmentSession("fixture-pc", "172.20.0.5");
        var otherPcRequest = Path.Combine(requests, "other-pc@172.20.0.5.enroll.json");
        var otherBundle = (await JsonFiles.ReadAsync<DeviceEnrollmentBundle>(requestPath)) with
        {
            ClientId = "other-pc", KeyId = "other-pc-key"
        };
        await JsonFiles.WriteAsync(otherPcRequest, otherBundle);
        var userFile = Path.Combine(requests, "user-note.txt");
        await File.WriteAllTextAsync(userFile, "keep me");

        var plan = fixture.Plan();
        Assert.Empty(plan.Blocks);
        Assert.True(Assert.Single(plan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, requestPath)).Remove);
        var otherEntry = Assert.Single(plan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, otherPcRequest));
        Assert.False(otherEntry.Remove);
        Assert.True(otherEntry.NeedsLauncherFileReview);
        var userEntry = Assert.Single(plan.Entries, item => SafePath.FileSystemComparer.Equals(item.Path, userFile));
        Assert.False(userEntry.Remove);
        Assert.True(userEntry.NeedsLauncherFileReview);

        Assert.Equal(0, fixture.Execute(plan));
        Assert.False(File.Exists(requestPath));
        Assert.True(File.Exists(otherPcRequest));
        Assert.Equal("keep me", await File.ReadAllTextAsync(userFile));
    }

    private static string[] Snapshot(string root) => Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
        .Order(SafePath.FileSystemComparer).Select(path => Path.GetRelativePath(root, path) + "|" +
            (Directory.Exists(path) ? "directory" : Hash(path))).ToArray();

    private static string WindowsPing() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");

    private static Process StartPing(string executable, string directory)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = directory };
        foreach (var arg in new[] { "-n", "7", "127.0.0.1" }) start.ArgumentList.Add(arg);
        return Process.Start(start)!;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string file, string existing, IntPtr reserved);

    internal sealed class Fixture : IDisposable
    {
        internal string Path { get; }

        internal string Launcher => System.IO.Path.Combine(Path, "launcher");
        internal string Executable => System.IO.Path.Combine(Launcher,
            Account.Profile == "developer" ? "UeDtLauncher.Developer.exe" : "UeDtLauncher.exe");
        internal string Configuration => Account.ConfigurationFor(Launcher);
        internal string Metadata => System.IO.Path.Combine(Path, "state", "fixture", "prod", "stable", "1.0.0", "windows-x64");
        internal WindowsUninstallAccount Account { get; }

        internal Fixture(string profile = "general", string pathSuffix = "", string? baseDirectory = null)
        {
            Path = System.IO.Path.Combine(baseDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "uedt-r12-4a-" + Guid.NewGuid().ToString("N") + pathSuffix);
            var data = Directory.CreateDirectory(System.IO.Path.Combine(Path, "data")).FullName;
            var receipts = System.IO.Path.Combine(Path, "receipts");
            var verification = Directory.CreateDirectory(System.IO.Path.Combine(Path, "verification")).FullName;
            Account = new(data, receipts, profile, "", "", "", verification);
        }

        internal LauncherConfig Settings() => new()
        {
            SchemaVersion = 3, ClientProfile = Account.Profile, ProjectId = "fixture",
            DistributionServerUrl = "https://updates.example.com",
            InstallDir = System.IO.Path.Combine(Path, "apps"), StateRootDir = System.IO.Path.Combine(Path, "state"),
            LogDir = System.IO.Path.Combine(Path, "logs"),
            Security = new LauncherSecurityConfig { CredentialName = "fixture-pc" }
        };

        internal async Task Register()
        {
            Directory.CreateDirectory(Launcher);
            File.WriteAllText(Executable, "portable launcher fixture");
            await JsonFiles.WriteAsync(Configuration, Settings());
        }

        internal async Task<SimpleInstallLayout> ConfigureSimpleApp(string pcName, string environment = "prod", string? installPath = null)
        {
            var settings = Settings();
            settings.Security.CredentialName = pcName;
            settings.Environment = environment;
            var key = PortableInstallLocations.TrackSimpleKey("fixture", environment, "stable", "windows-x64");
            settings.PortableInstallLocations = new()
            {
                [key] = new(installPath ?? System.IO.Path.Combine(Path, "simple-app"), Guid.Empty.ToString("N"))
            };
            await JsonFiles.WriteAsync(Configuration, settings);
            return SimpleInstallLayout.Find(settings, "fixture", "windows-x64")!;
        }

        internal string InstallSimpleApp(SimpleInstallLayout layout, string version, string environment = "prod")
        {
            const string fileName = "isolated-app-fixture.exe";
            var attempt = Guid.NewGuid().ToString("N");
            var stage = SimpleFolderSwap.Stage(layout.Root, attempt);
            Directory.CreateDirectory(stage);
            var source = System.IO.Path.Combine(stage, fileName);
            File.WriteAllText(source, version);
            var manifest = new LauncherManifest
            {
                AppId = "fixture", Version = version, Platform = "windows-x64", Channel = "stable", EntryPoint = fileName,
                Files = [new() { Path = fileName, Sha256 = Hash(source), Size = new FileInfo(source).Length }]
            };
            var document = JsonSerializer.Serialize(manifest, JsonFiles.Options);
            var release = new ReleaseSelection("fixture", environment, "stable", "windows-x64", version);
            var state = new InstallState
            {
                Version = version, Platform = release.Platform, Channel = release.Channel, Environment = release.Environment,
                ManifestSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document)))
            };
            layout.MarkStage(new LauncherConfig { InstallDir = stage, SelectedRelease = release }, attempt, document, state,
                new Dictionary<string, string> { [fileName] = Hash(source) });
            SimpleFolderSwap.Apply(layout, attempt, attempt, rollback: false, CancellationToken.None);
            RuntimeStore.Initialize(new LauncherConfig { InstallDir = layout.Root, SimpleLayout = layout });
            return System.IO.Path.Combine(layout.Root, fileName);
        }

        internal async Task<string> AddApp(string appId = "fixture", string? executableSource = null)
        {
            var folder = Directory.CreateDirectory(System.IO.Path.Combine(Settings().InstallDir, "fixture", "prod", "stable", "1.0.0", "windows-x64")).FullName;
            var app = System.IO.Path.Combine(folder, "isolated-app-fixture.exe");
            if (executableSource is null) File.WriteAllText(app, "signed app content");
            else File.Copy(executableSource, app);
            var manifest = new LauncherManifest
            {
                AppId = appId, Version = "1.0.0", Platform = "windows-x64", Channel = "stable", EntryPoint = System.IO.Path.GetFileName(app),
                Files = [new() { Path = System.IO.Path.GetFileName(app), Sha256 = Hash(app), Size = new FileInfo(app).Length }]
            };
            var manifestPath = System.IO.Path.Combine(Metadata, "installed-manifest.json");
            await JsonFiles.WriteAsync(manifestPath, manifest);
            await JsonFiles.WriteAsync(System.IO.Path.Combine(Metadata, "install-state.json"),
                new InstallState { Version = "1.0.0", Platform = "windows-x64", Channel = "stable", Environment = "prod", ManifestSha256 = Hash(manifestPath) });
            return app;
        }

        internal async Task AddManagedPaths(string appFolder, params string[] paths)
        {
            var manifestPath = System.IO.Path.Combine(Metadata, "installed-manifest.json");
            var manifest = await JsonFiles.ReadAsync<LauncherManifest>(manifestPath);
            manifest.Files.AddRange(paths.Select(path => new ManifestFile
            {
                Path = System.IO.Path.GetRelativePath(appFolder, path).Replace('\\', '/'),
                Sha256 = Hash(path), Size = new FileInfo(path).Length
            }));
            await JsonFiles.WriteAsync(manifestPath, manifest);
            var statePath = System.IO.Path.Combine(Metadata, "install-state.json");
            var state = await JsonFiles.ReadAsync<InstallState>(statePath);
            state.ManifestSha256 = Hash(manifestPath);
            await JsonFiles.WriteAsync(statePath, state);
        }

        internal async Task<(string RequestsDirectory, string RequestPath)> AddEnrollmentSession(string pcName, string? observedAddress)
        {
            var requests = Directory.CreateDirectory(Configuration + ".enrollment").FullName;
            var sessionPath = System.IO.Path.Combine(requests, EnrollmentWizard.SessionFileName);
            using var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var publicPem = signingKey.ExportSubjectPublicKeyInfoPem();
            var publicSha = Convert.ToHexString(SHA256.HashData(signingKey.ExportSubjectPublicKeyInfo())).ToLowerInvariant();
            var profile = new EnrollmentProfile(1, "https://updates.example.com", "fixture", "prod", "stable",
                Account.Profile, "fixture-key", publicPem, publicSha);
            using var deviceKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var bundle = new DeviceEnrollmentBundle(1, pcName, pcName + "-key",
                deviceKey.ExportSubjectPublicKeyInfoPem(), "fixture-host", ["192.0.2.10"], DateTimeOffset.UtcNow);
            if (observedAddress is not null)
                bundle = bundle with { Observation = new EnrollmentObservation(observedAddress, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "fixture-proof") };
            var session = new EnrollmentSession(1, LauncherBuildInfo.Platform, profile, bundle);
            await JsonFiles.WriteAsync(sessionPath, session);
            var requestPath = EnrollmentWizard.RequestPath(sessionPath, bundle);
            await JsonFiles.WriteAsync(requestPath, bundle);
            return (requests, requestPath);
        }

        internal async Task<string> AddDiagnosis(string pcName)
        {
            var path = Configuration + ".doctor.json";
            await JsonFiles.WriteAsync(path, new { ConfigurationSha256 = new string('a', 64), ConfigurationPath = Configuration, PcName = pcName });
            if (OperatingSystem.IsWindows()) SetCurrentOwner(System.IO.Path.GetDirectoryName(path)!, path);
            return path;
        }

        internal async Task<string> AddVerifyLog(string pcName)
        {
            var folder = System.IO.Path.Combine(Account.VerificationRoot!, "uedt-update-" + Guid.NewGuid().ToString("N"));
            var path = System.IO.Path.Combine(folder, "verify.log");
            await JsonFiles.WriteAsync(path, new { ConfigurationPath = Configuration, PcName = pcName });
            if (OperatingSystem.IsWindows()) SetCurrentOwner(folder, path);
            return path;
        }

        [SupportedOSPlatform("windows")]
        internal static void SetCurrentOwner(string directory, string path)
        {
            using var current = WindowsIdentity.GetCurrent();
            var folder = new DirectoryInfo(directory);
            var folderAcl = folder.GetAccessControl();
            folderAcl.SetOwner(current.User!);
            folder.SetAccessControl(folderAcl);
            var file = new FileInfo(path);
            var fileAcl = file.GetAccessControl();
            fileAcl.SetOwner(current.User!);
            file.SetAccessControl(fileAcl);
        }

        internal string AddSupportScript(string name)
        {
            var repository = new DirectoryInfo(AppContext.BaseDirectory);
            while (!Directory.Exists(System.IO.Path.Combine(repository.FullName, "scripts")))
                repository = repository.Parent ?? throw new DirectoryNotFoundException();
            string Read(string entry) => File.ReadAllText(System.IO.Path.Combine(repository.FullName, "scripts", entry)).ReplaceLineEndings("\r\n");
            const string fallback = "    & ([ScriptBlock]::Create((Get-Content -LiteralPath (Join-Path $PSScriptRoot 'operator-error.ps1') -Raw -Encoding UTF8))) @args";
            var text = Read(name).Replace("__UE_DT_ACL_SOURCE__", Read("WindowsLauncherFolderAcl.cs"))
                .Replace(fallback, Read("operator-error.ps1"));
            var path = System.IO.Path.Combine(Launcher, name);
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return path;
        }

        internal UninstallPlan Plan(bool apps = false, bool logs = false) =>
            new PortableUninstall(Configuration, Executable, new(apps, logs), Account).Read(CancellationToken.None);

        internal int Execute(UninstallPlan plan) => PortableUninstall.Start(plan, CancellationToken.None, Account);

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
