using System.Text.Json;

namespace UeDtLauncher.Distribution;

public sealed record ConsoleJobDetail(string Id, string State, string? Phase, long ProcessedBytes, long TotalBytes,
    string? ProjectId, string? Version, string? Platform, long? PackageSize, string? SnapshotDigest, string? Error,
    string? Environment = null, string? Channel = null, string? EntryPoint = null);
public sealed record ConsoleCleanupChoice(string Key, string? JobId, string? Temporary, long Bytes);

/// <summary>Terminal-only guided operations. Leases cover individual reads/mutations, never the session or prompts.</summary>
public sealed partial class OperationsConsole
{
    private readonly DistributionSettings settings;
    private readonly string configPath;
    private readonly TextReader input;
    private readonly TextWriter output;
    private readonly TextWriter terminalOutput;
    private readonly bool interactive;
    private readonly OperationsConsolePrompt prompt;
    private (string Path, string Digest)? diskCatalog;
    private long largestZip;

    public OperationsConsole(DistributionSettings settings, string configPath, TextReader input, TextWriter output,
        bool interactive)
    {
        this.settings = settings;
        this.configPath = configPath;
        this.input = input;
        this.output = new OperationsConsoleWriter(output);
        terminalOutput = output;
        this.interactive = interactive;
        prompt = new(input, this.output);
    }

    public async Task RunAsync(CancellationToken token = default)
    {
        if (!interactive)
        {
            output.WriteLine("안내형 콘솔은 터미널 입력만 지원합니다. 조회는 list / inspect / usage / token-list / client-key list 명령을 사용하세요. 변경 없음.");
            return;
        }
        if (OperatingSystem.IsLinux())
            output.WriteLine($"[Linux 패키지 배포 서버] {HumanText.Safe(Environment.MachineName)} · {HumanText.Safe(Environment.UserName)}");
        while (!token.IsCancellationRequested && !prompt.InputEnded)
        {
            var states = StorageMaintenance.Inspect<string[]>(settings, snapshot =>
            {
                try
                {
                    (string, string)? key = snapshot is null ? null : (snapshot.Head.Files["catalog"], snapshot.Head.Sha256["catalog"]);
                    if (diskCatalog != key)
                    {
                        largestZip = StorageMaintenance.LargestZip(StorageMaintenance.Releases(settings.Root, snapshot));
                        diskCatalog = key;
                    }
                    var capacity = DiskCapacity.Read(settings.Root, largestZip, settings.DiskWarning);
                    if (capacity.Status != "ok") OperationsConsoleTables.Disk(output, capacity);
                }
                catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    output.WriteLine("디스크 상태 확인 실패. 10번 디스크 사용량에서 다시 확인하세요.");
                }
                return snapshot is null ? [] : IntakeJobs.Read(snapshot).Jobs.Select(job => job.State).ToArray();
            });
            OperationsConsoleTables.Summary(output, states);
            output.WriteLine("[접수·배포] 1 접수 현황 | 2 작업 상세 | 3 승인 | 4 거절");
            output.WriteLine("            5 실패 재시도 | 6 승격 | 12 접수 승인·승격");
            output.WriteLine("[상태] 16 현재 상태 | 18 서버 한눈에 보기");
            output.WriteLine("[PC·권한] 8 자격 현황 | 13 등록 PC | 14 신규 PC 등록 | 17 런처 트랙 일괄 추가");
            output.WriteLine("          19 등록 프로필 저장 | 20 대기 요청 | 21 PC 이름 확인 | 22 옛 등록 확인·폐기");
            output.WriteLine("[저장소] 7 저장 공간·정리 | 9 버전 정리 | 10 디스크 사용량");
            output.WriteLine("         11 버전 보관 정책");
            output.WriteLine("[프로젝트] 15 프로젝트 정보");
            output.WriteLine("0 종료");
            var action = await PromptAsync("선택 [16 현재 상태, Enter / 0 종료]", token);
            if (action is null or "0") return;
            if (action == "") action = "16";
            try
            {
                switch (action)
                {
                    case "1": await ListAsync(); break;
                    case "2": await SelectJobAsync("2", token); break;
                    case "3": case "4": case "5": await MutateJobAsync(action, token); break;
                    case "6": await PromoteAsync(token); break;
                    case "7": await CleanupAsync(token); break;
                    case "8": await CredentialsAsync(token); break;
                    case "9": await ReleaseCleanupAsync(token); break;
                    case "10": OperationsConsoleTables.Usage(output, StorageMaintenance.Usage(settings)); break;
                    case "11": await ReleasePolicyAsync(token); break;
                    case "12": await AcceptUploadAsync(token); break;
                    case "13": await ManageRegisteredClientAsync(token); break;
                    case "14": await EnrollClientAsync(token); break;
                    case "15": await ProjectInformationAsync(token); break;
                    case "16": await SelectCurrentStateAsync(token); break;
                    case "17": await ClientEnrollment.AddLauncherTrackAsync(settings, prompt, output, token); break;
                    case "18": await ShowOverviewAsync(token); break;
                    case "19": await ExportEnrollmentProfileAsync(token); break;
                    case "20": await CleanEnrollmentInboxAsync(token); break;
                    case "21": await CheckEnrollmentNameAsync(token); break;
                    case "22": await ManageStaleClientsAsync(token); break;
                    default: output.WriteLine("잘못된 메뉴 번호입니다. 0~22에서 다시 선택하세요. 변경 없음."); break;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (ReleaseMaintenanceException error) { output.WriteLine(error.Message); }
            catch (EnrollmentInputException error) { foreach (var issue in error.Issues) output.WriteLine(issue); }
            catch (Exception error) { CliErrors.Write(output, error, server: true); }
        }
    }

    private async Task ShowOverviewAsync(CancellationToken token)
    {
        output.WriteLine("18 서버 한눈에 보기");
        var choice = await PromptAsync("1 디스크 | 2 프로젝트 | 3 키 | 4 등록 PC | 5 접수·게시 [Enter 디스크 제외 / 0 돌아가기]", token);
        if (choice is null or "0") return;
        if (choice is not ("" or "1" or "2" or "3" or "4" or "5"))
        {
            output.WriteLine("0~5에서 다시 선택하세요.");
            return;
        }
        var section = choice == "" ? null : ServerOverview.Sections[choice[0] - '1'];
        using var progress = new OverviewProgress(terminalOutput, terminal: !Console.IsOutputRedirected);
        var report = await ServerOverview.ReadAsync(settings, section, token, progress: progress);
        progress.EndLine();
        ServerOverview.WriteText(output, report);
    }

    private async Task ExportEnrollmentProfileAsync(CancellationToken token)
    {
        output.WriteLine("19 등록 프로필 저장");
        var project = await PromptAsync("프로젝트 ID [Enter 돌아가기]", token);
        if (string.IsNullOrWhiteSpace(project)) return;
        var choice = await ChooseAsync("1 일반 | 2 개발자", token, defaultChoice: "1");
        if (choice is null) return;
        var role = choice switch { "1" => "general", "2" => "developer", _ => "" };
        if (role.Length == 0) { output.WriteLine("1 또는 2를 선택하세요."); return; }
        var environment = "prod";
        var channel = "stable";
        if (role == "developer")
        {
            environment = await PromptAsync("환경 prod 또는 dev [Enter prod]", token) ?? "";
            channel = await PromptAsync("채널 stable, beta 또는 dev [Enter stable]", token) ?? "";
            if (environment.Length == 0) environment = "prod";
            if (channel.Length == 0) channel = "stable";
        }
        var path = await PromptAsync("새 company-enrollment.json의 경로 [Enter 돌아가기]", token);
        if (string.IsNullOrWhiteSpace(path)) return;
        var current = await JsonFiles.ReadAsync<DistributionSettings>(configPath);
        await EnrollmentProfileExport.SaveAsync(current, configPath, path, project.Trim(), role, environment, channel, output, token);
    }

    private async Task CheckEnrollmentNameAsync(CancellationToken token)
    {
        output.WriteLine("21 PC 이름 확인");
        var name = await PromptAsync("확인할 PC 이름 [Enter 돌아가기]", token);
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        try { DeviceCredentials.ValidateIdentifier(name); }
        catch (ArgumentException)
        {
            output.WriteLine("PC 이름은 영문자·숫자로 시작하고 영문자, 숫자, 점, 밑줄, 하이픈을 사용할 수 있습니다.");
            return;
        }
        var state = await ClientEnrollment.GetEnrollmentNameStateAsync(settings, name);
        output.WriteLine("PC 이름 · " + HumanText.Safe(name) + " · " + state);
        output.WriteLine("사용 중이거나 폐기된 이름은 다시 쓸 수 없습니다.");
    }

    private async Task EnrollClientAsync(CancellationToken token)
    {
        output.WriteLine("14 신규 PC 등록");
        var selected = await SelectEnrollmentRequestAsync(token);
        if (selected is null) return;
        var request = await EnrollmentInputs.ReadRequestAsync(settings, selected.Path, null, selected.Identity);
        if (request.RequestSha256 != selected.Digest)
            throw new EnrollmentInputException(["화면에 표시한 등록 요청 파일의 내용이 바뀌었습니다. 요청을 다시 선택하세요."]);
        output.WriteLine("등록 ID · " + HumanText.Safe(request.Bundle.ClientId));
        output.WriteLine("PC 이름 · " + HumanText.Safe(request.Bundle.HostName));
        output.WriteLine("PC가 보고한 IP · " + HumanText.Safe(string.Join(", ", request.Bundle.Ipv4Addresses)));
        output.WriteLine("등록 요청이 서버에 도달한 주소 · " + HumanText.Safe(request.ServerObservedAddress ?? "확인 불가"));
        output.WriteLine("관측 주소는 중계 또는 NAT 주소일 수 있습니다. PC의 허용 주소를 별도로 확인하세요.");
        var address = await PromptAsync("확인한 허용 IP/CIDR 입력 [Enter 돌아가기]", token);
        if (string.IsNullOrWhiteSpace(address)) return;
        var grants = await PromptEnrollmentGrantsAsync(token);
        if (grants is null) return;
        var includeLauncher = grants.RemoveAll(grant => grant == "-launcher") == 0;
        if (!includeLauncher)
        {
            grants.RemoveAll(grant => grant == EnrollmentInputs.LauncherTrack);
            if (grants.Count == 0) throw new EnrollmentInputException(["런처를 빼려면 다른 허용 트랙을 입력하세요."]);
        }
        var upload = await ChooseAsync("1 다운로드·실행 | 2 승인된 개발자 PC 업로드 추가", token, defaultChoice: "1");
        if (upload is null) return;
        if (upload is not ("1" or "2")) { output.WriteLine("등록을 취소했습니다."); return; }
        var options = new EnrollmentOptions(configPath, "", "", grants, true, upload == "2", selected.Path, address.Trim(),
            DisplayedRequestSha256: selected.Digest, DisplayedRequestIdentity: selected.Identity,
            ArchiveInboxRequest: selected.InboxIdentity is not null, IncludeLauncherTrack: includeLauncher);
        var fingerprint = await ClientEnrollment.RunSingleAsync(settings, options, output, displayPreview: (state, keyDigest) =>
        {
            output.WriteLine("등록 미리보기");
            output.WriteLine("PC · " + HumanText.Safe(request.Bundle.ClientId));
            output.WriteLine("키 · " + HumanText.Safe(request.Bundle.KeyId));
            output.WriteLine("키 SHA-256");
            output.WriteLine(keyDigest);
            WritePolicyState("등록 후", state);
        }, writeJson: false);
        var effect = upload == "2" ? "입력한 주소와 트랙에 다운로드·실행 및 업로드를 허용합니다."
            : "입력한 주소와 트랙에 다운로드·실행을 허용합니다.";
        if (!await prompt.ConfirmAsync("신규 PC 등록", request.Bundle.ClientId, effect, token)) return;
        await ClientEnrollment.RunSingleAsync(settings, options with { DryRun = false, Confirmation = fingerprint }, output, writeJson: false);
        output.WriteLine("신규 PC 등록 완료");
        await ArchiveEnrollmentRequestAsync(selected);
        await WriteCurrentClientAsync(request.Bundle.ClientId);
    }

    private async Task<T> SharedAsync<T>(Func<IntakeStore, Task<T>> action)
    {
        var store = new IntakeStore(settings);
        using var lease = DistributionMaintenanceLease.Acquire(settings.Root, false);
        return await action(store);
    }

    private async Task AcceptUploadAsync(CancellationToken token)
    {
        output.WriteLine("12 접수 승인·승격");
        output.WriteLine("  1 FTP 완료 폴더 | 2 기존 업로드 ID | 3 incoming 폴더");
        var id = await PromptAsync("FTP 접수 선택 [1, Enter / 0 돌아가기] 또는 선택자", token);
        if (id is null or "0") return;
        if (id is "" or "1" or "2" or "3")
        {
            var (label, prefix) = id switch
            {
                "2" => ("기존 업로드 ID (FTP는 ftp-id <ID>)", ""),
                "3" => ("정확한 incoming 폴더명", "incoming "),
                _ => ("FTP 완료 폴더 경로", "ftp ")
            };
            var value = await PromptAsync(label + " [Enter 돌아가기]", token);
            if (string.IsNullOrWhiteSpace(value)) return;
            id = prefix + value;
        }
        var intent = await PromptAsync("작업 [1 게시·승격, Enter / 2 게시만 / 0 돌아가기]", token);
        if (intent is null or "0") return;
        if (intent is not ("" or "1" or "2")) throw new ArgumentException("1 또는 2를 선택하세요.");
        var noPromote = intent == "2";
        var reason = noPromote ? null : await PromptAsync("승격 사유 [검증 완료, Enter]", token);
        if (!noPromote && reason is null) return;
        if (reason == "") reason = "검증 완료";
        var source = id.StartsWith("ftp ", StringComparison.Ordinal) ? id[4..].Trim() : null;
        var uploadId = id.StartsWith("ftp-id ", StringComparison.Ordinal) ? id[7..].Trim() : null;
        if (source is not null || uploadId is not null)
        {
            await ReleaseAccept.RunFtpAsync(settings, source, uploadId, reason, noPromote, input, output, interactive, token, prompt);
            return;
        }
        var exactIncoming = id.StartsWith("incoming ", StringComparison.Ordinal);
        await ReleaseAccept.RunAsync(settings, exactIncoming ? id[9..].Trim() : id, reason, noPromote,
            input, output, interactive, token, exactIncoming, prompt);
    }

    private async Task<string?> PromptAsync(string label, CancellationToken token)
    {
        output.WriteLine(label + ":");
        return await prompt.ReadAsync(token);
    }

    private async Task<string?> ChooseAsync(string menu, CancellationToken token, string? defaultChoice = null)
    {
        output.WriteLine(menu);
        var answer = await PromptAsync(defaultChoice is null ? "선택 [Enter 또는 0 돌아가기]" :
            $"선택 [{defaultChoice}, Enter / 0 돌아가기]", token);
        return answer switch { "0" => null, "" => defaultChoice, _ => answer };
    }

    private static async Task<ConsoleJobDetail> DetailAsync(IntakeStore store, string id)
    {
        var job = store.Get(id);
        ReleaseSidecar? metadata = null;
        string? digest = null;
        var message = DiagnosticRedactor.RedactNullable(job.Message);
        if (job.Snapshot is not null)
        {
            try
            {
                var processing = Path.Combine(store.Root, "processing");
                var snapshot = SafePath.ResolveInsideChecked(processing, Path.GetRelativePath(processing, job.Snapshot));
                var document = SafePath.ResolveInsideChecked(snapshot, "release.json");
                var bytes = await SidecarPackageValidator.ReadDocumentAsync(document);
                digest = Authority.AuthorityDocuments.Hash(bytes);
                metadata = SidecarPackageValidator.Parse(bytes);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            { message = "비공개 snapshot 요약을 확인할 수 없습니다. " + (message ?? "2번 상세와 서버 저장 상태를 점검하세요."); }
        }
        return new(job.Id, job.State, job.Phase, job.ProcessedBytes, job.TotalBytes, metadata?.ProjectId,
            metadata?.Version, metadata?.Platform, metadata?.PackageSize, digest, message, metadata?.Environment, metadata?.Channel, metadata?.EntryPoint);
    }

    private Task<List<ConsoleJobDetail>> JobRowsAsync() => SharedAsync(async store =>
    {
        var rows = new List<ConsoleJobDetail>();
        foreach (var job in store.List().OrderBy(j => j.State).ThenBy(j => j.Id)) rows.Add(await DetailAsync(store, job.Id));
        return rows;
    });

    private async Task ListAsync() => OperationsConsoleTables.Jobs(output, await JobRowsAsync());

    private static T? Select<T>(string answer, IReadOnlyList<T> rows, Func<T, string> id) where T : class
    {
        if (int.TryParse(answer, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 1 && number <= rows.Count)
            return rows[number - 1];
        return rows.SingleOrDefault(row => id(row) == answer);
    }

    private async Task<T?> SelectAsync<T>(string label, IReadOnlyList<T> rows, Func<T, string> id,
        string invalid, CancellationToken token, bool defaultSingle = false) where T : class
    {
        var single = defaultSingle && rows.Count == 1;
        var answer = await PromptAsync(label + (single ? " [1, Enter / 0 돌아가기]" : " [Enter 또는 0 돌아가기]"), token);
        if (answer is null) return null;
        if (answer == "") return single ? rows[0] : null;
        var selected = Select(answer, rows, id);
        if (selected is null && answer != "0") throw new ArgumentException(invalid);
        return selected;
    }

    private async Task<ConsoleJobDetail?> SelectJobAsync(string action, CancellationToken token)
    {
        var rows = (await JobRowsAsync()).Where(row => action switch
        {
            "3" => row.State is "pending" or "publishing",
            "4" => row.State == "pending",
            "5" => row.State == "failed",
            _ => true
        }).ToArray();
        OperationsConsoleTables.Jobs(output, rows);
        if (rows.Length == 0) return null;
        var selected = await SelectAsync("표시한 번호 또는 작업 ID 전체 선택", rows, row => row.Id,
            "Select a displayed job.", token, defaultSingle: true);
        if (selected is null) return null;
        var current = await SharedAsync(store => DetailAsync(store, selected.Id));
        if (current != selected) { output.WriteLine("목록이 변경됐습니다. 다시 조회하고 대상을 선택하세요. 변경 없음."); return null; }
        OperationsConsoleTables.Detail(output, current);
        return current;
    }

    private async Task MutateJobAsync(string action, CancellationToken token)
    {
        var before = await SelectJobAsync(action, token);
        if (before is null) return;
        if (action == "3" && before.Version is null) { output.WriteLine("승인할 비공개 snapshot의 버전을 확인할 수 없습니다. 저장 상태를 먼저 점검하세요."); return; }
        var id = before.Id;
        var (work, effect) = action switch
        {
            "3" => ("승인", "선택한 버전을 게시합니다. 권장판은 유지합니다."),
            "4" => ("거절", "선택한 작업을 거절 상태로 바꿉니다."),
            _ => ("실패 재시도", "실패 작업을 대기 상태로 되돌립니다.")
        };
        if (!await prompt.ConfirmAsync(work, id, effect, token)) return;
        var result = await SharedAsync(async store =>
        {
            if (await DetailAsync(store, id) != before) throw new InvalidOperationException("Job preview changed; inspect and confirm again.");
            if (action == "3") await new ApprovedPublisher(store, quiet: true).ApproveConfirmedAsync(id, before.SnapshotDigest!, token);
            else if (action == "4") store.Reject(id);
            else store.Retry(id);
            return store.Get(id);
        });
        output.WriteLine("결과: " + OperationsConsoleTables.State(result.State) + " · 작업 " + OperationsConsoleTables.ShortId(id));
        output.WriteLine(action switch
        {
            "3" => "다음 할 일: 개발자가 exact 버전으로 검증한 뒤 6번 승격을 실행하세요.",
            "4" => "다음 할 일: 수정한 자료는 새 업로드 ID로 올리세요.",
            _ => "다음 할 일: 서버의 다음 검사를 확인하세요. 오류가 반복되면 원인을 수정하고 새 업로드 ID로 올리세요."
        });
        if (action == "3") output.WriteLine("게시 승인 완료 · 승격 미실행");
        WriteCurrentState(settings, output, JobTrack(before), id, action switch
        {
            "3" => "정확한 버전을 검증한 뒤 6번에서 승격하세요.",
            "4" => "수정한 자료는 새 업로드 ID로 올리세요.",
            _ => "다음 검사 결과를 확인하세요."
        });
    }

    internal static bool SameRelease(PublishedRelease left, PublishedRelease right) => left.ReleaseId == right.ReleaseId && left.JobId == right.JobId && left.Directory == right.Directory &&
        JsonSerializer.Serialize(left.Metadata, JsonFiles.Options) == JsonSerializer.Serialize(right.Metadata, JsonFiles.Options);

    private async Task PromoteAsync(CancellationToken token)
    {
        var snapshot = await SharedAsync(store => Task.FromResult(new ReleasePromotions(store).Snapshot()));
        var releases = snapshot.Releases.OrderBy(r => r.Metadata.ProjectId).ThenBy(r => r.Metadata.Environment).ThenBy(r => r.Metadata.Channel).ThenBy(r => r.Metadata.Platform).ThenBy(r => r.Metadata.Version, StringComparer.Ordinal).ToArray();
        OperationsConsoleTables.Releases(output, releases, snapshot.Events);
        if (releases.Length == 0) return;
        var selected = await SelectAsync("게시된 번호 또는 ReleaseId 전체 선택", releases, r => r.ReleaseId,
            "Select a displayed published release.", token, defaultSingle: true);
        if (selected is null) return;
        var meta = selected.Metadata;
        var selection = new ReleaseSelection(meta.ProjectId, meta.Environment, meta.Channel, meta.Platform, meta.Version);
        var track = ReleasePromotions.Track(selection);
        var revision = snapshot.Events.LastOrDefault(e => e.Track == track)?.Revision ?? 0;
        var inspection = await SharedAsync(store =>
        {
            var current = new ApprovedPublisher(store).Find(selected.ReleaseId);
            if (current is null || !SameRelease(current, selected)) throw new InvalidOperationException("Publication changed; inspect again.");
            var state = new ReleasePromotions(store).Inspect(selection);
            if (state.Revision != revision) throw new InvalidOperationException("Displayed promotion changed; inspect again.");
            return Task.FromResult(state);
        });
        var manifest = await DistributionBackup.ReadVerifiedManifestAsync(selected.Directory, selected.ReleaseId, meta, settings, token);
        var reason = await PromptAsync("승격 사유 [검증 완료, Enter]", token);
        if (reason is null) return;
        if (reason.Length == 0) reason = "검증 완료";
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2048 || reason.Any(char.IsControl))
            throw new ArgumentException("승격 사유를 다시 입력하세요.");
        output.WriteLine("승격 미리보기");
        output.WriteLine("트랙 · " + HumanText.Safe(track));
        output.WriteLine("권장 변경 · " + HumanText.Safe(inspection.RecommendedRelease ?? "없음"));
        output.WriteLine($"         → {HumanText.Safe(selected.ReleaseId)} (리비전 {inspection.Revision})");
        output.WriteLine("승격 사유 · " + HumanText.Safe(reason));
        if (!await prompt.ConfirmAsync("승격", selected.ReleaseId,
            "이 트랙의 권장판을 선택한 버전으로 바꿉니다.", token)) return;
        await SharedAsync(async store =>
        {
            var current = new ApprovedPublisher(store).Find(selected.ReleaseId);
            if (current is null || !SameRelease(current, selected)) throw new InvalidOperationException("Publication changed; inspect again.");
            var verified = await DistributionBackup.ReadVerifiedManifestAsync(current.Directory, current.ReleaseId, current.Metadata, settings, token);
            if (verified.Digest != manifest.Digest) throw new InvalidDataException("The signed publication manifest changed after confirmation.");
            return new ReleasePromotions(store).Promote(selection, inspection.Revision, reason);
        });
        output.WriteLine("승격 완료: " + HumanText.Safe(selected.ReleaseId));
        WriteCurrentState(settings, output, track, selected.JobId);
    }

    public static Task<IReadOnlyList<ConsoleCleanupChoice>> CleanupChoicesAsync(IntakeStore store)
        => Task.FromResult<IReadOnlyList<ConsoleCleanupChoice>>(RetentionMaintenance.InspectCandidates(store.Settings)
            .Select(c => new ConsoleCleanupChoice(c.Key, c.JobId, c.Temporary, c.Bytes)).ToArray());

    private async Task CleanupAsync(CancellationToken token)
    {
        output.WriteLine("7 저장 공간·정리");
        output.WriteLine("정리 후보의 상태·크기를 조회합니다. 파일 내용의 전체 해시는 선택 후 계획 단계에서 계산합니다.");
        var choices = await SharedAsync(async store =>
        {
            OperationsConsoleTables.StorageAreas(output, StorageMaintenance.DirectoryTotals(store.Root));
            output.WriteLine("공개·승격·pending·active 자료는 정리에서 보호합니다.");
            return await CleanupChoicesAsync(store);
        });
        output.WriteLine("번호 | 크기 | 정리 대상");
        for (var i = 0; i < choices.Count; i++) output.WriteLine($"{i + 1,4} | {HumanText.Size(choices[i].Bytes),9} | {OperationsConsoleTables.Cell(choices[i].Key, 59)}");
        var choice = await SelectAsync("표시한 번호 또는 정리 대상 키 하나 선택", choices, c => c.Key,
            "Select an eligible cleanup candidate.", token, defaultSingle: true);
        if (choice is null) return;
        var plan = await SharedAsync(_ => RetentionMaintenance.PlanAsync(settings,
            choice.JobId is null ? [] : [choice.JobId], choice.Temporary is null ? [] : [choice.Temporary]));
        if (plan.Candidates.Sum(c => c.Bytes) != choice.Bytes)
        { output.WriteLine("정리 대상 크기가 목록 표시 뒤 변경됐습니다. 다시 조회하고 선택하세요. 변경 없음."); return; }
        output.WriteLine("저장 공간 정리 미리보기");
        output.WriteLine("계획 ID · " + plan.PlanId);
        output.WriteLine("정리 크기 · " + HumanText.Size(plan.Candidates.Sum(c => c.Bytes)) + " · 대상 " + plan.Candidates.Count + "개");
        output.WriteLine("보존 · 공개·승격·승인 대기·처리 중 자료");
        if (!await prompt.ConfirmAsync("저장 공간 정리", choice.Key, "계획의 자료를 격리한 뒤 승인된 파일을 삭제합니다.", token)) return;
        var path = SafePath.ResolveInsideChecked(settings.Root, "console-retention-" + plan.PlanId + ".json");
        await SharedAsync(async _ => { await JsonFiles.WriteAsync(path, plan, false, token); return true; });
        // No shared lease survives into ApplyAsync; its existing offline locks and reference/hash checks remain authoritative.
        try { await RetentionMaintenance.ApplyAsync(settings, plan, true); }
        catch (IOException error)
        {
            if (error.Data["RetentionBeforeMutation"] is true)
            {
                output.WriteLine("시작 전 잠금 대기 · 이 시도는 삭제를 시작하지 않았습니다.");
                output.WriteLine("serve/watch 또는 다른 정비 작업을 정상 종료한 뒤 같은 계획을 적용하세요.");
            }
            else
            {
                output.WriteLine("I/O 오류 · 일부 자료가 이미 처리됐을 수 있습니다.");
                output.WriteLine("계획과 journal을 보존하고 같은 계획으로 retention apply를 실행하세요.");
                output.WriteLine("새 계획으로 대체하지 마세요.");
            }
            output.WriteLine("서버 실행 파일·설정 파일·계획 파일의 경로를 확인하세요.");
            output.WriteLine("설정 파일");
            output.WriteLine(configPath);
            output.WriteLine("계획 파일");
            output.WriteLine(path);
            if (OperatingSystem.IsWindows())
            {
                output.WriteLine("$server = Read-Host '서버 실행 파일'");
                output.WriteLine("$config = Read-Host '설정 파일'");
                output.WriteLine("$plan = Read-Host '계획 파일'");
                output.WriteLine("& $server retention apply --config $config --plan $plan --confirm");
            }
            else
            {
                output.WriteLine("read -r -p '서버 실행 파일: ' server");
                output.WriteLine("read -r -p '설정 파일: ' config");
                output.WriteLine("read -r -p '계획 파일: ' plan");
                output.WriteLine("\"$server\" retention apply --config \"$config\" --plan \"$plan\" --confirm");
            }
            return;
        }
        output.WriteLine("정리 적용 완료. 선택한 계획의 자료만 처리했습니다.");
        try { File.Delete(path); output.WriteLine("이번 계획 파일 정리 완료."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { output.WriteLine("자료 정리는 완료됐지만 계획 파일이 남았습니다. 재적용하지 말고 계획 파일만 확인하세요: " + HumanText.Safe(path)); }
        WriteCurrentStorage(settings, output);
    }

    private async Task ReleaseCleanupAsync(CancellationToken token)
    {
        output.WriteLine("9 버전 정리");
        var answer = await ChooseAsync("1 트랙 상한 정리 | 2 특정 버전 보관 | 3 보관 기한 지난 버전 삭제", token, defaultChoice: "1");
        if (answer is null) return;
        var action = answer switch { "1" => "prune", "2" => "delete", "3" => "purge", _ => null };
        if (action is null) { output.WriteLine("1~3에서 선택하세요."); return; }
        var policySettings = RetentionPolicy.ReadSettings(configPath, settings.Root);
        ReleaseSelection? selection = null;
        if (action == "delete")
        {
            var releases = await SharedAsync(store => Task.FromResult(store.Catalog.Snapshot().Releases
                .OrderBy(release => release.ReleaseId, StringComparer.Ordinal).ToArray()));
            for (var i = 0; i < releases.Length; i++)
                output.WriteLine($"{i + 1,4} | {OperationsConsoleTables.Cell(releases[i].ReleaseId, 68)}");
            if (releases.Length == 0) return;
            var selected = await SelectAsync("번호 또는 정확한 버전 ID", releases, release => release.ReleaseId,
                "Select an exact published release.", token, defaultSingle: true);
            if (selected is null) return;
            var metadata = selected.Metadata;
            selection = new(metadata.ProjectId, metadata.Environment, metadata.Channel, metadata.Platform, metadata.Version);
        }

        var plan = await ReleaseRetention.PlanAsync(policySettings, action, selection);
        foreach (var track in plan.Tracks)
            output.WriteLine($"{track.Track} 공개 {track.Published}개, 계획 {track.Planned}개, 적용 후 초과 {track.RemainingOverLimit}개");
        foreach (var row in plan.Protected)
            output.WriteLine($"보호됨 {row.ReleaseId} ({string.Join(", ", row.Reasons)})");
        foreach (var row in plan.Candidates) output.WriteLine("대상 " + row.ReleaseId);
        if (plan.Candidates.Count == 0) { output.WriteLine("적용할 버전이 없습니다."); return; }
        output.WriteLine("버전 정리 미리보기");
        output.WriteLine("계획 ID · " + plan.PlanId);
        output.WriteLine($"보호 대상 {plan.Protected.Count}개 · {(action == "purge" ? "영구 삭제" : "보관 이동")} {plan.Candidates.Count}개");
        output.WriteLine(ReleaseRetention.StopService);
        if (plan.CatalogSchema == 1)
            output.WriteLine("첫 보관은 되돌릴 수 없는 저장소 형식 변경입니다. 이전 서버 버전으로 rollback 할 수 없습니다. 확인 직전에 오프라인 백업을 만들고 검증하세요.");
        if (!await prompt.ConfirmAsync("버전 정리", $"계획 {plan.PlanId} · {plan.Candidates.Count}개",
            action == "purge" ? "보관 기한이 지난 버전을 삭제합니다." : "계획에 나온 버전을 보관으로 이동합니다.",
            token)) return;
        await ReleaseRetention.ApplyAsync(policySettings, action, plan, true,
            refreshSettings: () => RetentionPolicy.ReadSettings(configPath, policySettings.Root));
        output.WriteLine("버전 정리 적용 완료.");
        WriteCurrentStorage(settings, output);
    }

    private async Task ReleasePolicyAsync(CancellationToken token)
    {
        output.WriteLine("11 버전 보관 정책");
        static string Limit(int? value) => value switch { null => "상속", 0 => "무제한(0)", _ => value.Value.ToString() };
        static string Days(int? value) => value is { } days ? days + "일" : "상속";
        void Show(RetentionPolicyView view, string? selectedProject = null, bool includeInventory = true)
        {
            if (selectedProject is null)
                output.WriteLine($"전체 기본 | 트랙 상한 {Limit(view.Defaults.MaxReleasesPerTrack)} | 보관 {Days(view.Defaults.ArchiveDays)}");
            var projects = view.Projects.Where(project => includeInventory || project.ProjectId == selectedProject).ToArray();
            if (selectedProject is not null && projects.Length == 0)
                output.WriteLine($"{HumanText.Safe(selectedProject)} | 상속 {Limit(view.Defaults.MaxReleasesPerTrack)} / {Days(view.Defaults.ArchiveDays)}");
            foreach (var project in projects)
            {
                output.WriteLine($"{HumanText.Safe(project.ProjectId)} | 지정 {Limit(project.Override?.MaxReleasesPerTrack)} / {Days(project.Override?.ArchiveDays)}");
                output.WriteLine($"  적용 | 트랙 상한 {Limit(project.Effective.MaxReleasesPerTrack)} | 보관 {Days(project.Effective.ArchiveDays)}");
                if (!project.Known) output.WriteLine("  경고: 게시 또는 보관 목록에서 프로젝트를 확인할 수 없습니다.");
                if (includeInventory)
                    foreach (var track in project.Tracks) output.WriteLine($"  {HumanText.Safe(track.Track)} | 현재 {track.Published}개");
            }
        }

        try
        {
            Show(RetentionPolicy.Show(configPath, settings.Root));
            var action = await ChooseAsync("1 전체 기본값 변경 | 2 프로젝트 설정 변경 | 3 프로젝트 설정 해제", token);
            if (action is null) return;
            if (action is not ("1" or "2" or "3")) throw new ArgumentException("0~3에서 선택하세요.");
            var project = action == "1" ? null : await PromptAsync("프로젝트 ID [Enter 돌아가기]", token);
            if (action != "1" && string.IsNullOrWhiteSpace(project)) return;
            int? limit = null, days = null;
            if (action != "3")
            {
                var limitText = await PromptAsync("트랙 상한 [유지, Enter / 0 무제한]", token);
                if (limitText is null) return;
                var daysText = await PromptAsync("보관 기간 일수 [유지, Enter]", token);
                if (daysText is null) return;
                if (limitText.Length != 0) limit = RetentionPolicy.Number(limitText, "트랙 상한");
                if (daysText.Length != 0) days = RetentionPolicy.Number(daysText, "보관 기간");
            }
            var change = new RetentionPolicyChange(project, limit, days, action == "3");
            var preview = await RetentionPolicy.PreviewAsync(configPath, change, settings.Root);
            output.WriteLine("버전 보관 정책 미리보기");
            output.WriteLine($"보관 후보 {preview.CurrentArchiveCandidates} → {preview.ArchiveCandidates}개 | 삭제 후보 {preview.CurrentPurgeCandidates} → {preview.PurgeCandidates}개");
            output.WriteLine("변경 전");
            Show(preview.Current, project, includeInventory: false);
            output.WriteLine("변경 후");
            Show(preview.Proposed, project, includeInventory: false);
            if (!await prompt.ConfirmAsync("버전 보관 정책 변경", project ?? "전체 기본값",
                "미리 본 보관 정책을 저장합니다.", token)) return;
            await RetentionPolicy.SaveAsync(configPath, change, preview.Confirmation, settings.Root);
            output.WriteLine("버전 보관 정책 저장 완료. 버전 정리는 메뉴 9에서 진행하세요.");
            WriteLatest(output, () => Show(RetentionPolicy.Show(configPath, settings.Root), project, includeInventory: false));
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException)
        {
            output.WriteLine("버전 보관 정책: " + error.Message);
        }
    }

    private static string CredentialStatus(bool revoked, bool expired) =>
        revoked ? "폐기됨" : expired ? "만료" : "사용 중";

    private void WriteHiddenRegistrations(int revoked, int expired, int noCredential = 0)
    {
        output.WriteLine($"폐기 {revoked}개 숨김" + (expired == 0 ? "" : $" · 만료 {expired}개 숨김") +
            (noCredential == 0 ? "" : $" · 자격 없음 {noCredential}개 숨김"));
    }

    private async Task CredentialsAsync(CancellationToken token)
    {
        var rows = await SharedAsync(store =>
        {
            var (keys, tokens, revoked) = CredentialAuthority.ClientInventory(store.Authority.ReadSnapshot());
            var now = DateTimeOffset.UtcNow;
            return Task.FromResult(tokens.Select(c => Row("토큰", c.Id, c.Client, c.ExpiresAtUtc, c.Revoked, c.Expired))
                .Concat(keys.OrderBy(c => c.KeyId, StringComparer.Ordinal)
                    .Select(c => Row("PC 키", c.KeyId, c.ClientId, c.ExpiresAtUtc, c.Revoked, c.Expired))).ToArray());

            (string Text, string Status) Row(string type, string id, string client, string? expires, bool retired, bool latched)
            {
                var status = CredentialStatus(retired || revoked.Contains(client), CredentialLifecycle.IsExpired(expires, latched, now));
                return ($"{type} | {HumanText.Safe(id)} | {HumanText.Safe(client)} | {HumanText.Safe(expires ?? "미지정")} | {status}", status);
            }
        });
        WriteRows(rows.Where(row => row.Status == "사용 중"));
        var revoked = rows.Count(row => row.Status == "폐기됨");
        var expired = rows.Count(row => row.Status == "만료");
        if (revoked + expired == 0) return;
        WriteHiddenRegistrations(revoked, expired);
        if (await PromptAsync("a 모두 보기 [Enter 또는 0 돌아가기]", token) is "a" or "A")
            WriteRows(rows);

        void WriteRows(IEnumerable<(string Text, string Status)> visible)
        {
            output.WriteLine("유형 | 관리 ID | 클라이언트 | 만료 시각 | 상태");
            foreach (var row in visible) output.WriteLine(row.Text);
        }
    }
}
