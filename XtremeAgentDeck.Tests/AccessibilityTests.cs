using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Tests;

/// <summary>What screen readers say for a card and for the switches that have no words of their own.</summary>
public class AccessibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(SessionStatus status) =>
        new("a", "Fix the login", "shop", "fix/login", "Claude Code", status, "", Now) { AgeText = "5m" };

    [Test]
    public void The_short_column_names_say_they_are_columns()
    {
        BoardBuilder.TitleOf(SessionStatus.ReadyToReview).Should().Be("Review");
        BoardBuilder.SpokenTitleOf(SessionStatus.ReadyToReview).Should().Be("Review column");
        BoardBuilder.SpokenTitleOf(SessionStatus.Working).Should().Be("Working");
        new BoardColumn(SessionStatus.ReadyToArchive, "Archive", [Card(SessionStatus.ReadyToArchive)]).SpokenName.Should().Be("Archive column, 1 card");
        new BoardColumn(SessionStatus.NeedsYou, "Needs you", []).SpokenName.Should().Be("Needs you, 0 cards");
    }

    [Test]
    public void A_card_says_its_title_column_and_project()
    {
        CardView.SpokenNameOf(Card(SessionStatus.Working)).Should().Be("Fix the login. Working. shop, 5m ago.");
    }

    [Test]
    public void A_card_that_needs_you_says_why()
    {
        var card = Card(SessionStatus.NeedsYou) with { Wait = WaitKind.Permission };
        CardView.SpokenNameOf(card).Should().Be($"Fix the login. Needs you: {card.WaitText}. shop, 5m ago.");
        card.WaitText.Should().NotBeEmpty();
    }

    [Test]
    public void An_archived_card_says_so()
    {
        var card = Card(SessionStatus.ReadyToArchive) with { IsArchived = true };
        CardView.SpokenNameOf(card).Should().Be("Fix the login. Archive column, archived. shop, 5m ago.");
    }

    [Test]
    public void A_guarded_action_names_itself_and_what_its_button_does()
    {
        var push = new GuardedAction("Push", [], []);
        push.ToggleName.Should().Be("Push: stops for you. Turn off");
        (push with { Enabled = false }).ToggleName.Should().Be("Push: off. Turn on");
    }
}
