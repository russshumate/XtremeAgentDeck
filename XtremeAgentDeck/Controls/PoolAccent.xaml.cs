namespace XtremeAgentDeck.Controls;

/// <summary>
/// A block filled with the colour of a pool of agent slots ("Start", "Long", "Auto"), or a quiet one ("None") for a
/// session that holds no slot: the edge of a card, a dot in the header's pills. Colour is never the only cue: the card
/// and the dot say their pool in words too.
/// </summary>
public sealed partial class PoolAccent : UserControl
{
    public static readonly DependencyProperty PoolProperty = DependencyProperty.Register(
        nameof(Pool), typeof(string), typeof(PoolAccent),
        new PropertyMetadata(SessionCard.NoSlot, (d, _) => ((PoolAccent)d).UpdateState()));

    public PoolAccent()
    {
        this.InitializeComponent();
        Loaded += (_, _) => UpdateState();
    }

    /// <summary>"Start", "Long", "Auto", or "None".</summary>
    public string Pool
    {
        get => (string)GetValue(PoolProperty);
        set => SetValue(PoolProperty, value);
    }

    /// <summary>The brush it is filled with now, for the UI checks.</summary>
    public Brush? FillBrush => Fill.Background;

    private void UpdateState() =>
        VisualStateManager.GoToState(this, Pool is "Start" or "Long" or "Auto" ? Pool : SessionCard.NoSlot, false);
}
