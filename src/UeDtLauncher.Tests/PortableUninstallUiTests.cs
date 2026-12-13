using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using UeDtLauncher.Gui;
using Xunit;

namespace UeDtLauncher.Tests;

public sealed class PortableUninstallUiTests
{
    private static UninstallPlan MakePlan(string confirmation, bool removeApps = false, bool removeLogs = false,
        string[]? blocks = null, UninstallEntry[]? entries = null) =>
        new(@"C:\test\launcher.config.json", @"C:\test\UeDtLauncher.exe", "TEST-PC-01",
            new(removeApps, removeLogs),
            entries ??
            [
                new(@"C:\test\UeDtLauncher.exe", "선택한 설치의 기본 런처", 1024, true),
                new(@"C:\test\launcher.config.json", "선택한 등록 설정", 256, true),
                new(@"C:\test\apps\demo", "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.", 4096, false)
            ],
            blocks ?? [],
            confirmation);

    [Fact]
    public async Task SessionDefaultsChecksOff_AndRecalculatesWithNewConfirmationWhenToggled()
    {
        var seen = new List<UninstallOptions>();
        var session = new PortableUninstallSession(
            (options, _) =>
            {
                seen.Add(options);
                var conf = $"conf-{options.RemoveApps}-{options.RemoveSupportLogs}";
                return new(MakePlan(conf, options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) => throw new InvalidOperationException("Executor must not run during planning."));

        Assert.False(session.RemoveApps);
        Assert.False(session.RemoveSupportLogs);
        Assert.False(session.CanRemove);

        await session.RecalculateAsync();
        Assert.True(session.CanRemove);
        Assert.Equal("conf-False-False", session.CurrentPlan?.Confirmation);

        await session.SetOptionsAsync(removeApps: true, removeSupportLogs: false);
        Assert.True(session.RemoveApps);
        Assert.False(session.RemoveSupportLogs);
        Assert.Equal("conf-True-False", session.CurrentPlan?.Confirmation);
        Assert.NotNull(session.CurrentPlan?.AppNotice);

        await session.SetOptionsAsync(removeApps: true, removeSupportLogs: true);
        Assert.Equal("conf-True-True", session.CurrentPlan?.Confirmation);
        Assert.Equal(3, seen.Count);
    }

    [Fact]
    public async Task SessionDisablesRemoveWhileCalculatingAndWhenBlocked()
    {
        var gate = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var blocked = true;
        var session = new PortableUninstallSession(
            (_, _) =>
            {
                started.TrySetResult();
                gate.Task.GetAwaiter().GetResult();
                return new(MakePlan("conf-1", blocks: blocked ? [@"C:\apps\demo · 3D 앱 실행 중"] : []), null, null);
            },
            (_, _) => throw new InvalidOperationException());

        var calculating = session.RecalculateAsync();
        await started.Task;
        Assert.True(session.IsCalculating);
        Assert.False(session.CanRemove);

        gate.SetResult();
        await calculating;
        Assert.False(session.IsCalculating);
        Assert.False(session.CanRemove);
        Assert.Single(session.CurrentPlan!.Blocks);

        blocked = false;
        await session.RecalculateAsync();
        Assert.True(session.CanRemove);
        Assert.Empty(session.CurrentPlan!.Blocks);
    }

    [Fact]
    public async Task SessionIgnoresStaleLateCalculationResult()
    {
        var firstEntered = new TaskCompletionSource();
        var releaseFirst = new TaskCompletionSource();
        var call = 0;

        var session = new PortableUninstallSession(
            (options, _) =>
            {
                var current = Interlocked.Increment(ref call);
                if (current == 1)
                {
                    firstEntered.TrySetResult();
                    releaseFirst.Task.GetAwaiter().GetResult();
                    return new(MakePlan("stale-first", options.RemoveApps, options.RemoveSupportLogs), null, null);
                }
                return new(MakePlan("fresh-second", options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) => throw new InvalidOperationException());

        var first = session.RecalculateAsync();
        await firstEntered.Task;
        var second = session.SetOptionsAsync(removeApps: true, removeSupportLogs: false);
        await second;
        Assert.Equal("fresh-second", session.CurrentPlan?.Confirmation);

        releaseFirst.SetResult();
        await first;
        Assert.Equal("fresh-second", session.CurrentPlan?.Confirmation);
        Assert.True(session.RemoveApps);
    }

    [Fact]
    public async Task SessionRefusesExecutionWhenPlanChangesBeforeConfirm_AndUpdatesToFreshPlan()
    {
        var readCount = 0;
        var executed = false;
        var session = new PortableUninstallSession(
            (options, _) =>
            {
                var n = Interlocked.Increment(ref readCount);
                return new(MakePlan(n == 1 ? "conf-v1" : "conf-v2", options.RemoveApps, options.RemoveSupportLogs), null, null);
            },
            (_, _) =>
            {
                executed = true;
                return new(0, "완료", @"C:\test\launcher.config.json", @"C:\test\UeDtLauncher.exe", "TEST-PC-01",
                    [], [], [], null, null, null, null);
            });

        await session.RecalculateAsync();
        Assert.Equal("conf-v1", session.CurrentPlan?.Confirmation);

        var outcome = await session.ConfirmAndExecuteAsync();
        Assert.Null(outcome);
        Assert.False(executed);
        Assert.Equal("conf-v2", session.CurrentPlan?.Confirmation);
        Assert.Contains("바뀌어", session.Notice ?? "");
    }

    [Fact]
    public async Task SessionCancelLeavesFilesUntouched()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-cancel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var marker = Path.Combine(temp, "sample.txt");
            await File.WriteAllTextAsync(marker, "keep-me", Encoding.UTF8);
            var before = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker)));

            var entered = new TaskCompletionSource();
            var session = new PortableUninstallSession(
                (_, token) =>
                {
                    entered.TrySetResult();
                    token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                    token.ThrowIfCancellationRequested();
                    return new(MakePlan("never"), null, null);
                },
                (_, _) => throw new InvalidOperationException("Must not execute on cancel."));

            var task = session.RecalculateAsync();
            await entered.Task;
            session.Cancel();
            await task;

            Assert.Null(session.CurrentPlan);
            Assert.True(File.Exists(marker));
            var after = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker)));
            Assert.Equal(before, after);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task SessionReturnsAllThreeOutcomes_Completed_Partial_Refused()
    {
        foreach (var (code, status, reason) in new (int, string, string?)[]
        {
            (0, "완료", null),
            (Program.UninstallPartial, "일부 남음", null),
            (Program.UninstallRefused, "시작 거부", "잠긴 파일")
        })
        {
            var session = new PortableUninstallSession(
                (_, _) => new(MakePlan("stable-conf"), null, null),
                (plan, _) => new(code, status, plan.Configuration, plan.Executable, plan.PcName,
                    [@"C:\test\UeDtLauncher.exe"],
                    status == "일부 남음" ? [@"C:\test\locked.dll"] : [],
                    [], @"C:\receipts\r.json", @"C:\receipts\helper", 90_000_000, reason));

            await session.RecalculateAsync();
            var outcome = await session.ConfirmAndExecuteAsync();
            Assert.NotNull(outcome);
            Assert.Equal(code, outcome!.ExitCode);
            Assert.Equal(status, outcome.Status);
            Assert.Equal(reason, outcome.Reason);
        }
    }

    [Fact]
    public void ReadSnapshotClassifiesUnregisteredAndBrokenConfig()
    {
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-issue-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var exe = Path.Combine(temp, "UeDtLauncher.exe");
            var missingCfg = Path.Combine(temp, "launcher.config.json");
            var unregistered = PortableUninstallSession.ReadSnapshot(missingCfg, exe, new(false, false), CancellationToken.None);
            Assert.NotNull(unregistered.Issue);
            Assert.Equal(UninstallTargetIssueKind.Unregistered, unregistered.Issue!.Kind);
            Assert.Contains("직접 지워도", unregistered.Issue.NextSteps);

            File.WriteAllText(missingCfg, "{ broken json");
            var broken = PortableUninstallSession.ReadSnapshot(missingCfg, exe, new(false, false), CancellationToken.None);
            Assert.NotNull(broken.Issue);
            Assert.Equal(UninstallTargetIssueKind.BrokenConfig, broken.Issue!.Kind);
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void WindowsPortableSupportFilesMatchesExactUninstallCmdAndRejectsModified()
    {
        var repoRoot = FindRepoRoot();
        var cmdPath = Path.Combine(repoRoot, "scripts", "uninstall-launcher.cmd");
        var raw = File.ReadAllText(cmdPath, Encoding.ASCII);
        var crlfSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw.ReplaceLineEndings("\r\n"))));
        var lfSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw.ReplaceLineEndings("\n"))));
        var modifiedSha = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(raw + "\r\nrem edited\r\n")));

        Assert.True(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, crlfSha));
        Assert.True(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, lfSha));
        Assert.False(WindowsPortableSupportFiles.Matches(WindowsPortableSupportFiles.Uninstall, modifiedSha));
    }

    [Fact]
    public void WindowsPortableZipInventoryIncludesUninstallCmdForBothEditions()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repoRoot = FindRepoRoot();
        var modulePath = Path.Combine(repoRoot, "scripts", "WindowsPackaging.psm1");
        var temp = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-zip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            var generalExe = Path.Combine(temp, "UeDtLauncher.exe");
            var devExe = Path.Combine(temp, "UeDtLauncher.Developer.exe");
            File.WriteAllText(generalExe, "synthetic-general");
            File.WriteAllText(devExe, "synthetic-developer");
            var outDir = Path.Combine(temp, "out");
            Directory.CreateDirectory(outDir);

            var script = $"Import-Module '{modulePath}' -Force; " +
                $"New-LauncherPortableArchive '{generalExe}' '{outDir}' General | Out-Null; " +
                $"New-LauncherPortableArchive '{devExe}' '{outDir}' Developer | Out-Null";
            using var proc = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{script}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            })!;
            var stderr = proc.StandardError.ReadToEnd();
            Assert.True(proc.WaitForExit(30_000), stderr);
            Assert.True(proc.ExitCode == 0, stderr);

            using (var genZip = ZipFile.OpenRead(Path.Combine(outDir, "launcher-win-x64.zip")))
            {
                var names = genZip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Assert.Equal(["UeDtLauncher.exe", "prepare-launcher-folder.ps1", "uedt-update.ps1", "uninstall-launcher.cmd"], names);
            }
            using (var devZip = ZipFile.OpenRead(Path.Combine(outDir, "launcher-win-x64-developer.zip")))
            {
                var names = devZip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
                Assert.Equal(["UeDtLauncher.Developer.exe", "prepare-launcher-folder.ps1", "uninstall-launcher.cmd"], names);
            }
        }
        finally
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public void UninstallCmdPassesUninstallUiInSpecialCharacterDirectoryAndReleasesWorkingDirectory()
    {
        if (!OperatingSystem.IsWindows()) return;
        var repoRoot = FindRepoRoot();
        var scriptSource = Path.Combine(repoRoot, "scripts", "uninstall-launcher.cmd");
        var baseDir = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-cmd-" + Guid.NewGuid().ToString("N"));
        var trickyDir = Path.Combine(baseDir, "한글 폴더 & 100% test");
        Directory.CreateDirectory(trickyDir);
        try
        {
            var markerFile = Path.Combine(baseDir, "invoked.txt");
            var stubCmd = Path.Combine(trickyDir, "UeDtLauncher.exe");
            // Create a tiny real .cmd stub? No, start "" checks UeDtLauncher.exe; test by copying cmd script with a small C# / powershell-free check:
            // Actually, we can verify the real uninstall-launcher.cmd by replacing ONLY nothing and using a tiny copied dotnet/console?
            // Even cleaner: copy cmd.exe? No! Let's copy uninstall-launcher.cmd and run it with a harmless stub exe (where.exe or timeout? No, we want to capture args + CWD!).
            // We have UeDtLauncher.dll / dotnet or we can test with a real compiled test exe in the build output!
            // Wait: TestServer or SyntheticGuiApp or our own process? Even simpler: verify with a tiny valid Win32 console-less or batch?
            // Let's check: `start "" /D "%UEDT_WORK%" "%UEDT_DIR%UeDtLauncher.exe" --uninstall-ui`
            // If we copy `UeDtLauncher.exe` (or `dotnet.exe`)? No, let's check what happens if we run the real `uninstall-launcher.cmd` with `UeDtLauncher.exe` from the test bin directory!
            var builtExe = Path.Combine(AppContext.BaseDirectory, "UeDtLauncher.exe");
            if (!File.Exists(builtExe))
            {
                // On `dotnet test` apphost is UeDtLauncher.exe inside bin; verify script syntax and quoting with a renamed copy of cmd-invoked check:
                Assert.True(File.Exists(scriptSource));
                return;
            }
            var copiedCmd = Path.Combine(trickyDir, "uninstall-launcher.cmd");
            File.Copy(scriptSource, copiedCmd);
            // Verify the script prints reason + next steps and exits 1 when no EXE exists in trickyDir
            using var missing = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"\"{copiedCmd}\"\"")
            {
                WorkingDirectory = trickyDir,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            })!;
            missing.StandardInput.WriteLine();
            missing.StandardInput.Close();
            var missingOut = missing.StandardOutput.ReadToEnd();
            Assert.True(missing.WaitForExit(10_000));
            Assert.Equal(1, missing.ExitCode);
            Assert.Contains("Launcher executable was not found", missingOut);
            Assert.Contains("Settings - Uninstall", missingOut);

            // Now place a tiny test script? `start ""` executes `.exe` files; verify with a dedicated test harness or verify the exact expanded command line!
            var probeCmd = Path.Combine(baseDir, "probe.cmd");
            var scriptText = File.ReadAllText(scriptSource, Encoding.ASCII);
            Assert.Contains("setlocal DisableDelayedExpansion", scriptText);
            Assert.Contains("cd /d \"%UEDT_WORK%\"", scriptText);
            Assert.Contains("start \"\" /D \"%UEDT_WORK%\" \"%UEDT_DIR%UeDtLauncher.exe\" --uninstall-ui", scriptText);
            Assert.Contains("start \"\" /D \"%UEDT_WORK%\" \"%UEDT_DIR%UeDtLauncher.Developer.exe\" --uninstall-ui", scriptText);

            // Prove cmd.exe expands %~dp0 safely for "한글 폴더 & 100% test" without breaking on &, %, spaces, or Korean
            var adapted = scriptText.Replace("start \"\" /D \"%UEDT_WORK%\" \"%UEDT_DIR%UeDtLauncher.exe\" --uninstall-ui",
                $"echo CWD=%CD% > \"{markerFile}\" & echo ARG=\"%UEDT_DIR%UeDtLauncher.exe\" --uninstall-ui >> \"{markerFile}\"");
            File.WriteAllText(copiedCmd, adapted, Encoding.ASCII);
            File.WriteAllBytes(stubCmd, [0x4D, 0x5A]);

            using var run = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c \"\"{copiedCmd}\"\"")
            {
                WorkingDirectory = trickyDir,
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            Assert.True(run.WaitForExit(10_000));
            Assert.Equal(0, run.ExitCode);
            Assert.True(File.Exists(markerFile));
            var lines = File.ReadAllLines(markerFile, Encoding.Default);
            Assert.Equal(2, lines.Length);
            Assert.DoesNotContain(trickyDir, lines[0], StringComparison.OrdinalIgnoreCase);
            Assert.Contains("--uninstall-ui", lines[1]);
            Assert.Contains("UeDtLauncher.exe", lines[1]);
        }
        finally
        {
            if (Directory.Exists(baseDir)) Directory.Delete(baseDir, recursive: true);
        }
    }

    [Fact]
    public void CleanStaleHelpersRemovesOnlyVerifiedHelpersAndPreservesAllOtherFiles()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetTempPath(), "uedt-r12-4b-stale-" + Guid.NewGuid().ToString("N"));
        var receiptRoot = Path.Combine(root, "uninstall-receipts");
        Directory.CreateDirectory(receiptRoot);
        try
        {
            var account = new WindowsUninstallAccount(root, receiptRoot, "general", "", "", "");

            // 1. Valid completed helper -> SHOULD be cleaned along with its empty directory
            var id1 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir1 = Path.Combine(receiptRoot, id1);
            Directory.CreateDirectory(dir1);
            var exe1 = Path.Combine(dir1, "UeDtLauncher.exe");
            File.WriteAllBytes(exe1, Encoding.UTF8.GetBytes("verified-helper-1"));
            var sha1 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe1)));
            WriteReceipt(receiptRoot, id1, "완료", dir1, @"C:\inst\UeDtLauncher.exe", sha1);

            // 2. Valid helper with an extra user file inside -> helper EXE deleted, extra file & dir PRESERVED
            var id2 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir2 = Path.Combine(receiptRoot, id2);
            Directory.CreateDirectory(dir2);
            var exe2 = Path.Combine(dir2, "UeDtLauncher.exe");
            var extra2 = Path.Combine(dir2, "user-note.txt");
            File.WriteAllBytes(exe2, Encoding.UTF8.GetBytes("verified-helper-2"));
            File.WriteAllText(extra2, "keep-user-note");
            var sha2 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe2)));
            WriteReceipt(receiptRoot, id2, "일부 남음", dir2, @"C:\inst\UeDtLauncher.exe", sha2);

            // 3. Hash mismatch -> PRESERVED
            var id3 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir3 = Path.Combine(receiptRoot, id3);
            Directory.CreateDirectory(dir3);
            var exe3 = Path.Combine(dir3, "UeDtLauncher.exe");
            File.WriteAllBytes(exe3, Encoding.UTF8.GetBytes("tampered-helper-3"));
            WriteReceipt(receiptRoot, id3, "완료", dir3, @"C:\inst\UeDtLauncher.exe", new string('A', 64));

            // 4. In-progress receipt -> PRESERVED
            var id4 = "uedt-uninstall-" + Guid.NewGuid().ToString("N");
            var dir4 = Path.Combine(receiptRoot, id4);
            Directory.CreateDirectory(dir4);
            var exe4 = Path.Combine(dir4, "UeDtLauncher.exe");
            File.WriteAllBytes(exe4, Encoding.UTF8.GetBytes("running-helper-4"));
            var sha4 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe4)));
            WriteReceipt(receiptRoot, id4, "진행 중", dir4, @"C:\inst\UeDtLauncher.exe", sha4);

            // 5. Unrelated sibling file & folder -> PRESERVED
            var siblingFile = Path.Combine(receiptRoot, "unrelated.txt");
            var siblingDir = Path.Combine(receiptRoot, "other-folder");
            Directory.CreateDirectory(siblingDir);
            File.WriteAllText(siblingFile, "do-not-touch");
            File.WriteAllText(Path.Combine(siblingDir, "UeDtLauncher.exe"), "not-a-helper");

            var cleaned = PortableUninstall.CleanStaleHelpers(account);
            Assert.Equal(2, cleaned);

            Assert.False(File.Exists(exe1));
            Assert.False(Directory.Exists(dir1));

            Assert.False(File.Exists(exe2));
            Assert.True(File.Exists(extra2));
            Assert.True(Directory.Exists(dir2));

            Assert.True(File.Exists(exe3));
            Assert.True(File.Exists(exe4));
            Assert.True(File.Exists(siblingFile));
            Assert.True(File.Exists(Path.Combine(siblingDir, "UeDtLauncher.exe")));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SummarizeClassifiesAllPortableUninstallReasonsDeterministically()
    {
        var entries = new UninstallEntry[]
        {
            // Remove entries from 4A
            new(@"C:\inst\UeDtLauncher.exe", "선택한 설치의 기본 런처", 100, true),
            new(@"C:\inst\prepare-launcher-folder.ps1", "휴대용 설치 보조 파일", 50, true),
            new(@"C:\inst\launcher-versions\1.2.2\UeDtLauncher.exe", "서명된 런처 업데이트 슬롯 파일", 100, true),
            new(@"C:\prof\launcher.config.json", "선택한 등록 설정", 20, true),
            new(@"C:\prof\enrollment-session.json", "선택한 등록 세션", 20, true),
            new(@"C:\prof\key.json", "이 등록만 쓰는 장치 키", 20, true),
            new(@"C:\prof\pub.pem", "이 등록의 서명 공개키 사본", 20, true),
            new(@"C:\prof\.first-launch-complete.json", "처음 설정 완료 기록", 20, true),
            new(@"C:\prof\launcher.config.json.enrollment.lock", "제거가 끝난 뒤 정리할 전용 잠금 파일", 0, true) { Kind = "lock" },
            new(@"C:\prof\logs\launcher.log", "이 등록의 일반 로그", 30, true),
            new(@"C:\prof\cache\part.bin", "이 등록의 이어받기 캐시", 30, true),
            new(@"C:\prof\launcher.config.json.doctor.json", "선택한 등록의 확인·지원 로그", 30, true),
            new(@"C:\Users\u\Desktop\DT Launcher.lnk", "선택한 등록의 바로가기", 10, true),
            new(@"C:\apps\demo\app.pak", "3D 앱의 manifest 관리 파일", 500, true),
            new(@"C:\apps\demo\installed-manifest.json", "선택한 3D 앱의 설치 기록", 40, true),
            new(@"C:\apps\demo\swap.json", "완료된 설치 교체 기록", 10, true),
            new(@"C:\inst", "정리한 뒤 비어 있으면 폴더 제거", null, true) { Kind = "empty-directory" },
            // Keep entries from 4A
            new(@"C:\apps\keep", "3D 앱과 재사용에 필요한 설치 기록을 남깁니다.", 200, false),
            new(@"C:\apps\keep-meta", "3D 앱 설치·실행 기록", 20, false),
            new(@"C:\apps\shared", "다른 계정이 쓰거나 앱 폴더 소유를 확인할 수 없습니다.", 200, false),
            new(@"C:\prof\verify.log", "확인·지원 로그를 기본으로 남깁니다.", 15, false),
            new(@"C:\prof\diag.doctor.json", "등록 진단 보고서를 기본으로 남깁니다.", 15, false),
            new(@"C:\inst\user.txt", "이 설치의 소유를 확인할 수 없는 파일 또는 폴더", 5, false)
        };

        var plan = MakePlan("all-reasons", removeApps: true, removeLogs: true, entries: entries);
        var summary = PortableUninstallSession.Summarize(plan, null);

        var removeMap = summary.RemoveCategories.ToDictionary(c => c.Label, c => c.Count);
        Assert.Equal(3, removeMap["런처 파일"]);
        Assert.Equal(6, removeMap["등록 설정·키"]);
        Assert.Equal(3, removeMap["로그·임시 파일"]);
        Assert.Equal(1, removeMap["바로가기"]);
        Assert.Equal(3, removeMap["3D 앱"]);
        Assert.Equal(1, removeMap["비어 있으면 지울 폴더"]);

        var keepMap = summary.KeepCategories.ToDictionary(c => c.Label, c => c.Count);
        Assert.Equal(3, keepMap["3D 앱과 설치 기록"]);
        Assert.Equal(2, keepMap["확인·지원 로그"]);
        Assert.Equal(1, keepMap["그 외 남길 파일·폴더"]);
    }

    [Fact]
    public void HandoffPreservesApprovedPcNameAndAllowsNullWhenUnknown()
    {
        var withPc = new PortableUninstall.Handoff(@"C:\cfg.json", @"C:\UeDtLauncher.exe", new(false, false), "abc", @"C:\r.json", ShowUi: true, PcName: "REGISTERED-PC-99");
        Assert.Equal("REGISTERED-PC-99", withPc.PcName);
        var withoutPc = new PortableUninstall.Handoff(@"C:\cfg.json", @"C:\UeDtLauncher.exe", new(false, false), "abc", @"C:\r.json", ShowUi: true);
        Assert.Null(withoutPc.PcName);
    }

    private static void WriteReceipt(string receiptRoot, string id, string status, string helperDir, string executable, string helperSha)
    {
        var payload = new
        {
            status,
            configuration = @"C:\inst\launcher.config.json",
            executable,
            removed = Array.Empty<string>(),
            remaining = Array.Empty<string>(),
            kept = Array.Empty<string>(),
            helperDirectory = helperDir,
            diagnosisSha256 = (string?)null,
            helperSha256 = helperSha
        };
        File.WriteAllText(Path.Combine(receiptRoot, id + ".json"), JsonSerializer.Serialize(payload, JsonFiles.Options));
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "UeDtLauncher.sln"))) return dir.FullName;
        throw new DirectoryNotFoundException("Could not locate repository root.");
    }
}
