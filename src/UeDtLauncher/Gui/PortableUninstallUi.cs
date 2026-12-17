using System.Diagnostics;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

[SupportedOSPlatform("windows")]
internal static class PortableUninstallUi
{
    internal sealed record WorkerLaunch(PortableUninstall.Handoff Handoff, string HelperDirectory, long HelperBytes,
        Func<bool> OnWindowOpened, Func<PortableUninstall.UninstallOutcome> Execute);

    internal static int RunWorkerWindow(PortableUninstall.Handoff handoff, string helperDirectory, long helperBytes,
        Func<bool> onWindowOpened, Func<PortableUninstall.UninstallOutcome> execute)
    {
        var exitCode = Program.UninstallRefused;
        Program.BuildAvaloniaApp()
            .AfterSetup(builder =>
            {
                var app = (App)builder.Instance!;
                app.UninstallWorker = new(handoff, helperDirectory, helperBytes, onWindowOpened, () =>
                {
                    var outcome = execute();
                    exitCode = outcome.ExitCode;
                    return outcome;
                });
            })
            .StartWithClassicDesktopLifetime([]);
        return exitCode;
    }

    internal static void StartStandalone(IClassicDesktopStyleApplicationLifetime desktop, string[] args)
    {
        var running = Environment.ProcessPath ?? throw new IOException("실행 파일 경로를 확인할 수 없습니다.");
        var slot = LauncherSlotPaths.Find(Path.GetDirectoryName(running)!);
        var executable = Path.GetFullPath(Program.GetOptionValue(args, "--launcher") ??
            (slot is null ? running : Path.Combine(slot.Bootstrap, Path.GetFileName(running))));
        var config = Path.GetFullPath(Program.GetOptionValue(args, "--config") ?? Program.DefaultUninstallConfig(executable));
        var preferences = LauncherUiPreferences.Load(LauncherUiPreferences.DefaultPath);
        var window = CreateConfirmationWindow(config, executable, running, preferences,
            extraBlockProvider: null, currentHelperDirectory: null,
            onHandedOff: () => desktop.Shutdown(Program.UninstallHandedOff),
            onCompletedOutcome: outcome => ShowResultWindow(desktop, outcome, preferences));
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    internal static void StartWorker(IClassicDesktopStyleApplicationLifetime desktop, WorkerLaunch launch)
    {
        var preferences = LauncherUiPreferences.Load(LauncherUiPreferences.DefaultPath);
        var window = CreateResultWindow(desktop, initialOutcome: null, launch, preferences);
        desktop.MainWindow = window;
        desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
    }

    internal static Window CreateConfirmationWindow(string configuration, string executable, string? runningExecutable,
        LauncherUiPreferences preferences, Func<string?>? extraBlockProvider, string? currentHelperDirectory,
        Action onHandedOff, Action<PortableUninstall.UninstallOutcome> onCompletedOutcome,
        Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot>? readerOverride = null,
        Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome>? executorOverride = null,
        Func<Window, UninstallPlan, UninstallSummary, LauncherUiPreferences, Task<bool>>? confirmOverride = null,
        WindowsUninstallAccount? windowsAccount = null)
    {
        var scale = preferences.TextScale;
        var dark = LauncherBuildInfo.Edition == LauncherEdition.Developer || preferences.HighContrast;
        var highContrast = preferences.HighContrast;
        var session = new PortableUninstallSession(
            readerOverride ?? ((options, token) =>
                PortableUninstallSession.ReadSnapshot(configuration, executable, options, token,
                    windowsAccount: windowsAccount, runningExecutable: runningExecutable, extraBlockProvider: extraBlockProvider)),
            executorOverride ?? ((plan, token) =>
                PortableUninstall.StartFromGui(plan, token, windowsAccount, currentHelperDirectory, legacyRechecked: readerOverride is null)),
            approvalReader: readerOverride is null ? (plan, token) =>
                PortableUninstallSession.ReadSnapshot(configuration, executable, plan.Options, token,
                    windowsAccount: windowsAccount, runningExecutable: runningExecutable, extraBlockProvider: extraBlockProvider, approved: plan) : null);

        var window = new Window
        {
            Title = "런처 제거",
            Icon = LauncherArtwork.WindowIcon(),
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Background = LauncherVisualTokens.Brush(LauncherVisualTokens.PageColor(dark, highContrast)),
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        SizeWindow(window, 680, 640);

        var fg = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkText : LauncherVisualTokens.LightText);
        var mutedFg = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkMutedText : LauncherVisualTokens.LightMutedText);
        var surface = LauncherVisualTokens.Brush(LauncherVisualTokens.SurfaceColor(dark, highContrast));
        var border = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkBorder : LauncherVisualTokens.LightBorder);

        TextBlock Text(string text, double size, bool bold = false, IBrush? brush = null) => new()
        {
            Text = text,
            FontSize = size * scale,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = brush ?? fg,
            TextWrapping = TextWrapping.Wrap
        };

        Border Card(Control child, IBrush? background = null, IBrush? stroke = null) => new()
        {
            Background = background ?? surface,
            BorderBrush = stroke ?? border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusCard),
            Padding = new Thickness(LauncherVisualTokens.SpaceMd),
            Child = child
        };

        var statusBanner = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        var progress = new ProgressBar { IsIndeterminate = true, Height = 6, IsVisible = false };
        var statusText = Identify(Text("제거 계획을 계산하는 중입니다...", LauncherVisualTokens.FontBody, true),
            "uninstall-status", "제거 계획 상태");
        statusBanner.Children.Add(statusText);
        statusBanner.Children.Add(progress);

        var noticeText = Identify(Text("", LauncherVisualTokens.FontBody, true,
            LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)), "uninstall-notice", "계획 변경 안내");
        var noticeCard = Card(noticeText,
            dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.WarningSoft),
            LauncherVisualTokens.Brush(LauncherVisualTokens.Warning));
        noticeCard.IsVisible = false;

        var summaryContent = new StackPanel { Spacing = 4 };
        var dynamicContent = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        var detailsExpander = Identify(new Expander
        {
            Header = "자세히",
            FontSize = LauncherVisualTokens.FontBody * scale,
            ContentTransition = null,
            Padding = new Thickness(0),
            IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = dynamicContent
            }
        }, "uninstall-details-expander", "자세히");

        var removeApps = Identify(new CheckBox
        {
            Content = "설치된 3D 앱도 삭제",
            IsChecked = false,
            Foreground = fg,
            FontSize = LauncherVisualTokens.FontBody * scale
        }, "uninstall-remove-apps", "설치된 3D 앱도 삭제");

        var appNoticeText = Identify(Text("", LauncherVisualTokens.FontCaption, false,
            LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)), "uninstall-app-notice", "3D 앱 공유 폴더 안내");
        var appNoticeCard = Card(appNoticeText,
            dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.WarningSoft),
            LauncherVisualTokens.Brush(LauncherVisualTokens.Warning));
        appNoticeCard.IsVisible = false;

        var removeSupportLogs = Identify(new CheckBox
        {
            Content = "확인·지원 로그도 삭제",
            IsChecked = false,
            Foreground = fg,
            FontSize = LauncherVisualTokens.FontBody * scale
        }, "uninstall-remove-support-logs", "확인·지원 로그도 삭제");

        var optionsCard = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                Text("추가 삭제 선택 (기본으로 남깁니다)", LauncherVisualTokens.FontBody, true),
                new WrapPanel { Children = { removeApps, removeSupportLogs } },
                appNoticeCard
            }
        };
        removeApps.Margin = new Thickness(0, 0, 16, 0);

        var feedback = Identify(Text("", LauncherVisualTokens.FontCaption, false, mutedFg),
            "uninstall-feedback", "작업 안내");
        MainWindow.ShowFeedbackWhenPopulated(feedback);

        var closeButton = Identify(ActionButton("닫기", scale, fg, surface, border, (_, _) => window.Close(), isCancel: true),
            "uninstall-cancel", "닫기");
        var recheckButton = Identify(ActionButton("다시 확인", scale, fg, surface, border, async (_, _) =>
        {
            try { await session.RecalculateAsync(); }
            catch (Exception error) { feedback.Text = "계획 확인 중 오류가 발생했습니다: " + error.Message; }
        }), "uninstall-recheck", "다시 확인");
        var removeButton = Identify(DangerButton("런처 제거", scale, async (_, _) =>
        {
            try
            {
                if (!session.CanRemove || session.CurrentPlan is not { } current) return;
                var summary = PortableUninstallSession.Summarize(current, session.CurrentApps);
                var askConfirm = confirmOverride ?? ShowSecondConfirmationAsync;
                if (!await askConfirm(window, current, summary, preferences)) return;
                var outcome = await session.ConfirmAndExecuteAsync();
                if (outcome is null) return;
                if (outcome.ExitCode == Program.UninstallHandedOff)
                {
                    window.Close();
                    onHandedOff();
                    return;
                }
                // Show result window and swap MainWindow BEFORE closing the confirmation window.
                onCompletedOutcome(outcome);
                window.Close();
            }
            catch (Exception error)
            {
                feedback.Text = "제거 실행 중 오류가 발생했습니다: " + error.Message;
            }
        }), "uninstall-confirm", "런처 제거");
        removeButton.IsDefault = false;
        removeButton.IsEnabled = false;

        var syncingChecks = false;
        var hasPresentedPlan = false;
        removeApps.IsCheckedChanged += async (_, _) =>
        {
            if (syncingChecks) return;
            try { await session.SetOptionsAsync(removeApps.IsChecked == true, removeSupportLogs.IsChecked == true); }
            catch (Exception error) { feedback.Text = "계획 계산 중 오류가 발생했습니다: " + error.Message; }
        };
        removeSupportLogs.IsCheckedChanged += async (_, _) =>
        {
            if (syncingChecks) return;
            try { await session.SetOptionsAsync(removeApps.IsChecked == true, removeSupportLogs.IsChecked == true); }
            catch (Exception error) { feedback.Text = "계획 계산 중 오류가 발생했습니다: " + error.Message; }
        };

        void RefreshUi()
        {
            progress.IsVisible = session.IsCalculating || session.IsExecuting;
            removeButton.IsEnabled = session.CanRemove;
            recheckButton.IsEnabled = !session.IsExecuting;
            removeApps.IsEnabled = !session.IsExecuting && session.Issue is null;
            removeSupportLogs.IsEnabled = !session.IsExecuting && session.Issue is null;
            closeButton.IsEnabled = !session.IsExecuting;

            syncingChecks = true;
            removeApps.IsChecked = session.RemoveApps;
            removeSupportLogs.IsChecked = session.RemoveSupportLogs;
            syncingChecks = false;

            if (!string.IsNullOrWhiteSpace(session.Notice))
            {
                noticeText.Text = session.Notice;
                noticeCard.IsVisible = true;
            }
            else noticeCard.IsVisible = false;

            dynamicContent.Children.Clear();
            summaryContent.Children.Clear();
            detailsExpander.IsVisible = false;
            optionsCard.IsVisible = false;

            if (session.IsExecuting)
            {
                statusText.Text = "제거 계획을 다시 확인하고 실행을 준비하는 중입니다...";
                return;
            }
            if (session.IsCalculating)
            {
                statusText.Text = "제거 계획을 계산하는 중입니다...";
                appNoticeCard.IsVisible = false;
                return;
            }
            if (session.Issue is { } issue)
            {
                statusText.Text = issue.Title;
                optionsCard.IsVisible = false;
                var panel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
                summaryContent.Children.Add(Text(issue.Reason, LauncherVisualTokens.FontBody, true));
                summaryContent.Children.Add(Text(issue.NextSteps, LauncherVisualTokens.FontBody));
                if (!string.IsNullOrWhiteSpace(issue.Path))
                {
                    panel.Children.Add(ReadOnlyPathBox(issue.Path, scale, "uninstall-issue-path", "확인 경로"));
                    detailsExpander.Header = "자세히 · 확인 경로";
                    detailsExpander.IsVisible = true;
                    dynamicContent.Children.Add(panel);
                }
                return;
            }
            if (session.CurrentPlan is not { } plan)
            {
                statusText.Text = "제거 계획을 확인할 수 없습니다.";
                return;
            }

            optionsCard.IsVisible = true;
            hasPresentedPlan = true;
            var summary = PortableUninstallSession.Summarize(plan, session.CurrentApps);

            if (plan.AppNotice is { Length: > 0 } appNotice)
            {
                appNoticeText.Text = appNotice;
                appNoticeCard.IsVisible = true;
            }
            else appNoticeCard.IsVisible = false;

            if (plan.Blocks.Length > 0)
            {
                statusText.Text = "제거 차단 · 해결 후 다시 확인";
                var reasons = plan.Blocks.Select(RemovalDialogText.BlockReason).Distinct();
                summaryContent.Children.Add(ReadOnlyPathBox(string.Join("\n", reasons), scale,
                    "uninstall-blocks", "제거 차단 사유"));
                var blockPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
                blockPanel.Children.Add(Text("시작할 수 없는 이유", LauncherVisualTokens.FontBody, true,
                    LauncherVisualTokens.Brush(LauncherVisualTokens.Danger)));
                blockPanel.Children.Add(ReadOnlyPathBox(string.Join(Environment.NewLine, plan.Blocks), scale,
                    "uninstall-block-paths", "제거 차단 사유와 경로"));
                dynamicContent.Children.Add(Card(blockPanel,
                    dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.DangerSoft),
                    LauncherVisualTokens.Brush(LauncherVisualTokens.Danger)));
            }
            else
            {
                statusText.Text = "제거할 항목을 확인해 주세요.";
            }

            // Summary: Remove
            var removePanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceXs };
            var removeSizeText = PortableUninstallSession.FormatBytes(summary.RemoveKnownBytes) +
                (summary.RemoveHasUnknownSize ? " 이상" : "");
            var removeHeader = $"지울 항목 · 파일 {summary.RemoveFileCount}개 ({removeSizeText})" +
                (summary.RemoveLockCount > 0 ? $" · 해제 뒤 정리할 잠금 {summary.RemoveLockCount}개" : "") +
                (summary.RemoveEmptyDirCount > 0 ? $" · 비어 있으면 지울 폴더 {summary.RemoveEmptyDirCount}개" : "");
            removePanel.Children.Add(Text("지울 항목 상세", LauncherVisualTokens.FontBody, true));
            foreach (var category in summary.RemoveCategories)
            {
                var sizePart = category.Bytes is { } b
                    ? " · " + PortableUninstallSession.FormatBytes(b) + (category.HasUnknownSize ? " 이상" : "")
                    : "";
                removePanel.Children.Add(Text($"• {category.Label}: {category.Count}개{sizePart}", LauncherVisualTokens.FontSecondary));
            }

            // Summary: Keep
            var keepPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceXs };
            var keepSizeText = PortableUninstallSession.FormatBytes(summary.KeepKnownBytes) +
                (summary.KeepHasUnknownSize ? " 이상" : "");
            keepPanel.Children.Add(Text("남길 항목 상세", LauncherVisualTokens.FontBody, true));
            var overview = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12 };
            overview.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Identify(Text(removeHeader, LauncherVisualTokens.FontBody, true), "uninstall-remove-summary", "지울 항목 요약"),
                    Text(string.Join(" · ", summary.RemoveCategories.Select(category => category.Label)), LauncherVisualTokens.FontCaption)
                }
            });
            var keepOverview = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Identify(Text($"남길 항목 · {summary.KeepCount}개 ({keepSizeText})", LauncherVisualTokens.FontBody, true),
                        "uninstall-keep-summary", "남길 항목 요약"),
                    Text(string.Join(" · ", summary.KeepCategories.Select(category => category.Label).Append("서버 등록")),
                        LauncherVisualTokens.FontCaption)
                }
            };
            Grid.SetColumn(keepOverview, 1);
            overview.Children.Add(keepOverview);
            summaryContent.Children.Add(overview);
            dynamicContent.Children.Add(Card(removePanel));
            if (summary.KeepCategories.Count == 0)
            {
                keepPanel.Children.Add(Text("• 남는 항목이 없습니다.", LauncherVisualTokens.FontSecondary, false, mutedFg));
            }
            else
            {
                foreach (var category in summary.KeepCategories)
                {
                    var sizePart = category.Bytes is { } b
                        ? " · " + PortableUninstallSession.FormatBytes(b) + (category.HasUnknownSize ? " 이상" : "")
                        : "";
                    keepPanel.Children.Add(Text($"• {category.Label}: {category.Count}개{sizePart}", LauncherVisualTokens.FontSecondary));
                }
            }
            dynamicContent.Children.Add(Card(keepPanel));

            // 3D Apps list
            if (summary.Apps.Count > 0)
            {
                var appsPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
                appsPanel.Children.Add(Text($"설치된 3D 앱 ({summary.Apps.Count}개)", LauncherVisualTokens.FontBody, true));
                for (var index = 0; index < summary.Apps.Count; index++)
                {
                    var app = summary.Apps[index];
                    var actionLabel = app.WillRemove ? "삭제 예정"
                        : app.KeptEvenWhenSelected ? "선택해도 남김"
                        : "남김";
                    var actionBrush = app.WillRemove
                        ? LauncherVisualTokens.Brush(LauncherVisualTokens.Danger)
                        : app.KeptEvenWhenSelected
                            ? LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)
                            : mutedFg;
                    var itemPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceXs };
                    itemPanel.Children.Add(Text(
                        $"{app.Project}{(app.Previous ? " (이전 버전 보관)" : "")} · {app.Version ?? "버전 확인 불가"} · [{actionLabel}]",
                        LauncherVisualTokens.FontBody, true, actionBrush));
                    var sizeLabel = app.Bytes is { } b ? PortableUninstallSession.FormatBytes(b) : "용량 확인 불가";
                    itemPanel.Children.Add(Text($"{app.Environment ?? "-"}/{app.Channel ?? "-"} · {sizeLabel}",
                        LauncherVisualTokens.FontCaption, false, mutedFg));
                    itemPanel.Children.Add(ReadOnlyPathBox(app.Path, scale, $"uninstall-app-path-{index}", $"{app.Project} 경로"));
                    if (app.KeptEvenWhenSelected)
                        itemPanel.Children.Add(Text("남기는 이유: " + app.Reason, LauncherVisualTokens.FontCaption, false,
                            LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)));
                    appsPanel.Children.Add(Card(itemPanel));
                }
                dynamicContent.Children.Add(Card(appsPanel));
            }

            // Server registration notice + PC Name copy
            var serverPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
            serverPanel.Children.Add(Text($"{LauncherDeviceNames.DistributionServer} 등록 안내", LauncherVisualTokens.FontBody, true));
            serverPanel.Children.Add(Text(plan.ServerRegistration, LauncherVisualTokens.FontSecondary));
            var pcRow = new WrapPanel { Orientation = Orientation.Horizontal };
            var pcLabel = Identify(Text($"등록 PC 이름: {plan.PcName}", LauncherVisualTokens.FontBody, true),
                "uninstall-pc-name", "등록 PC 이름");
            pcLabel.VerticalAlignment = VerticalAlignment.Center;
            pcLabel.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, LauncherVisualTokens.SpaceXs);
            var copyPc = Identify(ActionButton("PC 이름 복사", scale, fg, surface, border, async (_, _) =>
            {
                await CopyTextAsync(window.Clipboard, feedback, plan.PcName, "PC 이름을");
            }), "uninstall-copy-pc-name", "PC 이름 복사");
            pcRow.Children.Add(pcLabel);
            pcRow.Children.Add(copyPc);
            serverPanel.Children.Add(pcRow);
            dynamicContent.Children.Add(Card(serverPanel));

            // Details expander (all absolute paths & reasons)
            var detailsBox = ReadOnlyPathBox(summary.DetailsText, scale, "uninstall-details-text", "제거 계획 전체 경로");
            var copyDetails = Identify(ActionButton("전체 경로 복사", scale, fg, surface, border, async (_, _) =>
            {
                await CopyTextAsync(window.Clipboard, feedback, summary.DetailsText, "전체 경로 목록을");
            }), "uninstall-copy-details", "전체 경로 복사");
            var detailsContent = new StackPanel
            {
                Spacing = LauncherVisualTokens.SpaceSm,
                Children = { detailsBox, copyDetails }
            };
            dynamicContent.Children.Add(detailsContent);
            detailsExpander.Header = $"자세히 · 버전과 경로 {plan.Entries.Length}개";
            detailsExpander.IsVisible = true;
        }

        session.Changed += () => Dispatcher.UIThread.Post(RefreshUi);

        var essentials = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                statusBanner,
                noticeCard,
                summaryContent,
                optionsCard
            }
        };

        var buttons = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        foreach (var btn in new[] { closeButton, recheckButton, removeButton })
        {
            btn.Margin = new Thickness(LauncherVisualTokens.SpaceSm, LauncherVisualTokens.SpaceXs, 0, 0);
            buttons.Children.Add(btn);
        }

        var footer = new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceXs,
            Children = { feedback, buttons }
        };

        var root = new Grid
        {
            RowDefinitions = new("Auto,*,Auto"),
            RowSpacing = 6,
            Margin = new Thickness(12)
        };
        KeyboardNavigation.SetTabNavigation(root, KeyboardNavigationMode.Cycle);
        root.Children.Add(RemovalDialogLayout.ScrollSummary(root, essentials, detailsExpander, footer, fitWindow: true,
            deferFit: () => hasPresentedPlan && session.IsCalculating));
        Grid.SetRow(detailsExpander, 1);
        root.Children.Add(detailsExpander);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);
        window.Content = root;

        window.Opened += async (_, _) =>
        {
            try
            {
                closeButton.Focus();
                await session.RecalculateAsync();
            }
            catch (Exception error)
            {
                statusText.Text = "제거 계획을 불러오는 중 오류가 발생했습니다.";
                feedback.Text = error.Message;
            }
        };
        window.Closing += (_, args) =>
        {
            if (session.IsExecuting) args.Cancel = true;
            else session.Cancel();
        };

        return window;
    }

    private static async Task<bool> ShowSecondConfirmationAsync(Window owner, UninstallPlan plan, UninstallSummary summary,
        LauncherUiPreferences preferences)
    {
        var scale = preferences.TextScale;
        var dark = LauncherBuildInfo.Edition == LauncherEdition.Developer || preferences.HighContrast;
        var highContrast = preferences.HighContrast;
        var fg = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkText : LauncherVisualTokens.LightText);
        var surface = LauncherVisualTokens.Brush(LauncherVisualTokens.SurfaceColor(dark, highContrast));
        var border = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkBorder : LauncherVisualTokens.LightBorder);

        var confirmed = false;
        var dialog = new Window
        {
            Title = "제거할까요?",
            Icon = LauncherArtwork.WindowIcon(),
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Background = LauncherVisualTokens.Brush(LauncherVisualTokens.PageColor(dark, highContrast)),
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        SizeWindow(dialog, 460, 280);

        var scopeText = PortableUninstallSession.BuildFinalConfirmationMessage(plan, summary);

        var cancel = Identify(ActionButton("취소", scale, fg, surface, border, (_, _) => dialog.Close(), isCancel: true),
            "uninstall-final-cancel", "취소");
        var confirm = Identify(DangerButton("예, 제거합니다", scale, (_, _) =>
        {
            confirmed = true;
            dialog.Close();
        }), "uninstall-final-confirm", "예, 제거합니다");
        confirm.IsDefault = false;

        var body = new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceMd,
            Children =
            {
                new TextBlock { Text = "제거할까요?", FontSize = LauncherVisualTokens.FontSection * scale, FontWeight = FontWeight.SemiBold, Foreground = fg, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = scopeText, FontSize = LauncherVisualTokens.FontBody * scale, Foreground = fg, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = "삭제한 파일은 되돌릴 수 없습니다. 확인하면 실행 중인 런처 창과 트레이를 닫고 제거를 진행합니다.", FontSize = LauncherVisualTokens.FontSecondary * scale, Foreground = fg, TextWrapping = TextWrapping.Wrap }
            }
        };

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        cancel.Margin = new Thickness(0, LauncherVisualTokens.SpaceXs, LauncherVisualTokens.SpaceSm, 0);
        confirm.Margin = new Thickness(0, LauncherVisualTokens.SpaceXs, 0, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);

        var root = new Grid { RowDefinitions = new("*,Auto"), Margin = new Thickness(LauncherVisualTokens.SpaceLg) };
        root.Children.Add(new ScrollViewer { Content = body });
        Grid.SetRow(buttons, 1);
        root.Children.Add(buttons);
        dialog.Content = root;
        dialog.Opened += (_, _) => cancel.Focus();

        await dialog.ShowDialog(owner);
        return confirmed;
    }

    internal static void ShowResultWindow(IClassicDesktopStyleApplicationLifetime desktop,
        PortableUninstall.UninstallOutcome outcome, LauncherUiPreferences preferences)
    {
        var window = CreateResultWindow(desktop, outcome, launch: null, preferences);
        desktop.MainWindow = window;
        window.Show();
    }

    internal static Window CreateResultWindow(IClassicDesktopStyleApplicationLifetime? desktop,
        PortableUninstall.UninstallOutcome? initialOutcome, WorkerLaunch? launch, LauncherUiPreferences preferences,
        Action? onRetryHandedOff = null, Func<string?>? extraBlockProvider = null,
        Func<UninstallOptions, CancellationToken, UninstallPlanSnapshot>? readerOverride = null,
        Func<UninstallPlan, CancellationToken, PortableUninstall.UninstallOutcome>? executorOverride = null,
        Func<Window, UninstallPlan, UninstallSummary, LauncherUiPreferences, Task<bool>>? confirmOverride = null,
        Action<Window>? onRetryWindowCreated = null,
        Action<Window>? onResultWindowCreated = null,
        WindowsUninstallAccount? windowsAccount = null)
    {
        var scale = preferences.TextScale;
        var dark = LauncherBuildInfo.Edition == LauncherEdition.Developer || preferences.HighContrast;
        var highContrast = preferences.HighContrast;
        var fg = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkText : LauncherVisualTokens.LightText);
        var mutedFg = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkMutedText : LauncherVisualTokens.LightMutedText);
        var surface = LauncherVisualTokens.Brush(LauncherVisualTokens.SurfaceColor(dark, highContrast));
        var border = LauncherVisualTokens.Brush(dark ? LauncherVisualTokens.DarkBorder : LauncherVisualTokens.LightBorder);

        var window = new Window
        {
            Title = "런처 제거 결과",
            Icon = LauncherArtwork.WindowIcon(),
            RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            Background = LauncherVisualTokens.Brush(LauncherVisualTokens.PageColor(dark, highContrast)),
            CanResize = true,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        SizeWindow(window, 620, 540);

        TextBlock Text(string text, double size, bool bold = false, IBrush? brush = null) => new()
        {
            Text = text,
            FontSize = size * scale,
            FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = brush ?? fg,
            TextWrapping = TextWrapping.Wrap
        };

        Border Card(Control child, IBrush? background = null, IBrush? stroke = null) => new()
        {
            Background = background ?? surface,
            BorderBrush = stroke ?? border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusCard),
            Padding = new Thickness(LauncherVisualTokens.SpaceMd),
            Child = child
        };

        var running = initialOutcome is null;
        var titleText = Identify(Text("런처 제거를 진행하는 중입니다...", LauncherVisualTokens.FontSection, true),
            "uninstall-result-title", "제거 결과 제목");
        var progress = new ProgressBar { IsIndeterminate = true, Height = 6, IsVisible = running };
        var body = new StackPanel { Spacing = LauncherVisualTokens.SpaceMd };
        var feedback = Identify(Text("", LauncherVisualTokens.FontCaption, false, mutedFg),
            "uninstall-result-feedback", "결과 작업 안내");

        var closeButton = Identify(ActionButton("닫기", scale, fg, surface, border, (_, _) => window.Close(), isCancel: true),
            "uninstall-result-close", "닫기");
        closeButton.IsEnabled = !running;

        PortableUninstall.UninstallOutcome? currentOutcome = initialOutcome;

        var retryButton = Identify(ActionButton("다시 시도", scale, fg, surface, border, (_, _) =>
        {
            if (currentOutcome is null) return;
            void ShowNext(PortableUninstall.UninstallOutcome next)
            {
                if (desktop is not null) ShowResultWindow(desktop, next, preferences);
                else
                {
                    var nextWindow = CreateResultWindow(null, next, launch: null, preferences,
                        onRetryHandedOff, extraBlockProvider, readerOverride, executorOverride, confirmOverride,
                        onRetryWindowCreated, onResultWindowCreated, windowsAccount);
                    onResultWindowCreated?.Invoke(nextWindow);
                    nextWindow.Show();
                }
            }
            var retryWindow = CreateConfirmationWindow(
                currentOutcome.Configuration,
                currentOutcome.Executable,
                runningExecutable: null,
                preferences: preferences,
                extraBlockProvider: extraBlockProvider,
                currentHelperDirectory: currentOutcome.HelperDirectory,
                onHandedOff: () =>
                {
                    if (onRetryHandedOff is not null) onRetryHandedOff();
                    else if (desktop is not null) desktop.Shutdown(Program.UninstallHandedOff);
                    else if (window.IsVisible) window.Close();
                },
                onCompletedOutcome: ShowNext,
                readerOverride: readerOverride,
                executorOverride: executorOverride,
                confirmOverride: confirmOverride,
                windowsAccount: windowsAccount);
            onRetryWindowCreated?.Invoke(retryWindow);
            if (desktop is not null) desktop.MainWindow = retryWindow;
            retryWindow.Show();
            window.Close();
        }), "uninstall-result-retry", "다시 시도");
        retryButton.IsVisible = false;

        void RenderOutcome(PortableUninstall.UninstallOutcome outcome)
        {
            currentOutcome = outcome;
            running = false;
            progress.IsVisible = false;
            closeButton.IsEnabled = true;
            body.Children.Clear();

            var (heading, toneBrush, softBrush) = outcome.Status switch
            {
                "완료" => ("런처 제거를 완료했습니다.",
                    LauncherVisualTokens.Brush(LauncherVisualTokens.Success),
                    dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.SuccessSoft)),
                "일부 남음" => ("일부 파일을 지우지 못했습니다.",
                    LauncherVisualTokens.Brush(LauncherVisualTokens.Warning),
                    dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.WarningSoft)),
                _ => ("제거를 시작하지 못했습니다.",
                    LauncherVisualTokens.Brush(LauncherVisualTokens.Danger),
                    dark ? surface : LauncherVisualTokens.Brush(LauncherVisualTokens.DangerSoft))
            };
            titleText.Text = heading;
            titleText.Foreground = toneBrush;

            var summaryPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceXs };
            summaryPanel.Children.Add(Identify(Text($"상태: {outcome.Status}", LauncherVisualTokens.FontBody, true, toneBrush),
                "uninstall-result-status", "제거 최종 상태"));
            if (outcome.Status == "완료")
            {
                summaryPanel.Children.Add(Text($"지운 항목: {outcome.Removed.Length}개 · 남긴 항목: {outcome.Kept.Length}개",
                    LauncherVisualTokens.FontBody));
            }
            else if (outcome.Status == "일부 남음")
            {
                summaryPanel.Children.Add(Text($"지운 항목: {outcome.Removed.Length}개 · 남은 삭제 대상: {outcome.Remaining.Length}개",
                    LauncherVisualTokens.FontBody));
                summaryPanel.Children.Add(Text("남은 파일을 쓰는 프로그램을 닫은 뒤 '다시 시도'를 눌러 새 계획부터 다시 확인하세요.",
                    LauncherVisualTokens.FontSecondary));
                if (outcome.Remaining.Length > 0)
                {
                    var remainingBox = ReadOnlyPathBox(string.Join(Environment.NewLine, outcome.Remaining), scale,
                        "uninstall-result-remaining", "남은 경로 목록");
                    remainingBox.MaxHeight = 180;
                    summaryPanel.Children.Add(remainingBox);
                }
            }
            else
            {
                summaryPanel.Children.Add(Text(outcome.Reason ?? "실행 중인 작업이나 경로 상태를 확인한 뒤 다시 시도하세요.",
                    LauncherVisualTokens.FontBody));
            }
            if (outcome.UnverifiedKept is { Length: > 0 } unverified)
            {
                summaryPanel.Children.Add(Identify(Text(
                    $"주의 · 확인하지 못해 남긴 항목 {unverified.Length}개가 있습니다. 아래 경로를 확인하세요.",
                    LauncherVisualTokens.FontSecondary, true, LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)),
                    "uninstall-result-unverified-notice", "확인하지 못해 남긴 항목 안내"));
                var unverifiedBox = ReadOnlyPathBox(string.Join(Environment.NewLine, unverified), scale,
                    "uninstall-result-unverified-paths", "확인하지 못해 남긴 경로 목록");
                unverifiedBox.MaxHeight = 140;
                summaryPanel.Children.Add(unverifiedBox);
            }
            if (!outcome.ReceiptSaved)
            {
                summaryPanel.Children.Add(Identify(Text(
                    "제거 기록을 저장하지 못했습니다. 위 삭제 결과와 별개로 디스크 공간과 기록 폴더 권한을 확인하세요.",
                    LauncherVisualTokens.FontSecondary, true, LauncherVisualTokens.Brush(LauncherVisualTokens.Warning)),
                    "uninstall-result-receipt-failed", "제거 기록 저장 실패"));
            }
            else if (!string.IsNullOrWhiteSpace(outcome.ReportPath))
            {
                summaryPanel.Children.Add(Text("제거 기록 파일:", LauncherVisualTokens.FontCaption, false, mutedFg));
                summaryPanel.Children.Add(ReadOnlyPathBox(outcome.ReportPath, scale, "uninstall-result-report", "제거 기록 경로"));
            }
            body.Children.Add(Card(summaryPanel, softBrush, toneBrush));

            // Server registration + PC Name
            var serverPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
            serverPanel.Children.Add(Text("서버 등록은 남습니다. 정리가 필요하면 아래 PC 이름을 운영 관리자에게 전달하세요.",
                LauncherVisualTokens.FontSecondary));
            var pcRow = new WrapPanel { Orientation = Orientation.Horizontal };
            var hasPcName = !string.IsNullOrWhiteSpace(outcome.PcName);
            var pcDisplay = hasPcName ? outcome.PcName! : "확인 불가";
            var pcText = Identify(Text($"등록 PC 이름: {pcDisplay}", LauncherVisualTokens.FontBody, true),
                "uninstall-result-pc-name", "등록 PC 이름");
            pcText.VerticalAlignment = VerticalAlignment.Center;
            pcText.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, LauncherVisualTokens.SpaceXs);
            var copyPc = Identify(ActionButton("PC 이름 복사", scale, fg, surface, border, async (_, _) =>
            {
                if (!hasPcName) return;
                await CopyTextAsync(window.Clipboard, feedback, outcome.PcName!, "PC 이름을");
            }), "uninstall-result-copy-pc", "PC 이름 복사");
            copyPc.IsEnabled = hasPcName;
            pcRow.Children.Add(pcText);
            pcRow.Children.Add(copyPc);
            serverPanel.Children.Add(pcRow);
            body.Children.Add(Card(serverPanel));

            // Temp helper copy notice (Requirement 5)
            if (!string.IsNullOrWhiteSpace(outcome.HelperDirectory))
            {
                var helperSize = outcome.HelperBytes is { } bytes
                    ? PortableUninstallSession.FormatBytes(bytes)
                    : "크기 확인 불가";
                var helperPanel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
                helperPanel.Children.Add(Text($"남은 임시 사본 ({helperSize})", LauncherVisualTokens.FontBody, true));
                helperPanel.Children.Add(Text(
                    "실행 중인 임시 사본은 스스로 지울 수 없습니다. 이 창을 닫은 뒤 아래 폴더를 직접 지워도 되며, 다음 런처 실행 또는 제거 때 자동으로 정리됩니다.",
                    LauncherVisualTokens.FontSecondary));
                helperPanel.Children.Add(ReadOnlyPathBox(outcome.HelperDirectory, scale, "uninstall-helper-path", "임시 사본 경로"));
                var openFolder = Identify(ActionButton("폴더 열기", scale, fg, surface, border, async (_, _) =>
                {
                    try
                    {
                        var folder = outcome.HelperDirectory;
                        var opened = await Task.Run(() =>
                        {
                            if (!Directory.Exists(folder)) return false;
                            using var process = Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true });
                            return true;
                        });
                        feedback.Text = opened ? "임시 사본 폴더를 열었습니다." : "임시 사본 폴더를 찾을 수 없습니다.";
                    }
                    catch
                    {
                        feedback.Text = "폴더를 열 수 없습니다.";
                    }
                }), "uninstall-helper-open", "임시 사본 폴더 열기");
                helperPanel.Children.Add(openFolder);
                body.Children.Add(Card(helperPanel));
            }

            retryButton.IsVisible = outcome.Status != "완료" && File.Exists(outcome.Configuration);
            closeButton.Focus();
        }

        var scroller = new ScrollViewer
        {
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Spacing = LauncherVisualTokens.SpaceMd,
                Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceMd, 0),
                Children = { titleText, progress, body }
            }
        };

        var buttons = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        retryButton.Margin = new Thickness(0, LauncherVisualTokens.SpaceXs, LauncherVisualTokens.SpaceSm, 0);
        closeButton.Margin = new Thickness(0, LauncherVisualTokens.SpaceXs, 0, 0);
        buttons.Children.Add(retryButton);
        buttons.Children.Add(closeButton);

        var footer = new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceXs,
            Margin = new Thickness(0, LauncherVisualTokens.SpaceMd, 0, 0),
            Children = { feedback, buttons }
        };

        var root = new Grid
        {
            RowDefinitions = new("*,Auto"),
            Margin = new Thickness(LauncherVisualTokens.SpaceLg)
        };
        root.Children.Add(scroller);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        window.Content = root;

        window.Closing += (_, args) =>
        {
            if (running) args.Cancel = true;
        };

        if (initialOutcome is not null)
        {
            RenderOutcome(initialOutcome);
        }
        else if (launch is not null)
        {
            window.Opened += async (_, _) =>
            {
                PortableUninstall.UninstallOutcome outcome;
                try
                {
                    var committed = await Task.Run(launch.OnWindowOpened);
                    if (!committed)
                    {
                        running = false;
                        window.Close();
                        return;
                    }
                    outcome = await Task.Run(launch.Execute);
                }
                catch (Exception error)
                {
                    outcome = new(Program.UninstallRefused, "시작 거부", launch.Handoff.Configuration, launch.Handoff.Executable,
                        launch.Handoff.PcName, [], [], [], launch.Handoff.Report, launch.HelperDirectory, launch.HelperBytes,
                        error.Message);
                }
                RenderOutcome(outcome);
            };
        }

        return window;
    }

    private static void SizeWindow(Window window, double width, double height)
    {
        var screen = window.Screens.Primary;
        var availableWidth = screen?.WorkingArea.Width / (screen?.Scaling ?? 1) ?? 1280;
        var availableHeight = screen?.WorkingArea.Height / (screen?.Scaling ?? 1) ?? 760;
        window.MinWidth = Math.Min(420, Math.Max(320, availableWidth - 32));
        window.MinHeight = Math.Min(300, Math.Max(240, availableHeight - 48));
        window.Width = Math.Min(width, Math.Max(window.MinWidth, availableWidth - 32));
        window.Height = Math.Min(height, Math.Max(window.MinHeight, availableHeight - 48));
    }

    private static TextBox ReadOnlyPathBox(string text, double scale, string id, string name) =>
        Identify(new TextBox
        {
            Text = text,
            IsReadOnly = true,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = true,
            FontSize = LauncherVisualTokens.FontCaption * scale
        }, id, name);

    private static Button ActionButton(string label, double scale, IBrush fg, IBrush bg, IBrush border,
        EventHandler<Avalonia.Interactivity.RoutedEventArgs> click, bool isCancel = false)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = label, FontSize = LauncherVisualTokens.FontBody * scale, Foreground = fg },
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusControl),
            MinHeight = 40,
            Padding = new Thickness(LauncherVisualTokens.SpaceMd, LauncherVisualTokens.SpaceSm),
            IsCancel = isCancel
        };
        button.Click += click;
        return button;
    }

    internal static Button DangerButton(string label, double scale, EventHandler<Avalonia.Interactivity.RoutedEventArgs> click)
    {
        var button = new Button
        {
            Content = new TextBlock { Text = label, FontSize = LauncherVisualTokens.FontBody * scale, Foreground = Brushes.White, FontWeight = FontWeight.SemiBold },
            Background = LauncherVisualTokens.Brush(LauncherVisualTokens.Danger),
            BorderBrush = LauncherVisualTokens.Brush(LauncherVisualTokens.Danger),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusControl),
            MinHeight = 40,
            Padding = new Thickness(LauncherVisualTokens.SpaceMd, LauncherVisualTokens.SpaceSm),
            IsDefault = false
        };
        // Prevent accidental activation via Enter even when focused; Space and pointer clicks still work.
        button.AddHandler(InputElement.KeyDownEvent, (_, args) =>
        {
            if (args.Key is Key.Enter or Key.Return) args.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        button.Click += click;
        return button;
    }

    private static async Task CopyTextAsync(Avalonia.Input.Platform.IClipboard? clipboard, TextBlock feedback, string text, string label)
    {
        if (clipboard is null)
        {
            feedback.Text = $"{label} 복사할 수 없습니다.";
            return;
        }
        try
        {
            await clipboard.SetTextAsync(text);
            feedback.Text = $"{label} 복사했습니다.";
        }
        catch
        {
            feedback.Text = $"{label} 복사할 수 없습니다.";
        }
    }

    private static T Identify<T>(T control, string id, string name) where T : Control
    {
        AutomationProperties.SetAutomationId(control, id);
        AutomationProperties.SetName(control, name);
        return control;
    }
}
