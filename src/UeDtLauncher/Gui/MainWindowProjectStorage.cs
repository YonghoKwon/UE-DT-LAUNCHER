using System.Globalization;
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
            if (!ShowsProjectCards) Build();
        }, () =>
        {
            _projectStorageFailed = true;
            if (!ShowsProjectCards) Build();
        });
    }

    private Control ProjectStorage()
    {
        var project = _selectedProject.ProjectId;
        var pending = _projectStorage is null && !_projectStorageFailed;
        if (pending) Dispatcher.UIThread.Post(EnsureProjectStorage, DispatcherPriority.Background);
        var folders = _projectStorageFolders?[project] ?? [];
        var (status, locations) = ProjectStorageDisplay(folders, pending, _projectStorageFailed, _projectStorage);
        var panel = SettingsPanel(Identify(Txt(status, LauncherVisualTokens.FontBody, true), "project-storage-size", status));
        var feedback = CopyFeedback("project-storage-feedback");
        var snapshot = _projectStorage;
        var config = _config;
        var configPath = ConfigPath;
        bool Current() => !_windowClosed && ReferenceEquals(_projectStorage, snapshot) && ReferenceEquals(_config, config) &&
            ConfigPath == configPath && _selectedProject.ProjectId == project && !ShowsProjectCards;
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
            panel.Children.Add(Txt(folder.Previous ? "이전 버전 보관" : "설치 위치 · " + folder.Version,
                LauncherVisualTokens.FontCaption, true));
            panel.Children.Add(path);
            panel.Children.Add(new WrapPanel { Children = { open, copy } });
        }
        panel.Children.Add(feedback);
        return Card(panel);
    }

    internal static (string Status, InstalledAppFolder[] Locations) ProjectStorageDisplay(IEnumerable<InstalledAppFolder> folders,
        bool pending, bool failed, InstalledAppInventory? inventory)
    {
        if (pending) return ("설치 용량 계산 중", []);
        if (failed || inventory is null) return ("설치 정보 읽기 실패", []);
        if (!inventory.Supported) return (InstalledAppInventory.ManagedMessage, []);
        var entries = folders.ToArray();
        var locations = entries.Where(folder => folder.RecordConfirmed && folder.Status != InstalledAppStatus.FolderMissing)
            .DistinctBy(folder => folder.Path, SafePath.FileSystemComparer).ToArray();
        var measured = locations.Where(folder => folder.Bytes.HasValue).ToArray();
        var incomplete = inventory.BlockedPaths.Count != 0 || entries.Any(folder => folder.Status != InstalledAppStatus.Confirmed &&
            (folder.Status != InstalledAppStatus.FolderMissing || folder.RecordConfirmed || folder.BlockedPaths.Count != 0));
        if (measured.Length == 0)
            return (incomplete || locations.Length != 0 ? "설치 정보 읽기 실패" : "설치 안 됨", locations);
        var saved = measured.Where(folder => folder.Previous).ToArray();
        var backup = saved.Length > 0 ? "보관 " + DiskSpace.FormatBytes(saved.Sum(folder => folder.Bytes!.Value))
            : locations.Any(folder => folder.Previous) ? "보관 크기 읽기 실패" : "보관 없음";
        var total = DiskSpace.FormatBytes(measured.Sum(folder => folder.Bytes!.Value));
        return ($"총 용량 {total} · {backup}" + (incomplete ? " · 일부만 읽음" : ""), locations);
    }

    internal static string MiddleTrimInstallPath(string path)
    {
        var elements = StringInfo.ParseCombiningCharacters(path);
        return elements.Length <= 46 ? path : path[..elements[20]] + "…" + path[elements[^25]..];
    }
}
