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
            button.StartBringIntoView();
        }
    }

    /// <summary>The card's button on screen.</summary>
    private static Button? FindCard(DependencyObject root, string id)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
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
