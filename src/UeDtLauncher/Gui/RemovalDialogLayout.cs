using Avalonia.Controls;
using Avalonia.Controls.Primitives;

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

        void UpdateSummaryLimit()
        {
            var rowSpacing = layout.RowSpacing * (footer is null ? 1 : 2);
            var available = Math.Max(0, layout.Bounds.Height - (footer?.Bounds.Height ?? 0) - rowSpacing);
            // Leave room for the details header, and for a list viewport when expanded.
            var detailsLimit = details.IsExpanded ? 104 : 52;
            var detailsHeight = details.IsVisible ? Math.Min(detailsLimit, available / 2) : 0;
            scroll.MaxHeight = available - detailsHeight;
        }

        layout.SizeChanged += (_, _) => UpdateSummaryLimit();
        if (footer is not null) footer.SizeChanged += (_, _) => UpdateSummaryLimit();
        details.PropertyChanged += (_, args) =>
        {
            if (args.Property == Control.IsVisibleProperty || args.Property == Expander.IsExpandedProperty)
                UpdateSummaryLimit();
        };
        return scroll;
    }
}
