using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private readonly InstalledAppsRefresh _projectStorageRefresh = new(InstalledAppInventory.Read);
    private LauncherConfig? _projectStorageConfig;
    private string? _projectStoragePath;
    private InstalledAppInventory? _projectStorage;
    private ILookup<string, InstalledAppFolder>? _projectStorageFolders;
    private bool _projectStorageFailed;
    private ContentControl? _projectStorageContent;

    private void RefreshProjectStorage()
    {
        InvalidateProjectStorage();
        EnsureProjectStorage();
    }

    private void InvalidateProjectStorage()
    {
        _projectStorageRefresh.Cancel();
        _projectStorageConfig = null;
        _projectStoragePath = null;
        _projectStorage = null;
        _projectStorageFolders = null;
        _projectStorageFailed = false;
    }

    private void EnsureProjectStorage()
    {
        var display = _config;
        var path = ConfigPath;
        if (!OperatingSystem.IsWindows() || display.IsManagedDeployment || _configurationError is not null ||
            _windowClosed || ReferenceEquals(_projectStorageConfig, display) && _projectStoragePath == path) return;
        InvalidateProjectStorage();
        _projectStorageConfig = display;
        _projectStoragePath = path;
        bool Current() => !_windowClosed && ReferenceEquals(_config, display) && ConfigPath == path;
        _ = _projectStorageRefresh.RunAsync(path, Current, inventory =>
        {
            _projectStorage = inventory;
            _projectStorageFolders = inventory.Folders.ToLookup(folder => folder.Project, StringComparer.OrdinalIgnoreCase);
            UpdateProjectStorageView();
        }, () =>
        {
            _projectStorageFailed = true;
            UpdateProjectStorageView();
        });
    }

    private void UpdateProjectStorageView()
    {
        if (ShowsProjectCards && _projectCardsView is { } cards) SyncProjectCards(cards);
        else if (_projectStorageContent is { } content) content.Content = ProjectStorageCard();
    }

    private (string Status, InstalledAppFolder[] Locations, long? Bytes, bool Partial) ProjectStorageFor(string project) =>
        ProjectStorageDisplay(_projectStorageFolders?[project] ?? [], _projectStorage is null && !_projectStorageFailed,
            _projectStorageFailed, _projectStorage);

    private Control ProjectStorage()
    {
        if (_projectStorageConfig is null) Dispatcher.UIThread.Post(EnsureProjectStorage, DispatcherPriority.Background);
        return _projectStorageContent = new ContentControl
        {
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, Content = ProjectStorageCard()
        };
    }

    private Control ProjectStorageCard()
    {
        var project = _selectedProject.ProjectId;
        var (status, locations, _, _) = ProjectStorageFor(project);
        var size = Identify(Txt(status, LauncherVisualTokens.FontBody, true), "project-storage-size", status);
        var header = new WrapPanel { Children = { size } };
        size.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        size.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, 0);
        var panel = SettingsPanel(header);
        panel.Spacing = LauncherVisualTokens.SpaceXs;
        var feedback = CopyFeedback("project-storage-feedback");
        var snapshot = _projectStorage;
        var config = _config;
        var configPath = ConfigPath;
        bool Current() => !_windowClosed && ReferenceEquals(_projectStorage, snapshot) && ReferenceEquals(_config, config) &&
            ConfigPath == configPath && _selectedProject.ProjectId == project && !ShowsProjectCards;
        if (locations.Length != 0)
            header.Children.Add(EnterpriseButton("모두 삭제", "project-storage-delete-all", async (_, _) =>
            {
                if (Current()) await RemoveProjectAppsAsync(project, null, feedback);
            }, tracked: false));
        foreach (var (folder, index) in locations.Select((item, index) => (item, index)))
        {
            var path = Muted(MiddleTrimInstallPath(folder.Path), LauncherVisualTokens.FontCaption);
            ToolTip.SetTip(path, folder.Path);
            var open = EnterpriseButton("폴더 열기", $"project-storage-open-{index}", async (_, _) =>
            {
                if (!Current()) return;
                try
                {
                    var opened = await Task.Run(() => OpenInstalledAppFolder(folder));
                    if (Current() && !opened) feedback.Text = "설치 폴더를 찾을 수 없습니다.";
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                    InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    if (Current()) feedback.Text = "설치 폴더를 열 수 없습니다.";
                }
            }, tracked: false);
            var copy = EnterpriseButton("경로 복사", $"project-storage-copy-{index}", async (_, _) =>
            {
                if (Current()) await CopySupportTextAsync(PresentationWindow.Clipboard, feedback, folder.Path, "경로를");
            }, tracked: false);
            copy.Margin = new Thickness(LauncherVisualTokens.SpaceSm, 0, 0, 0);
            var delete = EnterpriseButton("삭제", $"project-storage-delete-{index}", async (_, _) =>
            {
                if (Current()) await RemoveProjectAppsAsync(project, folder.Path, feedback);
            }, tracked: false);
            delete.Margin = copy.Margin;
            var active = !folder.Previous && !folder.RemovalPending && _selectedRuntimeConfig is { } runtime &&
                _viewModel.ProjectStatus is { IsInstalled: true } installed &&
                installed.InstalledVersion == folder.Version && SafePath.FileSystemComparer.Equals(runtime.InstallDir, folder.Path);
            panel.Children.Add(Txt((folder.Previous ? "이전 버전 보관" : active ? "현재 버전" : "설치 위치") + " · " + folder.Version,
                LauncherVisualTokens.FontCaption, true));
            panel.Children.Add(path);
            panel.Children.Add(new WrapPanel { Children = { open, copy, delete } });
        }
        panel.Children.Add(feedback);
        return Card(panel);
    }

    internal static (string Status, InstalledAppFolder[] Locations, long? Bytes, bool Partial) ProjectStorageDisplay(IEnumerable<InstalledAppFolder> folders,
        bool pending, bool failed, InstalledAppInventory? inventory)
    {
        if (pending) return ("설치 용량 계산 중", [], null, false);
        if (failed || inventory is null) return ("설치 정보 읽기 실패", [], null, false);
        if (!inventory.Supported) return (InstalledAppInventory.ManagedMessage, [], null, false);
        var entries = folders.ToArray();
        var locations = entries.Where(folder => folder.RecordConfirmed && folder.Status != InstalledAppStatus.FolderMissing)
            .DistinctBy(folder => folder.Path, SafePath.FileSystemComparer).ToArray();
        var measured = locations.Where(folder => folder.Bytes.HasValue).ToArray();
        var incomplete = inventory.BlockedPaths.Count != 0 || entries.Any(folder => !folder.RemovalComplete && folder.Status != InstalledAppStatus.Confirmed &&
            (folder.Status != InstalledAppStatus.FolderMissing || folder.RecordConfirmed || folder.BlockedPaths.Count != 0));
        if (measured.Length == 0)
            return (incomplete || locations.Length != 0 ? "설치 정보 읽기 실패" : "설치 안 됨", locations, null, incomplete);
        var saved = measured.Where(folder => folder.Previous).ToArray();
        var backup = saved.Length > 0 ? "보관 " + DiskSpace.FormatBytes(saved.Sum(folder => folder.Bytes!.Value))
            : locations.Any(folder => folder.Previous) ? "보관 크기 읽기 실패" : "보관 없음";
        var total = measured.Sum(folder => folder.Bytes!.Value);
        return ($"총 용량 {DiskSpace.FormatBytes(total)} · {backup}" + (incomplete ? " · 일부만 읽음" : ""), locations, total, incomplete);
    }

    internal static string MiddleTrimInstallPath(string path)
    {
        var elements = StringInfo.ParseCombiningCharacters(path);
        return elements.Length <= 46 ? path : path[..elements[20]] + "…" + path[elements[^25]..];
    }
}
