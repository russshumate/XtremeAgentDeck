namespace XtremeAgentDeck.Presentation;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        this.InitializeComponent();
    }

    /// <summary>A section's link at the top: brings the section to the top of the page, and the focus into it.</summary>
    private void OnJump(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string name } || FindName(name) is not FrameworkElement section
            || section.Visibility != Visibility.Visible)
        {
            return;
        }

        section.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = !SystemDisplay.ReduceMotion });
        if (Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(section) is Control first)
        {
            first.Focus(FocusState.Keyboard);
        }
    }
}
