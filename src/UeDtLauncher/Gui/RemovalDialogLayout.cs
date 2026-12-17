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
    internal static ScrollViewer ScrollSummary(Grid layout, Control summary, Expander details, Control? footer = null)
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
        }

        layout.LayoutUpdated += (_, _) => UpdateSummaryLimit();
        return scroll;
    }
}
