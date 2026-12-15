using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private sealed record ProjectCardStatus(LauncherUiOperationContext Context, GeneralLauncherState State,
        string Label, string Action, string? Guidance = null, bool RecommendationChanged = false);

    private sealed record ProjectCardsView(Panel Cards, Control Empty, TextBlock Notice, Control Error, TextBlock Busy)
    {
        internal Dictionary<string, ProjectCardView> Items { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed record ProjectCardView(Border Card, Button Open, Button Action, StackPanel Face,
        TextBlock Title, TextBlock Label, TextBlock Storage, TextBlock Guidance, TextBlock ChangeNotice, Border Recommendation, Border Skeleton, TextBlock ActionText)
    {
        internal Bitmap? Bitmap { get; set; }
        internal ProjectCardStatus? Status { get; set; }
        internal bool Selected { get; set; }
    }

    private readonly Dictionary<string, ProjectCardStatus> _projectCardStatuses = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string? Path, Bitmap? Bitmap)> _projectCardImages = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _projectCardLifetime = new();
    private ProjectCardsView? _projectCardsView;
    private bool _loadingProjectCardImages;
    private bool _hasAuthorizedCatalog;
    private bool _showProjectDetails;
    private bool _cardOperation;
    private string? _projectListNotice;
    private string? _changedCardId;
    private const string CardChangedNotice = "상태가 바뀌었습니다. 현재 버튼을 확인해 주세요.";
    private const string CheckCardInstallation = "설치 상태 다시 확인";
    private string? _workspaceFocus;

    private bool HasProjectCards => !IsDeveloper && _hasAuthorizedCatalog &&
        _viewModel.ProjectsForProfile().Select(project => project.ProjectId).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Count() > 1;
    private bool ShowsProjectCards => HasProjectCards && !_showProjectDetails;

    private void ResetProjectCards()
    {
        _hasAuthorizedCatalog = _showProjectDetails = false;
        _projectCardStatuses.Clear();
        _projectCardImages.Clear();
        _projectListNotice = null;
        _changedCardId = null;
    }

    private void UpdateProjectCardCatalog(HashSet<string> previous, string previousSelection)
    {
        var allowed = _viewModel.ProjectsForProfile().DistinctBy(project => project.ProjectId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(project => project.ProjectId, StringComparer.OrdinalIgnoreCase);
        _projectListNotice = _hasAuthorizedCatalog && previous.Except(allowed.Keys, StringComparer.OrdinalIgnoreCase).Any()
            ? "받을 수 있는 프로그램 목록이 변경되었습니다."
            : null;
        if (!allowed.ContainsKey(previousSelection)) _showProjectDetails = false;
        if (_changedCardId is { } changedId && !allowed.ContainsKey(changedId)) _changedCardId = null;
        _hasAuthorizedCatalog = true;
        foreach (var (id, status) in _projectCardStatuses)
            if (!allowed.TryGetValue(id, out var project) || status.Context != DisplaySelectionContext(project))
                _projectCardStatuses.Remove(id);
        foreach (var (id, image) in _projectCardImages)
            if (!allowed.TryGetValue(id, out var project) || image.Path != project.ThumbnailPath)
                _projectCardImages.Remove(id);
    }

    private async Task RefreshProjectCardsAsync(bool pendingOnly = false)
    {
        if (!pendingOnly)
        {
            foreach (var (id, image) in _projectCardImages)
                if (image.Bitmap is null) _projectCardImages.Remove(id);
        }
        var projects = _viewModel.ProjectsForProfile()
            .DistinctBy(project => project.ProjectId, StringComparer.OrdinalIgnoreCase)
            .Where(project => !pendingOnly || !_projectCardStatuses.ContainsKey(project.ProjectId))
            .ToList();
        if (projects.Count == 0) return;
        _running = true;
        if (_projectCardsView is null) Build();
        else SyncProjectCards(_projectCardsView);
        SetBusy(true);
        try
        {
            foreach (var project in projects)
            {
                var id = project.ProjectId;
                var token = _projectCardLifetime.Token;
                var context = DisplaySelectionContext(project);
                var status = await ReadProjectCardStatusAsync(project, context, token);
                if (token.IsCancellationRequested) break;
                var changed = !_projectCardStatuses.TryGetValue(id, out var previous) || previous != status;
                _projectCardStatuses[id] = status;
                if (changed && _projectCardsView?.Items.TryGetValue(id, out var card) == true)
                    UpdateProjectCard(project, card);
            }
        }
        catch (OperationCanceledException) when (_projectCardLifetime.IsCancellationRequested) { }
        finally
        {
            _running = false;
            if (!_projectCardLifetime.IsCancellationRequested) SetBusy(false);
        }
    }

    private async Task LoadVisibleProjectCardImagesAsync()
    {
        if (_loadingProjectCardImages) return;
        _loadingProjectCardImages = true;
        try
        {
            while (!_windowClosed && !HighContrast && _projectCardsView is { } view)
            {
                var project = VisibleProjects().DistinctBy(item => item.ProjectId, StringComparer.OrdinalIgnoreCase)
                    .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.ThumbnailPath) &&
                    (!_projectCardImages.TryGetValue(item.ProjectId, out var image) || image.Path != item.ThumbnailPath));
                if (project is null) break;
                var path = project.ThumbnailPath;
                var configPath = ConfigPath;
                bool IsCurrent() => !_windowClosed && ReferenceEquals(view, _projectCardsView) &&
                    ConfigPath == configPath && project.ThumbnailPath == path && VisibleProjects().Contains(project);
                var bitmap = await LoadProjectCardImageAsync(project, configPath, IsCurrent);
                if (!IsCurrent()) continue;
                _projectCardImages[project.ProjectId] = (path, bitmap);
                if (view.Items.TryGetValue(project.ProjectId, out var card))
                    UpdateProjectCard(project, card);
            }
        }
        finally { _loadingProjectCardImages = false; }
    }

    private async Task<Bitmap?> LoadProjectCardImageAsync(ProjectUiConfig project, string configPath, Func<bool> isCurrent)
    {
        var asset = await Task.Run(() => ProjectVisualResolver.Resolve(project, configPath, ProjectVisualKind.Thumbnail));
        if (asset.ResolvedPath is not { } path || !isCurrent()) return null;
        var width = ThumbnailDecodePixels(320);
        var height = ThumbnailDecodePixels(180);
        var key = ThumbnailCacheKey(path, width, height);
        if (_projectVisualCache.TryGetValue(key, out var cached)) return cached;
        var bitmap = await Task.Run(() => DecodeProjectBitmap(path, width, height));
        if (bitmap is null) return null;
        if (!isCurrent()) { bitmap.Dispose(); return null; }
        if (_projectVisualCache.TryGetValue(key, out cached)) { bitmap.Dispose(); return cached; }
        _projectVisualCache.Add(key, bitmap);
        return bitmap;

    }

    private async Task<ProjectCardStatus> ReadProjectCardStatusAsync(ProjectUiConfig project,
        LauncherUiOperationContext context, CancellationToken token, bool readOnly = false)
    {
        try
        {
            if (context.Selection is null)
            {
                if (_catalog.SelectionPolicy == CatalogRecommendation.ExplicitPolicy && context.VersionPolicy != "exact")
                    return new(context, GeneralLauncherState.AwaitingPromotion, "실행 버전 지정 대기", CheckCardInstallation);
                throw new InvalidOperationException("허용된 배포 버전을 먼저 선택해 주세요.");
            }

            var config = await RunProjectConfig(project, context, readOnly: readOnly, token: token);
            var result = await _uiBackend.CheckAsync(context, config, _ => { }, token);
            context.Validate(result);
            var change = RecommendationChange.Find(context.VersionPolicy, SelectedCatalogRelease(project.ProjectId), result.Status);
            var runtime = LauncherDashboardViewModel.RequireRuntimeObservation(result.Runtime);
            TrackRuntime(context, result);
            if (runtime.State != RuntimeState.Quiescent)
                return new(context, GeneralLauncherState.RuntimeBlocked,
                    LauncherDashboardViewModel.RuntimeLabel(runtime.State), CheckCardInstallation,
                    RuntimeCardGuidance(runtime), RecommendationChanged: change is not null);
            if (change is not null)
            {
                var previous = LauncherDashboardViewModel.RequireRuntimeObservation(
                    await ObservePreviousRecommendationRuntimeAsync(project, context, change, token));
                if (previous.State != RuntimeState.Quiescent)
                    return new(context, GeneralLauncherState.RuntimeBlocked,
                        LauncherDashboardViewModel.RuntimeLabel(previous.State), CheckCardInstallation,
                        PreviousRuntimeCardGuidance(previous),
                        RecommendationChanged: true);
            }

            var state = LauncherDashboardViewModel.InstallationState(result.Status, developer: false);
            return new(context, state, LauncherDashboardViewModel.InstallationLabel(state),
                CardAction(state, result.Status, change is not null && !RecommendationExplained(change)),
                RecommendationChanged: change is not null);
        }
        catch (Exception error) when (!token.IsCancellationRequested)
        {
            if (error.GetBaseException() is RuntimeBlockedException blocked)
                return new(context, GeneralLauncherState.RuntimeBlocked,
                    LauncherDashboardViewModel.RuntimeLabel(blocked.Observation.State), CheckCardInstallation,
                    RuntimeCardGuidance(blocked.Observation));
            return new(context, GeneralLauncherState.RecoverableError, "오류", CheckCardInstallation, LauncherUiError.From(error).Message);
        }
    }

    private static string PreviousRuntimeCardGuidance(RuntimeObservation observation) =>
        observation.State == RuntimeState.Running ? "이전 설치 버전이 실행 중입니다." : "이전 설치 버전의 실행 상태를 확인해 주세요.";

    private static string? RuntimeCardGuidance(RuntimeObservation observation) =>
        observation.State == RuntimeState.Running ? LauncherDashboardViewModel.RunningGuidance : null;

    private static string CardAction(GeneralLauncherState state, ManagedProjectStatus? status, bool lowerRecommendation) =>
        state switch
        {
            GeneralLauncherState.NotInstalled => "설치",
            GeneralLauncherState.UpdateAvailable when IsInstallationDamaged(status) => "문제 해결",
            GeneralLauncherState.Ready or GeneralLauncherState.UpdateAvailable when lowerRecommendation => "권장 버전 변경 안내",
            GeneralLauncherState.Ready => "실행",
            GeneralLauncherState.UpdateAvailable => "업데이트",
            _ => CheckCardInstallation
        };

    private void RecordSelectedCardStatus()
    {
        if (!HasProjectCards || !HasProject) return;
        var state = _viewModel.GeneralState;
        _projectCardStatuses[_selectedProject.ProjectId] = new(DisplaySelectionContext(), state, _installState,
            _readOnlyRecoveryFollowUp ? CheckCardInstallation : CardAction(state, _viewModel.ProjectStatus,
                LowerRecommendation() is { } change && !RecommendationExplained(change)),
            state == GeneralLauncherState.RecoverableError || NormalRuntimeRunning ? _installDetail : null, ShowRecommendationBadge);
    }

    private void SelectCardProject(ProjectUiConfig project)
    {
        if (string.Equals(project.ProjectId, _selectedProject.ProjectId, StringComparison.OrdinalIgnoreCase)) return;
        _selectedProject = project;
        _config.ProjectId = project.ProjectId;
        InvalidateDisplayedInstallation();
        _presentation.Begin(LauncherUiOperation.None);
        UpdateReleaseNotes();
    }

    private async Task OpenProjectCardAsync(ProjectUiConfig project)
    {
        if (_running || !ShowsProjectCards || CatalogFailed) return;
        _changedCardId = null;
        SelectCardProject(project);
        _showProjectDetails = true;
        await RefreshInstallStatusAsync(suppressDialog: true);
        _workspaceFocus = "project-cards-back";
        Build();
    }

    private async Task ExecuteProjectCardAsync(ProjectUiConfig project, ProjectCardStatus status)
    {
        if (_running || !ShowsProjectCards || CatalogFailed) return;
        _changedCardId = null;
        if (status.Context != DisplaySelectionContext(project) ||
            !_projectCardStatuses.TryGetValue(project.ProjectId, out var current) || current != status)
        {
            _changedCardId = project.ProjectId;
            _workspaceFocus = "card-open-" + project.ProjectId;
            Build();
            return;
        }
        if (status.Action == CheckCardInstallation)
        {
            await RefreshSelectionStatusAsync();
            return;
        }
        if (status.Action == "권장 버전 변경 안내")
        {
            await OpenProjectCardAsync(project);
            return;
        }

        SelectCardProject(project);
        _cardOperation = true;
        try
        {
            if (status.State == GeneralLauncherState.Ready && status.Context.Selection is { } selection)
            {
                await LaunchInstalledAsync(selection, () => _changedCardId = project.ProjectId);
                return;
            }
            // Recheck the exact selection before turning a previously displayed action into work.
            await RefreshInstallStatusAsync(suppressDialog: true);
            if (!_projectCardStatuses.TryGetValue(project.ProjectId, out current) ||
                current.Context != status.Context || current.State != status.State || current.Action != status.Action)
            {
                _changedCardId = project.ProjectId;
                return;
            }
            await ExecutePrimaryActionAsync();
        }
        finally
        {
            _cardOperation = false;
            _workspaceFocus = "card-open-" + project.ProjectId;
            Build();
        }
    }

    private Control ProjectCards()
    {
        var narrow = CompactGeneralContent;
        var search = Identify(new TextBox
        {
            Text = _search, Watermark = "프로그램 검색", MinWidth = 160,
            FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale
        }, "card-search", "프로그램 검색");
        DescribeShortcut(search, "프로그램 검색", "Ctrl+F");
        var refresh = EnterpriseButton("상태 확인", "card-refresh", async (_, _) => await RefreshSelectionStatusAsync(), icon: LauncherIconKind.Refresh);
        refresh.IsVisible = !CatalogFailed;
        SetShortcut(refresh, Key.F6, "프로그램 목록과 설치 상태 확인");
        var actions = new WrapPanel { Children = { refresh } };
        if (OperatingSystem.IsWindows())
        {
            var location = InstallLocationEntry("card-install-location");
            location.Margin = new Thickness(LauncherVisualTokens.SpaceSm, 0, 0, 0);
            actions.Children.Add(location);
        }
        var heading = new Grid { ColumnDefinitions = new(narrow ? "*,Auto" : "*,Auto,Auto"),
            RowDefinitions = new(narrow ? "Auto,Auto" : "Auto"),
            ColumnSpacing = LauncherVisualTokens.SpaceMd, RowSpacing = LauncherVisualTokens.SpaceSm };
        var title = Txt("내 프로그램", LauncherVisualTokens.FontProject, true);
        if (narrow) Grid.SetColumnSpan(title, 2);
        Grid.SetRow(search, narrow ? 1 : 0);
        Grid.SetRow(actions, narrow ? 1 : 0);
        heading.Children.AddRange([title, At(search, narrow ? 0 : 1), At(actions, narrow ? 1 : 2)]);

        var clear = EnterpriseButton("검색어 지우기", "card-clear-search", (_, _) =>
        {
            search.Text = "";
            search.Focus();
        }, tracked: false, icon: LauncherIconKind.Clear);
        Panel cards = narrow
            ? new StackPanel()
            : new WrapPanel { ItemWidth = Math.Floor((Math.Max(800, CurrentLayoutWidth()) - 90) / 3) + LauncherVisualTokens.SpaceMd };
        var panel = new StackPanel { Spacing = LauncherVisualTokens.SpaceMd, Children = { heading } };
        if (_installLocationNotice is { } locationNotice)
            panel.Children.Add(ProjectCardNotice(locationNotice, "install-location-result"));
        var view = new ProjectCardsView(
            Identify(cards, "project-cards", "프로그램 카드 목록"),
            EmptyState("card-search-empty", LauncherIconKind.Search, "검색 결과가 없습니다.",
                "프로그램 이름을 다시 입력하거나 검색어를 지워 전체 목록을 확인하세요.", clear),
            ProjectCardNotice(_projectListNotice ?? string.Empty),
            CatalogFailure("card-catalog-error"),
            ProjectCardNotice(string.Empty, "card-busy-guidance"));
        _projectCardsView = view;
        panel.Children.AddRange([view.Notice, view.Error, view.Busy, view.Cards, view.Empty]);
        SyncProjectCards(view);
        if (_projectStorageConfig is null) Dispatcher.UIThread.Post(EnsureProjectStorage, DispatcherPriority.Background);
        search.TextChanged += (_, _) =>
        {
            _search = search.Text ?? string.Empty;
            SyncProjectCards(view);
        };
        return panel;
    }

    private TextBlock ProjectCardNotice(string notice, string id = "card-permission-notice")
    {
        var guidance = Identify(Muted(notice, LauncherVisualTokens.FontBody), id, notice);
        AutomationProperties.SetLiveSetting(guidance, AutomationLiveSetting.Polite);
        return guidance;
    }

    private void SyncProjectCards(ProjectCardsView view)
    {
        var allowed = _viewModel.ProjectsForProfile().Select(project => project.ProjectId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in view.Items.Keys)
            if (!allowed.Contains(id)) view.Items.Remove(id);
        var cards = new List<Control>();
        foreach (var project in VisibleProjects().DistinctBy(project => project.ProjectId, StringComparer.OrdinalIgnoreCase))
        {
            if (!view.Items.TryGetValue(project.ProjectId, out var card))
                view.Items.Add(project.ProjectId, card = CreateProjectCard(project, view.Cards));
            UpdateProjectCard(project, card);
            cards.Add(card.Card);
        }
        if (!view.Cards.Children.SequenceEqual(cards))
        {
            view.Cards.Children.Clear();
            view.Cards.Children.AddRange(cards);
        }
        var catalogError = CatalogFailed;
        view.Empty.IsVisible = !catalogError && cards.Count == 0;
        view.Notice.IsVisible = !catalogError && _projectListNotice is not null;
        view.Notice.Text = _projectListNotice;
        AutomationProperties.SetName(view.Notice, _projectListNotice);
        view.Error.IsVisible = catalogError;
        if (ReferenceEquals(view, _projectCardsView)) _ = LoadVisibleProjectCardImagesAsync();
    }

    private void UpdateProjectCardsAvailability()
    {
        if (_projectCardsView is not { } view) return;
        view.Busy.IsVisible = _running;
        view.Busy.Text = _cardOperation
            ? $"{_selectedProject.DisplayName} 작업이 끝나면 다른 프로그램을 사용할 수 있습니다."
            : "프로그램 상태를 확인하고 있습니다.";
        AutomationProperties.SetName(view.Busy, view.Busy.Text);
        foreach (var (id, card) in view.Items)
            SetProjectCardAvailability(card, _projectCardStatuses.GetValueOrDefault(id));
    }

    private ProjectCardStatus? DisplayedCardStatus(ProjectUiConfig project)
    {
        return _projectCardStatuses.GetValueOrDefault(project.ProjectId);
    }

    private void SetProjectCardAvailability(ProjectCardView card, ProjectCardStatus? status)
    {
        card.Open.IsEnabled = !_running && !CatalogFailed;
        card.Action.IsEnabled = !_running && !CatalogFailed && status is not null && status.State != GeneralLauncherState.RuntimeBlocked;
    }

    private void UpdateProjectCard(ProjectUiConfig project, ProjectCardView card)
    {
        var status = DisplayedCardStatus(project);
        var active = _cardOperation && _running && _selectedProject.ProjectId == project.ProjectId;
        var label = active ? "작업 중" : CatalogFailed
            ? status is null ? "확인 필요" : $"이전 확인 결과 · {status.Label}"
            : status?.Label ?? "상태 확인 중";
        var name = $"{project.DisplayName} — {label}";
        if (status?.RecommendationChanged == true) name += $" · {RecommendationBadgeText}";
        var bitmap = HighContrast ? null : _projectCardImages.GetValueOrDefault(project.ProjectId).Bitmap;
        var selected = _selectedProject.ProjectId == project.ProjectId;
        card.ChangeNotice.IsVisible = !CatalogFailed && _changedCardId == project.ProjectId;
        UpdateCardStorage(project.ProjectId, card.Storage);
        AutomationProperties.SetHelpText(card.Open, card.ChangeNotice.IsVisible ? CardChangedNotice : null);
        if (card.Status == status && card.Title.Text == project.DisplayName && card.Label.Text == label &&
            card.Bitmap == bitmap && card.Selected == selected) return;
        if (card.Title.Text != project.DisplayName || card.Bitmap != bitmap)
        {
            var visual = bitmap is not null
                ? new Border { ClipToBounds = true, CornerRadius = new(LauncherVisualTokens.RadiusControl),
                    Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill } }
                : BrandedFallback(ProjectVisualResolver.Fallback(project), hero: false);
            visual.Height = 92;
            card.Face.Children[0] = visual;
            card.Bitmap = bitmap;
        }
        card.Title.Text = project.DisplayName;
        card.Status = status;
        card.Selected = selected;
        card.Label.Text = label;
        card.Label.Foreground = label == LauncherDashboardViewModel.RunningLabel ? MutedBrush() : StatusBrush(status?.State switch
        {
            GeneralLauncherState.Ready => LauncherStatusTone.Normal,
            GeneralLauncherState.RecoverableError => LauncherStatusTone.Error,
            GeneralLauncherState.RuntimeBlocked or GeneralLauncherState.UpdateAvailable => LauncherStatusTone.Caution,
            _ => LauncherStatusTone.Progress
        });
        card.Guidance.Text = status?.Guidance;
        card.Guidance.IsVisible = status?.Guidance is not null;
        card.Recommendation.IsVisible = status?.RecommendationChanged == true;
        card.Skeleton.IsVisible = status is null;
        card.ActionText.Text = status?.Action ?? "상태 확인 중";
        AutomationProperties.SetName(card.Card, name);
        AutomationProperties.SetName(card.Open, $"{name} · 상세 보기");
        AutomationProperties.SetName(card.Action, card.ActionText.Text);
        ToolTip.SetTip(card.Action, status?.State == GeneralLauncherState.RuntimeBlocked
            ? status.Guidance ?? "프로그램의 실행 상태를 확인해 주세요." : null);
        card.Card.BorderBrush = LauncherVisualTokens.Brush(selected
            ? LauncherVisualTokens.ProjectSelectionColor(false, HighContrast)
            : LauncherVisualTokens.BorderColor(false, HighContrast));
        SetProjectCardAvailability(card, status);
    }

    private ProjectCardView CreateProjectCard(ProjectUiConfig project, Panel panel)
    {
        var visual = BrandedFallback(ProjectVisualResolver.Fallback(project), hero: false);
        visual.Height = 92;
        var title = Txt(project.DisplayName, LauncherVisualTokens.FontSection, true);
        var label = Txt(string.Empty, LauncherVisualTokens.FontCaption, true);
        var storage = Identify(Muted(string.Empty, LauncherVisualTokens.FontCaption), "card-storage-" + project.ProjectId, "설치 위치와 용량");
        storage.TextWrapping = TextWrapping.NoWrap;
        storage.TextTrimming = TextTrimming.CharacterEllipsis;
        var guidance = Muted(string.Empty, LauncherVisualTokens.FontCaption);
        var recommendation = RecommendationBadge("card-recommendation-" + project.ProjectId);
        recommendation.IsVisible = false;
        var skeleton = new Border { Height = 6, Width = 96, HorizontalAlignment = HorizontalAlignment.Left,
            CornerRadius = new(3), Background = LauncherVisualTokens.Brush(LauncherVisualTokens.MutedSurfaceColor(false, HighContrast)) };
        var face = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm,
            Children = { visual, title, label, storage, recommendation, guidance, skeleton } };
        var open = EnterpriseButton(project.DisplayName, "card-open-" + project.ProjectId,
            async (_, _) => await OpenProjectCardAsync(project), tracked: false);
        open.Content = face;
        open.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        open.Padding = new Thickness(open.Padding.Left, open.Padding.Top, open.Padding.Right, LauncherVisualTokens.SpaceSm);
        var action = EnterpriseButton(string.Empty, "card-action-" + project.ProjectId, async (_, _) =>
        {
            if (DisplayedCardStatus(project) is { } status) await ExecuteProjectCardAsync(project, status);
        }, primary: true, tracked: false);
        var changeNotice = ProjectCardNotice(CardChangedNotice, "card-change-" + project.ProjectId);
        changeNotice.IsVisible = false;
        var card = Card(new StackPanel { Spacing = LauncherVisualTokens.SpaceMd, Children = { open, changeNotice, action } });
        card.Margin = new Thickness(0, 0, LauncherVisualTokens.SpaceMd, LauncherVisualTokens.SpaceMd);
        open.KeyDown += (_, args) => MoveProjectCardFocus(panel, card, args);
        Identify(card, "program-card-" + project.ProjectId, project.DisplayName);
        return new(card, open, action, face, title, label, storage, guidance, changeNotice, recommendation, skeleton, (TextBlock)action.Content!);
    }

    private void UpdateCardStorage(string project, TextBlock storage)
    {
        storage.IsVisible = OperatingSystem.IsWindows() && !_config.IsManagedDeployment && _configurationError is null;
        if (!storage.IsVisible) return;
        var (status, locations, total, partial) = ProjectStorageFor(project);
        var path = (locations.FirstOrDefault(folder => !folder.Previous) ?? locations.FirstOrDefault())?.Path;
        if (total is null)
            storage.Text = status;
        else
            storage.Text = (partial ? "일부 " : "") + DiskSpace.FormatBytes(total.Value) +
                (path is null ? "" : " · " + MiddleTrimInstallPath(path));
        ToolTip.SetTip(storage, path is null ? status : $"{status}\n{path}");
        AutomationProperties.SetName(storage, path is null ? status : $"{status} · {path}");
    }

    private static void MoveProjectCardFocus(Panel panel, Border card, KeyEventArgs args)
    {
        Control? target;
        if (args.Key is Key.Left or Key.Right)
        {
            var index = panel.Children.IndexOf(card) + (args.Key == Key.Left ? -1 : 1);
            target = index >= 0 && index < panel.Children.Count ? panel.Children[index] : null;
        }
        else if (args.Key is Key.Up or Key.Down)
        {
            var direction = args.Key == Key.Up ? -1 : 1;
            target = panel.Children
                .Where(candidate => direction * (candidate.Bounds.Top - card.Bounds.Top) > 1)
                .OrderBy(candidate => direction * (candidate.Bounds.Top - card.Bounds.Top))
                .ThenBy(candidate => Math.Abs(candidate.Bounds.Center.X - card.Bounds.Center.X))
                .FirstOrDefault();
        }
        else return;
        if (target is Border { Child: StackPanel body } && body.Children[0] is Button open)
            open.Focus(NavigationMethod.Directional);
        args.Handled = true;
    }

    private Control ProjectCardsBack() => EnterpriseButton("뒤로", "project-cards-back", async (_, _) =>
    {
        if (_running) return;
        _showProjectDetails = false;
        _workspaceFocus = "card-open-" + _selectedProject.ProjectId;
        Build();
        await RefreshProjectCardsAsync(pendingOnly: true);
    });
}
