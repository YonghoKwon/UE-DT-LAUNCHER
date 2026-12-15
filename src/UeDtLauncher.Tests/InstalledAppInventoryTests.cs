using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;
using UeDtLauncher.Tests;
using Xunit;

namespace UeDtLauncher;

public sealed class InstalledAppInventoryTests(Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public void ProjectStorageGroupsVersionsAndPreviousAcrossOneLargeInventory()
    {
        using var fixture = new Fixture();
        var current = fixture.MarkVersioned("demo", "prod", "stable", "2");
        fixture.MarkVersioned("demo", "prod", "stable", "1");
        var simple = fixture.Short("factory", "prod", "stable");
        fixture.MarkSimple(simple, "factory", "prod", "stable", "2");
        fixture.MarkSimple(SimpleInstallLayout.PreviousPath(simple), "factory", "prod", "stable", "1", live: simple);
        fixture.Save();
        fixture.Save(Path.Combine(fixture.Root, "other.config.json"));
        const int files = 4096;
        for (var i = 0; i < files; i++)
            fixture.Write(Path.Combine(current, "tree", (i / 64).ToString(), i + ".dat"), [42]);
        var timer = Stopwatch.StartNew();
        var inventory = InstalledAppInventory.Read(fixture.ConfigPath);
        output.WriteLine($"{Environment.OSVersion} · {files} extra files · inventory {timer.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(inventory.SharedFolders);
        var groups = inventory.Folders.ToLookup(folder => folder.Project);
        var demo = MainWindow.ProjectStorageDisplay(groups["demo"], false, false, inventory);
        var factory = MainWindow.ProjectStorageDisplay(groups["factory"], false, false, inventory);
        Assert.Equal(2, demo.Locations.Length);
        Assert.Equal(2, factory.Locations.Length);
        Assert.Contains("보관 없음", demo.Status);
        Assert.DoesNotContain("보관 없음", factory.Status);
        Assert.Contains(DiskSpace.FormatBytes(files + 26), demo.Status);
        var previous = Assert.Single(factory.Locations, folder => folder.Previous);
        Assert.Contains(DiskSpace.FormatBytes(previous.Bytes!.Value), factory.Status);
        Assert.Equal("설치 안 됨", MainWindow.ProjectStorageDisplay([], false, false, inventory).Status);
        var missing = previous with { Status = InstalledAppStatus.FolderMissing, Bytes = null };
        Assert.Equal("설치 안 됨", MainWindow.ProjectStorageDisplay([missing with { RecordConfirmed = false }], false, false, inventory).Status);
        Assert.Equal("설치 정보 읽기 실패", MainWindow.ProjectStorageDisplay([missing], false, false, inventory).Status);
        Assert.Equal("설치 용량 계산 중", MainWindow.ProjectStorageDisplay([], true, false, null).Status);
        Assert.Equal("설치 정보 읽기 실패", MainWindow.ProjectStorageDisplay([], false, true, null).Status);
        var unreadable = previous with { Status = InstalledAppStatus.PartiallyRead, Bytes = null };
        Assert.Contains("일부만 읽음", MainWindow.ProjectStorageDisplay([factory.Locations[0], unreadable], false, false, inventory).Status);
        Assert.Equal("설치 정보 읽기 실패", MainWindow.ProjectStorageDisplay([unreadable], false, false, inventory).Status);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("backup-info.json")]
    [InlineData("transaction.json")]
    public async Task FirstInstallInventoryAcceptsLargeRecordsButRejectsOversizedMetadata(string? oversizedRecord)
    {
        using var fixture = new Fixture();
        var app = fixture.MarkVersioned("demo", "prod", "stable", "1");
        fixture.Save();
        var state = Path.Combine(fixture.Root, "state", "demo", "prod", "stable", "1", fixture.Platform);
        var backup = Path.Combine(state, "backups", "20261213000000");
        var addedPaths = LargeInstallMetadataFixture.AddedPaths();
        await BackupManager.WriteBackupMetadataAsync(backup, new BackupInfo { NewVersion = "1", AddedPaths = addedPaths },
            Path.Combine(state, "before-manifest.json"), Path.Combine(state, "before-state.json"), includeInventoryDigest: true);
        var backupInfo = Path.Combine(backup, BackupManager.MetaDirName, "backup-info.json");
        var journal = Path.Combine(state, "transaction.json");
        await JsonFiles.WriteAsync(journal, new UpdateTransactionJournal
        {
            Status = UpdateTransactionStatus.Committed,
            BackupName = Path.GetFileName(backup),
            NewVersion = "1",
            AddedPaths = addedPaths
        });
        const int maximum = 64 * 1024 * 1024;
        Assert.InRange(new FileInfo(backupInfo).Length, 1024 * 1024 + 1, maximum);
        Assert.InRange(new FileInfo(journal).Length, 1024 * 1024 + 1, maximum);

        if (oversizedRecord is not null)
        {
            var path = oversizedRecord == "backup-info.json" ? backupInfo : journal;
            using var output = File.Open(path, FileMode.Append);
            var whitespace = new byte[64 * 1024];
            Array.Fill(whitespace, (byte)' ');
            // Keep the JSON valid so only the size limit can reject the record.
            while (output.Length <= maximum)
                output.Write(whitespace, 0, (int)Math.Min(whitespace.Length, maximum + 1 - output.Length));
        }

        var inventory = InstalledAppInventory.Read(fixture.ConfigPath);
        var live = Assert.Single(inventory.Folders, folder => folder.Path == app);
        if (oversizedRecord == "backup-info.json")
        {
            var unverified = Assert.Single(inventory.Folders, folder => folder.Previous);
            Assert.Equal(InstalledAppStatus.RecordUnverified, unverified.Status);
            Assert.Contains(backupInfo, unverified.BlockedPaths);
            Assert.Equal(InstalledAppStatus.Confirmed, live.Status);
            Assert.Equal(3, Program.InstalledAppsExitCode(inventory));
        }
        else if (oversizedRecord == "transaction.json")
        {
            Assert.Single(inventory.Folders);
            Assert.Equal(InstalledAppStatus.RecordUnverified, live.Status);
            Assert.Contains(journal, live.BlockedPaths);
            Assert.Equal(3, Program.InstalledAppsExitCode(inventory));
        }
        else
        {
            Assert.Single(inventory.Folders);
            Assert.Equal(InstalledAppStatus.Confirmed, live.Status);
            Assert.False(inventory.IncludesPrevious);
            Assert.Equal(0, Program.InstalledAppsExitCode(inventory));
        }
    }

    [Fact]
    public async Task VersionedEngineInstallHasNoPreviousAndReplacingPayloadKeepsOneBackup()
    {
        using var fixture = new Fixture();
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        fixture.Config.ProjectId = "demo";
        fixture.Config.LaunchAfterUpdate = false;
        fixture.Config.ManifestPublicKeyPath = "release-public.pem";
        fixture.Config.ManifestUrl = "https://updates.example.com/manifest";
        fixture.Config.ManifestSignatureUrl = "https://updates.example.com/signature";
        fixture.Write(Path.Combine(fixture.Root, "release-public.pem"), Encoding.UTF8.GetBytes(signer.ExportSubjectPublicKeyInfoPem()));
        fixture.Config.PortableShortInstallRoot = null;
        fixture.Save();

        async Task Install(string version, string payload)
        {
            var config = await LauncherPaths.LoadResolvedAsync(fixture.ConfigPath, readOnly: true);
            config.CatalogAuthenticated = true;
            VersionedReleasePaths.Bind(config, new("demo", "prod", "stable", fixture.Platform, version));
            var bytes = Encoding.UTF8.GetBytes(payload);
            var manifest = JsonSerializer.Serialize(new LauncherManifest
            {
                AppId = "demo", Platform = fixture.Platform, Channel = "stable", Version = version, EntryPoint = "game.bin",
                Files = [new ManifestFile { Path = "game.bin", Url = "https://updates.example.com/file",
                    Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)), Executable = true }]
            }, JsonFiles.Options);
            var signature = Convert.ToBase64String(signer.SignData(Encoding.UTF8.GetBytes(manifest), HashAlgorithmName.SHA256));
            using var http = new HttpClient(new InstallResponseHandler(manifest, signature, bytes));
            using var engine = new LauncherEngine(config, null, null, false, http);
            await engine.RunAsync();
        }

        await Install("1", "first payload");
        var initial = InstalledAppInventory.Read(fixture.ConfigPath);
        var live = Assert.Single(initial.Folders);
        Assert.False(live.Previous);
        Assert.Equal(InstalledAppStatus.Confirmed, live.Status);
        Assert.Equal(0, Program.InstalledAppsExitCode(initial));

        // A newer version has its own versioned directory. Replacing the published payload
        // in the same versioned location exercises the engine's genuine rollback backup.
        await Install("1", "updated payload");
        var updated = InstalledAppInventory.Read(fixture.ConfigPath);
        var previous = Assert.Single(updated.Folders, folder => folder.Previous);
        Assert.Equal(InstalledAppStatus.Confirmed, previous.Status);
        Assert.Equal("first payload", File.ReadAllText(Path.Combine(previous.Path, "game.bin")));
        Assert.Equal(InstalledAppStatus.Confirmed, Assert.Single(updated.Folders, folder => !folder.Previous).Status);
        Assert.Equal(0, Program.InstalledAppsExitCode(updated));
    }

    [Fact]
    public void LinuxDiscoversExactTrackSpellingsInDefaultAndConfiguredRoots()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var fixture = new Fixture();
        var uppercase = fixture.MarkVersioned("city", "Prod", "Beta", "1");
        var lowercase = fixture.MarkVersioned("city", "prod", "beta", "1");
        var missing = fixture.MarkVersioned("city", "prod", "Beta", "2", payload: false);
        var displacedRoot = Path.Combine(fixture.Root, "displaced");
        fixture.Config.PortableInstallLayouts = new()
        {
            [PortableInstallLocations.ShortKey("factory", "prod", "beta", fixture.Platform)] = displacedRoot
        };
        var tail = Path.Combine("factory", "prod", "Beta", "3", fixture.Platform);
        var displaced = Path.Combine(displacedRoot, tail);
        fixture.Write(Path.Combine(displaced, "data.bin"), new byte[7]);
        fixture.MarkState(Path.Combine(fixture.Root, "state", tail, "loc", PortableInstallLocations.PathIdentity(displacedRoot)),
            "prod", "Beta", "3");
        fixture.Save();

        var items = InstalledAppInventory.Read(fixture.ConfigPath).Folders.ToDictionary(folder => folder.Path);
        Assert.Equal(new[] { uppercase, lowercase, displaced, missing }.Order(), items.Keys.Order());
        Assert.Equal("Prod", items[uppercase].Environment);
        Assert.Equal("Beta", items[uppercase].Channel);
        Assert.Equal("beta", items[lowercase].Channel);
        Assert.Equal(InstalledAppStatus.FolderMissing, items[missing].Status);
        Assert.Equal(InstalledAppStatus.Confirmed, items[displaced].Status);
    }

    [Fact]
    public void ListsAllLayoutsAndTracksWithoutChangingFiles()
    {
        using var fixture = new Fixture();
        var city = fixture.Short("city", "prod", "stable");
        fixture.MarkSimple(city, "city", "prod", "stable", "2");
        fixture.MarkSimple(city + ".previous", "city", "prod", "stable", "1", live: city);
        var displaced = Path.Combine(fixture.Root, "moved");
        var generation = Guid.NewGuid().ToString("N");
        fixture.Config.PortableInstallLocations = new()
        {
            [PortableInstallLocations.TrackSimpleKey("factory", "dev", "beta", fixture.Platform)] = new(displaced, generation)
        };
        fixture.MarkSimple(displaced, "factory", "dev", "beta", "4", generation);
        var versioned = fixture.MarkVersioned("campus", "prod", "beta", "5");
        var backup = Path.Combine(fixture.Root, "state", "campus", "prod", "beta", "5", fixture.Platform, "backups", "20261213080000");
        fixture.MarkState(Path.Combine(backup, BackupManager.MetaDirName), "prod", "beta", "3");
        fixture.Write(Path.Combine(backup, "data.bin"), new byte[19]);
        var retired = city + ".preserved-" + Guid.NewGuid().ToString("N");
        fixture.MarkSimple(retired, "city", "prod", "stable", "0", live: city);
        fixture.Save();
        // Give the synthetic directories explicit times after all fixture writes have closed.
        foreach (var directory in Directory.EnumerateDirectories(fixture.Root, "*", SearchOption.AllDirectories))
            Directory.SetLastWriteTimeUtc(directory, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var before = Fixture.Snapshot(fixture.Root);

        var listing = InstalledAppInventory.Read(fixture.ConfigPath);
        var byPath = listing.Folders.ToDictionary(folder => folder.Path, SafePath.FileSystemComparer);

        Assert.False(listing.IsIncomplete);
        Assert.True(listing.IncludesPrevious);
        Assert.Equal(new[] { city, city + ".previous", displaced, versioned, backup, retired }.Order(), byPath.Keys.Order());
        Assert.Equal("4", byPath[displaced].Version);
        Assert.Equal("beta", byPath[versioned].Channel);
        Assert.True(byPath[city + ".previous"].Previous);
        Assert.Equal("3", byPath[backup].Version);
        Assert.Equal(byPath.Keys.Sum(Fixture.FileBytes), listing.ConfirmedBytes);
        var after = Fixture.Snapshot(fixture.Root);
        Assert.True(before.SequenceEqual(after), string.Join(System.Environment.NewLine,
            before.Except(after).Select(value => "- " + value).Concat(after.Except(before).Select(value => "+ " + value))));
    }

    [Fact]
    public void ReportsMissingKnownPathsAndSeparatesUnverifiedAndPreviousOnlyFolders()
    {
        using var fixture = new Fixture();
        var previousOnly = fixture.Short("previous-only", "prod", "stable");
        fixture.MarkSimple(previousOnly + ".previous", "previous-only", "prod", "stable", "2", live: previousOnly);
        var unmarked = fixture.Short("unmarked", "prod", "stable");
        fixture.Write(Path.Combine(unmarked, "data.bin"), new byte[7]);
        var corrupt = fixture.Short("corrupt", "prod", "stable");
        fixture.Write(Path.Combine(corrupt, SimpleInstallLayout.Metadata, "identity.json"), "{"u8.ToArray());
        var missing = fixture.MarkVersioned("missing", "prod", "stable", "9", payload: false);
        var missingOverride = Path.Combine(fixture.Root, "moved");
        fixture.Config.PortableInstallLocations = new()
        {
            [PortableInstallLocations.TrackSimpleKey("moved", "dev", "stable", fixture.Platform)] =
                new(missingOverride, Guid.NewGuid().ToString("N"))
        };
        fixture.Save();

        var result = InstalledAppInventory.Read(fixture.ConfigPath);
        var byPath = result.Folders.ToDictionary(folder => folder.Path, SafePath.FileSystemComparer);

        Assert.True(result.IsIncomplete);
        Assert.True(byPath[previousOnly + ".previous"].Previous);
        Assert.DoesNotContain(previousOnly, byPath.Keys);
        Assert.Equal(InstalledAppStatus.RecordUnverified, byPath[unmarked].Status);
        Assert.Equal(InstalledAppStatus.RecordUnverified, byPath[corrupt].Status);
        Assert.Single(byPath[corrupt].BlockedPaths);
        Assert.Equal(8, result.UnverifiedBytes);
        Assert.Equal(InstalledAppStatus.FolderMissing, byPath[missing].Status);
        Assert.Equal("9", byPath[missing].Version);
        Assert.Null(byPath[missing].Bytes);
        Assert.Null(byPath[missingOverride].Version);
        Assert.Null(byPath[missingOverride].Bytes);
    }

    [Fact]
    public void SharesMatchingRootsAndKeepsDistinctRootsSeparate()
    {
        using var fixture = new Fixture();
        using var separate = new Fixture();
        fixture.MarkVersioned("city", "prod", "stable", "2");
        separate.MarkVersioned("factory", "dev", "beta", "4");
        fixture.Save();
        separate.Save();
        var shared = Path.Combine(fixture.Root, "second-config.json");
        fixture.Config.Security.CredentialName = "second-device";
        fixture.Save(shared);

        var first = InstalledAppInventory.Read(fixture.ConfigPath);
        var second = InstalledAppInventory.Read(shared);
        Assert.True(first.SharedFolders);
        Assert.True(second.SharedFolders);
        Assert.Equal(first.Folders.ToArray(), second.Folders.ToArray(), new FolderPathComparer());
        var other = InstalledAppInventory.Read(separate.ConfigPath);
        Assert.False(other.SharedFolders);
        Assert.Equal("factory", Assert.Single(other.Folders).Project);
    }

    [Fact]
    public void EmptyAndManagedDoNotCreateAnyDirectories()
    {
        using var fixture = new Fixture();
        fixture.Save();
        var before = Fixture.Snapshot(fixture.Root);
        var empty = InstalledAppInventory.Read(fixture.ConfigPath);
        Assert.True(empty.Supported);
        Assert.Empty(empty.Folders);
        Assert.False(empty.IsIncomplete);
        Assert.Equal(before, Fixture.Snapshot(fixture.Root));

        fixture.Config.DeploymentMode = "managed-agent";
        fixture.Save();
        before = Fixture.Snapshot(fixture.Root);
        Assert.False(InstalledAppInventory.Read(fixture.ConfigPath).Supported);
        Assert.Equal(before, Fixture.Snapshot(fixture.Root));
    }

    [Fact]
    public void LinksToOutsideAndBackToAppAreNotFollowed()
    {
        using var fixture = new Fixture();
        var app = fixture.MarkVersioned("city", "prod", "stable", "2");
        var outside = Path.Combine(fixture.Root, "outside");
        fixture.Write(Path.Combine(outside, "large.bin"), new byte[1024]);
        fixture.Save();
        var external = Path.Combine(app, "external");
        var cycle = Path.Combine(app, "cycle");
        try
        {
            MakeLink(external, outside);
            MakeLink(cycle, app);
            var result = InstalledAppInventory.Read(fixture.ConfigPath);
            Assert.False(result.IsIncomplete);
            Assert.Equal(13, Assert.Single(result.Folders).Bytes);
        }
        finally
        {
            if (Directory.Exists(external)) Directory.Delete(external);
            if (Directory.Exists(cycle)) Directory.Delete(cycle);
        }
    }

    [Fact]
    public void AllowsConfiguredRootAndConfigurationParentLinks()
    {
        using var fixture = new Fixture();
        var app = fixture.MarkVersioned("city", "prod", "stable", "2");
        fixture.Save();
        var root = Path.Combine(fixture.Root, "apps");
        var physical = Path.Combine(fixture.Root, "physical");
        Directory.Move(root, physical);
        var parentLink = Path.Combine(fixture.Root, "through");
        try
        {
            MakeLink(root, physical);
            MakeLink(parentLink, fixture.Root);

            var normal = InstalledAppInventory.Read(fixture.ConfigPath);
            Assert.False(normal.IsIncomplete);
            var folder = Assert.Single(normal.Folders);
            Assert.Equal(app, folder.Path);
            Assert.Equal(13L, folder.Bytes);
            Assert.True(InstalledAppInventory.CanOpenFolder(folder));

            var viaLink = InstalledAppInventory.Read(Path.Combine(parentLink, Path.GetFileName(fixture.ConfigPath)));
            Assert.False(viaLink.IsIncomplete);
            Assert.Equal(13L, Assert.Single(viaLink.Folders).Bytes);
        }
        finally
        {
            if (Directory.Exists(parentLink)) Directory.Delete(parentLink);
            if (Directory.Exists(root)) Directory.Delete(root);
        }
    }

    [Fact]
    public void RolledBackUpdateLeavesRestoredInstallAndDoesNotReportFailedFirstInstall()
    {
        using var fixture = new Fixture();
        var app = fixture.MarkVersioned("restored", "prod", "stable", "2");
        var firstTail = Path.Combine("failed-first", "prod", "stable", "1", fixture.Platform);
        Directory.CreateDirectory(Path.Combine(fixture.Root, "apps", firstTail));
        foreach (var tail in new[] { Path.Combine("restored", "prod", "stable", "2", fixture.Platform), firstTail })
            Fixture.WriteJson(Path.Combine(fixture.Root, "state", tail, "transaction.json"),
                new UpdateTransactionJournal { Status = UpdateTransactionStatus.RolledBack, NewVersion = "3" });
        fixture.Save();

        var result = InstalledAppInventory.Read(fixture.ConfigPath);
        Assert.False(result.IsIncomplete);
        var item = Assert.Single(result.Folders);
        Assert.Equal(app, item.Path);
        Assert.Equal("2", item.Version);
        Assert.Equal(InstalledAppStatus.Confirmed, item.Status);
    }

    [Fact]
    public void TextShowsReadableUnitsAndExactBytesForRowsAndTotals()
    {
        const long bytes = 13_207_024_435L;
        var folder = new InstalledAppFolder("city", "prod", "stable", "2", "app", false,
            InstalledAppStatus.Confirmed, bytes, [], true);
        var unverified = folder with { RecordConfirmed = false, Status = InstalledAppStatus.RecordUnverified };
        var listing = new InstalledAppInventory([folder, unverified], [], true);
        var expected = $"{DiskSpace.FormatBytes(bytes)} ({bytes:N0} B)";
        Assert.Equal(expected, InstalledAppText.Size(folder));
        Assert.Contains(expected, InstalledAppText.Total(listing));
        Assert.Contains(expected, InstalledAppText.UnverifiedTotal(listing));
    }

    [Theory]
    [InlineData("long app location")]
    [InlineData("한글설치")]
    [InlineData("location,with,commas")]
    public void ShellReceivesTheExactFolderAsTheOpenTarget(string directory)
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, directory, "version");
        var start = MainWindow.InstalledAppFolderStartInfo(path);
        Assert.Equal(path, start.FileName);
        Assert.True(start.UseShellExecute);
        Assert.Empty(start.ArgumentList);
    }

    [Fact]
    public void UnreadableSubdirectoryKeepsKnownBytesAndNamesTheBlockedPath()
    {
        using var fixture = new Fixture();
        var app = fixture.MarkVersioned("city", "prod", "stable", "2");
        var denied = Path.Combine(app, "denied");
        fixture.Write(Path.Combine(denied, "large.bin"), new byte[1024]);
        fixture.Save();
        using var restore = OperatingSystem.IsWindows() ? DenyWindows(denied) : DenyLinux(denied);
        var result = InstalledAppInventory.Read(fixture.ConfigPath);
        var item = Assert.Single(result.Folders);
        Assert.Equal(InstalledAppStatus.PartiallyRead, item.Status);
        Assert.Equal(13, item.Bytes);
        Assert.Equal(13, result.ConfirmedBytes);
        Assert.Contains(denied, item.BlockedPaths);
        Assert.True(result.IsIncomplete);
    }

    [Fact]
    public async Task ClosingOrChangingConfigurationDiscardsLateResults()
    {
        using var finished = new ManualResetEventSlim();
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = new InstalledAppInventory([], [], false);
        var next = new InstalledAppInventory([], [], true);
        var view = new InstalledAppsRefresh((path, token) =>
        {
            if (path == "new") return next;
            started.SetResult(token);
            Assert.True(finished.Wait(TimeSpan.FromSeconds(15)));
            return previous;
        });

        var publications = new List<InstalledAppInventory>();
        var old = view.RunAsync("old", () => true, publications.Add, () => Assert.Fail("Unexpected read error"));
        var oldToken = await started.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await view.RunAsync("new", () => true, publications.Add, () => Assert.Fail("Unexpected read error"));
        Assert.True(oldToken.IsCancellationRequested);
        finished.Set();
        await old;
        Assert.Same(next, Assert.Single(publications));

        view = new InstalledAppsRefresh((_, _) => previous);
        await view.RunAsync("old", () => false, publications.Add, () => Assert.Fail("Unexpected read error"));
        Assert.Same(next, Assert.Single(publications));

        finished.Reset();
        var closing = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        view = new InstalledAppsRefresh((_, token) =>
        {
            closing.SetResult(token);
            Assert.True(finished.Wait(TimeSpan.FromSeconds(15)));
            return previous;
        });
        var pending = view.RunAsync("closed", () => true, publications.Add, () => Assert.Fail("Unexpected read error"));
        var closedToken = await closing.Task.WaitAsync(TimeSpan.FromSeconds(15));
        view.Cancel();
        Assert.True(closedToken.IsCancellationRequested);
        finished.Set();
        await pending;
        Assert.Same(next, Assert.Single(publications));
    }

    private static void MakeLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        var info = new ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
        info.Arguments = $"/d /c mklink /J \"{link}\" \"{target}\"";
        using var process = Process.Start(info)!;
        Assert.True(process.WaitForExit(10_000));
        Assert.Equal(0, process.ExitCode);
    }

    [SupportedOSPlatform("windows")]
    private static IDisposable DenyWindows(string path)
    {
        using var user = WindowsIdentity.GetCurrent();
        var directory = new DirectoryInfo(path);
        var denied = directory.GetAccessControl();
        var rule = new FileSystemAccessRule(user.User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        denied.AddAccessRule(rule);
        directory.SetAccessControl(denied);
        return new Restore(() =>
        {
            denied.RemoveAccessRuleSpecific(rule);
            directory.SetAccessControl(denied);
        });
    }

    [UnsupportedOSPlatform("windows")]
    private static IDisposable DenyLinux(string path)
    {
        var old = File.GetUnixFileMode(path);
        File.SetUnixFileMode(path, UnixFileMode.UserExecute);
        return new Restore(() => File.SetUnixFileMode(path, old));
    }

    private sealed class Restore(Action restore) : IDisposable { public void Dispose() => restore(); }

    private sealed class InstallResponseHandler(string manifest, string signature, byte[] payload) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            HttpContent content = request.RequestUri!.AbsolutePath switch
            {
                "/manifest" => new StringContent(manifest),
                "/signature" => new StringContent(signature),
                "/file" => new ByteArrayContent(payload),
                _ => throw new InvalidOperationException($"Unexpected test request {request.RequestUri}")
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class FolderPathComparer : IEqualityComparer<InstalledAppFolder>
    {
        public bool Equals(InstalledAppFolder? x, InstalledAppFolder? y) =>
            x?.Path == y?.Path && x?.Version == y?.Version && x?.Bytes == y?.Bytes;

        public int GetHashCode(InstalledAppFolder obj) => obj.Path.GetHashCode(StringComparison.Ordinal);
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Directory.CreateTempSubdirectory("installed-apps-").FullName;
        internal string Platform => OperatingSystem.IsWindows() ? "windows-x64" : "linux-x64";
        internal string ConfigPath => Path.Combine(Root, "launcher.config.json");
        internal LauncherConfig Config { get; }

        internal Fixture()
        {
            Config = LauncherConfigurationTemplates.Distribution(new(ServerUrl: "https://updates.example.com",
                ProjectId: "unrelated", DeploymentMode: "portable", Platform: Platform));
            Config.InstallDir = "apps";
            Config.PortableShortInstallRoot = "apps";
            Config.StateRootDir = "state";
        }

        internal void Save(string? path = null) => WriteJson(path ?? ConfigPath, Config);
        internal string Short(string project, string environment, string channel) =>
            PortableInstallLocations.ShortPath(Path.Combine(Root, "apps"), project, environment, channel, Platform);

        internal void MarkSimple(string path, string project, string environment, string channel, string version,
            string? generation = null, string? live = null)
        {
            generation ??= PortableInstallLocations.PathIdentity($"{live ?? path}\n{Path.Combine(Root, "state")}\n{Config.DistributionServerUrl}");
            var metadata = Path.Combine(path, SimpleInstallLayout.Metadata);
            MarkState(metadata, environment, channel, version);
            WriteJson(Path.Combine(metadata, "identity.json"), new SimpleInstallLayout.Installation(Guid.NewGuid().ToString("N"),
                generation, new(project, environment, channel, Platform, version), DateTimeOffset.UtcNow.ToString("O")));
            Write(Path.Combine(path, "data.bin"), new byte[11]);
        }

        internal string MarkVersioned(string project, string environment, string channel, string version, bool payload = true)
        {
            var tail = Path.Combine(project, environment, channel, version, Platform);
            MarkState(Path.Combine(Root, "state", tail), environment, channel, version);
            var path = Path.Combine(Root, "apps", tail);
            if (payload) Write(Path.Combine(path, "data.bin"), new byte[13]);
            return path;
        }

        internal void MarkState(string metadata, string environment, string channel, string version) =>
            WriteJson(Path.Combine(metadata, "install-state.json"), new InstallState
            {
                Environment = environment, Channel = channel, Version = version, Platform = Platform,
                ManifestSha256 = new string('a', 64)
            });

        internal static void WriteJson<T>(string path, T value) =>
            JsonFiles.WriteAsync(Prepare(path), value).GetAwaiter().GetResult();

        internal void Write(string path, byte[] bytes) => File.WriteAllBytes(Prepare(path), bytes);
        private static string Prepare(string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            return path;
        }

        internal static long FileBytes(string path) => new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length);

        internal static string[] Snapshot(string path) => new DirectoryInfo(path).EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .OrderBy(item => item.FullName, StringComparer.Ordinal)
            .Select(item => item is FileInfo file
                ? $"{file.FullName}:{file.LastWriteTimeUtc.Ticks}:{file.Length}:{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file.FullName)))}"
                : $"{item.FullName}:{item.LastWriteTimeUtc.Ticks}").ToArray();

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
