using Windows.Foundation;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// Lays its children side by side in equal-width columns that share the available width, so the
/// board's column headers and every lane's columns line up. Each column is at least
/// <see cref="MinColumnWidth"/> wide.
/// </summary>
public partial class EqualColumnsPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(EqualColumnsPanel), new PropertyMetadata(12.0, OnLayoutChanged));

    public static readonly DependencyProperty MinColumnWidthProperty = DependencyProperty.Register(
        nameof(MinColumnWidth), typeof(double), typeof(EqualColumnsPanel), new PropertyMetadata(220.0, OnLayoutChanged));

    /// <summary>The gap between columns.</summary>
    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>The narrowest a column gets; below that the panel grows wider than its space.</summary>
    public double MinColumnWidth
    {
        get => (double)GetValue(MinColumnWidthProperty);
        set => SetValue(MinColumnWidthProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((EqualColumnsPanel)d).InvalidateMeasure();

    private double ColumnWidth(double available)
    {
        var count = Children.Count;
        if (count == 0)
        {
            return 0;
        }

        var share = double.IsInfinity(available) ? MinColumnWidth : (available - Spacing * (count - 1)) / count;
        return Math.Max(MinColumnWidth, share);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = ColumnWidth(availableSize.Width);
        var height = 0.0;
        foreach (var child in Children)
        {
            child.Measure(new Size(width, availableSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
        }

        var count = Children.Count;
        return new Size(count == 0 ? 0 : width * count + Spacing * (count - 1), height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = ColumnWidth(finalSize.Width);
        var x = 0.0;
        foreach (var child in Children)
        {
            child.Arrange(new Rect(x, 0, width, finalSize.Height));
            x += width + Spacing;
        }

        return finalSize;
    }
}
