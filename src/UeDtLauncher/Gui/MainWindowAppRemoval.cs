using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool _removingProjectApps;

    private async Task RemoveProjectAppsAsync(string project, string? selectedPath, TextBlock feedback)
    {
        if (_running || _removingProjectApps || _trayExitPending)
        {
            feedback.Text = "진행 중인 작업이 끝난 뒤 다시 시도하세요.";
            return;
        }
        if (!OperatingSystem.IsWindows() || _config.IsManagedDeployment)
        {
            feedback.Text = "관리형 설치입니다. 관리자에게 문의하세요.";
            return;
        }
        var owner = PresentationWindow;
        var path = ConfigPath;
        var name = _selectedProject.DisplayName;
        var executable = Environment.ProcessPath is { } process ? LauncherSlotPaths.BootstrapExecutable(process) :
            Path.Combine(LauncherUpdateStartup.BaseDirectory, "UeDtLauncher.exe");
        PortableUninstall Removal() => new(path, executable, new(RemoveApps: true, RemoveSupportLogs: false));
        _removingProjectApps = true;
        try
        {
            feedback.Text = "삭제할 파일과 용량을 확인하고 있습니다.";
            var plan = await Task.Run(() => Removal().ReadAppRemoval(project, selectedPath, CancellationToken.None));
            if (_windowClosed || !owner.IsVisible || _running || _trayExitPending || ConfigPath != path || _selectedProject.ProjectId != project) return;
            feedback.Text = "";
            var (confirmation, choice) = CreateAppRemovalConfirmation(owner, name, plan);
            await confirmation.ShowDialog(owner);
            if (choice() is not { } includeData || _running || _windowClosed || _trayExitPending || ConfigPath != path ||
                _selectedProject.ProjectId != project) return;

            _running = true;
            SetBusy(true);
            PortableUninstall.AppRemovalResult result;
            var progress = AccessibleDialog(owner, "3D 앱 삭제 중", AppRemovalText("확인한 파일을 삭제하고 있습니다."),
                SecondaryButton("닫기", (_, _) => { }, 40));
            var canClose = false;
            progress.Closing += (_, args) => args.Cancel = !canClose;
            var shown = progress.ShowDialog(owner);
            try { result = await Task.Run(() => Removal().ApplyAppRemoval(plan, includeData)); }
            finally
            {
                canClose = true;
                progress.Close();
                FinishUiOperation();
                RefreshProjectStorage();
            }
            await shown;
            await RefreshInstallStatusAsync(suppressDialog: true);
            if (!_windowClosed && owner.IsVisible) await CreateAppRemovalResult(owner, result).ShowDialog(owner);
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        {
            var message = error is PortableUninstall.Refused refused ? refused.Message :
                "파일과 설치 위치를 확인할 수 없습니다. 설치 정보를 다시 확인하세요.";
            feedback.Text = message;
            if (!_windowClosed && owner.IsVisible)
            {
                Window? dialog = null;
                dialog = AccessibleDialog(owner, "3D 앱 삭제 확인", AppRemovalText(message),
                    SecondaryButton("닫기", (_, _) => dialog!.Close(), 40));
                await dialog.ShowDialog(owner);
            }
        }
        finally { _removingProjectApps = false; }
    }

    internal (Window Dialog, Func<bool?> Choice) CreateAppRemovalConfirmation(Window owner, string projectName,
        PortableUninstall.AppRemovalPlan plan)
    {
        var title = plan.SelectedPath is null ? "3D 앱 모두 삭제" : "3D 앱 삭제";
        var summary = Identify(AppRemovalText(""), "app-removal-size", "삭제할 용량과 남는 파일");
        var optionLabel = "앱이 만든 설정·로그·저장 파일과 직접 넣은 파일도 삭제";
        var option = Identify(new CheckBox { Content = AppRemovalText(optionLabel), IsChecked = false },
            "app-removal-data", optionLabel);
        var blocked = plan.Targets.Where(target => target.Block is not null).ToArray();
        var removable = plan.Targets.Length - blocked.Length;
        var selection = plan.SelectedPath is null ? $"3D 앱 버전 {removable}개 삭제 가능" :
            plan.Targets.FirstOrDefault()?.App.Version ?? "버전 확인 불가";
        var scope = AppRemovalText($"{projectName} · {selection}");
        var essentials = new StackPanel { Spacing = 4, Children = { scope, summary, option,
            AppRemovalText("되돌릴 수 없습니다. 다시 쓰려면 내려받아야 합니다.") } };
        if (plan.Targets.Any(target => target.App.Previous && target.Block is null))
            essentials.Children.Add(AppRemovalText("이전 버전 보관 포함 · 삭제하면 바로 되돌릴 수 없습니다."));
        if (blocked.Length > 0)
        {
            var reasons = blocked.Select(target => RemovalDialogText.BlockReason(target.Block!)).Distinct();
            essentials.Children.Add(Identify(AppRemovalText($"삭제할 수 없는 버전 {blocked.Length}개\n" +
                string.Join("\n", reasons)), "app-removal-blocks", "삭제 차단 사유"));
        }
        var paths = new StackPanel { Spacing = 6 };
        var detailsList = new ScrollViewer
        {
            Content = paths,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var detailsExpander = Identify(new Expander
        {
            Header = $"자세히 · 버전과 경로 {plan.Targets.Length}개",
            Content = detailsList,
            ContentTransition = null,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch
        }, "app-removal-details", "버전과 경로 자세히");
        var body = new Grid { RowDefinitions = new("Auto,*"), RowSpacing = 6 };
        body.Children.Add(RemovalDialogLayout.ScrollSummary(body, essentials, detailsExpander, fitWindow: plan.SelectedPath is null));
        body.Children.Add(AtRow(detailsExpander, 1));
        var feedback = AppRemovalText("");
        var notices = new Dictionary<PortableUninstall.AppRemovalTarget, (TextBlock Partial, Control? Preservation)>();
        foreach (var target in plan.Targets)
        {
            var app = target.App;
            var details = SettingsPanel(
                AppRemovalText($"{app.Environment}/{app.Channel} · {app.Version ?? "버전 확인 불가"}" +
                    (app.Previous ? " · 이전 버전 보관" : "")), AppRemovalText(app.Path),
                AppRemovalText(target.Block ?? (app.Previous ? "삭제하면 이 버전으로 바로 되돌릴 수 없습니다." : "")));
            if (target.CommittedSwap is not null)
                details.Children.Add(AppRemovalText("삭제를 확인하면 완료된 설치 교체 기록을 먼저 정리합니다."));
            if (target.Block is null)
            {
                var partialNotice = AppRemovalText("사용 중인 파일과 설치 기록은 원래 위치에 남습니다. 파일을 쓰는 프로그램을 닫은 뒤 다시 시도하세요.");
                details.Children.Add(partialNotice);
                Control? preservation = null;
                if (target.PreservedPath is { } destination)
                {
                    preservation = SettingsPanel(AppRemovalText($"남긴 파일의 보존 위치\n{destination}"),
                        AppRemovalOpenButton(app.Path, feedback));
                    details.Children.Add(preservation);
                }
                notices.Add(target, (partialNotice, preservation));
            }
            paths.Children.Add(DialogCard(details));
        }
        var partial = plan.SelectedPath is null && removable > 0 && blocked.Length > 0;
        var approveLabel = partial ? $"{removable}개 버전 삭제" : plan.SelectedPath is null ? "모두 삭제" : "삭제";
        Window? dialog = null;
        bool? chosen = null;
        var cancel = Identify(SecondaryButton("취소", (_, _) => dialog!.Close(), 40), "app-removal-cancel", "취소");
        var approve = Identify(PrimaryButton(approveLabel, (_, _) =>
        {
            chosen = option.IsChecked == true;
            dialog!.Close();
        }, 40), "app-removal-confirm", partial ? approveLabel : title);
        approve.IsEnabled = removable > 0;
        option.IsEnabled = approve.IsEnabled;
        void Update()
        {
            if (removable == 0)
            {
                summary.Text = "비워질 용량 없음 · 모든 파일이 남습니다.";
                return;
            }
            var includeData = option.IsChecked == true;
            var remove = new List<PortableUninstall.AppRemovalItem>();
            var kept = new List<PortableUninstall.AppRemovalItem>();
            var partialTargets = new HashSet<PortableUninstall.AppRemovalTarget>();
            foreach (var target in plan.Targets.Where(target => target.Block is null))
            {
                // Execution retains the approved records if a selected file was unavailable at approval.
                var keepsRecords = target.Items.Any(item => !item.Record && item.File is null && item.Selected(includeData));
                if (keepsRecords) partialTargets.Add(target);
                foreach (var item in target.Items)
                {
                    if (item.File is not null && item.Selected(includeData) && (!item.Record || !keepsRecords))
                        remove.Add(item);
                    else
                        kept.Add(item);
                }
            }
            // Publish the calculated selection together so auto-fit measures the completed preview.
            var partialCount = partialTargets.Count;
            foreach (var (target, (partialNotice, preservation)) in notices)
            {
                var keepsRecords = partialTargets.Contains(target);
                partialNotice.IsVisible = keepsRecords;
                if (preservation is not null)
                    preservation.IsVisible = !keepsRecords &&
                        target.Items.Any(item => !item.Record && !item.Selected(includeData));
            }
            var completeCount = removable - partialCount;
            if (plan.SelectedPath is null)
                scope.Text = partialCount == 0 ? $"{projectName} · {selection}" :
                    $"{projectName} · 버전 완전 삭제 {completeCount}개 / 부분 정리 {partialCount}개";
            var action = partialCount == 0 ? approveLabel : plan.SelectedPath is not null ? "부분 정리" :
                completeCount == 0 ? $"{partialCount}개 버전 부분 정리" : $"{removable}개 버전 정리";
            ((TextBlock)approve.Content!).Text = action;
            Avalonia.Automation.AutomationProperties.SetName(approve, partial || partialCount > 0 ? action : title);
            static string Counts(IEnumerable<PortableUninstall.AppRemovalItem> items) =>
                $"앱이 만들었거나 직접 넣은 파일 {items.Count(item => item.Optional && !item.Changed && (item.File is not null || item.Unavailable))}개 · " +
                $"내용이 바뀐 설치 파일 {items.Count(item => item.Changed)}개";
            var removeBytes = remove.Sum(item => item.Bytes ?? 0);
            var removeSize = removeBytes < 1024 ? DiskSpace.FormatBytes(removeBytes) : InstalledAppText.FormatSize(removeBytes);
            summary.Text = $"비워질 용량 {removeSize} · " +
                $"남는 항목 {kept.Count}개 / {DiskSpace.FormatBytes(kept.Sum(item => item.Bytes ?? 0))}" +
                (kept.Any(IsUserFile) ? $"\n남김 · {Counts(kept)}" : "") +
                (remove.Any(IsUserFile) ? $"\n삭제 · {Counts(remove)}" : "") +
                (partialCount > 0 ? "\n사용 중인 파일과 해당 설치 기록은 남깁니다." : "") +
                (kept.Any(item => item.Changed) ? "\n내용이 바뀐 파일은 다시 설치할 때 경로가 겹칠 수 있습니다." : "") +
                (remove.Concat(kept).Any(item => item.Bytes is null) ? "\n크기를 확인하지 못한 항목이 있습니다." : "");
        }
        static bool IsUserFile(PortableUninstall.AppRemovalItem item) =>
            item.Changed || (item.Optional && (item.File is not null || item.Unavailable));
        option.IsCheckedChanged += (_, _) => Update();
        Update();
        dialog = CreateAccessibleDialog(owner, title, body, feedback, cancel, scrollBody: false, approve);
        return (dialog, () => chosen);
    }

    internal Window CreateAppRemovalResult(Window owner, PortableUninstall.AppRemovalResult result)
    {
        var changed = result.Remaining.Count(item => item.Changed);
        var appFiles = result.Remaining.Count(item => item.Optional && !item.Changed && (item.File is not null || item.Unavailable));
        var title = result.Incomplete ? "3D 앱 삭제 · 일부 남음" : "3D 앱 삭제 완료";
        var body = SettingsPanel(AppRemovalText($"지운 용량 {DiskSpace.FormatBytes(result.RemovedBytes)}"),
            AppRemovalText($"남은 항목 {result.Remaining.Length}개 · 앱이 만든 파일 {appFiles}개 · 내용이 바뀐 설치 파일 {changed}개"));
        if (changed > 0) body.Children.Add(AppRemovalText("내용이 바뀐 파일은 다시 설치할 때 경로가 겹칠 수 있습니다."));
        if (result.Incomplete) body.Children.Add(AppRemovalText("파일을 쓰는 프로그램을 닫고 같은 삭제 버튼을 눌러 이어서 진행하세요."));
        var feedback = AppRemovalText("");
        foreach (var folder in result.Folders)
            body.Children.Add(SettingsPanel(AppRemovalText(folder), AppRemovalOpenButton(folder, feedback)));
        foreach (var item in result.Remaining.Take(30))
            body.Children.Add(AppRemovalText($"{item.Reason}\n{item.Path}"));
        if (result.Remaining.Length > 30) body.Children.Add(AppRemovalText($"외 {result.Remaining.Length - 30}개"));
        Window? dialog = null;
        dialog = AccessibleDialog(owner, title, body, feedback, SecondaryButton("닫기", (_, _) => dialog!.Close(), 40));
        return dialog;
    }

    private async Task ShowRetainedAppFilesConflictAsync(RetainedAppFilesConflict conflict)
    {
        var feedback = AppRemovalText("");
        var body = SettingsPanel(AppRemovalText(conflict.Message), AppRemovalOpenButton(conflict.Folder, feedback));
        foreach (var path in conflict.Paths) body.Children.Add(AppRemovalText(path));
        if (conflict.Count > conflict.Paths.Count)
            body.Children.Add(AppRemovalText($"외 {conflict.Count - conflict.Paths.Count}개"));
        Window? dialog = null;
        dialog = AccessibleDialog(PresentationWindow, "남긴 파일과 새 설치 경로가 겹칩니다", body, feedback,
            SecondaryButton("닫기", (_, _) => dialog!.Close(), 40));
        await dialog.ShowDialog(PresentationWindow);
    }

    private TextBlock AppRemovalText(string value)
    {
        var text = Txt(value, LauncherVisualTokens.FontBody, false);
        text.TextWrapping = TextWrapping.Wrap;
        return text;
    }

    private Button AppRemovalOpenButton(string folder, TextBlock feedback) => SecondaryButton("폴더 열기", async (_, _) =>
    {
        try
        {
            await Task.Run(() =>
            {
                _ = PortableUninstallFiles.DirectoryIdentity(folder, appDataRoot: OperatingSystem.IsWindows() ? folder : null);
                using var process = Process.Start(InstalledAppFolderStartInfo(folder));
            });
        }
        catch (Exception error) when (PortableUninstallFiles.IsBoundaryError(error))
        { feedback.Text = "폴더를 열 수 없습니다. 위 경로를 확인하세요."; }
    }, 40);
}
