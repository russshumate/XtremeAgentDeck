namespace XtremeAgentDeck.Tests;

/// <summary>The menu a slot dot opens: what it offers for the session holding the slot, and for a free one.</summary>
public class SlotActionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string origin = ClaudeDesktopOpener.DesktopOrigin, int pid = 0, string desktopId = "") =>
        new("s1", "Fix the login page", "shop", "main", "Claude Code", SessionStatus.Working, "", Now)
        {
            Folder = Path.GetTempPath(),
            Origin = origin,
            ProcessId = pid,
            DesktopSessionId = desktopId,
        };

    private static ClaudeDesktopOpener Desktop() => new(new NoRunner(), new ClaudeCodeLauncher(), openLink: _ => true);

    private sealed class NoRunner : IProcessRunner
    {
        public Task<(int ExitCode, string Output)?> RunAsync(System.Diagnostics.ProcessStartInfo start, TimeSpan timeout, CancellationToken ct) =>
            throw new InvalidOperationException("The menu only asks; it never runs anything.");
    }

    [Test]
    public void A_held_dot_offers_to_open_its_session_in_the_deck_and_in_its_agent()
    {
        var dot = new SlotDot(1, 3, Card(desktopId: "local_abc"), SlotPool.Start);

        var menu = SlotActions.For(dot, Desktop());

        menu.Select(a => (a.Kind, a.SessionId, a.Label, a.IsEnabled)).Should().Equal(
            (SlotActionKind.OpenInDeck, "s1", "Open in the Deck", true),
            (SlotActionKind.OpenInAgent, "s1", "Open in its agent", true));
        menu.Select(a => a.AutomationId).Should().Equal("SlotActionOpenInDeck", "SlotActionOpenInAgent");
        menu.Select(a => a.Name).Should().Equal("Open in the Deck", "Open in its agent");
        menu.Should().OnlyContain(a => a.Glyph.Length > 0, "each item has its icon");
    }

    [Test]
    public void A_free_dot_offers_nothing()
    {
        SlotActions.For(new SlotDot(2, 3, null, SlotPool.Auto), Desktop()).Should().BeEmpty();
        SlotActions.For(new SlotDot(2, 3, null, SlotPool.Auto), new SampleSessionOpener()).Should().BeEmpty();
    }

    [Test]
    public void Every_action_is_offered_in_the_menu_once_in_order()
    {
        var menu = SlotActions.For(new SlotDot(1, 1, Card(desktopId: "local_abc")), Desktop());

        menu.Select(a => a.Kind).Should().Equal(SlotActions.All.Select(d => d.Kind), "the menu is built from the one list");
        SlotActions.All.Select(d => d.Kind).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(Enum.GetValues<SlotActionKind>());
    }

    [Test]
    public void Opening_in_the_agent_is_greyed_out_with_the_reason_when_the_agent_cant_take_the_session()
    {
        // Running in a terminal: it stays there while it runs, as the card's open button says.
        var menu = SlotActions.For(new SlotDot(1, 3, Card(origin: "cli", pid: 4242)), Desktop());

        menu[0].IsEnabled.Should().BeTrue("the Deck can always show it");
        var agent = menu[1];
        agent.IsEnabled.Should().BeFalse();
        agent.Refusal.Should().Be(ClaudeDesktopOpener.Refusal(Card(origin: "cli", pid: 4242)));
        agent.Text.Should().Be("Open in its agent: It is running in a terminal now. Switch to that window, or open it here once it ends.");
        agent.Name.Should().StartWith("Open in its agent, unavailable: It is running in a terminal now.");
    }

    [Test]
    public void On_a_companion_away_from_the_host_opening_in_the_agent_says_it_happens_on_the_host()
    {
        var menu = SlotActions.For(new SlotDot(1, 3, Card()), new NoSessionOpener());

        menu[0].IsEnabled.Should().BeTrue();
        menu[1].IsEnabled.Should().BeFalse();
        menu[1].Refusal.Should().Be("Sessions open on the desktop that runs them.");
    }

    [Test]
    public void The_sample_opener_lets_the_agent_choice_be_tried()
    {
        SlotActions.For(new SlotDot(1, 3, Card()), new SampleSessionOpener()).Should().OnlyContain(a => a.IsEnabled);
    }
}
