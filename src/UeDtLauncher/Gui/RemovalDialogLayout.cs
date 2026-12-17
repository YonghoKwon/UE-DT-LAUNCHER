using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace UeDtLauncher.Gui;

internal static class RemovalDialogLayout
{
    internal static ScrollViewer ScrollSummary(Grid layout, Control summary, Expander details, Control? footer = null,
        bool fitWindow = false, Func<bool>? deferFit = null)
    {
        var scroll = new ScrollViewer
        {
            Content = summary,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        var detailList = (ScrollViewer)details.Content!;
        var integrated = new StackPanel { Spacing = layout.RowSpacing };
        var combined = false;
        var fitQueued = false;
        var desiredHeight = 0d;
        Window? automaticWindow = null;
        if (fitWindow)
        {
            layout.AttachedToVisualTree += (_, _) =>
            {
                if (TopLevel.GetTopLevel(layout) is not Window window) return;
                automaticWindow = window;
                window.Resized += (_, args) =>
                {
                    if (args.Reason == WindowResizeReason.User && window.WindowState == WindowState.Normal)
                        automaticWindow = null;
                };
                window.PropertyChanged += (_, args) =>
                {
                    if (args.Property == Window.WindowStateProperty && window.WindowState == WindowState.Normal)
                        layout.InvalidateMeasure();
                };
            };
        }
        bool CanFit(Window window) => automaticWindow == window && window.IsVisible &&
            window.WindowState == WindowState.Normal && deferFit?.Invoke() != true;
        AutomationProperties.SetName(scroll, "삭제 요약과 자세히");
        scroll.KeyDown += (_, args) =>
        {
            if (!combined || !scroll.IsFocused) return;
            if (args.Key == Key.End) scroll.ScrollToEnd();
            else if (args.Key == Key.Home) scroll.ScrollToHome();
            else return;
            args.Handled = true;
        };
        void UpdateSummaryLimit()
        {
            var rowSpacing = layout.RowSpacing * (footer is null ? 1 : 2);
            var available = Math.Max(0, layout.Bounds.Height - (footer?.Bounds.Height ?? 0) - rowSpacing);
            var header = details.GetVisualDescendants().OfType<ToggleButton>().FirstOrDefault();
            var headerHeight = header is { Bounds.Height: > 0 } ? header.Bounds.Height : 48;
            // Keep at least two short lines of the list visible when it has its own viewport.
            const double minimumListHeight = 40;
            var summaryHeight = details.IsExpanded ? summary.DesiredSize.Height : 0;
            var combine = details.IsVisible && available - summaryHeight < headerHeight + minimumListHeight;
            if (combined != combine)
            {
                var focus = TopLevel.GetTopLevel(details)?.FocusManager?.GetFocusedElement() as Control;
                var restoreFocus = focus is not null && (focus == details || details.IsVisualAncestorOf(focus));
                combined = combine;
                if (combined)
                {
                    layout.Children.Remove(details);
                    scroll.Content = null;
                    integrated.Children.Add(summary);
                    integrated.Children.Add(details);
                    detailList.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    scroll.Content = integrated;
                }
                else
                {
                    integrated.Children.Clear();
                    detailList.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    scroll.Content = summary;
                    layout.Children.Add(details);
                }
                if (restoreFocus) Dispatcher.UIThread.Post(() => focus!.Focus());
            }
            // In the separate details row, keep the closed header next to the summary.
            // An expanded list can use the entire remaining row.
            details.VerticalAlignment = details.IsExpanded && !combined
                ? VerticalAlignment.Stretch : VerticalAlignment.Top;
            scroll.Focusable = combined;
            var reserved = details.IsVisible && !combined
                ? Math.Min(available, headerHeight + (details.IsExpanded ? minimumListHeight : 0))
                : 0;
            scroll.MaxHeight = available - reserved;

            if (automaticWindow is not { } window || !CanFit(window) || layout.Bounds.Height <= 0) return;
            var detailsHeight = !details.IsVisible ? 0 : details.IsExpanded
                ? headerHeight + ((Control)detailList.Content!).DesiredSize.Height
                : details.DesiredSize.Height;
            var chromeAndFooter = layout.Margin.Top + layout.Margin.Bottom + (footer?.DesiredSize.Height ?? 0);
            if (layout.Parent is Grid outer)
                chromeAndFooter += outer.Margin.Top + outer.Margin.Bottom +
                    outer.RowSpacing * (outer.RowDefinitions.Count - 1) +
                    outer.Children.Where(child => child != layout && child.IsVisible).Sum(child => child.DesiredSize.Height);
            desiredHeight = Math.Ceiling(chromeAndFooter + rowSpacing + summary.DesiredSize.Height + detailsHeight);
            if (fitQueued) return;
            fitQueued = true;
            Dispatcher.UIThread.Post(() =>
            {
                fitQueued = false;
                if (CanFit(window)) FitHeight(window, desiredHeight);
            }, DispatcherPriority.Background);
        }

        layout.LayoutUpdated += (_, _) => UpdateSummaryLimit();
        return scroll;
    }

    private static void FitHeight(Window window, double desired)
    {
        var screen = window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary;
        var frame = Math.Max(0, (window.FrameSize?.Height ?? window.ClientSize.Height) - window.ClientSize.Height);
        var limit = screen is null ? window.MaxHeight :
            Math.Min(window.MaxHeight, Math.Floor(screen.WorkingArea.Height / screen.Scaling - Math.Max(48, frame)));
        var height = Math.Clamp(desired, Math.Min(window.MinHeight, limit), limit);
        if (Math.Abs(window.Height - height) >= 1) window.Height = height;
        if (screen is null) return;
        var work = screen.WorkingArea;
        var bottom = Math.Max(work.Y, work.Bottom - (int)Math.Ceiling((height + frame) * screen.Scaling));
        var y = Math.Clamp(window.Position.Y, work.Y, bottom);
        if (window.Position.Y != y) window.Position = new PixelPoint(window.Position.X, y);
    }
}
