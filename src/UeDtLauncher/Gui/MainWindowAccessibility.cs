using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace UeDtLauncher.Gui;
public sealed partial class MainWindow
{
    private readonly List<Window> _openDialogs=[];
    private void RefreshOpenDialogs()
    {
        foreach(var dialog in _openDialogs)
        {
            dialog.Background=PageBrush;
            dialog.RequestedThemeVariant=PresentationWindow.RequestedThemeVariant;
            dialog.Classes.Set("high-contrast",HighContrast);
            foreach (var card in dialog.GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("dialog-card")))
            {
                card.Background = SurfaceBrush;
                card.BorderBrush = LauncherVisualTokens.Brush(LauncherVisualTokens.BorderColor(IsDeveloper, HighContrast));
            }
            foreach(var text in dialog.GetVisualDescendants().OfType<TextBlock>())text.Foreground=Fg();
            foreach(var box in dialog.GetVisualDescendants().OfType<TextBox>()){box.Foreground=Fg();box.Background=SurfaceBrush;}
            foreach(var combo in dialog.GetVisualDescendants().OfType<ComboBox>()){combo.Foreground=Fg();combo.Background=SurfaceBrush;}
            foreach(var check in dialog.GetVisualDescendants().OfType<CheckBox>())check.Foreground=Fg();
            foreach(var button in dialog.GetVisualDescendants().OfType<Button>())
            {
                // Switching accessibility palettes must not blend through a low-contrast color.
                button.Transitions=null;
                var primary=button.Classes.Contains("launcher-primary-action");
                button.Foreground=HighContrast||primary?Brushes.White:Fg();
                button.Background=HighContrast?Brushes.Black:primary?LauncherVisualTokens.Brush(LauncherVisualTokens.Accent):SurfaceBrush;
                // An OS contrast change does not raise GotFocus again on the focused button.
                button.BorderBrush=button.IsKeyboardFocusWithin
                    ? HighContrast?Brushes.Yellow:LauncherVisualTokens.Brush(IsDeveloper?LauncherVisualTokens.DarkFocusAccent:LauncherVisualTokens.Accent)
                    : HighContrast?Brushes.White:LauncherVisualTokens.Border(IsDeveloper);
                button.BorderThickness=new Thickness(button.IsKeyboardFocusWithin?3:1);
                foreach(var text in button.GetVisualDescendants().OfType<TextBlock>())text.Foreground=button.Foreground;
            }
        }
    }
    private Border DialogCard(Control child)
    {
        var card = Card(child);
        card.Classes.Add("dialog-card");
        return card;
    }
    private Window AccessibleDialog(string title,Control body,Button cancel,params Button[] actions) =>
        AccessibleDialog(PresentationWindow,title,body,cancel,actions);

    private Window AccessibleDialog(Window? owner,string title,Control body,Button cancel,params Button[] actions) =>
        AccessibleDialog(owner, title, body, null, cancel, actions);

    private Window AccessibleDialog(Window? owner,string title,Control body,TextBlock? feedback,Button cancel,params Button[] actions) =>
        CreateAccessibleDialog(owner, title, body, feedback, cancel, scrollBody: true, actions);

    private Window CreateAccessibleDialog(Window? owner, string title, Control body, TextBlock? feedback,
        Button cancel, bool scrollBody, params Button[] actions)
    {
        var origin=owner?.FocusManager?.GetFocusedElement() as Control;
        var originId=origin is null?null:AutomationProperties.GetAutomationId(origin);
        var dialog=new Window();
        var screen=(owner is null ? null : owner.Screens.ScreenFromWindow(owner))??dialog.Screens.Primary;
        var maxWidth=(screen?.WorkingArea.Width??1200)/(screen?.Scaling??1)-32;
        var maxHeight=(screen?.WorkingArea.Height??800)/(screen?.Scaling??1)-(scrollBody ? 80 : 48);
        dialog.Title=title;
        dialog.Width=Math.Min(640,maxWidth);
        dialog.Height=Math.Min(540,maxHeight);
        dialog.MinWidth=Math.Min(360,maxWidth);
        dialog.MinHeight=Math.Min(240,maxHeight);
        dialog.WindowStartupLocation=owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        dialog.Background=PageBrush;
        dialog.RequestedThemeVariant=PresentationWindow.RequestedThemeVariant;
        if(HighContrast)dialog.Classes.Add("high-contrast");
        _openDialogs.Add(dialog);
        cancel.IsCancel=true; cancel.IsDefault=false; foreach(var button in actions)button.IsDefault=false;
        var root=new Grid {RowDefinitions=new(feedback is null ? "Auto,*,Auto" : "Auto,*,Auto,Auto"),
            RowSpacing=scrollBody ? 16 : 6, Margin=new Thickness(scrollBody ? 20 : 12)};
        KeyboardNavigation.SetTabNavigation(root,KeyboardNavigationMode.Cycle);
        root.Children.Add(Txt(title,20,true));
        var content = scrollBody
            ? new ScrollViewer { Content = body, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
            : body;
        root.Children.Add(AtRow(Identify(content, "dialog-body", "대화상자 내용"), 1));
        var footer=new WrapPanel {Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        foreach(var button in new[]{cancel}.Concat(actions)){button.Margin=new Thickness(8,4,0,0);footer.Children.Add(button);}
        if (feedback is not null)
        {
            if (!scrollBody) ShowFeedbackWhenPopulated(feedback);
            root.Children.Add(AtRow(feedback, 2));
        }
        root.Children.Add(AtRow(footer, feedback is null ? 2 : 3));dialog.Content=root;
        dialog.Opened+=(_,_)=>Dispatcher.UIThread.Post(()=>cancel.Focus(NavigationMethod.Tab));
        dialog.Closed+=(_,_)=>
        {
            _openDialogs.Remove(dialog);
            Dispatcher.UIThread.Post(()=>
            {
                if(owner?.IsVisible == true)
                    (owner==PresentationWindow?FindFocusTarget(originId):origin)?.Focus(NavigationMethod.Tab);
            });
        };
        return dialog;
    }

    internal static void ShowFeedbackWhenPopulated(TextBlock feedback)
    {
        feedback.IsVisible = !string.IsNullOrEmpty(feedback.Text);
        feedback.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBlock.TextProperty) feedback.IsVisible = !string.IsNullOrEmpty(feedback.Text);
        };
    }
    private async Task<bool> ShowConfirmationAsync(string title, Control body, string actionLabel,
        string cancelLabel = "취소", bool allowHidden = false, Window? ownerOverride = null)
    {
        if (_releasePresentation && !IsPresentationVisible && !allowHidden) return false;
        var owner = ownerOverride ?? (allowHidden && !IsPresentationVisible ? null : PresentationWindow);
        Window? dialog = null;
        var confirmed = false;
        var cancel = Identify(SecondaryButton(cancelLabel, (_, _) => dialog!.Close(), 40), "dialog-cancel", cancelLabel);
        var accept = Identify(PrimaryButton(actionLabel, (_, _) =>
        {
            confirmed = true;
            dialog!.Close();
        }, 40), "dialog-confirm", actionLabel);
        dialog = AccessibleDialog(owner, title, body, cancel, accept);
        if (owner is not null)
        {
            await dialog.ShowDialog(owner);
            return confirmed;
        }
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        dialog.Closed += (_, _) => closed.TrySetResult();
        dialog.Show();
        await closed.Task;
        return confirmed;
    }
    internal Window ShowEnterpriseSettings(bool developer) => developer ? ShowDeveloperSettings() : ShowGeneralSettings();

    private Window ShowDeveloperSettings()
    {
        var openedWith = _preferences;
        var scale=Identify(new ComboBox {ItemsSource=new[]{"100%","125%","150%","200%"},SelectedIndex=Array.IndexOf(LauncherUiPreferences.SupportedScales,_preferences.TextScale),MinHeight=40,FontSize=14*_preferences.TextScale},"text-scale","글자 크기");
        var contrast=Identify(new CheckBox {Content="앱 고대비 사용",IsChecked=_preferences.HighContrast,Foreground=Fg(),FontSize=14*_preferences.TextScale},"high-contrast","앱 고대비 사용");
        var (keepInTray, trayInterval, autoApply) = TrayPreferenceControls();
        var body=new StackPanel {Spacing=16,Children={Txt("화면 접근성",18,true),Muted("글자 크기",14),scale,contrast,Muted("운영체제에서 고대비를 요청하면 앱 설정과 관계없이 고대비로 표시합니다.",13),
            KeyValue("프로젝트",_selectedProject.DisplayName),KeyValue("설치 버전",ReadInstalledVersion()??"미설치")}};
        body.Children.Add(DeveloperKeyValue("설정 파일",ConfigPath));body.Children.Add(DeveloperKeyValue("선택",_config.Environment+" / "+_config.Channel));
        body.Children.Add(keepInTray);
        body.Children.Add(Txt("확인 주기", LauncherVisualTokens.FontBody, true));
        body.Children.Add(trayInterval);
        body.Children.Add(autoApply);
        Window? dialog=null;
        var info = SettingsPanel(
            Identify(Txt(LauncherSubtitle, LauncherVisualTokens.FontBody, true), "launcher-info-subtitle", LauncherSubtitle),
            KeyValue("런처 버전", LauncherDisplayVersion));
        var doctorFeedback = CopyFeedback("developer-settings-update-feedback");
        if (LauncherUpdateDiagnosticButton(() => dialog, doctorFeedback) is { } doctor)
        {
            info.Children.Add(doctor);
            info.Children.Add(doctorFeedback);
        }
        var updateFolders = UpdateFoldersButton(() => dialog);
        void RefreshUpdateFolders() => Dispatcher.UIThread.Post(() =>
            updateFolders.IsVisible = LauncherUpdateStartup.FolderFailures.Length != 0);
        updateFolders.IsVisible = LauncherUpdateStartup.FolderFailures.Length != 0;
        info.Children.Add(updateFolders);
        body.Children.Add(Identify(ScaleHeader(new Expander
        {
            Header = "정보",
            IsExpanded = true,
            Content = info
        }), "developer-settings-info", "정보"));
        if (InstalledAppsSettings(() => dialog!) is { } installedApps) body.Children.Add(installedApps);
        if (OperatingSystem.IsWindows() && InstallLocationSettings(() => dialog!) is { } location)
            body.Children.Add(DialogCard(location));
        body.Children.Add(EnterpriseButton("지원 로그 ZIP 저장","settings-export",(_,_)=>ExportLogsZip(),tracked:false));
        body.Children.Add(EnterpriseButton("연결·준비 상태 점검","settings-readiness",(_,_)=>ShowReadinessDialog(),tracked:false));
        if (LauncherUpdateStartup.Notice() is { } launcherNotice) body.Children.Add(Muted(launcherNotice, 12));
        else if (_config.SelfUpdate?.Enabled == true ||
                 File.Exists(Path.Combine(LauncherUpdateStartup.BaseDirectory, "self-update-pending.json")))
            body.Children.Add(Muted(LauncherBuildInfo.UpdateNotice, 12));
        if (PortableUninstallSettings(() => dialog!) is { } uninstallSection) body.Children.Add(uninstallSection);
        var close=Identify(SecondaryButton("닫기",(_,_)=>dialog!.Close(),40),"dialog-cancel","닫기");
        var apply=Identify(PrimaryButton("적용",async (sender,_)=>
        {
            var index=Math.Clamp(scale.SelectedIndex,0,3);
            if(sender is Button source)source.IsEnabled=false;
            try
            {
                await SaveDisplayPreferencesAsync(openedWith, index, contrast.IsChecked == true,
                    keepInTray.IsChecked == true, LauncherUiPreferences.TrayCheckIntervals[Math.Max(0, trayInterval.SelectedIndex)],
                    autoApply.IsVisible ? autoApply.IsChecked == true : null);
                dialog!.Close(); Build(); RefreshOpenDialogs(); RecordDisplayDiagnostic();
            }
            catch(Exception ex){RecordDeveloperHistory("화면 설정", "저장", LauncherHistoryResult.Failed);MarkError(ex,"화면 설정 저장 실패");}
            finally {if(sender is Button sourceButton)sourceButton.IsEnabled=true;}
        },40),"dialog-confirm","화면 설정 적용");
        dialog=AccessibleDialog("개발자 설정",body,close,apply);
        LauncherUpdateStartup.StatusChanged += RefreshUpdateFolders;
        dialog.Closed += (_, _) => LauncherUpdateStartup.StatusChanged -= RefreshUpdateFolders;
        dialog.Show(PresentationWindow);
        return dialog;
    }
    private void ShowEnterpriseError(string title,string message)
    {
        if (_releasePresentation && !IsPresentationVisible) return;
        var retry=_presentation.Retry;
        var supportId = _presentation.SupportId;
        var feedback = CopyFeedback("dialog-copy-feedback");
        Window? dialog=null;
        var close=Identify(SecondaryButton("닫기",(_,_)=>dialog!.Close(),40),"dialog-cancel","닫기");
        var again=Identify(SecondaryButton("다시 시도",async (_,_)=>{dialog!.Close();if(retry is not null&&ReferenceEquals(retry,_presentation.Retry))await RetryCurrentAsync();else await RefreshInstallStatusAsync();},40),"dialog-retry","같은 작업 다시 시도");
        var copy = Identify(SecondaryButton("지원 ID 복사",
            async (_, _) => await CopySupportTextAsync(dialog!.Clipboard, feedback, supportId!, "지원 ID를"), 40),
            "copy-support-id", "지원 ID 복사");
        copy.IsVisible = LauncherUiError.IsSupportTag(supportId);
        dialog = AccessibleDialog(PresentationWindow, title, Txt(message, 14, false), feedback, close, copy, again);
        dialog.Show(PresentationWindow);
    }
    private static int SemanticTabIndex(string id) => id switch
    {
        "project-search"=>10,"clear-project-search"=>11,"project-list" or "compact-project"=>20,"catalog-refresh"=>21,
        "filter-환경"=>30,"filter-채널"=>31,"filter-버전 정책"=>32,"filter-exact-version" or "filter-요청 버전"=>33,
        "primary-action"=>40,"update"=>41,"status-check" or "card-refresh"=>42,
        "install-location" or "card-install-location"=>43,"maintenance"=>50,"repair"=>51,"rollback"=>52,
        "cache-clear"=>53,"backup-cleanup"=>54,"open-folder"=>55,"export-logs"=>56,"details-tabs"=>60,
        "release-help"=>50,"retry-operation"=>43,"action-details"=>44,"operation-log"=>80,"settings"=>90,_=>70
    };
}
