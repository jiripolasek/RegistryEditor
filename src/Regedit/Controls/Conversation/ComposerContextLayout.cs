// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace JPSoftworks.Regedit.Controls.Conversation;

public sealed partial class ComposerContextLayout : NonVirtualizingLayout
{
    private const double Spacing = 4;

    protected override Size MeasureOverride(NonVirtualizingLayoutContext context, Size availableSize)
    {
        foreach (var child in context.Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return LayoutItems(context, availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(NonVirtualizingLayoutContext context, Size finalSize)
    {
        LayoutItems(context, finalSize.Width, arrange: true);
        return finalSize;
    }

    private static Size LayoutItems(NonVirtualizingLayoutContext context, double width, bool arrange)
    {
        double rowWidth = 0, rowHeight = 0, y = 0, widestRow = 0;
        foreach (var child in context.Children)
        {
            var size = child.DesiredSize;
            var x = rowWidth > 0 ? rowWidth + Spacing : 0;
            if (x > 0 && x + size.Width > width)
            {
                y += rowHeight + Spacing;
                x = 0;
                rowHeight = 0;
            }

            if (arrange)
            {
                child.Arrange(new Rect(x, y, size.Width, size.Height));
            }

            rowWidth = x + size.Width;
            rowHeight = Math.Max(rowHeight, size.Height);
            widestRow = Math.Max(widestRow, rowWidth);
        }

        return new Size(widestRow, y + rowHeight);
    }
}
