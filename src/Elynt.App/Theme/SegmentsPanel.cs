using System.Windows;
using System.Windows.Controls;

namespace Elynt.App.Theme;

/// <summary>
/// Lays out a pick-one choice's segments (the <c>Segmented</c> style): side by side when they all fit, else one under
/// another, each as wide as the widest. Wrapping would leave one segment alone on a second line ("Ultimate" in the
/// narrow detail pane), which reads as a separate control.
/// </summary>
public sealed class SegmentsPanel : Panel
{
    private bool _stacked;

    protected override Size MeasureOverride(Size availableSize)
    {
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        double rowWidth = 0, rowHeight = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(unbounded);
            rowWidth += child.DesiredSize.Width;
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
        }

        _stacked = rowWidth > availableSize.Width;
        if (!_stacked)
            return new Size(rowWidth, rowHeight);

        // One under another: each segment gets the room there is, and the column is as wide as the widest.
        var column = new Size(availableSize.Width, double.PositiveInfinity);
        double width = 0, height = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(column);
            width = Math.Max(width, child.DesiredSize.Width);
            height += child.DesiredSize.Height;
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double offset = 0;
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            child.Arrange(_stacked
                ? new Rect(0, offset, finalSize.Width, size.Height)
                : new Rect(offset, 0, size.Width, finalSize.Height));
            offset += _stacked ? size.Height : size.Width;
        }
        return finalSize;
    }
}
