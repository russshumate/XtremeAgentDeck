using Windows.System;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;

namespace XtremeAgentDeck.Presentation;

public sealed partial class BoardPage : Page
{
    public BoardPage()
    {
        this.InitializeComponent();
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
        };

        foreach (var panel in new FrameworkElement[] { DetailsPanel, WelcomePanel, DigestPanel, InboxPanel, ShelfPanel, ActPanel, ReportPanel, NewSessionPanel })
        {
            panel.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => OnPanelShownOrHidden(panel));
        }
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
            }

            var from = FocusManager.GetFocusedElement(XamlRoot);
            DispatcherQueue.TryEnqueue(() => FocusFirstIn(panel, how, from));
        }
        else if (_focusBeforePanel.Remove(panel, out var was))
        {
            // A card may have been drawn again while the panel was open: find it again by its session.
            var before = was.CardId is { } id && FindCard(this, id) is { } card ? card : was.Control;

            if (before.XamlRoot is null || !IsShown(before))
            {
                return;
            }

            var inPanel = FocusManager.GetFocusedElement(XamlRoot) as Control;
            before.Focus(inPanel?.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic);
        }
    }

    /// <summary>
    /// Moves the focus to the panel's first control. On a busy machine the panel may not be laid out yet, with nothing
    /// in it to take the focus: then it tries again after each layout, until the panel closes or you move the focus
    /// yourself.
    /// </summary>
    private void FocusFirstIn(FrameworkElement panel, FocusState how, object? from)
    {
        if (TryFocus())
        {
            return;
        }

        panel.LayoutUpdated += OnLayoutUpdated;

        void OnLayoutUpdated(object? sender, object e)
        {
            if (panel.Visibility != Visibility.Visible || XamlRoot is null
                || !ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), from) || TryFocus())
            {
                panel.LayoutUpdated -= OnLayoutUpdated;
            }
        }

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
}
