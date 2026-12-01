using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace UeDtLauncher.Gui;

public sealed partial class MainWindow
{
    private bool _developerNotesExpanded;
    private ContentControl? _developerServiceVersion;
    private const string SelectDeveloperVersionGuidance = "특정 버전을 선택한 뒤 설치 상태를 확인하세요.";
    private bool NeedsDeveloperVersion => IsDeveloper && UsesDistributionServer &&
        _config.VersionPolicy == "exact" && SelectedCatalogRelease() is null;

    private sealed record DeveloperFilterChoice(string Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class DeveloperVersionPanel : VirtualizingStackPanel
    {
        protected override Control? ScrollIntoView(int index)
        {
            var row = base.ScrollIntoView(index);
            if (row is null || IndexFromContainer(row) >= 0 || !Children.Contains(row)) return row;

            // Avalonia 11.3.14 can leave a temporary row attached when layout cannot
            // adopt it during ScrollIntoView. Only discard that unindexed container.
            ItemContainerGenerator?.ClearItemContainer(row);
            RemoveInternalChild(row);
            return ContainerFromIndex(index);
        }
    }

    private Control EnterpriseFilters()
    {
        var track = HasProject ? MatchingReleases().ToArray() : [];
        var release = HasProject ? SelectedCatalogRelease() : null;
        var allowed = HasProject
            ? _catalog.Releases.Where(item => item.ProjectId.Equals(_selectedProject.ProjectId, StringComparison.OrdinalIgnoreCase) &&
                item.Platform.Equals(CurrentPlatform, StringComparison.OrdinalIgnoreCase)).ToArray()
            : [];
        var channelsByEnvironment = allowed.GroupBy(item => item.Environment, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(item => item.Channel)
                .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var currentEnvironment = _config.Environment ?? string.Empty;
        var environment = DeveloperFilter("환경", currentEnvironment,
            channelsByEnvironment.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray(), value =>
            {
                var allowedChannels = channelsByEnvironment[value];
                var nextChannel = allowedChannels.Contains(_config.Channel, StringComparer.OrdinalIgnoreCase)
                    ? _config.Channel : allowedChannels[0];
                SetDeveloperTrack(value, nextChannel);
            });
        var channel = DeveloperFilter("채널", _config.Channel,
            channelsByEnvironment.GetValueOrDefault(currentEnvironment) ?? [],
            value => SetDeveloperTrack(currentEnvironment, value));
        var policy = DeveloperFilter("버전 정책", _config.VersionPolicy, ["latest", "exact"], SetDeveloperVersionPolicy,
            value => value == "latest" ? "권장 버전" : "특정 버전");
        var exact = _config.VersionPolicy == "exact";
        var versionLabel = exact ? "선택한 버전" : release is { IsLatest: false } ? "최신 배포 버전" : "권장 버전";
        Control version = exact && track.Length != 0
            ? DeveloperFilter("요청 버전", release?.Version, track.Select(item => item.Version).ToArray(),
                value => _config.RequestedVersion = value, label: versionLabel)
            : new StackPanel
            {
                Spacing = LauncherVisualTokens.SpaceXs,
                Children = { Muted(versionLabel, LauncherVisualTokens.FontCaption), Txt(release?.Version ?? "선택 없음", LauncherVisualTokens.FontBody, true) }
            };

        var filters = new Grid
        {
            ColumnDefinitions = new("*,*"),
            RowDefinitions = new("Auto,Auto"),
            ColumnSpacing = LauncherVisualTokens.SpaceMd,
            RowSpacing = LauncherVisualTokens.SpaceSm
        };
        var fields = new[] { environment, channel, policy, version };
        for (var index = 0; index < fields.Length; index++)
        {
            Grid.SetRow(fields[index], index / 2);
            filters.Children.Add(At(fields[index], index % 2));
        }
        var panel = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm, Children = { filters } };
        if (exact)
        {
            var selection = release is not null ? $"{release.Version} 버전으로 고정됨" :
                _config.RequestedVersion is not null ? "선택한 버전이 현재 환경·채널에서 확인되지 않습니다." :
                SelectDeveloperVersionGuidance;
            panel.Children.Add(Txt(selection, LauncherVisualTokens.FontCaption, true));
            panel.Children.Add(EnterpriseButton("권장 버전으로 전환", "developer-use-recommended", (_, _) =>
            {
                if (_building || _running) return;
                SetDeveloperVersionPolicy("latest");
                _workspaceFocus = "filter-버전 정책";
                SelectionChanged();
                Build();
            }));
        }
        return Identify(Card(panel, LauncherVisualTokens.SpaceMd), "developer-release-filters", "배포 선택");
    }

    private void SetDeveloperVersionPolicy(string policy)
    {
        _config.VersionPolicy = policy;
        _config.RequestedVersion = null;
    }

    private void SetDeveloperTrack(string environment, string channel)
    {
        _config.Environment = environment;
        _config.Channel = channel;
        _config.RequestedVersion = null;
    }

    private Control DeveloperFilter(string name, string? current, IReadOnlyList<string> values, Action<string> apply,
        Func<string, string>? display = null, string? label = null)
    {
        var caption = Muted(label ?? name, LauncherVisualTokens.FontCaption);
        var choices = values.Select(value => new DeveloperFilterChoice(value, display?.Invoke(value) ?? value)).ToArray();
        var combo = Identify(new ComboBox
        {
            ItemsSource = choices,
            SelectedItem = choices.FirstOrDefault(choice => string.Equals(choice.Value, current, StringComparison.OrdinalIgnoreCase)),
            PlaceholderText = "선택",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = LauncherVisualTokens.FontBody * _preferences.TextScale,
            MinHeight = 36
        }, "filter-" + name, label ?? name);
        AutomationProperties.SetLabeledBy(combo, caption);
        _selectionControls.Add(combo);
        combo.SelectionChanged += (_, _) =>
        {
            if (_building || _running || combo.SelectedItem is not DeveloperFilterChoice choice ||
                string.Equals(choice.Value, current, StringComparison.OrdinalIgnoreCase)) return;
            apply(choice.Value);
            SelectionChanged();
            Build();
        };
        return new StackPanel { Spacing = LauncherVisualTokens.SpaceXs, Children = { caption, combo } };
    }

    private Border DeveloperReleaseBadge(string text, IBrush foreground)
    {
        var label = Txt(text, LauncherVisualTokens.FontCaption, true);
        label.Foreground = foreground;
        return new()
        {
            BorderBrush = LauncherVisualTokens.Brush(LauncherVisualTokens.BorderColor(IsDeveloper, HighContrast)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(LauncherVisualTokens.RadiusControl),
            Padding = new Thickness(LauncherVisualTokens.SpaceSm, LauncherVisualTokens.SpaceXs),
            Child = label
        };
    }

    private WrapPanel DeveloperVersionBadges(CatalogReleaseOption release, double fontSize, bool recommended, bool pinned)
    {
        var line = new WrapPanel
        {
            ItemSpacing = LauncherVisualTokens.SpaceSm,
            Children = { Txt(release.Version, fontSize, true) }
        };
        if (recommended) line.Children.Add(DeveloperReleaseBadge("권장 버전", StatusBrush(LauncherStatusTone.Normal)));
        if (pinned) line.Children.Add(DeveloperReleaseBadge("선택한 버전", StatusBrush(LauncherStatusTone.Progress)));
        if (DeveloperBuildLabel(release) is { } build) line.Children.Add(DeveloperReleaseBadge(build, MutedBrush()));
        return line;
    }

    private static string? DeveloperBuildLabel(CatalogReleaseOption release) => release.Build switch
    {
        UnrealPackageBuild.Shipping => "Shipping",
        UnrealPackageBuild.Development => "Development",
        _ => null
    };

    private Control DeveloperSelectionPanels()
    {
        var release = SelectedCatalogRelease();
        var recommendation = MatchingReleases().FirstOrDefault(release => release.IsLatest);
        var deployment = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        deployment.Children.Add(Txt("선택한 배포", LauncherVisualTokens.FontSection, true));
        if (release is null)
            deployment.Children.Add(Muted("선택한 배포가 없습니다. 환경·채널과 버전 선택을 확인하세요.", LauncherVisualTokens.FontBody));
        else
        {
            deployment.Children.Add(DeveloperVersionBadges(release, LauncherVisualTokens.FontStatus,
                ReferenceEquals(release, recommendation), _config.VersionPolicy == "exact"));
            var notes = Identify(ScaleHeader(new Expander
            {
                Header = "바뀐 점",
                IsExpanded = _developerNotesExpanded,
                Content = ReleaseNotesView(release.Notes, "developer-selected-notes", "선택한 배포의 변경 내역")
            }), "developer-release-notes", "바뀐 점");
            notes.PropertyChanged += (_, args) =>
            {
                if (args.Property == Expander.IsExpandedProperty) _developerNotesExpanded = notes.IsExpanded;
            };
            if (!ReferenceEquals(release, recommendation))
                deployment.Children.Add(KeyValue("권장 버전", recommendation?.Version ?? "지정된 버전 없음"));
            deployment.Children.Add(notes);
        }

        var status = !UsesDistributionServer || release is not null ? _viewModel.ProjectStatus : null;
        var installation = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        installation.Children.Add(Txt("이 선택의 설치 상태", LauncherVisualTokens.FontSection, true));
        installation.Children.Add(KeyValue("설치 여부", status switch
        {
            { IsInstalled: true } => "설치됨",
            { IsInstalled: false } => "미설치",
            _ => "확인 필요"
        }));
        if (status is not null)
        {
            if (status.IsInstalled && status.InstalledVersion is { } version)
                installation.Children.Add(KeyValue("설치된 버전", version));
            installation.Children.Add(KeyValue("백업", status.HasBackup ? "있음" : "없음"));
            if (status.PreviousInstallation is { } previous)
                installation.Children.Add(KeyValue("마지막으로 쓴 버전", $"{previous.Release.Version} (기록)"));
        }
        installation.Children.Add(EnterpriseButton("설치 폴더 열기", "open-folder", (_, _) => OpenInstallFolder(),
            tracked: false, icon: LauncherIconKind.Folder));

        var sideBySide = CurrentLayoutWidth() >= 1100 && _preferences.TextScale <= 1.5;
        var panels = new Grid
        {
            ColumnDefinitions = new(sideBySide ? "*,*" : "*"),
            RowDefinitions = new(sideBySide ? "Auto" : "Auto,Auto"),
            ColumnSpacing = LauncherVisualTokens.SpaceMd,
            RowSpacing = LauncherVisualTokens.SpaceMd
        };
        panels.Children.Add(Identify(Card(deployment), "release-info", "선택한 배포"));
        var installPanel = Identify(Card(installation), "developer-installation", "이 선택의 설치 상태");
        panels.Children.Add(sideBySide ? At(installPanel, 1) : AtRow(installPanel, 1));
        return panels;
    }

    private Control DeveloperVersionList()
    {
        var allowed = MatchingReleases().ToArray();
        var selected = SelectedCatalogRelease();
        var recommended = allowed.FirstOrDefault(release => release.IsLatest);
        var pinned = _config.VersionPolicy == "exact" ? selected : null;
        var body = new StackPanel { Spacing = LauncherVisualTokens.SpaceSm };
        body.Children.Add(Txt("버전 목록", LauncherVisualTokens.FontSection, true));
        if (allowed.Length == 0)
        {
            body.Children.Add(Muted("이 환경·채널에 허용된 버전이 없습니다. 환경·채널을 확인하세요.", LauncherVisualTokens.FontBody));
        }
        else
        {
            var list = Identify(new ListBox
            {
                // Initial selection must not scroll the containing workspace down to this list.
                AutoScrollToSelectedItem = false,
                ItemsSource = allowed,
                ItemsPanel = new FuncTemplate<Panel?>(() => new DeveloperVersionPanel()),
                ItemTemplate = new FuncDataTemplate<CatalogReleaseOption>((release, _) =>
                    release is null ? null : DeveloperVersionRow(release, ReferenceEquals(release, recommended), ReferenceEquals(release, pinned))),
                SelectedIndex = Array.IndexOf(allowed, selected),
                MaxHeight = 230,
                Background = SurfaceBrush
            }, "developer-version-list", "허용된 버전");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
            list.ContainerPrepared += (_, args) =>
            {
                var release = allowed[args.Index];
                if (args.Container is ListBoxItem row)
                    row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var name = new List<string> { release.Version };
                if (ReferenceEquals(release, recommended)) name.Add("권장 버전");
                if (ReferenceEquals(release, pinned)) name.Add("선택한 버전");
                if (DeveloperBuildLabel(release) is { } build) name.Add(build);
                Identify(args.Container, DeveloperVersionId(release), string.Join(", ", name));
            };
            _selectionControls.Add(list);
            list.SelectionChanged += (_, _) =>
            {
                if (_building || _running || list.SelectedIndex < 0) return;
                var release = allowed[list.SelectedIndex];
                if (_config.VersionPolicy == "exact" && ReferenceEquals(release, selected)) return;
                if (!MatchingReleases().Contains(release)) return;
                _config.VersionPolicy = "exact";
                _config.RequestedVersion = release.Version;
                _workspaceFocus = DeveloperVersionId(release);
                SelectionChanged(release);
                Build();
            };
            body.Children.Add(list);
        }
        return Card(body);
    }

    private static string DeveloperVersionId(CatalogReleaseOption release) => "developer-version-" + release.Version;

    private ListBox? FindDeveloperVersionListForFocus(string? id)
    {
        if (id?.StartsWith("developer-version-", StringComparison.Ordinal) != true) return null;
        return PresentationWindow.GetVisualDescendants().OfType<ListBox>().FirstOrDefault(list =>
            AutomationProperties.GetAutomationId(list) == "developer-version-list" &&
            list.SelectedItem is CatalogReleaseOption release && id == DeveloperVersionId(release));
    }

    private static Control? FindDeveloperVersionFocusTarget(ListBox list)
    {
        if (!list.IsEffectivelyEnabled || list.SelectedItem is not CatalogReleaseOption release) return null;

        // ScrollIntoView can create a temporary container while the list measures.
        // Focus the realized row so subsequent keys and UI Automation refer to the visible item.
        list.ScrollIntoView(release);
        list.UpdateLayout();
        return list.ContainerFromItem(release) ?? list;
    }

    private string? FocusAfterDeveloperVersionCheck(CatalogReleaseOption? release)
    {
        if (release is null || !IsPresentationVisible || !ReferenceEquals(SelectedCatalogRelease(), release)) return null;
        if (FocusManager?.GetFocusedElement() is Control { IsEffectivelyEnabled: true } focused && focused is not Window)
            return AutomationProperties.GetAutomationId(focused);
        return DeveloperVersionId(release);
    }

    private Control DeveloperVersionRow(CatalogReleaseOption release, bool recommended, bool pinned)
    {
        var firstLine = release.Notes?.Split(['\r', '\n'], 2)[0].Trim();
        var details = new StackPanel { Spacing = LauncherVisualTokens.SpaceXs };
        details.Children.Add(DeveloperVersionBadges(release, LauncherVisualTokens.FontBody, recommended, pinned));
        if (!string.IsNullOrEmpty(firstLine))
        {
            var preview = Muted(firstLine, LauncherVisualTokens.FontCaption);
            preview.MaxLines = 1;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            details.Children.Add(preview);
        }
        return details;
    }

    private Control DeveloperBuildInformation()
    {
        _developerServiceVersion = new ContentControl();
        RefreshDeveloperServiceVersion();
        return Identify(Card(new StackPanel
        {
            Spacing = LauncherVisualTokens.SpaceSm,
            Children =
            {
                Txt("정보", LauncherVisualTokens.FontSection, true),
                KeyValue("런처 빌드", LauncherDisplayVersion),
                KeyValue("운영체제", CurrentPlatform),
                _developerServiceVersion
            }
        }), "developer-build-info", "런처 정보");
    }

    private void RefreshDeveloperServiceVersion()
    {
        if (_developerServiceVersion is null) return;
        _developerServiceVersion.Content = _serviceVersion is { } version ? KeyValue("서비스 버전", version) : null;
        _developerServiceVersion.IsVisible = _serviceVersion is not null;
    }
}
