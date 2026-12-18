using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private const string LauncherSubtitle = "디지털 트윈 런처";
    private readonly LauncherOperationPresentation _presentation = new();
    private LauncherUiPreferences _preferences = new();
    private readonly List<Control> _selectionControls = [];
    private TextBlock? _serviceLabel;
    private TextBlock? _stageLabel;
    private TextBlock? _announcer;
    private ListBox? _enterpriseProjects;
    private Control? _projectSearchEmpty;
    private ScrollViewer? _enterpriseScroll;
    private Bitmap? _launcherMark;
    private bool _building;
    private string? _configDraft;
    private ScrollViewer? _actionDetails;
    private string? _lastDisplayDiagnostic;
    private readonly string _displaySessionId=Guid.NewGuid().ToString("N");
    private readonly DateTimeOffset _displaySessionStarted=DateTimeOffset.UtcNow;
    private bool _maintenanceExpanded;
    private bool _helpExpanded;
    private TextBlock? _downloadCancellationGuidance;
    private int _detailsTabIndex;
    private bool HighContrast => _preferences.HighContrast || PresentationWindow.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;
    private IBrush PageBrush => HighContrast ? Brushes.Black : LauncherVisualTokens.Brush(LauncherVisualTokens.PageColor(IsDeveloper, false));
    private IBrush SurfaceBrush => HighContrast ? Brushes.Black : LauncherVisualTokens.Brush(LauncherVisualTokens.SurfaceColor(IsDeveloper, false));
    private bool HasProject => _viewModel.ProjectsForProfile().Any(p => p.ProjectId == _selectedProject.ProjectId);
    private bool CompactGeneralContent => CurrentLayoutWidth() < 800 || _preferences.TextScale > 1.5;
    private bool CompactStatusToolbar => OperatingSystem.IsWindows() && _preferences.TextScale > 1.5 &&
        CurrentLayoutWidth() < 1100;
    private bool CatalogFailed => _catalogState == "카탈로그 오류";

    private T Identify<T>(T control, string id, string name) where T : Control
    {
        AutomationProperties.SetAutomationId(control,id); AutomationProperties.SetName(control,name); control.TabIndex=SemanticTabIndex(id); return control;
    }
    private Button EnterpriseButton(string text,string id,EventHandler<Avalonia.Interactivity.RoutedEventArgs> action,bool primary=false,bool tracked=true,LauncherIconKind? icon=null)
    {
        var button=primary?PrimaryButton(text,action,48):SecondaryButton(text,action,40);
        if (icon is { } kind && button.Content is TextBlock label &&
            (CurrentLayoutWidth() >= 800 || _preferences.TextScale <= 1.5))
        {
            button.Content = null;
            button.Content = IconLabel(kind, label, LauncherVisualTokens.SpaceLg);
        }
        Identify(button,id,text); if(tracked) Track(button); return button;
    }

    private static Control IconLabel(LauncherIconKind kind, TextBlock label, double size)
    {
        var row = new Grid { ColumnDefinitions = new("Auto,*"), ColumnSpacing = LauncherVisualTokens.SpaceSm };
        row.Children.Add(LauncherIconFactory.Create(kind, size, label.Foreground!));
        row.Children.Add(At(label, 1));
        return row;
    }
    private T ScaleHeader<T>(T control) where T : TemplatedControl
    {
        // String headers use the template's inherited font rather than Label().
        control.FontSize=LauncherVisualTokens.FontBody*_preferences.TextScale;
        return control;
    }
    private void BuildEnterprise()
    {
        if(_building) return;
        _building=true;
        try
        {
            var window=PresentationWindow;
            var focused=window.FocusManager?.GetFocusedElement() as Control;
            var focusId=_workspaceFocus ?? (focused is null?null:AutomationProperties.GetAutomationId(focused));
            _workspaceFocus = null;
            if(focused is ListBoxItem && focusId?.StartsWith("project-",StringComparison.Ordinal)==true)
                focusId="project-"+_selectedProject.ProjectId;
            var caret=focused is TextBox tb?tb.CaretIndex:0;
            var selectionStart=focused is TextBox start?start.SelectionStart:0;
            var selectionEnd=focused is TextBox end?end.SelectionEnd:0;
            var offset=_enterpriseScroll?.Offset ?? default;
            _configDraft=_configPathBox?.Text ?? _configDraft ?? _startupOptions.ConfigPath;
            _configPathBox=null;
            _enterpriseProjects=null; _projectSearchEmpty=null;
            _projectCardsView = null;
            _actionButtons.Clear(); _selectionControls.Clear(); _nextTabIndex=0;
            window.Title=IsDeveloper?"DT Launcher (개발자)":"DT Launcher";
            window.Icon ??= LauncherArtwork.WindowIcon();
            window.RequestedThemeVariant=IsDeveloper||HighContrast?Avalonia.Styling.ThemeVariant.Dark:Avalonia.Styling.ThemeVariant.Light;
            var screen=window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
            var availableWidth=screen?.WorkingArea.Width / (screen?.Scaling ?? 1) ?? 1280;
            var availableHeight=screen?.WorkingArea.Height / (screen?.Scaling ?? 1) ?? 760;
            window.MinWidth=Math.Min(520,availableWidth-32); window.MinHeight=Math.Min(360,availableHeight-64);
            if(!_windowMetricsInitialized)
            {
                window.Width=Math.Min(IsDeveloper?1280:1120,availableWidth-32);
                window.Height=Math.Min(740,availableHeight-64); _windowMetricsInitialized=true;
            }
            var width=CurrentLayoutWidth(); _layoutBucket=GeneralLayoutBucket(width);
            var registrationDeferred = RegistrationDeferred;
            var wide=width>=1100; var projects=_viewModel.ProjectsForProfile().ToList();
            var sidebar=wide && (IsDeveloper || (!_hasAuthorizedCatalog && projects.Count>1));
            window.Background=PageBrush;
            window.Classes.Set("high-contrast",HighContrast);
            window.Resources["LauncherProjectSelectionBrush"] = LauncherVisualTokens.Brush(
                LauncherVisualTokens.ProjectSelectionColor(IsDeveloper, HighContrast));
            _logBox = null;
            _developerHistoryText = null;
            _developerServiceVersion = null;
            var root=new Grid { RowDefinitions=new("Auto,*,Auto"), RowSpacing=LauncherVisualTokens.SpaceMd, Background=PageBrush, Margin=new Thickness(width<800?LauncherVisualTokens.SpaceMd:LauncherVisualTokens.SpaceXl) };
            root.AddHandler(KeyDownEvent, (_, args) =>
            {
                if (args.Key == Key.F && args.KeyModifiers == KeyModifiers.Control &&
                    FindFocusTarget(ShowsProjectCards ? "card-search" : "project-search", fallback: false) is TextBox search)
                {
                    search.Focus(NavigationMethod.Tab);
                    search.SelectAll();
                    args.Handled = true;
                }
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            var header = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
            header.Children.Add(EnterpriseHeader(registrationDeferred));
            if (OperatingSystem.IsWindows()) header.Children.Add(CreateLauncherUpdatePanel());
            root.Children.Add(header);
            var work=new Grid { ColumnDefinitions=new(sidebar?"248,*":"*"),ColumnSpacing=20 };
            if(sidebar)work.Children.Add(EnterpriseProjectList());
            var content=new StackPanel { Spacing=LauncherVisualTokens.SpaceLg };
            var catalogCheck = _running && _catalogRetryShown;
            var showActionBar = !registrationDeferred && (!ShowsProjectCards || _cardOperation || catalogCheck) &&
                (IsDeveloper || _running || !CatalogFailed && (!_hasAuthorizedCatalog || HasProject));
            if (showActionBar && !ShowsProjectCards && CompactStatusToolbar)
            {
                var toolbar = new WrapPanel();
                AddStatusActions(toolbar);
                toolbar.Children[0].Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, 0);
                content.Children.Add(toolbar);
            }
            if (!registrationDeferred && CanOpenEnrollment)
                content.Children.Add(EnterpriseButton("이 PC 등록", "open-enrollment", async (_, _) => await OpenEnrollmentAsync(), primary: true));
            else if (!registrationDeferred && CanRunWindowsFirstLaunch)
            {
                var firstLaunchButton = EnterpriseButton("처음 설정 계속", "continue-first-launch",
                    async (_, _) => await OpenWindowsFirstLaunchAsync(), primary: true);
                if (_configurationError is null)
                {
                    content.Children.Add(Card(new StackPanel
                    {
                        Spacing = LauncherVisualTokens.SpaceSm,
                        Children =
                        {
                            Identify(Muted(
                                "처음 설정이 남아 런처 자체 업데이트와 자동 적용이 보류 중입니다. 처음 설정 계속 또는 업데이트 확인을 눌러 완료하세요.",
                                LauncherVisualTokens.FontBody), "first-launch-pending-notice", "처음 설정 보류 안내"),
                            firstLaunchButton
                        }
                    }));
                }
                else content.Children.Add(firstLaunchButton);
            }
            if (!registrationDeferred && StartupFailureVisible && (IsDeveloper || !CatalogFailed)) content.Children.Add(StartupFailureCard());
            if (_configurationError is CliArgumentException registration)
            {
                content.Children.Add(Card(Txt(registration.Message, LauncherVisualTokens.FontBody, false)));
            }
            else if(_viewModel.GeneralState==GeneralLauncherState.ConfigurationRequired && (IsDeveloper || _configurationError is null))
            {
                content.Children.Add(Identify(Card(new StackPanel{Spacing=12,Children={Txt("화면 설정 준비",18,true),Muted("관리자에게 프로젝트 ID와 업데이트 서비스 준비 상태를 확인해 주세요. 실행 파일 옆에 화면 설정을 생성한 뒤 다시 확인하세요. 아래 명령의 프로젝트ID를 실제 등록값으로 바꿉니다.",14),ConfigurationExample()}}),"configuration-help","화면 설정 생성 안내"));
            }
            if (_legacyRegistrationRole)
                content.Children.Add(Muted("이 설정에 역할 정보가 없습니다.", LauncherVisualTokens.FontBody));
            if(!sidebar && projects.Count>1 && !_hasAuthorizedCatalog) content.Children.Add(CompactProjectSelector());
            if(IsDeveloper) content.Children.Add(EnterpriseFilters());
            if (!ShowsProjectCards && !CatalogFailed && _projectListNotice is { } notice && _hasAuthorizedCatalog)
                content.Children.Add(ProjectCardNotice(notice));
            if (HasProjectCards && _showProjectDetails)
                content.Children.Add(ProjectCardsBack());
            if (registrationDeferred)
            {
                content.Children.Add(Identify(Txt("이 PC 등록이 아직 끝나지 않았습니다", LauncherVisualTokens.FontBody, true),
                    "unregistered-notice", "이 PC 등록이 아직 끝나지 않았습니다"));
                content.Children.Add(EnterpriseButton("이 PC 등록", "open-enrollment",
                    async (_, _) => await OpenEnrollmentAsync(), primary: true, tracked: false));
            }
            else if (ShowsProjectCards)
            {
                content.Children.Add(ProjectCards());
            }
            else if (!IsDeveloper && CatalogFailed)
            {
                content.Children.Add(CatalogFailure("deployment-catalog-error"));
                if (_hasAuthorizedCatalog && HasProject) content.Children.Add(EnterpriseOverview());
            }
            else if (_showStartupSkeleton || (!IsDeveloper && _running && _viewModel.GeneralState == GeneralLauncherState.Checking))
            {
                content.Children.Add(StartupSkeleton());
            }
            else if(!IsDeveloper && _configurationError is not null)
            {
                content.Children.Add(Card(Txt(_installDetail,LauncherVisualTokens.FontBody,false)));
            }
            else if(!HasProject)
            {
                var unavailable = projects.Count != 0 || _configurationError is not null || _presentation.ErrorCode is not null;
                var refresh = EnterpriseButton(IsDeveloper ? "배포 다시 확인" : "프로그램 목록 다시 확인", "empty-refresh",
                    async (_, _) => await RefreshSelectionStatusAsync(), primary: !IsDeveloper, icon: LauncherIconKind.Refresh);
                if (!IsDeveloper && _hasAuthorizedCatalog) SetShortcut(refresh, Key.F6, "프로그램 목록과 설치 상태 확인");
                content.Children.Add(EmptyState(
                    "deployment-empty", LauncherIconKind.Package,
                    IsDeveloper ? "사용 가능한 프로젝트가 없습니다" : "이 PC에서 받을 수 있는 프로그램이 없습니다",
                    !IsDeveloper ? "배포가 필요한 경우 관리자에게 문의해 주세요." : unavailable
                        ? "이 PC에 허용된 배포를 확인하거나 관리자에게 문의해 주세요."
                        : "아직 공개된 버전이 없습니다. 담당자가 공개하면 표시됩니다.",
                    refresh));
            }
            else
            {
                if (IsDeveloper) content.Children.Add(DeveloperSelectionPanels());
                content.Children.Add(EnterpriseOverview());
                if (OperatingSystem.IsWindows() && _configurationError is null)
                    content.Children.Add(_config.IsManagedDeployment
                        ? Card(AppRemovalText("관리형 앱 설치를 삭제하려면 관리자에게 문의하세요.")) : ProjectStorage());
                if(IsDeveloper)
                {
                    var more=ScaleHeader(new Expander { Header="유지보수 및 진단",Content=EnterpriseMaintenance(),IsExpanded=_maintenanceExpanded });
                    // Keep template headers in both Tab directions before/after their own content.
                    KeyboardNavigation.SetTabNavigation(more,KeyboardNavigationMode.Local);
                    more.PropertyChanged+=(_,e)=>{if(e.Property==Expander.IsExpandedProperty)_maintenanceExpanded=more.IsExpanded;};
                    Identify(more,"maintenance","유지보수 및 진단"); content.Children.Add(more);
                    content.Children.Add(DeveloperVersionList());
                    var details=DeveloperBuildInformation(); var logs=EnterpriseLogs();
                    if(wide)
                    {
                        var split=new Grid {ColumnDefinitions=new("*,*"),ColumnSpacing=16}; split.Children.Add(details);split.Children.Add(At(logs,1));content.Children.Add(split);
                    }
                    else
                    {
                        var tabs=Identify(new TabControl {ItemsSource=new[]{ScaleHeader(new TabItem {Header="정보",Content=details}),ScaleHeader(new TabItem {Header="작업 기록",Content=logs})},SelectedIndex=_detailsTabIndex},"details-tabs","정보와 작업 기록");
                        KeyboardNavigation.SetTabNavigation(tabs,KeyboardNavigationMode.Local);
                        tabs.SelectionChanged+=(_,_)=>{if(!_building)_detailsTabIndex=Math.Max(0,tabs.SelectedIndex);};
                        content.Children.Add(tabs);
                    }
                }
                else
                {
                    var help=ScaleHeader(new Expander {Header="릴리스 설명 및 도움말",IsExpanded=_helpExpanded});
                    if (_helpExpanded) help.Content = GeneralReleaseHelp();
                    KeyboardNavigation.SetTabNavigation(help,KeyboardNavigationMode.Local);
                    Identify(help,"release-help","릴리스 설명 및 도움말");
                    help.PropertyChanged+=(_,e)=>
                    {
                        if (e.Property != Expander.IsExpandedProperty) return;
                        _helpExpanded=help.IsExpanded;
                        if (help.IsExpanded) help.Content ??= GeneralReleaseHelp();
                    };
                    content.Children.Add(Card(help));
                }
            }
            if (IsDeveloper && !HasProject && !_showStartupSkeleton)
                content.Children.Add(EnterpriseLogs());
            if (!registrationDeferred && !IsDeveloper && !ShowsProjectCards && !_showStartupSkeleton && (_presentation.ErrorCode is not null ||
                _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked && !NormalRuntimeRunning ||
                (_viewModel.GeneralState == GeneralLauncherState.UpdateAvailable && SelectedInstallationDamaged)))
                content.Children.Add(GeneralErrorDetails());
            _enterpriseScroll=Identify(new ScrollViewer {Content=content,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},"workspace-scroll","프로젝트 작업 공간");
            work.Children.Add(At(_enterpriseScroll,sidebar?1:0)); root.Children.Add(AtRow(work,1));
            if (showActionBar)
                root.Children.Add(AtRow(EnterpriseActionBar(projectCards: ShowsProjectCards),2));
            else
            {
                _statusText = _percentText = _stageLabel = _downloadCancellationGuidance = null;
                _progress = null;
                _actionDetails = null;
            }
            window.Content=root;
            UpdateActionDetailsLimit(); SetBusy(_running); RefreshPresentation();
            Dispatcher.UIThread.Post(()=>
            {
                if (!ReferenceEquals(window.Content, root)) return;
                if(_enterpriseScroll is not null)_enterpriseScroll.Offset=offset;
                if(focusId is null)return;
                var control=FindFocusTarget(focusId);
                if(control is TextBox box) {box.CaretIndex=Math.Min(caret,box.Text?.Length??0);box.SelectionStart=Math.Min(selectionStart,box.Text?.Length??0);box.SelectionEnd=Math.Min(selectionEnd,box.Text?.Length??0);}
                control?.Focus(NavigationMethod.Tab);
            });
        }
        finally
        {
            _building = false;
        }
    }
    private Control EnterpriseHeader(bool registrationDeferred)
    {
        var grid = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = LauncherVisualTokens.SpaceMd, MinHeight = 52 };
        var mark = new Image { Source = _launcherMark ??= LauncherArtwork.Header(), Width = 40, Height = 40,
            Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(mark, "launcher-mark");
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        grid.Children.Add(mark);
        var title = Identify(Txt("DT Launcher", LauncherVisualTokens.FontSection, true), "launcher-title", "DT Launcher");
        var version = Identify(Muted(LauncherDisplayVersion, LauncherVisualTokens.FontCaption),
            "launcher-version", $"런처 버전 {LauncherDisplayVersion}");
        var subtitle = Identify(Muted(LauncherSubtitle, LauncherVisualTokens.FontCaption), "launcher-subtitle", LauncherSubtitle);
        title.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, 0);
        title.VerticalAlignment = version.VerticalAlignment = VerticalAlignment.Center;
        var name = new WrapPanel { Children = { title, version } };
        grid.Children.Add(At(new StackPanel { Spacing = LauncherVisualTokens.SpaceXs, VerticalAlignment = VerticalAlignment.Center,
            Children = { name, subtitle } }, 1));
        if (registrationDeferred) return grid;
        _serviceLabel=Identify(Muted(_agentState,LauncherVisualTokens.FontCaption),"service-status","업데이트 서비스 상태");
        var right=new StackPanel {Orientation=Orientation.Horizontal,Spacing=12,VerticalAlignment=VerticalAlignment.Center};
        if (CurrentLayoutWidth() >= 800) right.Children.Add(_serviceLabel);
        else if (ShowsProjectCards)
        {
            grid.RowDefinitions = new("Auto,Auto");
            grid.RowSpacing = LauncherVisualTokens.SpaceXs;
            Grid.SetColumnSpan(_serviceLabel, 3);
            grid.Children.Add(AtRow(_serviceLabel, 1));
        }
        if (LauncherUpdateCheckAvailable) right.Children.Add(LauncherUpdateCheckButton());
        var settings=EnterpriseButton("설정","settings",(_,_)=>SettingsDialog(IsDeveloper),tracked:false,icon:LauncherIconKind.Settings);right.Children.Add(settings);grid.Children.Add(At(right,2));
        return grid;
    }
    private Control EnterpriseProjectList()
    {
        var grid=new Grid {RowDefinitions=new("Auto,Auto,*"),RowSpacing=LauncherVisualTokens.SpaceMd};
        var heading=new Grid {ColumnDefinitions=new("*,Auto")};heading.Children.Add(Txt("프로젝트",LauncherVisualTokens.FontSection,true));
        heading.Children.Add(At(EnterpriseButton("새로고침","catalog-refresh",async (_,_)=>await RefreshSelectionStatusAsync(true),icon:LauncherIconKind.Refresh),1));grid.Children.Add(heading);
        var search=Identify(new TextBox {Text=_search,Watermark="프로젝트 검색",MinHeight=40,FontSize=LauncherVisualTokens.FontBody*_preferences.TextScale},"project-search","프로젝트 검색");
        var clearSearch = EnterpriseButton("검색어 지우기", "clear-project-search", (_, _) =>
        {
            search.Text = string.Empty;
            search.Focus();
        }, icon: LauncherIconKind.Clear);
        var empty = EmptyState("project-search-empty", LauncherIconKind.Search, "검색 결과가 없습니다",
            "프로젝트 이름을 다시 입력하거나 검색어를 지워 전체 목록을 확인하세요.", clearSearch);
        empty.VerticalAlignment = VerticalAlignment.Top;
        _projectSearchEmpty = empty;
        search.TextChanged+=(_,_)=>{_search=search.Text??"";RenderEnterpriseProjects();};grid.Children.Add(AtRow(search,1));
        _enterpriseProjects=Identify(new ListBox {Background=Brushes.Transparent,BorderThickness=new Thickness(0),SelectionMode=SelectionMode.Single},"project-list","프로젝트 선택");
        RenderEnterpriseProjects();
        _enterpriseProjects.SelectionChanged+=(_,_)=>
        {
            if(_building||_running||_enterpriseProjects.SelectedItem is not ListBoxItem {Tag:ProjectUiConfig project})return;
            if(_selectedProject.ProjectId==project.ProjectId)return;
            _selectedProject=project;_config.ProjectId=project.ProjectId;SelectionChanged();Build();
        };
        _selectionControls.Add(_enterpriseProjects);
        grid.Children.Add(AtRow(new Grid { Children = { _enterpriseProjects, empty } }, 2));
        return grid;
    }
    private void RenderEnterpriseProjects()
    {
        if(_enterpriseProjects is null || _projectSearchEmpty is not { } empty)return;
        var previous=_building; _building=true;
        try
        {
            var items = VisibleProjects().Select(project =>
            {
                var selected = project.ProjectId == _selectedProject.ProjectId;
                return Identify(new ListBoxItem
                {
                    Tag = project,
                    Classes = { "launcher-project" },
                    Padding = new Thickness(LauncherVisualTokens.SpaceMd),
                    Margin = new Thickness(0, 0, 0, LauncherVisualTokens.SpaceSm),
                    Content = new StackPanel
                    {
                        Spacing = LauncherVisualTokens.SpaceXs,
                        Children =
                        {
                            Label(project.DisplayName, LauncherVisualTokens.FontBody, selected ? Brushes.White : Fg(), true),
                            Label(project.ProjectId, LauncherVisualTokens.FontCaption, selected ? Brushes.White : MutedBrush())
                        }
                    }
                }, "project-" + project.ProjectId, project.DisplayName);
            }).ToList();
            _enterpriseProjects.ItemsSource=items;
            _enterpriseProjects.SelectedItem=items.FirstOrDefault(i=>((ProjectUiConfig)i.Tag!).ProjectId==_selectedProject.ProjectId);
            empty.IsVisible = items.Count == 0 && !string.IsNullOrWhiteSpace(_search) && _viewModel.ProjectsForProfile().Any();
            _enterpriseProjects.IsVisible = !empty.IsVisible;
        }
        finally {_building=previous;}
    }

    private Control EmptyState(string id, LauncherIconKind icon, string title, string detail, params Button[] buttons)
    {
        var actions = Identify(new WrapPanel { }, id + "-actions", "다음 행동");
        foreach (var button in buttons)
        {
            button.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceSm, LauncherVisualTokens.SpaceSm);
            actions.Children.Add(button);
        }
        var content = new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceMd,
            Children =
            {
                IconLabel(icon, Txt(title, LauncherVisualTokens.FontSection, true), LauncherVisualTokens.FontSection),
                Muted(detail, LauncherVisualTokens.FontBody),
                actions
            }
        };
        return Identify(Card(content), id, title);
    }

    private Control CatalogFailure(string id)
    {
        var refresh = EnterpriseButton("프로그램 목록 다시 확인", "catalog-retry",
            async (_, _) => await RefreshSelectionStatusAsync(), primary: true, icon: LauncherIconKind.Refresh);
        SetShortcut(refresh, Key.F6, "프로그램 목록과 설치 상태 확인");
        var guidance = LauncherGuidance.For(_presentation.ErrorCode ?? "unknown");
        var detail = $"{guidance.Message} {guidance.NextAction}";
        if (_hasAuthorizedCatalog && HasProject) detail = $"아래 목록은 이전 확인 결과입니다. {detail}";
        if (LauncherUiError.IsSupportTag(_presentation.SupportId)) detail += $"\n지원 ID: {_presentation.SupportId}";
        return EmptyState(id, LauncherIconKind.Warning, "프로그램 목록을 확인할 수 없습니다.", detail,
            refresh, EnterpriseButton("연결 진단", "catalog-diagnosis", (_, _) => ShowReadinessDialog(onlineOnOpen: true),
                tracked: false, icon: LauncherIconKind.Wrench));
    }

    private Control StartupSkeleton()
    {
        var brush = LauncherVisualTokens.Brush(LauncherVisualTokens.SkeletonColor(IsDeveloper, HighContrast));
        var blocks = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        AutomationProperties.SetAccessibilityView(blocks, AccessibilityView.Raw);
        foreach (var (width, height) in new[] { (168d, 20d), (112d, 12d), (144d, 12d) })
        {
            blocks.Children.Add(new Border
            {
                Width = width * _preferences.TextScale,
                Height = height * _preferences.TextScale,
                HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusControl),
                Background = brush
            });
        }
        return Identify(Card(new StackPanel { Spacing = LauncherVisualTokens.SpaceMd,
            Children = { Txt("프로그램 상태 확인 중", LauncherVisualTokens.FontSection, true), blocks } }),
            "startup-skeleton", "프로그램 상태 확인 중");
    }
    private Control EnterpriseOverview()
    {
        var narrow = CompactGeneralContent;
        var grid=new Grid {ColumnDefinitions=new(narrow && !IsDeveloper ? "*" : narrow ? "*,88" : "*,164"),
            ColumnSpacing=LauncherVisualTokens.SpaceLg};
        var stack=new StackPanel {Spacing=LauncherVisualTokens.SpaceMd};
        stack.Children.Add(Txt(_selectedProject.DisplayName,LauncherVisualTokens.FontProject,true));
        var (tone, icon) = _viewModel.GeneralState switch
        {
            GeneralLauncherState.Ready => (LauncherStatusTone.Normal, LauncherIconKind.Check),
            GeneralLauncherState.RuntimeBlocked when NormalRuntimeRunning => (LauncherStatusTone.Normal, LauncherIconKind.Play),
            GeneralLauncherState.UpdateAvailable or GeneralLauncherState.RuntimeBlocked or GeneralLauncherState.AwaitingPromotion =>
                (LauncherStatusTone.Caution, LauncherIconKind.Warning),
            GeneralLauncherState.RecoverableError or GeneralLauncherState.ConfigurationRequired =>
                (LauncherStatusTone.Error, LauncherIconKind.Error),
            GeneralLauncherState.NotInstalled => (LauncherStatusTone.Progress, LauncherIconKind.Package),
            _ => (LauncherStatusTone.Progress, LauncherIconKind.Refresh)
        };
        var label = !IsDeveloper && CatalogFailed ? "이전 확인 결과" : _installState;
        var status = Identify(Txt(label, LauncherVisualTokens.FontBody, true), "project-install-status", label);
        status.Foreground = NormalRuntimeRunning ? MutedBrush() : StatusBrush(tone);
        stack.Children.Add(IconLabel(icon, status, LauncherVisualTokens.FontSection));
        if (IsDeveloper || !CatalogFailed && _viewModel.GeneralState != GeneralLauncherState.Ready)
            stack.Children.Add(Identify(Muted(IsDeveloper && _presentation.ErrorCode is not null
                    ? "작업 기록에서 결과를 확인한 뒤 상태를 다시 확인해 주세요."
                    : IsDeveloper ? _installDetail : GeneralStateDetail(),LauncherVisualTokens.FontBody),
                "project-state-guidance","프로그램 상태 안내"));
        if (ShowRecommendationBadge)
            stack.Children.Add(RecommendationBadge("recommendation-badge"));
        if (!IsDeveloper && LowerRecommendation() is { } recommendation && _explainedRecommendation == recommendation.Recommended)
            stack.Children.Add(Muted("현재 권장 버전을 설치할 수 있습니다. 이전 설치는 보존됩니다.", LauncherVisualTokens.FontBody));
        if (!IsDeveloper)
        {
            Panel versions = narrow ? new StackPanel { Spacing = LauncherVisualTokens.SpaceMd } : new WrapPanel();
            var installed = _viewModel.ProjectStatus is { IsInstalled: false } ? "미설치" : ReadInstalledVersion() ?? "확인 필요";
            versions.Children.Add(OverviewVersion("설치된 버전", installed));
            if (_viewModel.ProjectStatus is { IsInstalled: false, PreviousInstallation: { } previous })
                versions.Children.Add(OverviewVersion("이전 설치 버전", previous.Release.Version));
            var exact = _config.VersionPolicy == "exact";
            var release = exact ? null : SelectedCatalogRelease();
            var recommended = release is { IsLatest: true } || _catalog.SelectionPolicy == CatalogRecommendation.ExplicitPolicy;
            var versionLabel = exact ? "선택한 버전" : recommended ? "권장 버전" : "최신 배포 버전";
            var version = exact ? _config.RequestedVersion : release?.Version;
            versions.Children.Add(OverviewVersion(versionLabel, version ?? "확인 필요"));
            stack.Children.Add(versions);
        }
        grid.Children.Add(stack);
        if (!narrow || IsDeveloper)
        {
            var visual = narrow || HighContrast
                ? BrandedFallback(ProjectVisualResolver.Fallback(_selectedProject), hero: !narrow)
                : ProjectHeroVisual(ProjectVisualResolver.Resolve(_selectedProject, ConfigPath, ProjectVisualKind.Hero));
            visual.Height = narrow ? 72 : 108;
            visual.VerticalAlignment = VerticalAlignment.Top;
            AutomationProperties.SetAccessibilityView(visual, AccessibilityView.Raw);
            grid.Children.Add(At(visual, 1));
        }
        return Card(grid,LauncherVisualTokens.SpaceLg);
    }

    private Control OverviewVersion(string label, string version) => new StackPanel
    {
        Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceLg, 0),
        Children = { Muted(label, LauncherVisualTokens.FontCaption), Txt(version, LauncherVisualTokens.FontBody, true) }
    };
    private Control EnterpriseMaintenance()
    {
        var wrap=new WrapPanel {Orientation=Orientation.Horizontal};
        var buttons=new[]{EnterpriseButton("검증/복구","repair",async (_,_)=>await RunAsync(true,false),icon:LauncherIconKind.Wrench),EnterpriseButton("백업 복원","rollback",async (_,_)=>await RollbackLatestAsync(),icon:LauncherIconKind.Refresh),
            EnterpriseButton("임시 파일 정리","cache-clear",async(_,_)=>await RunMaintenanceAsync(false),icon:LauncherIconKind.Clear),EnterpriseButton("백업 정리","backup-cleanup",async(_,_)=>await RunMaintenanceAsync(true),icon:LauncherIconKind.Clear),
            EnterpriseButton("로그 ZIP 저장","export-logs",(_,_)=>ExportLogsZip(),tracked:false,icon:LauncherIconKind.Log)};
        foreach(var b in buttons){b.Margin=new Thickness(0,8,8,0);wrap.Children.Add(b);}return wrap;
    }
    private Control EnterpriseActionBar(bool projectCards = false)
    {
        var panel=new StackPanel {Spacing=LauncherVisualTokens.SpaceMd};var actions=new WrapPanel {Orientation=Orientation.Horizontal};
        var primaryIcon = _configurationError is not null || _readOnlyRecoveryFollowUp
            ? LauncherIconKind.Refresh
            : IsDeveloper ? LauncherIconKind.Play
            : _viewModel.PrimaryAction switch
            {
                PrimaryActionKind.Launch => LauncherIconKind.Play,
                PrimaryActionKind.Install or PrimaryActionKind.Update => LauncherIconKind.Download,
                _ => LauncherIconKind.Refresh
            };
        var displayedRelease = IsDeveloper && HasProject && SelectedCatalogRelease() is not null
            ? CurrentReleaseSelection() : null;
        string VersionedAction(string action) => displayedRelease is { } release ? $"{release.Version} {action}" : action;
        var primary=EnterpriseButton(_configurationError is not null?"설정 다시 확인":_readOnlyRecoveryFollowUp?"상태 다시 확인":
            IsDeveloper?VersionedAction("실행"):GeneralActionText(),"primary-action",async (_,_) =>
        {
            if (IsDeveloper && _configurationError is null)
            {
                if (_readOnlyRecoveryFollowUp || !UsesDistributionServer || displayedRelease is not null)
                    await RunAsync(false, true, displayedRelease);
            }
            else await ExecutePrimaryActionAsync();
        },true,icon:primaryIcon);
        primary.Tag="general-primary-action"; primary.IsEnabled=HasProject&&_viewModel.PrimaryAction!=PrimaryActionKind.Disabled&&!_running;
        if(IsDeveloper)primary.IsEnabled=HasProject&&!_running;
        SetShortcut(primary, Key.F5, $"{AutomationProperties.GetName(primary)} 버튼 실행");
        primary.IsVisible = IsDeveloper || HasProject || _configurationError is not null || _showStartupSkeleton;
        if (!projectCards) actions.Children.Add(primary);
        if (_pendingRelocationResume is { RepairRequired: true } pendingRepair && !_running)
            actions.Children.Add(EnterpriseButton($"{pendingRepair.Context.RequestedVersion} 파일 복구", "relocation-resume-repair",
                async (_, _) => await TroubleshootAsync(), tracked: false, icon: LauncherIconKind.Refresh));
        if(IsDeveloper)actions.Children.Add(EnterpriseButton(VersionedAction("업데이트"),"update",async (_,_) =>
        {
            if (!UsesDistributionServer || displayedRelease is not null)
                await RunAsync(false, false, displayedRelease);
        },icon:LauncherIconKind.Download));
        if (!projectCards && !CompactStatusToolbar) AddStatusActions(actions);
        if(_running && _operationCancellation is not null)
        {
            var cancel=EnterpriseButton(_operationCancellation.IsCancellationRequested ? "중단 요청 중" : _pauseAvailable ? "다운로드 일시 정지" : "작업 중단","cancel-operation",(_,_)=>RequestOperationCancellation(),tracked:false,icon:LauncherIconKind.Stop);
            cancel.IsEnabled=!_operationCancellation.IsCancellationRequested && (IsDeveloper || !_presentation.Committing);actions.Children.Add(cancel);
        }
        var canResume = !_running && CanResumeSelected();
        if (canResume)
            actions.Children.Add(EnterpriseButton(_retainedPartialDownload == true ? "다운로드 이어받기" : "다시 다운로드", "resume-operation", async (_, _) => await ResumeUiOperationAsync(), icon: LauncherIconKind.Download));
        if (_viewModel.GeneralState != GeneralLauncherState.RuntimeBlocked && _presentation.ErrorCode is not null &&
            _presentation.Retry is not null && !(canResume && ResumeDuplicatesRetry()))
            actions.Children.Add(EnterpriseButton("다시 시도", "retry-operation", async (_, _) => await RetryCurrentAsync(), icon:LauncherIconKind.Refresh));
        foreach(var item in actions.Children)item.Margin=new Thickness(0,0,LauncherVisualTokens.SpaceSm,0);
        panel.Children.Add(actions);
        _statusText=Identify(Txt(_presentation.Title,LauncherVisualTokens.FontBody,true),"operation-status","작업 상태");
        _percentText=Muted("",LauncherVisualTokens.FontSecondary);_stageLabel=Muted("",LauncherVisualTokens.FontSecondary);
        AutomationProperties.SetAutomationId(_percentText, "operation-percent");
        AutomationProperties.SetAutomationId(_stageLabel, "operation-stage");
        _progress=Identify(new ProgressBar {Minimum=0,Maximum=100,Height=6,
            Background=LauncherVisualTokens.Brush(LauncherVisualTokens.MutedSurfaceColor(IsDeveloper, HighContrast)),
            Foreground=StatusBrush(LauncherStatusTone.Progress)},"operation-progress","작업 진행률");
        if(_announcer?.Parent is Panel oldParent)oldParent.Children.Remove(_announcer);
        _announcer ??= Identify(new TextBlock {Height=1,Opacity=0,IsHitTestVisible=false},"operation-announcement","작업 상태 알림");
        AutomationProperties.SetLiveSetting(_announcer,AutomationLiveSetting.Polite);
        // Bound the title together with the details: two large-text lines must not
        // consume the remaining project workspace in a short window.
        var detailsPanel=new StackPanel {Spacing=8};detailsPanel.Children.Add(_statusText);var detail=new Grid {ColumnDefinitions=new("*,Auto")};detail.Children.Add(_stageLabel);detail.Children.Add(At(_percentText,1));detailsPanel.Children.Add(detail);detailsPanel.Children.Add(_progress);panel.Children.Add(_announcer);
        _downloadDetails = Identify(Muted("", LauncherVisualTokens.FontSecondary), "download-details", "다운로드 양, 전송 속도와 남은 시간");
        detailsPanel.Children.Add(_downloadDetails);
        if (_installLocationNotice is { } location)
            detailsPanel.Children.Add(Identify(Muted(location, LauncherVisualTokens.FontCaption),
                "install-location-result", "설치 위치 결과"));
        if (!IsDeveloper && _presentation.InstallationNotice is { } notice)
            detailsPanel.Children.Add(Identify(Txt(notice, LauncherVisualTokens.FontBody, true), "installation-completed", notice));
        if (!IsDeveloper && _viewModel.GeneralState == GeneralLauncherState.Ready)
            detailsPanel.Children.Add(Identify(Muted(GeneralStateDetail(), LauncherVisualTokens.FontBody), "project-state-guidance", "프로그램 상태 안내"));
        if (!IsDeveloper && _running && _presentation.Committing)
            detailsPanel.Children.Add(Identify(Muted("설치 마무리 중에는 멈출 수 없습니다.", 14), "commit-guidance", "설치 마무리 안내"));
        _downloadCancellationGuidance = null;
        if (!IsDeveloper && _running && _operationCancellation is not null && !_presentation.Committing &&
            _presentation.Kind != LauncherUiOperation.Catalog)
        {
            _downloadCancellationGuidance = Identify(Muted("중단하면 다음 시도에서 다운로드를 처음부터 받을 수 있습니다.", 14), "cancel-guidance", "다운로드 중단 안내");
            detailsPanel.Children.Add(_downloadCancellationGuidance);
        }
        if(CurrentLayoutWidth()<800 && !projectCards && _serviceLabel is not null)detailsPanel.Children.Add(_serviceLabel);
        if(_presentation.SupportId is not null)detailsPanel.Children.Add(Muted("지원 ID: "+_presentation.SupportId,12));
        _actionDetails=Identify(new ScrollViewer {Content=detailsPanel,Focusable=true,IsTabStop=true,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled},"action-details","작업 상세 안내");
        panel.Children.Add(_actionDetails);
        return Card(panel,12);
    }

    private void AddStatusActions(WrapPanel panel)
    {
        var label = _readOnlyRecoveryFollowUp ? "설치 상태 다시 확인"
            : _viewModel.GeneralState == GeneralLauncherState.RuntimeBlocked ? "다시 확인"
            : _viewModel.GeneralState == GeneralLauncherState.RecoverableError && IsDeveloper ? "문제 해결" : "상태 확인";
        var check = EnterpriseButton(label, "status-check", async (_, _) => await ExecuteStatusActionAsync(),
            icon: LauncherIconKind.Check);
        SetShortcut(check, Key.F6, "상태 확인");
        panel.Children.Add(check);
        if (OperatingSystem.IsWindows()) panel.Children.Add(InstallLocationEntry("install-location"));
    }
    private void UpdateActionDetailsLimit()
    {
        if(_actionDetails is not null)_actionDetails.MaxHeight=Math.Max(48,Math.Min(140,PresentationWindow.ClientSize.Height*0.18));
    }
    private static void DescribeShortcut(Control control, string description, string shortcut)
    {
        var help = $"{description} ({shortcut})";
        ToolTip.SetTip(control, help);
        AutomationProperties.SetHelpText(control, help);
    }

    private static void SetShortcut(Button button, Key key, string description)
    {
        button.HotKey = new KeyGesture(key);
        DescribeShortcut(button, description, key.ToString());
    }

    private Control? FindFocusTarget(string? id, bool fallback = true)
    {
        if (FindDeveloperVersionListForFocus(id) is { } versions) return FindDeveloperVersionFocusTarget(versions);
        var controls=PresentationWindow.GetVisualDescendants().OfType<Control>().Where(c=>c.IsEffectivelyVisible&&c.IsEnabled&&c.Focusable).ToList();
        foreach(var candidate in fallback ? new[]{id,"project-list","compact-project","catalog-retry","empty-refresh","status-check","card-refresh","settings"} : [id])
        {
            if(candidate is null)continue;
            var found=controls.FirstOrDefault(c=>AutomationProperties.GetAutomationId(c)==candidate);
            if(found is not null)return found;
        }
        return null;
    }
    private void RecordDisplayDiagnostic()
    {
        var window=PresentationWindow;
        var screen=window.Screens.ScreenFromWindow(window)??window.Screens.Primary;
        var value=System.Text.Json.JsonSerializer.Serialize(new {profile=_config.ClientProfile,sessionId=_displaySessionId,
            sessionStartedUtc=_displaySessionStarted,processId=Environment.ProcessId,screenPixels=screen?.Bounds.ToString(),
            workingPixels=screen?.WorkingArea.ToString(),renderScaling=window.RenderScaling,clientDip=window.ClientSize.ToString(),
            textScale=_preferences.TextScale,highContrast=HighContrast});
        if(value==_lastDisplayDiagnostic)return;
        _lastDisplayDiagnostic=value;_fileLogger?.Log("UiDisplay",value);
    }
    private void SetStatus(string message)
    {
        _presentation.Title=message;RefreshPresentation();
    }
    private void RefreshPresentation()
    {
        var active = _running && _presentation.Kind != LauncherUiOperation.None && _presentation.ErrorCode is null;
        var showProgress = IsDeveloper || active || _presentation.ShowCompletion;
        if(_statusText is not null)_statusText.Text=_presentation.Title;
        if (_downloadDetails is not null)
        {
            _downloadDetails.Text = _presentation.DownloadDetails;
            _downloadDetails.IsVisible = active && _presentation.DownloadDetails is not null;
        }
        if (_downloadCancellationGuidance is not null)
            _downloadCancellationGuidance.IsVisible = active && !_pauseAvailable && _presentation.CurrentStage == "파일 준비";
        var percent = IsDeveloper || _presentation.ShowCompletion || _presentation.Percent is null
            ? _presentation.Percent : Math.Min(99, _presentation.Percent.Value);
        if(_percentText is not null){_percentText.IsVisible=showProgress;_percentText.Text=percent is { } p?$"{p:0}%":_running?"진행 중":"대기";}
        if(_progress is not null){_progress.IsVisible=showProgress;_progress.IsIndeterminate=percent is null && _running;_progress.Value=percent??0;}
        if(_stageLabel is not null)
        {
            _stageLabel.IsVisible=showProgress;
            _stageLabel.Text=!IsDeveloper && _operationCancellation is not null && _presentation.Kind != LauncherUiOperation.Check
                ? _presentation.DownloadSteps : "현재 단계 · "+_presentation.CurrentStage;
        }
        if(_announcer is not null && _announcer.Text!=_presentation.Announcement)_announcer.Text=_presentation.Announcement;
    }
}
