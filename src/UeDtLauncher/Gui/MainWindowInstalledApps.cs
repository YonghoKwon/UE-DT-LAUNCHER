using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;

namespace UeDtLauncher.Gui;

internal sealed class InstalledAppsRefresh(Func<string, CancellationToken, InstalledAppInventory> read)
{
    private CancellationTokenSource? active;

    internal void Cancel()
    {
        var pending = active;
        active = null;
        pending?.Cancel();
    }

    internal async Task RunAsync(string path, Func<bool> current, Action<InstalledAppInventory> show, Action showError)
    {
        Cancel();
        using var request = new CancellationTokenSource();
        active = request;
        bool CanPublish() => ReferenceEquals(active, request) && !request.IsCancellationRequested && current();
        try
        {
            var result = await Task.Run(() => read(path, request.Token), request.Token);
            if (CanPublish()) show(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
            System.Text.Json.JsonException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (CanPublish()) showError();
        }
        finally
        {
            if (ReferenceEquals(active, request)) active = null;
        }
    }
}

public sealed partial class MainWindow
{
    private Window? _installedAppsDialog;

    internal static ProcessStartInfo InstalledAppExplorer(string path) => new()
    {
        FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
        UseShellExecute = false,
        ArgumentList = { path }
    };

    private Button? InstalledAppsSettings(Func<Window> owner) =>
        OperatingSystem.IsWindows() && !_config.IsManagedDeployment && _configurationError is null
            ? EnterpriseButton("설치된 3D 앱", "settings-installed-apps", (_, _) => ShowInstalledApps(owner()), tracked: false)
            : null;

    private void ShowInstalledApps(Window owner)
    {
        if (_installedAppsDialog is not null) return;
        var path = ConfigPath;
        var config = _config;
        var refresh = new InstalledAppsRefresh(InstalledAppInventory.Read);
        var status = Identify(Txt("", LauncherVisualTokens.FontBody, true), "installed-apps-summary", "설치된 3D 앱 조회 상태");
        var feedback = CopyFeedback("installed-apps-feedback");
        var rows = SettingsPanel();
        var body = SettingsPanel(status, rows);
        Window? dialog = null;
        bool Current() => dialog?.IsVisible == true && ReferenceEquals(_config, config) &&
            SafePath.FileSystemComparer.Equals(ConfigPath, path);

        void Show(InstalledAppInventory result)
        {
            if (!result.Supported)
            {
                status.Text = InstalledAppInventory.ManagedMessage;
                return;
            }
            status.Text = result.Folders.Count == 0
                ? result.IsIncomplete ? "설치된 3D 앱 목록을 모두 확인할 수 없습니다." : "설치된 3D 앱이 없습니다."
                : InstalledAppText.Total(result);
            if (result.SharedFolders)
                rows.Children.Add(Muted("다른 설정과 함께 쓰는 폴더입니다.", LauncherVisualTokens.FontCaption));
            if (result.Folders.Any(folder => !folder.RecordConfirmed && folder.Bytes.HasValue))
                rows.Children.Add(Muted(InstalledAppText.UnverifiedTotal(result), LauncherVisualTokens.FontCaption));
            foreach (var (folder, index) in result.Folders.Select((entry, index) => (entry, index)))
                rows.Children.Add(InstalledAppRow(folder, index, dialog!, Current, feedback));
            foreach (var blocked in result.BlockedPaths)
                rows.Children.Add(Muted("읽기 제한 · " + blocked, LauncherVisualTokens.FontCaption));
            if (result.IsIncomplete)
                feedback.Text = "표시된 경로의 폴더와 읽기 권한을 확인해 주세요.";
        }

        async Task Recalculate()
        {
            status.Text = "설치된 3D 앱과 용량을 확인하는 중입니다.";
            feedback.Text = "";
            rows.Children.Clear();
            await refresh.RunAsync(path, Current, Show, () =>
            {
                status.Text = "설치 목록을 읽을 수 없습니다.";
                feedback.Text = $"설정 경로와 읽기 권한을 확인해 주세요. {path}";
            });
        }

        var recalculate = EnterpriseButton("다시 계산", "installed-apps-recalculate", async (_, _) => await Recalculate(), tracked: false);
        var close = Identify(SecondaryButton("닫기", (_, _) => dialog!.Close(), 40), "dialog-cancel", "닫기");
        dialog = AccessibleDialog(owner, "설치된 3D 앱", body, feedback, close, recalculate);
        _installedAppsDialog = dialog;
        dialog.Closed += (_, _) =>
        {
            refresh.Cancel();
            if (ReferenceEquals(_installedAppsDialog, dialog)) _installedAppsDialog = null;
        };
        dialog.Opened += async (_, _) => await Recalculate();
        _ = dialog.ShowDialog(owner);
    }

    private Control InstalledAppRow(InstalledAppFolder folder, int index, Window dialog, Func<bool> current, TextBlock feedback)
    {
        var path = Identify(new TextBox
        {
            Text = folder.Path, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true
        }, $"installed-apps-path-{index}", $"{folder.Project} 설치 경로");
        var copy = EnterpriseButton("경로 복사", $"installed-apps-copy-{index}", async (_, _) =>
            await CopySupportTextAsync(dialog.Clipboard, feedback, folder.Path, "경로를"), tracked: false);
        var open = EnterpriseButton("폴더 열기", $"installed-apps-open-{index}", async (_, _) =>
        {
            if (!current()) return;
            try
            {
                var opened = await Task.Run(() =>
                {
                    if (!InstalledAppInventory.CanOpenFolder(folder)) return false;
                    using var process = Process.Start(InstalledAppExplorer(folder.Path)) ?? throw new IOException();
                    return true;
                });
                if (current()) feedback.Text = opened ? "폴더 열기 요청을 보냈습니다." : $"폴더 없음 · {folder.Path}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (current()) feedback.Text = $"폴더를 열 수 없습니다. 경로와 접근 권한을 확인해 주세요. {folder.Path}";
            }
        }, tracked: false);
        open.IsEnabled = folder.Bytes.HasValue;
        var row = SettingsPanel(Txt(folder.Project + (folder.Previous ? " · 이전 버전 보관" : ""), LauncherVisualTokens.FontBody, true),
            Muted($"{folder.Environment ?? "환경 확인 불가"}/{folder.Channel ?? "채널 확인 불가"} · {folder.Version ?? "버전 확인 불가"}",
                LauncherVisualTokens.FontCaption),
            Txt($"{InstalledAppText.Status(folder.Status)} · {InstalledAppText.Size(folder)}", LauncherVisualTokens.FontBody, false),
            path, SettingsPanel(open, copy));
        foreach (var blocked in folder.BlockedPaths)
            row.Children.Add(Muted("읽기 제한 또는 손상된 기록 · " + blocked, LauncherVisualTokens.FontCaption));
        return DialogCard(row);
    }
}
