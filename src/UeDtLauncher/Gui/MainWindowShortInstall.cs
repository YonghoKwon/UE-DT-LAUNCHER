using Avalonia.Controls;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    internal async Task<PortableInstallLocation.ShortInstall?> ChooseShortInstallAsync(LauncherUiOperationContext context,
        LauncherConfig source, InstallPathLengthException error, CancellationToken token)
    {
        if (!IsPresentationVisible) return null;
        var display = _config;
        var configPath = ConfigPath;
        var manifest = error.VerifiedManifest!;
        var location = await PortableInstallLocation.ReadAsync(configPath, display, context, token);
        var remembered = await Task.Run(() => location.TryPrepareRememberedShortInstall(source, manifest), token);
        if (remembered is not null) return await ConfirmAsync(remembered);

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
        var label = Txt("추천 폴더", LauncherVisualTokens.FontBody, true);
        var space = Muted("", LauncherVisualTokens.FontCaption);
        UpdateFolder("추천 폴더");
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
                UpdateFolder("선택한 폴더");
                status.Text = "";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (PortableInstallLocation.IsShortInstallError(ex))
            {
                selected = null;
                UpdateFolder("선택한 폴더");
                status.Text = PortableInstallLocation.ShortInstallError(ex);
            }
            finally
            {
                if (dialog!.IsVisible) { button.IsEnabled = true; install.IsEnabled = selected is not null; }
            }
        }, 40), "short-install-pick", "다른 폴더 고르기");
        if (!IsPresentationVisible || _windowClosed) return null;
        dialog = AccessibleDialog(owner, "짧은 설치 폴더 선택", SettingsPanel(
            Txt(PortableInstallLocation.LongInstallMessage, LauncherVisualTokens.FontBody, true),
            Muted(error.ShortCause, LauncherVisualTokens.FontCaption), label, path, space,
            Muted("설치된 다른 앱은 옮기지 않습니다.", LauncherVisualTokens.FontCaption), status),
            cancel, pick, install);
        using (token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close())))
            await dialog.ShowDialog(owner);
        token.ThrowIfCancellationRequested();
        if (accepted is null) return null;
        return await ConfirmAsync(accepted);

        void UpdateFolder(string heading)
        {
            label.Text = heading;
            label.IsVisible = path.IsVisible = space.IsVisible = selected is not null;
            path.Text = selected?.Destination.InstallDirectory;
            space.Text = selected is null ? "" : string.Join("\n", selected.Space.Select(volume =>
                $"{volume.Label} · 남은 공간 {DiskSpace.FormatBytes(volume.AvailableBytes)} · 필요한 공간 {DiskSpace.FormatBytes(volume.RequiredBytes)}"));
        }

        async Task<PortableInstallLocation.ShortInstall> ConfirmAsync(PortableInstallLocation.ShortInstall choice)
        {
            token.ThrowIfCancellationRequested();
            if (_windowClosed || !ReferenceEquals(_config, display) || ConfigPath != configPath || CaptureUiOperation() != context)
                throw new InvalidOperationException("프로젝트나 설정이 바뀌었습니다. 다시 확인해 주세요.");
            await Task.Run(() => location.ConfirmShortInstallAsync(choice, token), token);
            PortableInstallLocations.Set(display, choice.Key, choice.Location);
            InvalidateProjectStorage();
            return choice;
        }
    }
}
