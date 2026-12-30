using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Shapes;

namespace XtremeAgentDeck.Presentation;

public sealed partial class SettingsPage : Page
{
    /// <summary>How far under the menu a section's heading sits after a jump, and how near it counts as "in" it.</summary>
    private const double HeadingGap = 12;

    /// <summary>The section last chosen in the menu, kept while its jump scrolls; any scroll after that follows the page again.</summary>
    private FrameworkElement? _chosen;
    private DateTime _chosenAt;
    private DateTime? _chosenArrivedAt;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _jumpTimer;

    /// <summary>
    /// Whether the page is on screen. Once it is being left, its scrolling, sizing and jump timer do nothing more: they
    /// would measure and focus elements on their way out of the window, in the middle of the move to the next page.
    /// </summary>
    private bool _shown;

    public SettingsPage()
    {
        this.InitializeComponent();
        Loaded += (_, _) =>
        {
            _shown = true;
            FollowScroll();
        };
        Unloaded += (_, _) => Leave();
        SizeChanged += (_, _) => FollowScroll();
    }

    protected override void OnNavigatingFrom(NavigatingCancelEventArgs e)
    {
        Leave();
        base.OnNavigatingFrom(e);
    }

    private void Leave()
    {
        _shown = false;
        _jumpTimer?.Stop();
        _jumpTimer = null;
        _chosen = null;
    }

    /// <summary>The section the menu marks as the one you are in, by its name, such as "AboutSection".</summary>
    public string? CurrentSection { get; private set; }

    /// <summary>A section's link in the menu: brings the section's heading just under the menu, and the focus onto it.</summary>
    private void OnJump(object sender, RoutedEventArgs e)
    {
        if (!_shown || sender is not FrameworkElement { Tag: string name } || FindName(name) is not FrameworkElement section
            || section.Visibility != Visibility.Visible)
        {
            return;
        }

        _chosen = section;
        _chosenAt = DateTime.UtcNow;
        _chosenArrivedAt = null;
        Mark(section);
        if (IsAt(section))
        {
            Arrive(section);
        }
        else
        {
            // The focus waits until the page gets there: focusing now would scroll the heading into view on its own,
            // and cut the jump short.
            PageScroller.ChangeView(null, OffsetOf(section), null, disableAnimation: SystemDisplay.ReduceMotion);
            FinishJump(section);
        }
    }

    /// <summary>
    /// Sees the jump through: a page just opened may still be growing, so a jump can stop short of its section, and one
    /// with no motion may land without a scroll event to say so.
    /// </summary>
    private void FinishJump(FrameworkElement section)
    {
        _jumpTimer?.Stop();
        var timer = _jumpTimer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        var last = PageScroller.VerticalOffset;
        timer.Tick += (_, _) =>
        {
            var waited = DateTime.UtcNow - _chosenAt;
            if (!_shown || _chosen != section || _chosenArrivedAt is not null)
            {
                timer.Stop();
            }
            else if (waited > TimeSpan.FromSeconds(2))
            {
                // The jump never got there: the page is wherever it was left, so the mark follows it again.
                timer.Stop();
                _chosen = null;
                FollowScroll();
            }
            else if (IsAt(section))
            {
                timer.Stop();
                Arrive(section);
            }
            else if (waited > TimeSpan.FromMilliseconds(300) && Math.Abs(PageScroller.VerticalOffset - last) < 0.5)
            {
                PageScroller.ChangeView(null, OffsetOf(section), null, disableAnimation: true);
            }

            last = PageScroller.VerticalOffset;
        };
        timer.Start();
    }

    /// <summary>The page's offset that puts a section's heading just under the menu, or as near as the page goes.</summary>
    private double OffsetOf(FrameworkElement section) =>
        Math.Clamp(section.TransformToVisual(Sections).TransformPoint(default).Y - HeadingGap, 0, PageScroller.ScrollableHeight);

    private bool IsAt(FrameworkElement section) => Math.Abs(PageScroller.VerticalOffset - OffsetOf(section)) < 1;

    private void Arrive(FrameworkElement section)
    {
        _chosenArrivedAt = DateTime.UtcNow;
        FocusHeading(section);
    }

    /// <summary>Puts the focus on a section's heading, which is a Tab stop only while it has it.</summary>
    private static void FocusHeading(FrameworkElement section)
    {
        if (section is Panel { Children: [Control heading, ..] })
        {
            heading.IsTabStop = true;
            heading.LostFocus += OnHeadingLostFocus;
            heading.Focus(FocusState.Keyboard);
        }
    }

    private static void OnHeadingLostFocus(object sender, RoutedEventArgs e)
    {
        var heading = (Control)sender;
        heading.LostFocus -= OnHeadingLostFocus;
        heading.IsTabStop = false;
    }

    private void OnPageScrolled(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!_shown)
        {
            return;
        }

        // A jump passes other sections on its way: the chosen one stays marked until the page has reached it (or the jump
        // was cut short). After that, a scroll away from it follows the page again.
        if (_chosen is { } chosen)
        {
            if (IsAt(chosen))
            {
                if (_chosenArrivedAt is null)
                {
                    Arrive(chosen);
                }

                return;
            }

            if (_chosenArrivedAt is null && DateTime.UtcNow - _chosenAt < TimeSpan.FromSeconds(2))
            {
                return;
            }

            _chosen = null;
        }

        FollowScroll();
    }

    /// <summary>Marks the section you are in: the last one whose heading has reached the top, or the last one at the very bottom.</summary>
    private void FollowScroll()
    {
        if (!_shown)
        {
            return;
        }

        if (_chosen is not null)
        {
            Mark(_chosen);
            return;
        }

        var shown = Menu.Children.OfType<FrameworkElement>()
            .Where(link => link.Visibility == Visibility.Visible)
            .Select(link => FindName((string)link.Tag) as FrameworkElement)
            .OfType<FrameworkElement>()
            .Where(section => section.Visibility == Visibility.Visible)
            .ToList();
        if (shown.Count == 0)
        {
            return;
        }

        var current = shown[0];
        if (PageScroller.ScrollableHeight > 0 && PageScroller.VerticalOffset >= PageScroller.ScrollableHeight - 1)
        {
            current = shown[^1];
        }
        else
        {
            // Measured within the page, which doesn't move as it scrolls, against the offset: right after a jump, where
            // a section is on screen may not have caught up with the offset yet.
            foreach (var section in shown)
            {
                if (section.TransformToVisual(Sections).TransformPoint(default).Y - PageScroller.VerticalOffset <= HeadingGap * 4)
                {
                    current = section;
                }
            }
        }

        Mark(current);
    }

    /// <summary>Marks a section's link as the current one, and scrolls the menu sideways to show it.</summary>
    private void Mark(FrameworkElement section)
    {
        if (CurrentSection == section.Name)
        {
            return;
        }

        CurrentSection = section.Name;
        foreach (var link in Menu.Children.OfType<HyperlinkButton>())
        {
            var isCurrent = (string)link.Tag == section.Name;
            if (link.Content is Panel { Children: [_, Rectangle mark] })
            {
                mark.Opacity = isCurrent ? 1 : 0;
            }

            AutomationProperties.SetItemStatus(link, isCurrent ? "Current section" : "");
            if (isCurrent && link.ActualWidth > 0)
            {
                var left = link.TransformToVisual(Menu).TransformPoint(default).X;
                var right = left + link.ActualWidth;
                var view = MenuScroller.HorizontalOffset;
                var width = MenuScroller.ViewportWidth;
                if (left < view)
                {
                    MenuScroller.ChangeView(left, null, null, disableAnimation: SystemDisplay.ReduceMotion);
                }
                else if (right > view + width)
                {
                    MenuScroller.ChangeView(right - width, null, null, disableAnimation: SystemDisplay.ReduceMotion);
                }
            }
        }
    }
}
