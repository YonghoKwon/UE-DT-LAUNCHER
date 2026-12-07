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
        EnterpriseButton("업데이트 폴더 권한", "settings-update-folders", (_, _) => TryShowUpdateFolders(owner()), tracked: false);

    [SupportedOSPlatform("windows")]
    private void ShowUpdateFolders(Window owner)
    {
        var root = LauncherUpdateStartup.BaseDirectory;
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User!.Value;
        var account = identity.Name;
        var instructions = WindowsUpdateFolderAction.RepairInstructions(root, account);
        var detail = Txt(LauncherUpdateFolderFailure.Format(LauncherUpdateStartup.FolderFailures), 14, false);
        detail.TextWrapping = TextWrapping.Wrap;
        var manual = Txt("", 14, false);
        manual.TextWrapping = TextWrapping.Wrap;
        manual.IsVisible = false;
        string? savedFolder = null;
        var saving = false;
        var feedback = CopyFeedback("update-folders-feedback");
        feedback.TextWrapping = TextWrapping.Wrap;
        var close = Identify(SecondaryButton("닫기", (_, _) => _updateFoldersDialog?.Close(), 40),
            "update-folders-close", "닫기");
        var copy = Identify(SecondaryButton("복사", async (_, _) =>
            await CopySupportTextAsync(_updateFoldersDialog?.Clipboard, feedback,
                detail.Text + "\n\n" + (manual.IsVisible ? manual.Text : instructions),
                "권한 진단을"), 40), "update-folders-copy", "복사");
        Button save = null!, elevate = null!, check = null!;
        Window dialog = null!;
        save = Identify(SecondaryButton("관리자용 조치 파일 저장", Save, 40),
            "update-folders-save", "관리자용 조치 파일 저장");
        elevate = Identify(PrimaryButton("관리자 권한으로 고치기", Repair, 40),
            "update-folders-repair", "관리자 권한으로 고치기");
        check = Identify(SecondaryButton("다시 확인", async (_, _) => await Recheck(), 40),
            "update-folders-check", "다시 확인");
        dialog = AccessibleDialog(owner, "런처 업데이트 폴더 권한", SettingsPanel(detail, manual), feedback, close, copy, save, check, elevate);
        _updateFoldersDialog = dialog;
        dialog.Closed += (_, _) => _updateFoldersDialog = null;
        dialog.Show(owner);

        async void Save(object? sender, RoutedEventArgs args)
        {
            saving = true;
            save.IsEnabled = false;
            try
            {
                LauncherUpdateStartup.CheckRepairScope();
                var result = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = "관리자에게 전달할 파일 저장 위치"
                });
                if (result.SingleOrDefault()?.TryGetLocalPath() is not { } destination) return;
                var folder = Path.Combine(destination, "launcher-folder-repair-" + Guid.NewGuid().ToString("N")[..8]);
                LauncherSlotPaths.WritableTree(folder);
                RuntimeDataPolicy.CheckLinks(destination);
                Directory.CreateDirectory(folder);
                var encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
                await SaveNewAsync(WindowsUpdateFolderAction.ScriptName, WindowsUpdateFolderAction.BoundScript(root, sid));
                await SaveNewAsync(WindowsUpdateFolderAction.InstructionsName,
                    $"업데이트 폴더 {root}\r\n실행 계정 {account} ({sid})\r\n\r\n" +
                    "관리자는 스크립트와 대상 폴더를 확인한 후 관리자 PowerShell에서 실행하세요.\r\n" +
                    WindowsUpdateFolderAction.SavedScriptCommand(folder) + "\r\n" +
                    "결과가 ✅이면 런처에서 [다시 확인]을 누르세요.\r\n");
                savedFolder = folder;
                ShowManual("조치 파일을 저장했습니다.");

                async Task SaveNewAsync(string name, string content)
                {
                    await using var stream = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await using var writer = new StreamWriter(stream, encoding);
                    await writer.WriteAsync(content);
                }
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { feedback.Text = "조치 파일을 저장할 수 없습니다. 저장 위치와 업데이트 폴더를 확인해 주세요."; }
            finally
            {
                saving = false;
                save.IsEnabled = LauncherUpdateStartup.FolderFailures.Length != 0;
            }
        }

        async void Repair(object? sender, RoutedEventArgs args)
        {
            SetActions(false);
            try
            {
                LauncherUpdateStartup.CheckRepairScope();
                ShowManual("Windows PowerShell 관리자 승인을 기다리는 중입니다.");
                var result = await WindowsUpdateFolderAction.ElevateAsync(root, sid);
                if (result == WindowsUpdateFolderAction.Cancelled)
                {
                    ShowManual("관리자 승인이 취소됐습니다. 자격을 입력할 수 없으면 조치 파일을 사용하세요.");
                    return;
                }
                if (result == WindowsUpdateFolderAction.TimedOut)
                {
                    ShowManual("관리자 확인 시간이 지났습니다. 승인 창이 보이지 않으면 조치 파일을 사용하세요.");
                    return;
                }
                await Recheck(result != 0);
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error) || error is System.ComponentModel.Win32Exception)
            { ShowManual("관리자 PowerShell을 열거나 권한을 수정할 수 없습니다."); }
            finally { SetActions(LauncherUpdateStartup.FolderFailures.Length != 0); }
        }

        async Task Recheck(bool repairFailed = false)
        {
            SetActions(false);
            try
            {
                var (folders, ready) = await LauncherUpdateStartup.RecheckWindowsFoldersAsync();
                if (folders.Length == 0)
                {
                    manual.IsVisible = false;
                    detail.Text = $"폴더 {root}";
                    feedback.Text = ready ? (repairFailed ? "폴더 권한을 확인했습니다." : "✅ 권한을 확인했습니다. 런처 새 버전을 확인합니다.") :
                        "폴더 권한을 확인했습니다. 런처를 다시 열어 업데이트를 확인해 주세요.";
                    if (ready) LauncherUpdateStartup.BeginStaging();
                }
                else
                {
                    detail.Text = LauncherUpdateFolderFailure.Format(folders);
                    ShowManual(repairFailed ? "❌ 권한을 수정할 수 없습니다. 표시된 권한을 관리자에게 확인해 주세요." :
                        "❌ 확인이 필요한 폴더 권한이 있습니다.");
                }
            }
            catch (Exception error) when (LauncherUpdateStartup.Expected(error))
            { feedback.Text = "폴더 권한을 다시 확인할 수 없습니다."; }
            finally { SetActions(LauncherUpdateStartup.FolderFailures.Length != 0); }
        }

        void SetActions(bool enabled)
        {
            elevate.IsEnabled = check.IsEnabled = enabled;
            save.IsEnabled = !saving && LauncherUpdateStartup.FolderFailures.Length != 0;
        }

        void ShowManual(string message)
        {
            feedback.Text = message;
            manual.Text = (savedFolder is null
                    ? "[관리자용 조치 파일 저장]을 눌러 저장 위치를 선택하세요. 관리자 PowerShell에서 저장한 폴더를 연 뒤 실행하세요."
                    : $"저장 위치 {savedFolder}\n관리자 PowerShell에서 실행하세요.") +
                "\n" + WindowsUpdateFolderAction.SavedScriptCommand(savedFolder);
            manual.IsVisible = true;
        }
    }
}
