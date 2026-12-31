using Windows.System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;

namespace XtremeAgentDeck.Presentation;

public sealed partial class BoardPage : Page
{
    public BoardPage()
    {
        this.InitializeComponent();
        WatchPanelSizes();
        AddHandler(KeyDownEvent, new KeyEventHandler(OnPageKeyDown), handledEventsToo: true);
        AddHandler(KeyUpEvent, new KeyEventHandler((_, e) => _controlDown &= e.Key != VirtualKey.Control), handledEventsToo: true);

        // Arrow keys move between cards. Handled here, before the scroll viewer would scroll with them.
        WideLanes.AddHandler(KeyDownEvent, new KeyEventHandler((_, e) => MoveFocus(WideLanes, e, narrow: false)), handledEventsToo: true);
        NarrowLanes.AddHandler(KeyDownEvent, new KeyEventHandler((_, e) => MoveFocus(NarrowLanes, e, narrow: true)), handledEventsToo: true);

        // A side panel takes the keyboard focus when it opens, and gives it back to where it was when it closes, so a
        // keyboard or screen reader user lands in the panel and isn't left at the top of the page after it.
        // Views popped out into windows of their own last time open again, once the board's model is here.
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is not null)
            {
                PopOutWindows.StartFor(this);
            }

            WatchArrivals((e.NewValue as BoardViewModel)?.Model.Notices.Stack);
        };

        foreach (var panel in new FrameworkElement[] { DetailsPanel, WelcomePanel, DigestPanel, InboxPanel, ShelfPanel, ActPanel, ReportPanel, NewSessionPanel })
        {
            panel.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => OnPanelShownOrHidden(panel));
        }

        Loaded += (_, _) =>
        {
            FocusManager.GettingFocus -= OnGettingFocus;
            FocusManager.GettingFocus += OnGettingFocus;
        };
        Unloaded += (_, _) => FocusManager.GettingFocus -= OnGettingFocus;
    }

    /// <summary>Back from Settings with "Show the welcome": the board opens it.</summary>
    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (WelcomeRequest.Take()
            && DataContext?.GetType().GetProperty("OpenWelcome")?.GetValue(DataContext) is System.Windows.Input.ICommand open)
        {
            open.Execute(null);
        }
    }

    private readonly Dictionary<FrameworkElement, (Control Control, string? CardId)> _focusBeforePanel = [];

    private void OnPanelShownOrHidden(FrameworkElement panel)
    {
        if (XamlRoot is null)
        {
            return;
        }

        if (panel.Visibility == Visibility.Visible)
        {
            // From the keyboard, the focus shows where it went; from a click or a tap, it moves without a ring.
            var how = FocusState.Programmatic;
            if (FocusManager.GetFocusedElement(XamlRoot) is Control before && !IsInside(before, panel))
            {
                _focusBeforePanel[panel] = (before, (before.DataContext as CardView)?.Id);
                how = before.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;

                // Opened while its card was being drawn again: the panel takes the focus now, and gives it to the card.
                if (_fallingFocus is { } falling && ReferenceEquals(falling.At, before))
                {
                    _focusBeforePanel[panel] = (before, falling.CardId);
                    _fallingFocus = null;
                }
            }

            var from = FocusManager.GetFocusedElement(XamlRoot);
            var cardId = _focusBeforePanel.TryGetValue(panel, out var opener) ? opener.CardId : null;
            DispatcherQueue.TryEnqueue(() => FocusFirstIn(panel, how, from, cardId));
        }
        else if (_focusBeforePanel.Remove(panel, out var was))
        {
            var now = FocusManager.GetFocusedElement(XamlRoot);
            var how = (now as Control)?.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;

            // A card may have been drawn again while the panel was open: find it again by its session.
            if (was.CardId is { } id)
            {
                FocusCard(id, how, () => now);
            }
            else if (was.Control.XamlRoot is not null && IsShown(was.Control))
            {
                was.Control.Focus(how);
            }
        }
    }

    /// <summary>
    /// When a card changes place, its column is drawn again with new buttons, and the focus falls from the old button
    /// to the top of the page. Then it goes back to the same card, so an update never costs a keyboard or screen reader
    /// user their place. The old button is off the page by then; when you move the focus yourself, it is still on it.
    /// </summary>
    private void OnGettingFocus(object? sender, GettingFocusEventArgs e)
    {
        if (XamlRoot is not { } root || e.OldFocusedElement is not Control old || old.XamlRoot != root)
        {
            return;
        }

        if (old.IsLoaded)
        {
            _fallingFocus = null; // Moved by you, or back on its card.
        }
        else if (_fallingFocus is { } falling && ReferenceEquals(falling.At, old))
        {
            falling.At = e.NewFocusedElement; // Onto another button of the old column, which goes too: follow it down.
        }
        else if (old is Button { DataContext: CardView card })
        {
            var fall = _fallingFocus = new FallingFocus(card.Id) { At = e.NewFocusedElement };
            var how = old.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
            DispatcherQueue.TryEnqueue(() => FocusCard(fall.CardId, how, () => ReferenceEquals(_fallingFocus, fall) ? fall.At : fall));
        }
    }

    private FallingFocus? _fallingFocus;

    /// <summary>Where the focus has fallen to, on its way from a card that was drawn again.</summary>
    private sealed class FallingFocus(string cardId)
    {
        public string CardId { get; } = cardId;

        public object? At { get; set; }
    }

    /// <summary>
    /// Moves the focus to a card, once it is drawn. Gives up when the focus is no longer where <paramref name="from"/>
    /// says, because you moved it, or when the card has left the board.
    /// </summary>
    private void FocusCard(string id, FocusState how, Func<object?> from)
    {
        if (!IsDone())
        {
            LayoutUpdated += OnLayoutUpdated;
        }

        void OnLayoutUpdated(object? sender, object e)
        {
            if (IsDone())
            {
                LayoutUpdated -= OnLayoutUpdated;
            }
        }

        bool IsDone() => XamlRoot is null
            || !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), from())
            || !IsOnBoard(id)
            || (FindCard(this, id) is { } card && card.Focus(how));
    }

    /// <summary>True when the card is in a column of a lane that isn't folded.</summary>
    private bool IsOnBoard(string id) => WideLanes.ItemsSource is IEnumerable<LaneView> lanes
        && lanes.Any(lane => lane.IsOpen && lane.Columns.Any(column => column.Cards.Any(card => card.Id == id)));

    /// <summary>
    /// Moves the focus to the panel's first control. On a busy machine the panel may not be laid out yet, with nothing
    /// in it to take the focus: then it tries again after each layout, until the panel closes or you move the focus
    /// yourself. The card it was opened from may be drawn again meanwhile: that isn't you moving the focus.
    /// </summary>
    private void FocusFirstIn(FrameworkElement panel, FocusState how, object? from, string? cardId)
    {
        if (TryFocus())
        {
            return;
        }

        panel.LayoutUpdated += OnLayoutUpdated;

        void OnLayoutUpdated(object? sender, object e)
        {
            if (panel.Visibility != Visibility.Visible || XamlRoot is null
                || !IsUnmoved(FocusManager.GetFocusedElement(XamlRoot)) || TryFocus())
            {
                panel.LayoutUpdated -= OnLayoutUpdated;
            }
        }

        bool IsUnmoved(object? now) => ReferenceEquals(now, from)
            || (cardId is not null && now is Button { DataContext: CardView card } && card.Id == cardId)
            || (cardId is not null && _fallingFocus is { } falling && falling.CardId == cardId && ReferenceEquals(falling.At, now));

        bool TryFocus() => panel.Visibility == Visibility.Visible
            && FocusManager.FindFirstFocusableElement(panel) is Control first && first.Focus(how);
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node == container)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsShown(DependencyObject element)
    {
        for (var node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is UIElement { Visibility: Visibility.Collapsed })
            {
                return false;
            }
        }

        return true;
    }

    // Tracked from the key events too, since not every platform reports the key state on demand.
    private bool _controlDown;

    /// <summary>The "/" key on most keyboards.</summary>
    private const VirtualKey Slash = (VirtualKey)191;

    /// <summary>Ctrl+F from anywhere on the board, or "/" when not typing: to the search box.</summary>
    private void OnPageKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Control)
        {
            _controlDown = true;
            return;
        }

        var typing = e.OriginalSource is TextBox or PasswordBox or AutoSuggestBox;
        if ((e.Key == VirtualKey.F && (_controlDown || IsDown(VirtualKey.Control)))
            || (!typing && e.Key is Slash or VirtualKey.Divide))
        {
            SearchBox.Focus(FocusState.Keyboard);
            SearchBox.SelectAll();
            e.Handled = true;
        }
    }

    private static bool IsDown(VirtualKey key) =>
        Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private static void MoveFocus(ItemsControl lanes, KeyRoutedEventArgs e, bool narrow)
    {
        MoveDirection? direction = e.Key switch
        {
            VirtualKey.Up => MoveDirection.Up,
            VirtualKey.Down => MoveDirection.Down,
            VirtualKey.Left => MoveDirection.Left,
            VirtualKey.Right => MoveDirection.Right,
            _ => null,
        };
        if (direction is null
            || (e.OriginalSource as FrameworkElement)?.DataContext is not CardView card
            || lanes.ItemsSource is not IEnumerable<LaneView> laneViews)
        {
            return;
        }

        e.Handled = true;
        var next = BoardNavigation.Next(laneViews, card.Id, direction.Value, narrow);
        if (next is not null && next != card.Id && FindCard(lanes, next) is { } button)
        {
            button.Focus(FocusState.Keyboard);
            button.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = !SystemDisplay.ReduceMotion });
        }
    }

    /// <summary>The card's button on screen (not in a part that is out of sight).</summary>
    private static Button? FindCard(DependencyObject root, string id)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: Visibility.Collapsed })
            {
                continue; // The other board (wide or narrow) holds the same cards, out of sight.
            }

            if (child is Button { DataContext: CardView card } button && card.Id == id
                && AutomationProperties.GetAutomationId(button) != "CardArchiveButton")
            {
                return button;
            }

            if (FindCard(child, id) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // ── A new notification draws the eye for a moment, without covering anything ──

    private NotificationStack? _watched;
    private long _arrived;

    private void WatchArrivals(NotificationStack? stack)
    {
        if (ReferenceEquals(stack, _watched))
        {
            return;
        }

        if (_watched is not null)
        {
            _watched.Changed -= OnNotificationsChanged;
        }

        _watched = stack;
        _arrived = stack?.Arrived ?? 0;
        if (stack is not null)
        {
            stack.Changed += OnNotificationsChanged;
        }
    }

    private void OnNotificationsChanged(object? sender, EventArgs e)
    {
        if (sender is not NotificationStack stack || stack.Arrived == _arrived)
        {
            return;
        }

        _arrived = stack.Arrived;
        DispatcherQueue.TryEnqueue(() =>
        {
            foreach (var flash in new UIElement[] { RightDockFlash, RightStripFlash, BottomDockFlash, BottomStripFlash, PhoneStripFlash })
            {
                var fade = new Microsoft.UI.Xaml.Media.Animation.DoubleAnimation
                {
                    From = 0.3,
                    To = 0,
                    Duration = new Duration(TimeSpan.FromMilliseconds(1400)),
                };
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTarget(fade, flash);
                Microsoft.UI.Xaml.Media.Animation.Storyboard.SetTargetProperty(fade, "Opacity");
                var story = new Microsoft.UI.Xaml.Media.Animation.Storyboard();
                story.Children.Add(fade);
                story.Begin();
            }
        });
    }

    /// <summary>
    /// A held slot dot opens a small menu of what can be done with its session, built from the one list of slot actions:
    /// a click, a tap, Enter or Space opens it; arrow keys move through it and Escape closes it. An action that can't be
    /// done now is greyed out and says why. A free dot is disabled, so it does nothing.
    /// </summary>
    private void OnSlotDotClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: SlotDot dot } button || DataContext is not BoardViewModel board)
        {
            return;
        }

        var actions = board.Model.SlotActionsFor(dot);
        if (actions.IsEmpty)
        {
            return;
        }

        var menu = new MenuFlyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedLeft };
        AutomationProperties.SetName(menu, $"{dot.Card?.Title}: what to do with it");
        foreach (var action in actions)
        {
            var item = new MenuFlyoutItem
            {
                Text = action.Text,
                Icon = new FontIcon { Glyph = action.Glyph },
                IsEnabled = action.IsEnabled,
                Command = board.RunSlotAction,
                CommandParameter = action,
            };
            AutomationProperties.SetName(item, action.Name);
            AutomationProperties.SetAutomationId(item, action.AutomationId);
            menu.Items.Add(item);
        }

        menu.ShowAt(button);
    }
}
