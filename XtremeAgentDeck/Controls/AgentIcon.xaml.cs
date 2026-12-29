using XtremeAgentDeck.Core.Sessions.ClaudeCode;

namespace XtremeAgentDeck.Controls;

/// <summary>The mark of the agent a session belongs to, such as Claude's burst.</summary>
public sealed partial class AgentIcon : UserControl
{
    public static readonly DependencyProperty AgentProperty = DependencyProperty.Register(
        nameof(Agent), typeof(string), typeof(AgentIcon),
        new PropertyMetadata("", (d, _) => ((AgentIcon)d).ShowMark()));

    public AgentIcon()
    {
        this.InitializeComponent();
        ShowMark();
    }

    /// <summary>The agent's name, as its cards give it.</summary>
    public string Agent
    {
        get => (string)GetValue(AgentProperty);
        set => SetValue(AgentProperty, value);
    }

    private void ShowMark()
    {
        var isClaude = Agent == SessionRules.AgentName;
        ClaudeMark.Visibility = isClaude ? Visibility.Visible : Visibility.Collapsed;
        OtherMark.Visibility = isClaude ? Visibility.Collapsed : Visibility.Visible;
    }
}
