using Windows.Foundation;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// Lays its children in a row, left to right, and starts a new row when the next one doesn't fit: a row of buttons
/// that stays whole on a phone instead of running off the screen.
/// </summary>
public partial class WrapRow : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(WrapRow), new PropertyMetadata(8.0, (d, _) => ((WrapRow)d).InvalidateMeasure()));

    /// <summary>The gap between children, across and down.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return Lay(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Lay(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Lay(double width, bool arrange)
    {
        double x = 0, y = 0, rowHeight = 0, widest = 0;
        foreach (var child in Children)
        {
            if (child.Visibility == Visibility.Collapsed)
            {
                continue;
            }

            var size = child.DesiredSize;
            // A little room for rounding: laid out at its own measured width, a row must not wrap its last child.
            if (x > 0 && x + size.Width > width + 0.5)
            {
                y += rowHeight + Spacing;
                x = 0;
                rowHeight = 0;
            }

            if (arrange)
            {
                child.Arrange(new Rect(x, y, size.Width, size.Height));
            }

            x += size.Width + Spacing;
            rowHeight = Math.Max(rowHeight, size.Height);
            widest = Math.Max(widest, x - Spacing);
        }

        return new Size(widest, y + rowHeight);
    }
}
