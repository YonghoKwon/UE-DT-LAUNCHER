using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private Window? _updateFoldersDialog;

    internal bool TryShowUpdateFolders(Window? owner = null)
    {
        if (!OperatingSystem.IsWindows() || LauncherUpdateStartup.FolderFailures.Length == 0 ||
            (owner is null && !IsPresentationVisible)) return false;
        if (_updateFoldersDialog is null) ShowUpdateFolders(owner ?? PresentationWindow);
        return true;
    }

    private Button UpdateFoldersButton(Func<Window?> owner) =>
        EnterpriseButton("관리자 조치 안내", "settings-update-folders", (_, _) => TryShowUpdateFolders(owner()), tracked: false);

    [SupportedOSPlatform("windows")]
    private void ShowUpdateFolders(Window owner)
    {
        var root = LauncherUpdateStartup.BaseDirectory;
        using var identity = WindowsIdentity.GetCurrent();
        var account = identity.Name;
        string? zipPath = null;
        var detail = Txt(LauncherUpdateFolderFailure.Format(LauncherUpdateStartup.FolderFailures), 14, false);
        detail.TextWrapping = TextWrapping.Wrap;
        var manual = Txt(WindowsUpdateFolderInstructions.Format(root, account), 14, false);
        manual.TextWrapping = TextWrapping.Wrap;
        var feedback = CopyFeedback("update-folders-feedback");
        feedback.TextWrapping = TextWrapping.Wrap;
        var close = Identify(SecondaryButton("닫기", (_, _) => _updateFoldersDialog?.Close(), 40),
            "update-folders-close", "닫기");
        var copy = Identify(SecondaryButton("블록 복사", async (_, _) =>
            await CopySupportTextAsync(_updateFoldersDialog?.Clipboard, feedback,
                WindowsUpdateFolderInstructions.Command(root, account, zipPath), "관리자 PowerShell 블록을"),
            40), "update-folders-copy", "블록 복사");
        Button save = null!, check = null!;
        Window dialog = null!;
        var selectZip = Identify(SecondaryButton("ZIP 선택", SelectZip, 40),
            "update-folders-select-zip", "ZIP 선택");
        save = Identify(SecondaryButton("안내 텍스트 저장", Save, 40),
            "update-folders-save", "안내 텍스트 저장");
        check = Identify(PrimaryButton("다시 확인", async (_, _) => await Recheck(), 40),
            "update-folders-check", "다시 확인");
        dialog = AccessibleDialog(owner, "관리자 조치 안내", SettingsPanel(detail, manual), feedback, close, selectZip, copy, save, check);
        _updateFoldersDialog = dialog;
        dialog.Closed += (_, _) => _updateFoldersDialog = null;
        dialog.Show(owner);

        string Guidance() => detail.Text + "\n\n" + manual.Text;

        async void SelectZip(object? sender, RoutedEventArgs args)
        {
            try
            {
                var result = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = "Release ZIP 선택",
                    FileTypeFilter = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }]
                });
                if (result.SingleOrDefault() is not { } file) return;
                zipPath = file.TryGetLocalPath();
                manual.Text = WindowsUpdateFolderInstructions.Format(root, account, zipPath);
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { feedback.Text = "ZIP 경로를 가져올 수 없습니다."; }
        }

        async void Save(object? sender, RoutedEventArgs args)
        {
            save.IsEnabled = false;
            check.IsEnabled = false;
            try
            {
                var result = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "관리자에게 전달할 안내 텍스트 저장 위치"
                });
                if (result.SingleOrDefault()?.TryGetLocalPath() is not { } destination) return;
                var path = Path.Combine(destination, WindowsUpdateFolderInstructions.FileName);
                LauncherSlotPaths.Writable(path);
                RuntimeDataPolicy.CheckLinks(destination);
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                await writer.WriteAsync(Guidance());
                feedback.Text = "안내 텍스트를 저장했습니다. " + path;
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { feedback.Text = "안내 텍스트를 저장할 수 없습니다. 다른 폴더를 선택해 주세요."; }
            finally { save.IsEnabled = check.IsEnabled = LauncherUpdateStartup.FolderFailures.Length != 0; }
        }

        async Task Recheck()
        {
            save.IsEnabled = check.IsEnabled = false;
            try
            {
                var (folders, ready) = await LauncherUpdateStartup.RecheckWindowsFoldersAsync();
                if (folders.Length == 0)
                {
                    manual.IsVisible = selectZip.IsEnabled = copy.IsEnabled = false;
                    detail.Text = $"폴더 {root}";
                    feedback.Text = ready ? "✅ 권한을 확인했습니다. 런처 새 버전을 확인합니다." :
                        "폴더 권한을 확인했습니다. 런처를 다시 열어 업데이트를 확인해 주세요.";
                    if (ready) LauncherUpdateStartup.BeginStaging(manual: true);
                }
                else
                {
                    detail.Text = LauncherUpdateFolderFailure.Format(folders);
                    feedback.Text = "❌ 확인이 필요한 폴더 권한이 있습니다.";
                }
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { feedback.Text = "폴더 권한을 다시 확인할 수 없습니다."; }
            finally { save.IsEnabled = check.IsEnabled = LauncherUpdateStartup.FolderFailures.Length != 0; }
        }
    }
}
