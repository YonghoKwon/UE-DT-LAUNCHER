using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private async Task<PortableInstallLocation.ShortInstall?> ChooseShortInstallAsync(LauncherUiOperationContext context,
        LauncherConfig source, InstallPathLengthException error, CancellationToken token)
    {
        if (!IsPresentationVisible) return null;
        var display = _config;
        var configPath = ConfigPath;
        var manifest = error.VerifiedManifest!;
        var location = await PortableInstallLocation.ReadAsync(configPath, display, context, token);
        var (selected, reason) = await Task.Run<(PortableInstallLocation.ShortInstall?, string)>(() =>
        {
            var failures = new List<string>();
            foreach (var root in location.ShortInstallRoots(source))
            {
                token.ThrowIfCancellationRequested();
                try { return (location.PrepareShortInstall(source, manifest, root), string.Empty); }
                catch (Exception ex) when (PortableInstallLocation.IsShortInstallError(ex))
                { failures.Add(PortableInstallLocation.ShortInstallError(ex)); }
            }
            return (null, string.Join("\n", failures.Distinct()));
        }, token);

        var status = Muted(reason.Length == 0 && selected is null ? "쓸 수 있는 짧은 폴더가 없습니다." : reason,
            LauncherVisualTokens.FontBody);
        var path = new SelectableTextBlock
        {
            Text = selected?.Destination.InstallDirectory, TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        var owner = PresentationWindow;
        Window? dialog = null;
        PortableInstallLocation.ShortInstall? accepted = null;
        var cancel = Identify(SecondaryButton("취소", (_, _) => dialog!.Close(), 40), "short-install-cancel", "취소");
        var install = Identify(PrimaryButton("이 폴더로 설치", (_, _) =>
        {
            accepted = selected;
            dialog!.Close();
        }, 40), "short-install-accept", "이 폴더로 설치");
        install.IsEnabled = selected is not null;
        var pick = Identify(SecondaryButton("다른 폴더 고르기", async (sender, _) =>
        {
            var button = (Button)sender!;
            button.IsEnabled = install.IsEnabled = false;
            try
            {
                var root = await PickInstallDirectoryAsync(dialog!);
                if (root is null || !dialog!.IsVisible) return;
                selected = await Task.Run(() => location.PrepareShortInstall(source, manifest, root), token);
                path.Text = selected.Destination.InstallDirectory;
                status.Text = "";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (PortableInstallLocation.IsShortInstallError(ex))
            {
                selected = null;
                path.Text = "";
                status.Text = PortableInstallLocation.ShortInstallError(ex);
            }
            finally
            {
                if (dialog!.IsVisible) { button.IsEnabled = true; install.IsEnabled = selected is not null; }
            }
        }, 40), "short-install-pick", "다른 폴더 고르기");
        if (!IsPresentationVisible || _windowClosed) return null;
        dialog = AccessibleDialog(owner, "짧은 설치 폴더 선택", SettingsPanel(
            Txt(PortableInstallLocation.LongInstallMessage, LauncherVisualTokens.FontBody, true), path, status),
            cancel, pick, install);
        using (token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close())))
            await dialog.ShowDialog(owner);
        token.ThrowIfCancellationRequested();
        if (accepted is null) return null;
        if (_windowClosed || !ReferenceEquals(_config, display) || ConfigPath != configPath || CaptureUiOperation() != context)
            throw new InvalidOperationException("프로젝트나 설정이 바뀌었습니다. 다시 확인해 주세요.");
        await Task.Run(() => location.ConfirmShortInstallAsync(accepted, token), token);
        PortableInstallLocations.Set(display, accepted.Key, accepted.Location);
        InvalidateProjectStorage();
        return accepted;
    }
}
