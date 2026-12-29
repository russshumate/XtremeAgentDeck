using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// The dashboard's sections, all one under another when there is room; on a phone-narrow width, one at a time (the key
/// figures first, then a chart per screen), with Previous and Next above them, and a swipe to turn the page. A section is
/// a child of the panel given as <see cref="Sections"/> whose name (its screen-reader name) is its title;
/// children with no name, such as a message, always show.
/// </summary>
[Microsoft.UI.Xaml.Markup.ContentProperty(Name = nameof(Sections))]
public sealed partial class DashboardPager : UserControl
{
    public static readonly DependencyProperty SectionsProperty = DependencyProperty.Register(
        nameof(Sections), typeof(UIElement), typeof(DashboardPager), new PropertyMetadata(null, (d, e) =>
        {
            var pager = (DashboardPager)d;
            pager._presenter.Content = e.NewValue;
            pager.Lay();
        }));

    /// <summary>The panel whose named children are the sections.</summary>
    public UIElement? Sections
    {
        get => (UIElement?)GetValue(SectionsProperty);
        set => SetValue(SectionsProperty, value);
    }

    /// <summary>Narrower than this, the sections show one at a time.</summary>
    public const double PagedBelow = 600;

    private readonly Button _previous = NavButton("\uE76B", "Previous", "DashboardPreviousButton");
    private readonly Button _next = NavButton("\uE76C", "Next", "DashboardNextButton");
    private readonly TextBlock _where = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Grid _bar = new() { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
    private readonly ContentPresenter _presenter = new();
    private int _index;

    public DashboardPager()
    {
        IsTabStop = false;
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_where, 1);
        Grid.SetColumn(_next, 2);
        _bar.Children.Add(_previous);
        _bar.Children.Add(_where);
        _bar.Children.Add(_next);
        AutomationProperties.SetAutomationId(_where, "DashboardPage");
        AutomationProperties.SetLiveSetting(_where, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _previous.Click += (_, _) => Turn(-1);
        _next.Click += (_, _) => Turn(1);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(_presenter, 1);
        root.Children.Add(_bar);
        root.Children.Add(_presenter);
        Content = root;

        // A swipe across turns the page.
        _presenter.ManipulationMode = ManipulationModes.TranslateX | ManipulationModes.TranslateRailsX;
        _presenter.ManipulationCompleted += (_, e) =>
        {
            if (IsPaged && Math.Abs(e.Cumulative.Translation.X) > 60 && Math.Abs(e.Cumulative.Translation.X) > Math.Abs(e.Cumulative.Translation.Y))
            {
                Turn(e.Cumulative.Translation.X < 0 ? 1 : -1);
            }
        };

        SizeChanged += (_, _) => Lay();
        Loaded += (_, _) => Lay();
    }

    /// <summary>True while the sections show one at a time.</summary>
    public bool IsPaged { get; private set; }

    /// <summary>The section showing, while paged.</summary>
    public int Index => _index;

    /// <summary>The sections' titles, in order.</summary>
    public IReadOnlyList<string> Titles => [.. Pages().Select(AutomationProperties.GetName)];

    /// <summary>Shows a section, while paged.</summary>
    public void Show(int index)
    {
        _index = Math.Clamp(index, 0, Math.Max(0, Pages().Count - 1));
        Lay();
    }

    private void Turn(int by) => Show(_index + by);

    /// <summary>A new page starts at its top, with Previous and Next in view.</summary>
    private void ToTop()
    {
        for (var parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(this); parent is not null; parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent))
        {
            if (parent is ScrollViewer scroller)
            {
                scroller.ChangeView(null, 0, null, disableAnimation: true);
                return;
            }
        }
    }

    private List<FrameworkElement> Pages() =>
        _presenter.Content is Panel panel
            ? [.. panel.Children.OfType<FrameworkElement>().Where(c => AutomationProperties.GetName(c) is { Length: > 0 })]
            : [];

    private (bool Paged, int Index) _shown;

    private void Lay()
    {
        var pages = Pages();
        IsPaged = ActualWidth > 0 && ActualWidth < PagedBelow && pages.Count > 1;
        if (IsPaged && _shown != (IsPaged, _index))
        {
            DispatcherQueue.TryEnqueue(ToTop);
        }

        _shown = (IsPaged, _index);
        _bar.Visibility = IsPaged ? Visibility.Visible : Visibility.Collapsed;
        _index = Math.Clamp(_index, 0, Math.Max(0, pages.Count - 1));
        for (var i = 0; i < pages.Count; i++)
        {
            pages[i].Visibility = !IsPaged || i == _index ? Visibility.Visible : Visibility.Collapsed;
        }

        if (IsPaged)
        {
            _where.Text = $"{AutomationProperties.GetName(pages[_index])} · {_index + 1} of {pages.Count}";
            _previous.IsEnabled = _index > 0;
            _next.IsEnabled = _index < pages.Count - 1;
        }
    }

    private static Button NavButton(string glyph, string name, string id)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, MinWidth = 44, MinHeight = 40 };
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        ToolTipService.SetToolTip(button, name);
        return button;
    }
}
