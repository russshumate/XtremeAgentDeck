namespace XtremeAgentDeck.Controls;

/// <summary>A block filled with the colour of a session status: the stripe on a card, the dot on a column.</summary>
public sealed partial class StatusAccent : UserControl
{
    public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
        nameof(Status), typeof(SessionStatus), typeof(StatusAccent),
        new PropertyMetadata(SessionStatus.Working, (d, _) => ((StatusAccent)d).UpdateState()));

    public StatusAccent()
    {
        this.InitializeComponent();
        Loaded += (_, _) => UpdateState();
    }

    public SessionStatus Status
    {
        get => (SessionStatus)GetValue(StatusProperty);
        set => SetValue(StatusProperty, value);
    }

    private void UpdateState() => VisualStateManager.GoToState(this, Status.ToString(), false);
}
