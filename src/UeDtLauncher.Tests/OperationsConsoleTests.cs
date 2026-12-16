using System.IO.Compression;
using System.Security.Cryptography;
using UeDtLauncher.Distribution;
using UeDtLauncher.Distribution.Authority;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class OperationsConsoleTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "console-tests-" + Guid.NewGuid().ToString("N"));
    private readonly DistributionSettings settings;
    private readonly IntakeStore store;
    public OperationsConsoleTests()
    {
        Directory.CreateDirectory(root);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var keyPath = Path.Combine(root, "private.pem");
        File.WriteAllText(keyPath, key.ExportPkcs8PrivateKeyPem());
        settings = new() { Root = Path.Combine(root, "server"), SigningKeyPath = keyPath, PolicyPath = Path.Combine(root, "policy.json") };
        File.WriteAllText(settings.PolicyPath, "{\"clients\":[]}");
        Directory.CreateDirectory(settings.Root);
        store = new(settings);
    }

    private async Task<IntakeJob> UploadAsync(string version, string environment = "prod", string project = "demo", string channel = "stable",
        string? incomingName = null)
    {
        var source = Path.Combine(store.Root, "incoming", incomingName ?? "v" + version + "-" + environment);
        Directory.CreateDirectory(source);
        var zip = Path.Combine(source, "payload.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("app.exe").Open())) writer.Write("synthetic only");
        await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(source, "release.json"), new()
        { ProjectId = project, Version = version, Environment = environment, Channel = channel, Platform = "windows-x64", EntryPoint = "app.exe" });
        return await store.IngestAsync(source);
    }

    private async Task<string> RunAsync(TextReader input, bool interactive = true)
    {
        using var output = new StringWriter();
        await new OperationsConsole(settings, Path.Combine(root, "server.json"), input, output, interactive).RunAsync();
        return output.ToString();
    }

    [Fact]
    public async Task EnrollmentInboxListsValidRequestsAndPublishedTracksAndArchivesOnlyTheConfirmedSelection()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(root, "requests")).FullName;
        settings.ConsoleEnrollmentInbox = inbox;
        var older = await WriteRequestAsync(inbox, "pc-old");
        var newest = await WriteRequestAsync(inbox, "pc-new");
        File.SetLastWriteTimeUtc(older, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newest, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        await File.WriteAllTextAsync(Path.Combine(inbox, "invalid.enroll.json"), "{}");
        var done = Directory.CreateDirectory(Path.Combine(inbox, "done")).FullName;
        var existing = Path.Combine(done, Path.GetFileName(newest));
        await File.WriteAllTextAsync(existing, "existing archive");
        var publisher = new ApprovedPublisher(store);
        await publisher.ApproveAsync((await UploadAsync("1.0", project: "actual-project")).Id);
        await publisher.ApproveAsync((await UploadAsync("2.0", "dev", "actual-project", "beta")).Id);
        await publisher.ApproveAsync((await UploadAsync("3.0", project: "ue-dt-launcher")).Id);

        var requestBytes = await File.ReadAllBytesAsync(newest);
        using var input = new StringReader("14\n\n192.0.2.44\n2,1\n\ny\n14\n2\n취소\n0\n");
        var transcript = await RunAsync(input);
        Assert.Contains("1 | pc-new / pc-new-host | 192.0.2.3 | 2026-01-02", transcript);
        Assert.Contains("2 | pc-old / pc-old-host | 192.0.2.3 | 2026-01-01", transcript);
        Assert.Contains("등록 요청 1개를 목록에서 제외", transcript);
        Assert.Contains("일반 예시 actual-project:prod:stable", transcript);
        Assert.Contains("개발자 예시 actual-project:prod:stable,actual-project:dev:beta", transcript);
        Assert.Contains("런처 업데이트 기본 포함 · ue-dt-launcher:prod:stable", transcript);
        Assert.Contains("2 승인된 개발자 PC 업로드 추가", transcript);
        Assert.Contains("화면에 표시된 요청 번호를 선택하세요", transcript);
        Assert.DoesNotContain("공개 릴리스가 현재 없습니다", transcript);
        Assert.False(File.Exists(newest));
        Assert.True(File.Exists(older));
        Assert.Equal("existing archive", await File.ReadAllTextAsync(existing));
        var archived = Assert.Single(Directory.GetFiles(done), path => path != existing);
        Assert.Equal(requestBytes, await File.ReadAllBytesAsync(archived));
        var client = Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath)).Clients);
        Assert.Equal("pc-new", client.Id);
        Assert.Equal(3, client.Grants.Count);
        Assert.Empty(client.UploadGrants ?? []);

        using var number = new StringReader("14\n1\n192.0.2.45\n1,-launcher\n2\ny\n0\n");
        Assert.Contains("등록 완료 · 요청 파일 보관", await RunAsync(number));
        Assert.False(File.Exists(older));
        Assert.Equal(3, Directory.GetFiles(done).Length);
        var other = (await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath)).Clients.Single(row => row.Id == "pc-old");
        Assert.DoesNotContain(other.Grants, grant => ClientEnrollment.ClientGrantTrack(grant) == EnrollmentInputs.LauncherTrack);
    }

    [Fact]
    public async Task EnrollmentInboxDirectPathAndEmptyCancelWorkWithoutCreatingMissingInbox()
    {
        settings.ConsoleEnrollmentInbox = Path.Combine(root, "missing");
        var request = await WriteRequestAsync(root, "pc-a");
        using var input = new StringReader($"14\n\n14\n취소\n14\n{request}\n192.0.2.44\nfuture:dev:beta\n\ny\n0\n");
        var transcript = await RunAsync(input);
        Assert.Contains("받은 편지함에 선택할 수 있는 등록 요청이 없습니다", transcript);
        Assert.Contains("직접 입력한 트랙 future:dev:beta의 공개 릴리스가 현재 없습니다", transcript);
        Assert.True(File.Exists(request));
        Assert.False(Directory.Exists(settings.ConsoleEnrollmentInbox));
        Assert.Equal("pc-a", Assert.Single(new DistributionDeviceKeys(store).List()).ClientId);
    }

    [Theory]
    [InlineData("list")]
    [InlineData("confirm")]
    [InlineData("decline")]
    [InlineData("blank")]
    [InlineData("eof")]
    public async Task EnrollmentInboxRejectsStaleSelectionOrMissingConfirmation(string stop)
    {
        settings.ConsoleEnrollmentInbox = Directory.CreateDirectory(Path.Combine(root, "requests")).FullName;
        var request = await WriteRequestAsync(settings.ConsoleEnrollmentInbox, "pc-a");
        var confirmation = stop switch { "decline" => "NO", "blank" => "", _ => "y" };
        var lines = new[] { "14", "", "192.0.2.44", "demo:prod:stable", "", confirmation, "0" };
        using var input = new ActionReader(stop == "eof" ? lines[..5] : lines, index =>
        {
            if (index == (stop == "list" ? 1 : stop == "confirm" ? 5 : -1))
            {
                // Replace rather than rewrite. Even the same bytes must not authorize moving the new file.
                var replacement = request + ".new";
                File.Copy(request, replacement);
                File.Move(replacement, request, overwrite: true);
            }
        });
        var transcript = await RunAsync(input);
        Assert.Contains(stop switch
        {
            "list" or "confirm" => "파일이 교체되었습니다",
            "eof" => "입력 종료 · 변경하지 않았습니다.",
            "blank" => "취소 · 변경하지 않았습니다.",
            _ => "확인 입력 불일치 · 변경하지 않았습니다."
        }, transcript);
        Assert.Empty(new DistributionDeviceKeys(store).List());
        Assert.Empty((await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath)).Clients);
        Assert.True(File.Exists(request));
        Assert.False(Directory.Exists(Path.Combine(settings.ConsoleEnrollmentInbox, "done")));
    }

    [Fact]
    public async Task EnrollmentInboxArchiveFailurePreservesRegistrationAndCanBeRetriedWithoutWrites()
    {
        settings.ConsoleEnrollmentInbox = Directory.CreateDirectory(Path.Combine(root, "requests")).FullName;
        var request = await WriteRequestAsync(settings.ConsoleEnrollmentInbox, "pc-a");
        var original = await File.ReadAllBytesAsync(request);
        var done = Path.Combine(settings.ConsoleEnrollmentInbox, "done");
        await File.WriteAllTextAsync(done, "blocks archival");
        const string lines = "14\n1\n192.0.2.44\ndemo:prod:stable\n\ny\n0\n";
        using var first = new StringReader(lines);
        Assert.Contains("등록 완료 · 파일 보관 필요", await RunAsync(first));
        Assert.Equal("pc-a", Assert.Single(new DistributionDeviceKeys(store).List()).ClientId);
        Assert.Equal("pc-a", Assert.Single((await JsonFiles.ReadAsync<AccessPolicy>(settings.PolicyPath)).Clients).Id);
        Assert.True(File.Exists(request));
        var generation = store.Authority.ReadSnapshot().Generation;

        File.Move(done, done + ".blocked");
        var changed = (await JsonFiles.ReadAsync<DeviceEnrollmentBundle>(request)) with { HostName = "changed-host" };
        await JsonFiles.WriteAsync(request, changed);
        using var replaced = new StringReader(lines);
        Assert.Contains("이미 확인한 등록 요청의 내용과 다릅니다", await RunAsync(replaced));
        Assert.Equal(generation, store.Authority.ReadSnapshot().Generation);
        Assert.True(File.Exists(request));
        Assert.False(Directory.Exists(done));

        await File.WriteAllBytesAsync(request, original);
        using var retry = new StringReader(lines);
        Assert.Contains("등록 완료 · 요청 파일 보관", await RunAsync(retry));
        Assert.Equal(generation, store.Authority.ReadSnapshot().Generation);
        Assert.False(File.Exists(request));
        Assert.Single(Directory.GetFiles(done));
    }

    [Fact]
    public async Task EnrollmentInboxDirectPathRefusesLinkedAncestors()
    {
        if (!OperatingSystem.IsLinux()) return;
        var actual = Directory.CreateDirectory(Path.Combine(root, "actual")).FullName;
        var request = await WriteRequestAsync(actual, "pc-a");
        var linked = Path.Combine(root, "linked");
        Directory.CreateSymbolicLink(linked, actual);
        settings.ConsoleEnrollmentInbox = linked;
        using var input = new StringReader($"14\n{Path.Combine(linked, Path.GetFileName(request))}\n0\n");
        var transcript = await RunAsync(input);
        Assert.Contains("받은 편지함을 확인할 수 없습니다", transcript);
        Assert.DoesNotContain("확인한 허용 IP/CIDR 입력", transcript);
        Assert.Empty(new DistributionDeviceKeys(store).List());
        Assert.True(File.Exists(request));
    }

    [Fact]
    public async Task EnrollmentInboxArchiveCollisionPreservesTheRegisteredRequestAndExistingFile()
    {
        var inbox = Directory.CreateDirectory(Path.Combine(root, "requests")).FullName;
        settings.ConsoleEnrollmentInbox = inbox;
        var request = await WriteRequestAsync(inbox, "pc-a");
        var bytes = await File.ReadAllBytesAsync(request);
        var done = Directory.CreateDirectory(Path.Combine(inbox, "done")).FullName;
        var existing = Path.Combine(done, Convert.ToHexString(SHA256.HashData(bytes)) + ".enroll.json");
        await File.WriteAllTextAsync(existing, "existing file");

        using var input = new StringReader("14\n1\n192.0.2.44\ndemo:prod:stable\n\ny\n0\n");
        Assert.Contains("등록 완료 · 파일 보관 필요", await RunAsync(input));
        Assert.Equal("pc-a", Assert.Single(new DistributionDeviceKeys(store).List()).ClientId);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(request));
        Assert.Equal("existing file", await File.ReadAllTextAsync(existing));
        Assert.Single(Directory.GetFileSystemEntries(done));
    }

    [Theory]
    [InlineData("directory")]
    [InlineData("entry")]
    public async Task EnrollmentInboxSubstitutionsWarnAndPreserveFilesAtTheMoveBoundary(string changed)
    {
        if (!OperatingSystem.IsLinux()) return;
        settings.ConsoleEnrollmentInbox = Directory.CreateDirectory(Path.Combine(root, "requests")).FullName;
        var request = await WriteRequestAsync(settings.ConsoleEnrollmentInbox, "pc-a");
        var original = await File.ReadAllBytesAsync(request);
        string? replacement = null;
        try
        {
            EnrollmentArchive.BeforeMove.Value = (done, source) =>
            {
                if (changed == "directory")
                {
                    Directory.Move(done, done + "-original");
                    Directory.CreateDirectory(done);
                    replacement = Path.Combine(done, "other.enroll.json");
                }
                else
                {
                    File.Move(source, source + ".original");
                    File.WriteAllText(source, "replacement");
                    replacement = Path.Combine(done, Convert.ToHexString(SHA256.HashData(original)) + ".enroll.json");
                    return;
                }
                File.WriteAllText(replacement, "replacement");
            };
            using var input = new StringReader("14\n1\n192.0.2.44\ndemo:prod:stable\n\ny\n0\n");
            Assert.Contains("등록 완료 · 파일 보관 필요", await RunAsync(input));
        }
        finally { EnrollmentArchive.BeforeMove.Value = null; }

        Assert.Equal("pc-a", Assert.Single(new DistributionDeviceKeys(store).List()).ClientId);
        Assert.NotNull(replacement);
        Assert.Equal("replacement", await File.ReadAllTextAsync(replacement));
        if (changed == "directory")
        {
            Assert.Equal(original, await File.ReadAllBytesAsync(request));
            Assert.Empty(Directory.GetFiles(Path.Combine(settings.ConsoleEnrollmentInbox, "done-original")));
        }
        else
        {
            Assert.False(File.Exists(request));
            Assert.Equal(original, await File.ReadAllBytesAsync(request + ".original"));
            Assert.Single(Directory.GetFiles(Path.Combine(settings.ConsoleEnrollmentInbox, "done")));
        }
    }

    private static async Task<string> WriteRequestAsync(string folder, string client)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var path = Path.Combine(folder, client + ".enroll.json");
        await JsonFiles.WriteAsync(path, new DeviceEnrollmentBundle(1, client, client + "-key", key.ExportSubjectPublicKeyInfoPem(),
            client + "-host", ["192.0.2.3"], DateTimeOffset.UtcNow));
        return path;
    }

    [Fact]
    public async Task FtpMenuPublishesAndResumesUsingTheSameFolder()
    {
        var source = Directory.CreateDirectory(Path.Combine(store.Root, "ftp-inbox", "release-1")).FullName;
        var zip = Path.Combine(source, "release.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("app.exe").Open())) writer.Write("synthetic");
        await SidecarPackageValidator.GenerateAsync(zip, Path.Combine(source, "release.json"), new()
        { ProjectId = "demo", Version = "1.0", EntryPoint = "app.exe" });
        const string release = "demo/prod/stable/1.0/windows-x64";
        var posted = await RunAsync(new StringReader($"12\nftp {source}\n2\ny\n0\n"));
        Assert.Contains("게시 완료", posted);
        Assert.Contains("게시 승인 완료 · 승격 미실행", posted);
        Assert.Equal("published", Assert.Single(store.List()).State);
        var resumed = await RunAsync(new StringReader($"12\nftp {source}\n\n\nY\n0\n"));
        Assert.Contains("현재 권장 · " + release, resumed);
        Assert.Contains("승격 완료", resumed);
        Assert.Single(store.List());
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n0\n")]
    [InlineData("n\n0\n")]
    [InlineData("yes\n0\n")]
    public async Task CombinedAcceptRequiresOneExplicitConfirmation(string confirmation)
    {
        var job = await UploadAsync("1.0");
        var before = store.Authority.ReadSnapshot().Generation;
        await RunAsync(new StringReader("12\nincoming v1.0-prod\n\n\n" + confirmation));
        Assert.Equal(before, store.Authority.ReadSnapshot().Generation);
        Assert.Equal("pending", store.Get(job.Id).State);
        Assert.Empty(new ApprovedPublisher(store).List());
    }

    [Fact]
    public async Task CombinedAcceptCanResumeAfterPublicationWithoutPublishingAgain()
    {
        var job = await UploadAsync("1.0");
        var track = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0");
        const string accept = "12\nincoming v1.0-prod\n\n\ny\n0\n";
        ReleasePromotions.BeforeCommit.Value = () => throw new IOException("synthetic interruption");
        try
        {
            var partial = await RunAsync(new StringReader(accept));
            Assert.Contains("게시 완료 · 이번 승격 처리 중단", partial);
            Assert.Contains("현재 권장 · 없음", partial);
            Assert.Equal("published", store.Get(job.Id).State);
            Assert.Empty(new ReleasePromotions(store).Inspect(track).History);
        }
        finally { ReleasePromotions.BeforeCommit.Value = null; }

        var resumed = await RunAsync(new StringReader(accept));
        Assert.Contains("승격 완료 · " + track.ReleaseId, resumed);
        Assert.Equal(track.ReleaseId, new ReleasePromotions(store).Inspect(track).RecommendedRelease);
        var snapshot = store.Authority.ReadSnapshot();
        var audit = store.Authority.ReadAudit(snapshot).ToArray();
        Assert.Single(audit, row => row.Action == "published" && row.Job == job.Id);
        Assert.Single(audit, row => row.Action == "release-promoted" && row.Job == track.ReleaseId);

        var read = await RunAsync(new StringReader("16\n1\n0\n"));
        Assert.Contains("현재 권장 · " + track.ReleaseId, read);
        Assert.Contains("직전 권장 · 없음", read);
        Assert.Equal(snapshot.Generation, store.Authority.ReadSnapshot().Generation);
        Assert.Contains("이미 현재 권장판입니다.", await RunAsync(new StringReader(accept)));
        Assert.Equal(snapshot.Generation, store.Authority.ReadSnapshot().Generation);
    }

    [Fact]
    public async Task IncomingAcceptResumesPublishingOnlyAfterTheOwnerReleasesTheJob()
    {
        var job = await UploadAsync("1.0");
        CatalogAuthority.PublicationBoundary.Value = point =>
        {
            if (point == AuthorityBoundary.BeforeHeadRename) throw new IOException("interrupted publication");
        };
        try { await Assert.ThrowsAsync<IOException>(() => new ApprovedPublisher(store).ApproveAsync(job.Id)); }
        finally { CatalogAuthority.PublicationBoundary.Value = null; }
        Assert.Equal("publishing", store.Get(job.Id).State);
        Assert.Null(new ApprovedPublisher(store).FindByJob(job.Id));
        const string accept = "12\nincoming v1.0-prod\n\n\ny\n0\n";

        using (store.LockJob(job.Id))
        {
            using var waiting = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            using var blocked = new StringWriter();
            await new OperationsConsole(settings, Path.Combine(root, "server.json"),
                new StringReader(accept), blocked, true).RunAsync(waiting.Token);
            Assert.DoesNotContain("[y/N]", blocked.ToString());
            Assert.Equal("publishing", store.Get(job.Id).State);
        }

        var resumed = await RunAsync(new StringReader(accept)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("승격 완료", resumed);
        Assert.Equal("published", store.Get(job.Id).State);
        var snapshot = store.Authority.ReadSnapshot();
        Assert.Single(store.Authority.ReadAudit(snapshot), row => row.Action == "published" && row.Job == job.Id);
    }

    [Fact]
    public async Task CurrentTrackShowsNewerPublishedOnlyVersionBesideTheCurrentRecommendation()
    {
        var first = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0");
        var publisher = new ApprovedPublisher(store);
        await publisher.ApproveAsync((await UploadAsync(first.Version)).Id);
        new ReleasePromotions(store).Promote(first, 0, "validated");
        var later = await publisher.ApproveAsync((await UploadAsync("2.0")).Id);
        var generation = store.Authority.ReadSnapshot().Generation;

        var transcript = await RunAsync(new StringReader("16\n1\n0\n"));
        Assert.Contains("현재 권장 · " + first.ReleaseId, transcript);
        Assert.Contains("1.0 · 현재 권장", transcript);
        Assert.Contains("2.0 · 게시만 됨 · 승격 필요(6번)", transcript);
        Assert.Contains(later.JobId, transcript);
        Assert.Contains("게시만 된 버전을 검증한 뒤 6번에서 승격하세요.", transcript);
        Assert.Equal(generation, store.Authority.ReadSnapshot().Generation);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("policy")]
    [InlineData("snapshot")]
    [InlineData("manifest")]
    public async Task CombinedAcceptRejectsChangesAfterPreview(string change)
    {
        var existing = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        var pending = await UploadAsync("2.0");
        var prior = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "1.0");
        var incoming = change == "manifest" ? "incoming v1.0-prod" : "incoming v2.0-prod";
        using var input = new ActionReader(["12", incoming, "", "", "y", "0"], index =>
        {
            if (index != 4) return;
            switch (change)
            {
                case "revision": new ReleasePromotions(store).Promote(prior, 0, "other operator"); break;
                case "policy": File.AppendAllText(settings.PolicyPath, " "); break;
                case "snapshot": File.AppendAllText(Path.Combine(pending.Snapshot!, "release.json"), " "); break;
                case "manifest": File.AppendAllText(Path.Combine(existing.Directory, "manifest.json"), " "); break;
            }
        });
        var transcript = await RunAsync(input);
        Assert.Contains("처리 중단", transcript);
        Assert.Equal("pending", store.Get(pending.Id).State);
        Assert.Single(new ApprovedPublisher(store).List());
        Assert.Equal(change == "revision" ? prior.ReleaseId : null, new ReleasePromotions(store).Inspect(prior).RecommendedRelease);
    }

    [Fact]
    public async Task RetentionPolicyMenuPreviewsCancelsSavesAndUnsetsOnlyConfiguration()
    {
        var publisher = new ApprovedPublisher(store);
        await publisher.ApproveAsync((await UploadAsync("1.0")).Id);
        await publisher.ApproveAsync((await UploadAsync("2.0")).Id);
        var path = Path.Combine(root, "server.json");
        await JsonFiles.WriteAsync(path, new { settings.Root, Extra = "preserved" });
        var before = File.ReadAllBytes(path);
        var head = store.Authority.ReadSnapshot().Head.HeadSha256;

        var display = await RunAsync(new StringReader("11\n0\n0\n"));
        Assert.Contains("전체 기본 | 트랙 상한 10 | 보관 7일", display);
        Assert.Contains("demo/prod/stable/windows-x64 | 현재 2개", display);
        var cancel = await RunAsync(new StringReader("11\n2\ndemo\n1\n\n취소\n0\n"));
        Assert.Contains("보관 후보 0 → 1개", cancel);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".bak"));

        var save = await RunAsync(new StringReader("11\n2\ndemo\n1\n\ny\n0\n"));
        Assert.Contains("정책 저장 완료", save);
        Assert.Equal(before, File.ReadAllBytes(path + ".bak"));
        Assert.Equal(new ReleaseRetentionSettings(1, 7), RetentionPolicy.ReadSettings(path).ReleaseRetention.Effective("demo"));
        Assert.Contains("preserved", File.ReadAllText(path));

        var updated = File.ReadAllBytes(path);
        var unset = await RunAsync(new StringReader("11\n3\ndemo\ny\n0\n"));
        Assert.Contains("보관 후보 1 → 0개", unset);
        Assert.Null(RetentionPolicy.ReadSettings(path).ReleaseRetention.Projects);
        Assert.Equal(updated, File.ReadAllBytes(path + ".bak"));

        var reset = File.ReadAllBytes(path);
        var defaults = await RunAsync(new StringReader("11\n1\n4\n3\ny\n0\n"));
        Assert.Contains("전체 기본 | 트랙 상한 4 | 보관 3일", defaults);
        Assert.Equal(new ReleaseRetentionSettings(4, 3), RetentionPolicy.ReadSettings(path).ReleaseRetention);
        Assert.Equal(reset, File.ReadAllBytes(path + ".bak"));
        Assert.Equal(head, store.Authority.ReadSnapshot().Head.HeadSha256);
    }

    [Fact]
    public async Task RetentionPolicyRefusesStaleConfirmationAndKeepsConfigOnInterruptedSave()
    {
        await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        var path = Path.Combine(root, "server.json");
        await JsonFiles.WriteAsync(path, new { settings.Root, Extra = "old" });
        var change = new RetentionPolicyChange("demo", 0, null);
        var old = await RetentionPolicy.PreviewAsync(path, change);
        await JsonFiles.WriteAsync(path, new { settings.Root, Extra = "new" });
        await Assert.ThrowsAsync<InvalidOperationException>(() => RetentionPolicy.SaveAsync(path, change, old.Confirmation));
        Assert.False(File.Exists(path + ".bak"));
        var current = File.ReadAllBytes(path);
        var staleHead = await RetentionPolicy.PreviewAsync(path, change);
        await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("2.0")).Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RetentionPolicy.SaveAsync(path, change, staleHead.Confirmation));
        Assert.False(File.Exists(path + ".bak"));
        var preview = await RetentionPolicy.PreviewAsync(path, change);
        RetentionPolicy.BeforeReplace.Value = () => throw new IOException("Injected interruption before replacement");
        try { await Assert.ThrowsAsync<IOException>(() => RetentionPolicy.SaveAsync(path, change, preview.Confirmation)); }
        finally { RetentionPolicy.BeforeReplace.Value = null; }
        Assert.Equal(current, File.ReadAllBytes(path));
        Assert.Null(RetentionPolicy.ReadSettings(path).ReleaseRetention.Projects);
    }

    [Fact]
    public async Task RetentionPolicySupportsLegacyCaseAndRejectsDuplicatePolicyFieldsAndRootChanges()
    {
        var path = Path.Combine(root, "server.json");
        await JsonFiles.WriteAsync(path, new { settings.Root, ReleaseRetention = new Dictionary<string, int> { ["MaxReleasesPerTrack"] = 3, ["ArchiveDays"] = 4 } });
        Assert.Equal(new ReleaseRetentionSettings(3, 4), RetentionPolicy.ReadSettings(path).ReleaseRetention);
        var changed = await RunAsync(new StringReader("11\n0\n0\n"));
        Assert.Contains("트랙 상한 3 | 보관 4일", changed);
        await JsonFiles.WriteAsync(path, new { settings.Root, ReleaseRetention = new Dictionary<string, int> { ["ArchiveDays"] = 4, ["archiveDays"] = 1 } });
        Assert.Throws<InvalidDataException>(() => RetentionPolicy.ReadSettings(path));
        await JsonFiles.WriteAsync(path, new { Root = Path.Combine(root, "other") });
        Assert.Contains("배포 저장소 경로가 변경됐습니다", await RunAsync(new StringReader("9\n1\n0\n")));
    }

    [Theory]
    [InlineData("demo", "-1")]
    [InlineData("demo", "ten")]
    [InlineData("missing", "1")]
    public async Task RetentionPolicyCliRejectsInvalidInputWithoutChangingConfig(string project, string value)
    {
        await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        var path = Path.Combine(root, "server.json");
        await JsonFiles.WriteAsync(path, new { settings.Root });
        var before = File.ReadAllBytes(path);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(1, await RetentionPolicy.RunAsync(path, ["set", "--project", project, "--max-releases-per-track", value], stdout, stderr));
        Assert.Contains("버전 보관 정책:", stderr.ToString());
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(path + ".bak"));
    }

    [Fact]
    public void EmptyStorageReportsZeroContentAndNoZipShortfall()
    {
        var usage = StorageMaintenance.Usage(store);
        Assert.Equal(0, usage.Jobs);
        Assert.Empty(usage.Projects);
        Assert.Equal(0, usage.LargestReleaseBytes);
        Assert.Equal(0, usage.Capacity.LargestZipBytes);
        Assert.DoesNotContain(usage.Capacity.Reasons, reason => reason.StartsWith("free-", StringComparison.Ordinal));
        Assert.Equal(new[] { "incoming", "processing", "archive", "releases", "staging" }, usage.Directories.Select(area => area.Name));
        Assert.All(usage.Directories, area => Assert.Equal(0, area.Bytes));
    }

    [Fact]
    public async Task UsageAndDiskMenuLeaveUninitializedAuthorityUntouched()
    {
        var empty = Directory.CreateDirectory(Path.Combine(root, "uninitialized")).FullName;
        settings.Root = empty;
        Assert.Empty(StorageMaintenance.Usage(settings).Projects);
        Assert.Contains("10 디스크 사용량", await RunAsync(new StringReader("10\n0\n")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(empty));

        Directory.CreateDirectory(Path.Combine(empty, ".authority-init.v1"));
        Assert.Throws<FileNotFoundException>(() => StorageMaintenance.Usage(settings));
        Assert.Single(Directory.EnumerateFileSystemEntries(empty));

        File.WriteAllBytes(Path.Combine(empty, ".maintenance.lock"), []);
        var before = Directory.GetFileSystemEntries(empty).Order().ToArray();
        Assert.Throws<AuthorityRootException>(() => StorageMaintenance.Usage(settings));
        Assert.Equal(before, Directory.GetFileSystemEntries(empty).Order());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(empty, ".authority-init.v1")));
    }

    [Fact]
    public async Task DiskMenuShowsThresholdWarningAndPublishedTrackTotals()
    {
        var publisher = new ApprovedPublisher(store);
        var prod = await publisher.ApproveAsync((await UploadAsync("1.0")).Id);
        var dev = await publisher.ApproveAsync((await UploadAsync("2.0", "dev")).Id);
        settings.DiskWarning.WarnUsedPercent = 0;
        var usage = StorageMaintenance.Usage(store);
        var project = Assert.Single(usage.Projects);
        Assert.Equal("demo", project.ProjectId);
        Assert.Equal(2, project.ReleaseCount);
        Assert.Equal(2, project.Tracks.Count);
        Assert.Equal(project.Tracks.Sum(track => track.Bytes), project.Bytes);
        Assert.Equal(project.Tracks.Select(track => (track.Track, track.ReleaseCount)), usage.ReleaseTracks.Select(track => (track.Track, track.Published)));
        Assert.Equal(usage.Directories.Single(area => area.Name == "releases").Bytes, project.Bytes);
        Assert.Equal(Math.Max(prod.Metadata.PackageSize, dev.Metadata.PackageSize), usage.Capacity.LargestZipBytes);
        var output = await RunAsync(new StringReader("10\n0\n"));
        Assert.StartsWith("디스크 ", output);
        Assert.Contains("9 버전 정리 | 10 디스크 사용량", output);
        Assert.Contains("demo | 2 |", output);
        foreach (var track in project.Tracks) Assert.Contains(track.Track + " | 1 |", output);
    }

    [Fact]
    public async Task FreeformZeroIsAValidUploadAndProjectIdentifier()
    {
        var job = await UploadAsync("1.0", project: "0", incomingName: "0");
        var published = await RunAsync(new StringReader("12\n2\n0\n2\ny\n0\n"));
        Assert.Contains("승격 미실행", published);
        Assert.Equal("published", store.Get(job.Id).State);

        var config = Path.Combine(root, "server.json");
        await JsonFiles.WriteAsync(config, settings);
        var policy = await RunAsync(new StringReader("11\n2\n0\n2\n\ny\n0\n"));
        Assert.Contains("정책 저장 완료", policy);
        Assert.Equal(2, RetentionPolicy.ReadSettings(config).ReleaseRetention.Effective("0").MaxReleasesPerTrack);
    }

    [Fact]
    public async Task ApprovalUsesPrivateSnapshotAndDoesNotPromote()
    {
        var job = await UploadAsync("1.0");
        var sourceMetadata = Path.Combine(job.Source, "release.json");
        File.WriteAllText(sourceMetadata, File.ReadAllText(sourceMetadata).Replace("1.0", "9.9"));
        var output = await RunAsync(new StringReader($"3\n{job.Id}\ny\n0\n"));
        Assert.Equal("published", store.Get(job.Id).State);
        Assert.Contains("버전: 1.0", output);
        Assert.DoesNotContain("9.9", output);
        Assert.Null(new ReleasePromotions(store).Inspect(new("demo", "prod", "stable", "windows-x64", "1.0")).RecommendedRelease);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("4")]
    public async Task MismatchedConfirmationDoesNotChangeJob(string menu)
    {
        var job = await UploadAsync("1.0");
        await RunAsync(new StringReader($"{menu}\n{job.Id}\nwrong-id\n0\n"));
        Assert.Equal(job, store.Get(job.Id));
        Assert.Empty(new ApprovedPublisher(store).List());
    }

    [Fact]
    public async Task PromotionRechecksDisplayedRevision()
    {
        var one = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        var two = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("2.0")).Id);
        var selection = new ReleaseSelection("demo", "prod", "stable", "windows-x64", "2.0");
        using var input = new ActionReader(["6", one.ReleaseId, "validated", "y", "0"], index =>
        {
            if (index == 3) new ReleasePromotions(store).Promote(selection, 0, "concurrent operator");
        });
        await RunAsync(input);
        var state = new ReleasePromotions(store).Inspect(selection);
        Assert.Equal(two.ReleaseId, state.RecommendedRelease);
        Assert.Single(state.History);
    }

    [Fact]
    public async Task CleanupCandidatesExcludePublicPromotedPendingAndActive()
    {
        var published = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        new ReleasePromotions(store).Promote(new("demo", "prod", "stable", "windows-x64", "1.0"), 0, "validated");
        var pending = await UploadAsync("2.0");
        var failed = Path.Combine(store.Root, "incoming", "failed");
        Directory.CreateDirectory(failed); File.WriteAllText(Path.Combine(failed, "payload"), "failed");
        store.Save(new("failed", failed, "failed", null, null));
        var active = Path.Combine(store.Root, "processing", "active"); Directory.CreateDirectory(active);
        IntakeAuthorityTests.AddAbandonedWork(store, "active", active);
        var choices = await OperationsConsole.CleanupChoicesAsync(store);
        Assert.Contains(choices, c => c.JobId == "failed");
        Assert.DoesNotContain(choices, c => c.JobId == published.JobId || c.JobId == pending.Id || c.Temporary == "processing/active");
    }

    [Fact]
    public async Task NonterminalCannotMutateAndEofExitsSafely()
    {
        var job = await UploadAsync("1.0");
        await RunAsync(new StringReader($"3\n{job.Id}\ny\n"), false);
        Assert.Equal("pending", store.Get(job.Id).State);
        await RunAsync(new StringReader(""));
        using var offline = DistributionMaintenanceLease.Acquire(store.Root, true);
    }

    [Fact]
    public async Task CredentialsShowMetadataOnly()
    {
        var secret = new DistributionTokens(store).Issue("pc");
        var output = await RunAsync(new StringReader("8\n0\n"));
        Assert.Contains("pc", output);
        Assert.DoesNotContain(secret, output);
        Assert.DoesNotContain("privatePem", output);
    }

    [Fact]
    public async Task CredentialAndRegisteredPcMenusHideInactiveRecordsUntilExpanded()
    {
        var credentials = new DistributionTokens(store);
        var secret = credentials.Issue("pc-active");
        credentials.Issue("pc-retired");
        credentials.Revoke("pc-retired");
        credentials.Issue("pc-expired", DateTimeOffset.UtcNow.AddDays(-1));
        await File.WriteAllTextAsync(settings.PolicyPath, """{"clients":[{"id":"pc-keyless","addresses":["127.0.0.1"],"grants":[]}]}""");

        foreach (var menu in new[] { "8", "13" })
        {
            var limited = await RunAsync(new StringReader($"{menu}\n0\n0\n"));
            Assert.Contains("pc-active", limited);
            Assert.Contains(" | 사용 중", limited);
            Assert.Contains("폐기 1개 숨김", limited);
            Assert.DoesNotContain("pc-retired", limited);
            Assert.DoesNotContain("pc-expired", limited);
            Assert.DoesNotContain("pc-keyless", limited);
            var expanded = await RunAsync(new StringReader($"{menu}\na\n0\n0\n"));
            Assert.Contains("pc-retired", expanded);
            Assert.Contains(" | 폐기됨", expanded);
            Assert.Contains("pc-expired", expanded);
            Assert.Contains(" | 만료", expanded);
            if (menu == "13") Assert.Contains("pc-keyless | 키 없음", expanded);
            Assert.DoesNotContain(secret, expanded);
            Assert.DoesNotContain(" | True", expanded);
            Assert.DoesNotContain(" | False", expanded);
        }
        Assert.Equal(3, credentials.List().Count);
    }

    [Fact]
    public async Task SuccessfulPromotionUsesExplicitConfirmation()
    {
        var release = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        await RunAsync(new StringReader($"6\n{release.ReleaseId}\nvalidated\ny\n0\n"));
        Assert.Equal(release.ReleaseId, new ReleasePromotions(store).Inspect(new("demo", "prod", "stable", "windows-x64", "1.0")).RecommendedRelease);
    }

    [Fact]
    public async Task FailedRetryUsesExistingStateTransition()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        store.Save(new("failed", source, "failed", null, "invalid archive"));
        await RunAsync(new StringReader("5\nfailed\ny\n0\n"));
        Assert.Equal("waiting", store.Get("failed").State);
    }

    [Theory]
    [InlineData("wrong\n0\n")]
    [InlineData("\n0\n")]
    [InlineData("")]
    public async Task RetryPromotionAndCleanupRequireConfirmationEvenAtEof(string confirmation)
    {
        var source = Path.Combine(store.Root, "incoming", "failed");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        var rejected = confirmation switch { "" => "입력 종료", "\n0\n" => "취소", _ => "확인 입력 불일치" };
        Assert.Contains(rejected + " · 변경하지 않았습니다.", await RunAsync(new StringReader("5\nfailed\n" + confirmation)));
        Assert.Equal("failed", store.Get("failed").State);
        var release = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        Assert.Contains(rejected + " · 변경하지 않았습니다.",
            await RunAsync(new StringReader($"6\n{release.ReleaseId}\nvalidated\n" + confirmation)));
        Assert.Empty(new ReleasePromotions(store).Inspect(new("demo", "prod", "stable", "windows-x64", "1.0")).History);
        await RunAsync(new StringReader("7\njob:failed\n" + confirmation));
        Assert.True(File.Exists(Path.Combine(source, "payload")));
        Assert.Empty(Directory.GetFiles(store.Root, "console-retention-*.json"));
    }

    [Fact]
    public async Task ConfirmationPromptDoesNotHoldMaintenanceLease()
    {
        var job = await UploadAsync("1.0");
        var inspected = false;
        using var input = new ActionReader(["3", job.Id, "wrong", "0"], index =>
        {
            if (index != 2) return;
            using var exclusive = DistributionMaintenanceLease.Acquire(store.Root, true, create: false);
            inspected = true;
        });
        await RunAsync(input);
        Assert.True(inspected);
        Assert.Equal("pending", store.Get(job.Id).State);
    }

    [Fact]
    public async Task BusyCleanupPreservesPlanAndPrintsExactApplyCommand()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "failed");
        store.Save(new("failed", source, "failed", null, null));
        using var output = new StringWriter();
        using var input = new PlanReader();
        using (var live = DistributionMaintenanceLease.Acquire(store.Root, false))
            await new OperationsConsole(settings, Path.Combine(root, "server.json"), input, output, true).RunAsync();
        Assert.True(Directory.Exists(source));
        Assert.Single(Directory.GetFiles(store.Root, "console-retention-*.json"));
        Assert.Contains("retention apply --config", output.ToString());
        Assert.Contains("--confirm", output.ToString());
        Assert.Contains("시작 전 잠금 대기", output.ToString());
        Assert.Empty(Directory.GetFiles(store.Root, "retention-*.json"));
        using var exclusive = DistributionMaintenanceLease.Acquire(store.Root, true);
    }

    private sealed class PlanReader : TextReader
    {
        private int index;
        public override ValueTask<string?> ReadLineAsync(CancellationToken token)
        {
            var value = index++ switch
            {
                0 => "7",
                1 => "job:failed",
                2 => "y",
                _ => "0"
            };
            return ValueTask.FromResult<string?>(value);
        }
    }

    private sealed class ActionReader(string[] lines, Action<int> before) : TextReader
    {
        private int index;
        public override ValueTask<string?> ReadLineAsync(CancellationToken token)
        {
            before(index);
            return ValueTask.FromResult(index < lines.Length ? lines[index++] : null);
        }
    }

    [Fact]
    public void NumberedTableUsesKoreanStatesReadableSizesAndShortIds()
    {
        using var output = new StringWriter();
        OperationsConsoleTables.Jobs(output,
            [new("0123456789abcdef", "pending", "awaiting-approval", 1024, 1024, "프로젝트全角 이름", "1.2.0", "windows-x64", 1024, "digest", null)]);
        var text = output.ToString();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(new[] { "번호", "상태", "프로젝트", "버전", "플랫폼", "크기", "진행", "작업 ID" },
            lines[0].Split(" | ").Select(cell => cell.Trim()));
        Assert.Contains("프로젝…", text);
        Assert.All(lines, line => Assert.InRange(OperationsConsoleTables.DisplayWidth(line.TrimEnd('\r')), 1, 80));
        Assert.Equal(8, OperationsConsoleTables.DisplayWidth("한Ａ글字"));
        Assert.Contains("   1 | 승인 대기", text);
        Assert.Contains("1 KB", text);
        Assert.Contains("100%", text);
        Assert.Contains("01234567", text);
        Assert.DoesNotContain("89abcdef", text);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "UeDtLauncher.sln"))) directory = directory.Parent;
        var artifact = Path.Combine(directory!.FullName, "artifacts", "ai-progress", "fix01-console-table-sample.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(artifact)!);
        File.WriteAllText(artifact, text, new System.Text.UTF8Encoding(false));
    }

    [Fact]
    public async Task NumberSelectsTheDisplayedTargetAndSummaryReflectsApproval()
    {
        var one = await UploadAsync("1.0");
        var two = await UploadAsync("2.0");
        var ordered = store.List().OrderBy(j => j.Id).ToList();
        var number = ordered.FindIndex(j => j.Id == two.Id) + 1;
        var output = await RunAsync(new StringReader($"3\n{number}\ny\n0\n"));
        Assert.Equal("published", store.Get(two.Id).State);
        Assert.Equal("pending", store.Get(one.Id).State);
        Assert.Contains("승인 대기 2", output);
        Assert.Contains("게시됨 1", output);
        Assert.Contains("exact 버전으로 검증한 뒤 6번", output);
    }

    [Fact]
    public async Task SelectionChangedAfterTableWasShownIsRejected()
    {
        var job = await UploadAsync("1.0");
        using var input = new ActionReader(["3", "1", "y", "0"], index => { if (index == 1) store.Reject(job.Id); });
        var output = await RunAsync(input);
        Assert.Contains("목록이 변경됐습니다", output);
        Assert.Equal("rejected", store.Get(job.Id).State);
        Assert.Empty(new ApprovedPublisher(store).List());
    }

    [Fact]
    public async Task ApprovalConfirmationRejectsAnIdPrefix()
    {
        var job = await UploadAsync("1.0");
        var output = await RunAsync(new StringReader($"3\n1\n{OperationsConsoleTables.ShortId(job.Id)}\n0\n"));
        Assert.Contains("위 내용 적용 [y/N] >", output);
        Assert.Equal("pending", store.Get(job.Id).State);
        Assert.Empty(new ApprovedPublisher(store).List());
    }

    [Fact]
    public async Task InvalidMenuReturnsToTheMenuAndCanStillListJobs()
    {
        await UploadAsync("1.0");
        var output = await RunAsync(new StringReader("99\n1\n0\n"));
        Assert.Contains("다시 선택하세요", output);
        Assert.Contains("번호 | 상태", output);
        Assert.Contains("1 접수 현황", output);
        Assert.DoesNotContain("①", output);
    }

    [Fact]
    public async Task PromotionTableGroupsTracksAndMarksTheCurrentRecommendation()
    {
        var release = await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("1.0")).Id);
        await new ApprovedPublisher(store).ApproveAsync((await UploadAsync("2.0", "dev")).Id);
        new ReleasePromotions(store).Promote(new("demo", "prod", "stable", "windows-x64", "1.0"), 0, "validated");
        var output = await RunAsync(new StringReader("6\n"));
        Assert.Contains("트랙: demo/dev/stable/windows-x64", output);
        Assert.Contains("트랙: demo/prod/stable/windows-x64", output);
        Assert.Contains("* 추천", output);
        Assert.Contains(release.ReleaseId, output);
        Assert.Contains("0 돌아가기", output);
        Assert.DoesNotContain('\u001b', output);
    }

    [Fact]
    public async Task CleanupListingReadsSizesWithoutPayloadStreamsOrPersistentPlans()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        var payload = Path.Combine(source, "payload"); File.WriteAllText(payload, "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        var before = Directory.GetFileSystemEntries(store.Root).Order().ToArray();
        long AuditCount()
        {
            return store.Authority.ReadAudit(store.Authority.ReadSnapshot()).LongCount();
        }
        var audit = AuditCount();
        using (var exclusivePayload = new FileStream(payload, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var choices = await OperationsConsole.CleanupChoicesAsync(store);
            var choice = Assert.Single(choices, c => c.JobId == "failed");
            Assert.Equal(exclusivePayload.Length, choice.Bytes);
        }
        Assert.Equal(before, Directory.GetFileSystemEntries(store.Root).Order().ToArray());
        Assert.Equal(audit, AuditCount());
        Assert.Empty(Directory.GetFiles(store.Root, "console-retention-*.json"));
        Assert.Empty(Directory.GetFiles(store.Root, "retention-*.json"));
    }

    [Fact]
    public async Task ConsoleCleanupDeletesItsPlanOnlyAfterSuccessfulApply()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        using var output = new StringWriter(); using var input = new PlanReader();
        await new OperationsConsole(settings, Path.Combine(root, "server.json"), input, output, true).RunAsync();
        Assert.False(Directory.Exists(source));
        Assert.Empty(Directory.GetFiles(store.Root, "console-retention-*.json"));
        var journal = Assert.Single(Directory.GetFiles(store.Root, "retention-*.json"));
        Assert.Equal("Completed", (await JsonFiles.ReadAsync<RetentionJournal>(journal)).Phase);
        Assert.Contains("이번 계획 파일 정리 완료", output.ToString());
    }

    [Fact]
    public async Task SavedConsolePlanDoesNotEnterIntakeOrBackupInventory()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        var plan = await RetentionMaintenance.PlanAsync(settings, ["failed"], []);
        var path = Path.Combine(store.Root, "console-retention-" + plan.PlanId + ".json");
        await JsonFiles.WriteAsync(path, plan, false);
        await store.ScanAsync(CancellationToken.None);
        Assert.Single(store.List());
        var after = await RetentionMaintenance.PlanAsync(settings, ["failed"], []);
        Assert.Equal(plan.ReferenceHash, after.ReferenceHash);
        Assert.Equal(plan.Candidates.Select(c => c.Path), after.Candidates.Select(c => c.Path));
        var backup = await DistributionBackup.CreateAsync(settings, Path.Combine(root, "backup"));
        Assert.DoesNotContain(backup.Files, file => file.Path.Contains("console-retention-"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task MidApplyIoFailurePreservesTheSamePlanAndOffersJournalResume()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        using var output = new StringWriter(); using var input = new PlanReader();
        RetentionMaintenance.Boundary.Value = phase => { if (phase == "quarantine") throw new IOException("synthetic failure"); };
        try { await new OperationsConsole(settings, Path.Combine(root, "server.json"), input, output, true).RunAsync(); }
        finally { RetentionMaintenance.Boundary.Value = null; }
        Assert.Contains("일부 자료가 이미 처리됐을 수 있습니다", output.ToString());
        Assert.Contains("같은 계획으로 retention apply", output.ToString());
        Assert.DoesNotContain("이 시도는 삭제를 시작하지 않았습니다", output.ToString());
        var path = Assert.Single(Directory.GetFiles(store.Root, "console-retention-*.json"));
        var plan = await JsonFiles.ReadAsync<RetentionPlan>(path);
        await RetentionMaintenance.ApplyAsync(settings, plan, true);
        Assert.Equal("Completed", (await JsonFiles.ReadAsync<RetentionJournal>(Assert.Single(Directory.GetFiles(store.Root, "retention-*.json")))).Phase);
    }

    [Fact]
    public async Task CleanupCandidatesMatchTheAuthoritativePlanSelection()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "payload"), "synthetic only");
        store.Save(new("failed", source, "failed", null, null));
        var temporary = Path.Combine(store.Root, "processing", "orphan"); Directory.CreateDirectory(temporary);
        File.WriteAllText(Path.Combine(temporary, "payload"), "orphan");
        var choices = await OperationsConsole.CleanupChoicesAsync(store);
        Assert.Equal(2, choices.Count);
        foreach (var choice in choices)
        {
            var plan = await RetentionMaintenance.PlanAsync(settings, choice.JobId is null ? [] : [choice.JobId], choice.Temporary is null ? [] : [choice.Temporary]);
            Assert.NotEmpty(plan.Candidates);
            Assert.Equal(choice.Bytes, plan.Candidates.Sum(c => c.Bytes));
        }
    }

    [Fact]
    public async Task ChangedCleanupSizeIsRejectedBeforePlanPublicationOrConfirmation()
    {
        var source = Path.Combine(store.Root, "incoming", "failed"); Directory.CreateDirectory(source);
        var payload = Path.Combine(source, "payload"); File.WriteAllText(payload, "before");
        store.Save(new("failed", source, "failed", null, null));
        using var input = new ActionReader(["7", "job:failed", "0"], index => { if (index == 1) File.WriteAllText(payload, "changed synthetic bytes"); });
        var output = await RunAsync(input);
        Assert.Contains("다시 조회하고 선택하세요", output);
        Assert.True(File.Exists(payload));
        Assert.Empty(Directory.GetFiles(store.Root, "console-retention-*.json"));
        Assert.Empty(Directory.GetFiles(store.Root, "retention-*.json"));
    }

    public void Dispose() { Directory.Delete(root, true); }
}
