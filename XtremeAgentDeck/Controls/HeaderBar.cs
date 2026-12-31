using Windows.Foundation;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// Lays out the board's header: its first child is the title, the second the search box, the third the toolbar.
/// When the window is wide enough the three share one line, the toolbar at the right end. When it isn't, the toolbar
/// moves to a line of its own under them and wraps there, so no button is ever cut off or out of reach. With
/// <see cref="StackSearch"/> (a phone), the search box takes a line of its own too.
/// </summary>
/// <remarks>
/// A grid can't do this: it measures a child spanning an Auto column with no width at all, so a toolbar spanning the
/// search box's column would never wrap. The children keep their order, so the tab order stays title, search, toolbar.
/// </remarks>
public partial class HeaderBar : Panel
{
    public static readonly DependencyProperty StackSearchProperty = DependencyProperty.Register(
        nameof(StackSearch), typeof(bool), typeof(HeaderBar), new PropertyMetadata(false, Changed));

    public static readonly DependencyProperty ColumnSpacingProperty = DependencyProperty.Register(
        nameof(ColumnSpacing), typeof(double), typeof(HeaderBar), new PropertyMetadata(12.0, Changed));

    public static readonly DependencyProperty RowSpacingProperty = DependencyProperty.Register(
        nameof(RowSpacing), typeof(double), typeof(HeaderBar), new PropertyMetadata(10.0, Changed));

    public static readonly DependencyProperty MinTitleWidthProperty = DependencyProperty.Register(
        nameof(MinTitleWidth), typeof(double), typeof(HeaderBar), new PropertyMetadata(220.0, Changed));

    private Layout _layout;

    /// <summary>The search box on a line of its own, the whole width (a phone).</summary>
    public bool StackSearch
    {
        get => (bool)GetValue(StackSearchProperty);
        set => SetValue(StackSearchProperty, value);
    }

    /// <summary>The gap between the title, the search box and the toolbar on one line.</summary>
    public double ColumnSpacing
    {
        get => (double)GetValue(ColumnSpacingProperty);
        set => SetValue(ColumnSpacingProperty, value);
    }

    /// <summary>The gap between lines.</summary>
    public double RowSpacing
    {
        get => (double)GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>The narrowest the title gets before the toolbar moves to a line of its own.</summary>
    public double MinTitleWidth
    {
        get => (double)GetValue(MinTitleWidthProperty);
        set => SetValue(MinTitleWidthProperty, value);
    }

    /// <summary>True while the toolbar sits on a line of its own, under the title.</summary>
    public bool ToolbarOnOwnLine => _layout is not Layout.OneLine;

    /// <summary>The width the header needs to keep the title (at its narrowest), the search box and every button on one line.</summary>
    public double OneLineWidth { get; private set; }

    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((HeaderBar)d).InvalidateMeasure();

    private enum Layout { OneLine, ToolbarBelow, AllStacked }

    private UIElement? Title => Children.Count > 0 ? Children[0] : null;

    private UIElement? Search => Children.Count > 1 ? Children[1] : null;

    private UIElement? Toolbar => Children.Count > 2 ? Children[2] : null;

    private static bool Shown(UIElement? e) => e is { Visibility: Visibility.Visible };

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = availableSize.Width;
        var unbounded = double.IsInfinity(width);
        var gap = ColumnSpacing;

        // The toolbar's width on one line: measured with no limit, a wrapping row keeps all its buttons on one line.
        var toolbarLine = 0.0;
        if (Shown(Toolbar))
        {
            Toolbar!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            toolbarLine = Toolbar.DesiredSize.Width;
        }

        var searchWidth = 0.0;
        if (Shown(Search))
        {
            Search!.Measure(new Size(StackSearch || unbounded ? width : Math.Max(0, width - MinTitleWidth - gap), double.PositiveInfinity));
            searchWidth = Search.DesiredSize.Width;
        }

        double Beside(double w) => w > 0 ? w + gap : 0;
        OneLineWidth = MinTitleWidth + Beside(searchWidth) + Beside(toolbarLine);

        _layout = StackSearch || (!unbounded && width < MinTitleWidth + Beside(searchWidth))
            ? Layout.AllStacked
            : unbounded || width + 0.5 >= OneLineWidth
                ? Layout.OneLine
                : Layout.ToolbarBelow;

        switch (_layout)
        {
            case Layout.OneLine:
            {
                var titleWidth = unbounded ? double.PositiveInfinity : Math.Max(0, width - Beside(searchWidth) - Beside(toolbarLine));
                Title?.Measure(new Size(titleWidth, double.PositiveInfinity));
                var title = Title?.DesiredSize ?? default;
                var height = Math.Max(title.Height, Math.Max(Shown(Search) ? Search!.DesiredSize.Height : 0, Shown(Toolbar) ? Toolbar!.DesiredSize.Height : 0));
                return new Size(unbounded ? title.Width + Beside(searchWidth) + Beside(toolbarLine) : width, height);
            }

            case Layout.ToolbarBelow:
            {
                Title?.Measure(new Size(Math.Max(0, width - Beside(searchWidth)), double.PositiveInfinity));
                Toolbar!.Measure(new Size(width, double.PositiveInfinity));
                var top = Math.Max(Title?.DesiredSize.Height ?? 0, Shown(Search) ? Search!.DesiredSize.Height : 0);
                return new Size(width, top + RowSpacing + Toolbar.DesiredSize.Height);
            }

            default:
            {
                Title?.Measure(new Size(width, double.PositiveInfinity));
                if (Shown(Toolbar))
                {
                    Toolbar!.Measure(new Size(width, double.PositiveInfinity));
                }

                var height = Title?.DesiredSize.Height ?? 0;
                foreach (var below in new[] { Search, Toolbar }.Where(Shown))
                {
                    height += RowSpacing + below!.DesiredSize.Height;
                }

                return new Size(width, height);
            }
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var width = finalSize.Width;
        var gap = ColumnSpacing;
        var search = Shown(Search) ? Search!.DesiredSize : default;
        var toolbar = Shown(Toolbar) ? Toolbar!.DesiredSize : default;

        switch (_layout)
        {
            case Layout.OneLine:
            {
                var height = finalSize.Height;
                var right = width;
                if (Shown(Toolbar))
                {
                    right -= toolbar.Width;
                    Toolbar!.Arrange(new Rect(right, (height - toolbar.Height) / 2, toolbar.Width, toolbar.Height));
                    right -= gap;
                }

                if (Shown(Search))
                {
                    right -= search.Width;
                    Search!.Arrange(new Rect(right, (height - search.Height) / 2, search.Width, search.Height));
                    right -= gap;
                }

                var title = Title?.DesiredSize ?? default;
                Title?.Arrange(new Rect(0, (height - title.Height) / 2, Math.Max(0, right), title.Height));
                break;
            }

            case Layout.ToolbarBelow:
            {
                var title = Title?.DesiredSize ?? default;
                var top = Math.Max(title.Height, search.Height);
                if (Shown(Search))
                {
                    Search!.Arrange(new Rect(width - search.Width, (top - search.Height) / 2, search.Width, search.Height));
                }

                Title?.Arrange(new Rect(0, (top - title.Height) / 2, Math.Max(0, width - (search.Width > 0 ? search.Width + gap : 0)), title.Height));
                Toolbar!.Arrange(new Rect(0, top + RowSpacing, width, toolbar.Height));
                break;
            }

            default:
            {
                var title = Title?.DesiredSize ?? default;
                Title?.Arrange(new Rect(0, 0, width, title.Height));
                var y = title.Height;
                foreach (var below in new[] { Search, Toolbar }.Where(Shown))
                {
                    y += RowSpacing;
                    below!.Arrange(new Rect(0, y, width, below.DesiredSize.Height));
                    y += below.DesiredSize.Height;
                }

                break;
            }
        }

        return finalSize;
    }
}
