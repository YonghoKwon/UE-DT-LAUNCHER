using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using System.Runtime.Versioning;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool _usedWindowsFirstLaunch;
    private bool _windowsFirstLaunchOpen;

    private sealed record EnrollmentProfileChoice(string FullPath)
    {
        public override string ToString() => Path.GetFileName(FullPath);
    }

    private bool CanRunWindowsFirstLaunch
    {
        get
        {
            if (!OperatingSystem.IsWindows() || IsDeveloper || _config.IsManagedDeployment ||
                !WindowsFirstLaunch.IsBase(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath)) return false;
            if (_configurationError is null)
                return EnrollmentWizard.IsWindowsUserConfiguration(ConfigPath, LauncherUpdateStartup.BaseDirectory) &&
                    WindowsFirstLaunch.IsPending(ConfigPath);
            if (_startupOptions.ConfigSource != LauncherConfigSource.Missing || _configurationError is not FileNotFoundException)
                return false;
            try
            {
                var registration = EnrollmentWizard.WindowsUserConfiguration(LauncherUpdateStartup.BaseDirectory);
                return EnrollmentWizard.IsMissingFile(registration);
            }
            catch (UnauthorizedAccessException) { return false; }
        }
    }

    private async Task OpenWindowsFirstLaunchAsync()
    {
        if (!OperatingSystem.IsWindows() || _windowsFirstLaunchOpen || !CanRunWindowsFirstLaunch) return;
        _windowsFirstLaunchOpen = _usedWindowsFirstLaunch = true;
        try
        {
            var root = LauncherUpdateStartup.BaseDirectory;
            var config = EnrollmentWizard.WindowsUserConfiguration(root);
            if (_configurationError is null)
            {
                await FinishWindowsFirstLaunchAsync(config);
                return;
            }
            var profile = await SelectWindowsEnrollmentProfileAsync(root, config);
            if (profile is not null && !_windowClosed)
                await OpenEnrollmentAsync(profile, firstLaunch: true);
        }
        catch (Exception error) when (FirstLaunchError(error))
        {
            var id = ReportFirstLaunchFailure("first-launch-location", error);
            SetStatus($"런처 위치 또는 이 계정의 등록 폴더를 확인할 수 없습니다. 관리자에게 지원 ID {id}를 알려 주세요.");
        }
        finally { _windowsFirstLaunchOpen = false; }
    }

    [SupportedOSPlatform("windows")]
    private async Task<string?> SelectWindowsEnrollmentProfileAsync(string root, string config)
    {
        string? selected = null;
        var location = Identify(new SelectableTextBlock { Text = root, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            "first-launch-location", "현재 런처 위치");
        var status = Identify(new SelectableTextBlock { FontSize = 14, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            "first-launch-location-status", "런처 위치 및 등록 프로필 상태");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var profiles = Identify(new ComboBox { IsVisible = false }, "first-launch-profiles", "등록 프로필");
        Window? dialog = null;
        var choose = Identify(SecondaryButton("프로필 파일 선택", async (_, _) =>
        {
            try
            {
                var files = await dialog!.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "관리자가 제공한 등록 프로필 선택",
                    FileTypeFilter = [new FilePickerFileType("등록 프로필") { Patterns = ["*.json"] }]
                });
                if (files.SingleOrDefault()?.TryGetLocalPath() is { } path)
                {
                    profiles.ItemsSource = new[] { new EnrollmentProfileChoice(path) };
                    profiles.IsVisible = true;
                    profiles.SelectedIndex = 0;
                }
            }
            catch (Exception error) when (FirstLaunchError(error))
            {
                status.Text = "로컬 등록 프로필을 열 수 없습니다. 파일을 확인한 뒤 다시 선택하세요.";
            }
        }, 40), "first-launch-choose-profile", "프로필 파일 선택");
        var next = Identify(PrimaryButton("등록 계속", (_, _) =>
        {
            if (profiles.SelectedItem is not EnrollmentProfileChoice choice) return;
            selected = choice.FullPath;
            dialog!.Close();
        }, 40), "first-launch-register", "등록 계속");
        next.IsEnabled = choose.IsEnabled = false;
        profiles.SelectionChanged += (_, _) =>
        {
            var choice = profiles.SelectedItem as EnrollmentProfileChoice;
            next.IsEnabled = choice is not null;
            ToolTip.SetTip(profiles, choice?.FullPath);
        };
        var close = SecondaryButton("나중에", (_, _) => dialog!.Close(), 40);
        dialog = AccessibleDialog("Windows 런처 처음 설정", new StackPanel
        {
            Spacing = 12,
            Children = { Txt("현재 런처 위치", 15, true), location, status, profiles, choose, next }
        }, close);
        dialog.Opened += (_, _) =>
        {
            try
            {
                WindowsFirstLaunch.ValidateLocation(root, Environment.ProcessPath!);
                choose.IsEnabled = true;
                var remembered = WindowsFirstLaunch.RememberedProfile(config);
                var candidates = remembered is not null && File.Exists(remembered) ? new[] { remembered } :
                    Directory.GetFiles(root, "company-enrollment*.json").Order(StringComparer.OrdinalIgnoreCase).ToArray();
                profiles.ItemsSource = candidates.Select(path => new EnrollmentProfileChoice(path)).ToArray();
                profiles.IsVisible = candidates.Length > 0;
                profiles.SelectedIndex = candidates.Length == 1 ? 0 : -1;
                status.Text = candidates.Length switch
                {
                    0 => "위치를 확인했습니다. 관리자에게 받은 등록 프로필(company-enrollment.json)을 [프로필 파일 선택]으로 고른 뒤 [등록 계속]을 누르세요.",
                    1 => "위치를 확인했습니다. 승인받은 등록 프로필을 확인하고 [등록 계속]을 누르세요.",
                    _ => "위치를 확인했습니다. 관리자가 지정한 등록 프로필을 고른 뒤 [등록 계속]을 누르세요."
                };
            }
            catch (Exception error) when (FirstLaunchError(error))
            {
                var id = ReportFirstLaunchFailure("first-launch-location", error);
                status.Text = error is WindowsFirstLaunchLocationException
                    ? $"{error.Message}\n지원 ID {id}"
                    : $"이 위치에서 등록 프로필을 읽을 수 없습니다. 지원 ID {id}";
            }
        };
        await dialog.ShowDialog(PresentationWindow);
        return selected;
    }

    private async Task FinishWindowsFirstLaunchAsync(string configPath)
    {
        if (!OperatingSystem.IsWindows()) return;
        var verified = false;
        var busy = false;
        var verifying = false;
        using var dialogLifetime = new CancellationTokenSource();
        Window? dialog = null;
        var status = Identify(new SelectableTextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            "first-launch-verification", "기본 런처 확인 결과");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var details = new StackPanel { Spacing = 8 };
        var continueToCheck = false;
        var check = Identify(PrimaryButton(UpdateCheckLabel, (_, _) =>
        {
            if (!verified || busy) return;
            continueToCheck = true;
            dialog!.Close();
        }, 40), "first-launch-update-check", UpdateCheckLabel);
        check.IsEnabled = false;
        var retry = Identify(new Button { Content = "기본 런처 다시 확인" },
            "first-launch-verify-retry", "기본 런처 다시 확인");
        var shortcuts = Identify(PrimaryButton("바로가기 만들기", async (_, _) =>
        {
            if (!verified || busy) return;
            busy = true;
            status.Text = "등록 완료 · 기본 런처 확인 완료";
            try
            {
                var result = await Task.Run(() => Program.CreateEditionShortcuts(configPath, switchProfile: false, replaceVerified: true));
                details.Children.Clear();
                AddShortcutResult("바탕 화면", "desktop", Environment.SpecialFolder.DesktopDirectory);
                AddShortcutResult("시작 메뉴", "start-menu", Environment.SpecialFolder.Programs);
                check.IsEnabled = true;
                if (result.Failures.Count == 0)
                    status.Text = "바로가기 확인 완료 · 이제 [업데이트 확인]을 눌러 처음 설정을 마치세요.";

                void AddShortcutResult(string label, string location, Environment.SpecialFolder folder)
                {
                    var path = result.Paths.FirstOrDefault(path =>
                        SafePath.FileSystemComparer.Equals(Path.GetDirectoryName(path), Environment.GetFolderPath(folder)));
                    var failure = result.Failures.FirstOrDefault(item => item.Location == location || item.Location == "launcher");
                    var hasPreserved = result.PreservedPaths.TryGetValue(location, out var preserved);
                    var hasConflict = result.ConflictPaths.TryGetValue(location, out var conflict);
                    var hasUnreadable = result.UnreadableRegistrationPaths.TryGetValue(location, out var unreadableConfig);
                    var message = failure?.Code switch
                    {
                        "shortcut-fallback-conflict" when hasUnreadable => "기존 바로가기가 가리키는 등록 설정이 손상됐거나 읽을 수 없고 폴더 이름을 붙인 새 이름도 이미 사용 중이라 만들지 않았습니다. 기존 바로가기와 설정을 확인해 정리한 뒤 다시 시도하세요.",
                        "shortcut-fallback-conflict" => "다른 등록의 기존 바로가기가 있고 폴더 이름을 붙인 새 이름도 이미 사용 중이라 만들지 않았습니다. 기존 바로가기를 정리한 뒤 다시 시도하세요.",
                        "shortcut-profile-conflict" => "다른 등록 설정의 기존 바로가기를 보존했습니다. 기존 바로가기를 확인한 뒤 다시 시도하세요.",
                        "shortcut-conflict" => "기존 바로가기의 대상이나 소유자를 확인할 수 있어야 교체할 수 있습니다. 기존 파일을 보존했습니다.",
                        "shortcut-cleanup-failed" => "바로가기를 만들었습니다. 이전 바로가기 정리를 확인하세요.",
                        not null => "바로가기 경로 또는 쓰기 권한을 확인해 주세요.",
                        _ when hasPreserved && hasUnreadable => "기존 바로가기가 가리키는 등록 설정이 손상됐거나 읽을 수 없어 덮어쓰지 않고 새 이름으로 만들었습니다. 기존 바로가기와 설정을 확인해 필요 없으면 정리하세요.",
                        _ when hasPreserved => "다른 등록의 기존 바로가기를 그대로 두고 새 이름으로 만들었습니다.",
                        _ => "바로가기 확인 완료"
                    };
                    if (hasPreserved) message += "\n기존 바로가기 · " + preserved;
                    if (hasUnreadable) message += "\n확인할 등록 설정 · " + unreadableConfig;
                    if (path is not null) message += (hasPreserved ? "\n새 바로가기 · " : "\n") + path;
                    if (hasConflict) message += (failure?.Code == "shortcut-fallback-conflict" ? "\n충돌 이름 · " : "\n경로 · ") + conflict;
                    if (result.BackupPaths.TryGetValue(location, out var backup) && File.Exists(backup)) message += "\n이전 바로가기 백업 · " + backup;
                    details.Children.Add(Identify(new SelectableTextBlock { Text = label + " · " + message,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap }, "first-launch-shortcuts-" + location, label + " 바로가기 결과"));
                }
            }
            catch (Exception error) when (FirstLaunchError(error))
            {
                var id = ReportFirstLaunchFailure("first-launch-shortcuts", error);
                status.Text = $"기본 런처를 확인했습니다. 바로가기 작업이 중단됐습니다. 다시 시도하거나 관리자에게 지원 ID {id}를 알려 주세요.";
            }
            finally { busy = false; }
        }, 40), "first-launch-shortcuts", "바로가기 만들기");
        shortcuts.IsEnabled = false;
        retry.IsVisible = false;
        retry.Click += async (_, _) => await VerifyAsync();
        var close = SecondaryButton("나중에", (_, _) => { if (!busy || verifying) dialog!.Close(); }, 40);
        dialog = AccessibleDialog("Windows 런처 처음 설정", new StackPanel
        {
            Spacing = 12,
            Children = { status, retry, Txt("같은 등록의 런처 바로가기는 이전 링크를 백업한 뒤 교체합니다.", 14, false), shortcuts, details, check }
        }, close);
        dialog.Closing += (_, options) => options.Cancel = busy && !verifying;
        dialog.Closed += (_, _) => dialogLifetime.Cancel();
        dialog.Opened += async (_, _) => await VerifyAsync();
        await dialog.ShowDialog(PresentationWindow);
        if (WindowsFirstLaunch.IsPending(configPath))
            LauncherUpdateStartup.SetFirstLaunchPending(true);
        if (continueToCheck && !_windowClosed)
            ShowLauncherUpdateCheck(requireFirstLaunchBase: true);

        async Task VerifyAsync()
        {
            if (!OperatingSystem.IsWindows() || busy) return;
            busy = verifying = true;
            retry.IsVisible = false;
            status.Text = "등록 완료 · 서버 게시본과 기본 런처를 대조하고 있습니다.";
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(dialogLifetime.Token);
            deadline.CancelAfter(TimeSpan.FromMinutes(2));
            try
            {
                await Task.Run(() => OperatingSystem.IsWindows()
                    ? WindowsFirstLaunch.VerifyAsync(LauncherUpdateStartup.BaseDirectory, Environment.ProcessPath!, configPath, deadline.Token)
                    : Task.CompletedTask);
                if (dialogLifetime.IsCancellationRequested) return;
                verified = shortcuts.IsEnabled = check.IsEnabled = true;
                status.Text = "등록 완료 · 기본 런처 확인 완료\n[바로가기 만들기]를 누른 뒤 [업데이트 확인]을 눌러 처음 설정을 마치세요.";
            }
            catch (Exception error) when (dialogLifetime.IsCancellationRequested && FirstLaunchError(error)) { }
            catch (Exception error) when (FirstLaunchError(error))
            {
                var id = ReportFirstLaunchFailure("first-launch-base-verification", error);
                status.Text = error is WindowsFirstLaunchLocationException or WindowsFirstLaunchApprovalMismatchException
                    ? $"{error.Message}\n지원 ID {id}"
                    : $"등록 완료 · 기본 런처 확인 대기\n관리자에게 실행 중인 버전의 Windows 런처 게시·열람 권한과 배포 파일을 확인해 달라고 요청하세요. 지원 ID {id}";
                retry.IsVisible = true;
            }
            finally { busy = verifying = false; }
        }
    }

    private static bool FirstLaunchError(Exception error) => LauncherUpdateStartup.Expected(error) ||
        error is System.Security.SecurityException or System.Runtime.InteropServices.COMException;

    private static string ReportFirstLaunchFailure(string stage, Exception error)
    {
        var id = Guid.NewGuid().ToString("N");
        CrashReporter.Report(error, stage + ":" + id, Program.ShortcutDiagnosticRoot());
        return id;
    }
}
