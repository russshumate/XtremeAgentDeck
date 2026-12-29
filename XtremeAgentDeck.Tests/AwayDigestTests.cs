using XtremeAgentDeck.Core.Automation;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The "while you were away" digest (XAD-64).</summary>
public class AwayDigestTests
{
    private static readonly DateTimeOffset Since = Now.AddHours(-3);

    private static AutopilotEvent Event(int minutesAgo, string kind, string key, string text) => new(Now.AddMinutes(-minutesAgo), kind, key, "Show delivery dates", text);

    [Test]
    public void It_tells_what_finished_what_shipped_what_is_stuck_and_why_and_what_needs_you_first_in_that_order()
    {
        SessionCard[] cards =
        [
            Card("done", SessionStatus.ReadyToReview) with { Title = "Delivery dates", LastActivity = Now.AddMinutes(-30), Report = WorkReport.ReadyToShip },
            Card("old", SessionStatus.ReadyToArchive) with { Title = "Old work", LastActivity = Now.AddHours(-5) },
            Card("blocked", SessionStatus.ReadyToReview) with { Title = "Invoices", LastActivity = Now.AddMinutes(-20), Report = WorkReport.Blocked, ReportNote = "the test database is down" },
            Card("red", SessionStatus.ReadyToReview) with { Title = "Cart", LastActivity = Now.AddHours(-6), Progress = new WorkProgress { PullRequest = new("o/r", 9, "u", PullRequestState.Open) { Checks = ChecksState.Failed, FailedChecks = ["ui"] } } },
            Card("asks", SessionStatus.NeedsYou) with { Title = "Keychain", Wait = WaitKind.Question, Detail = "Asks: security tool or a binding?" },
            Card("turn", SessionStatus.NeedsYou) with { Title = "Screenshots", Wait = WaitKind.TurnEnded, Detail = "Ready for a look", LastActivity = Now.AddHours(-4) },
            Card("busy") with { Title = "Running" },
        ];
        Approval[] approvals =
        [
            new("a1", "push", "shop", "Publish the image", "Bash", "git push origin x", "", Now.AddMinutes(-5), Urgency.High) { Guard = "Push" },
        ];
        AutopilotEvent[] events =
        [
            Event(200, AutopilotEvent.Shipped, "SHOP-1", "Merged PR #1."),
            Event(60, AutopilotEvent.Shipped, "SHOP-41", "Merged PR #41."),
            Event(50, AutopilotEvent.Shipped, "SHOP-41", "Deployed to production."),
            Event(40, AutopilotEvent.Paused, "", "Paused by the kill switch: no trigger starts new work until you resume."),
            Event(30, AutopilotEvent.Started, "SHOP-42", "Started on its own."),
        ];

        var digest = AwayDigest.Build(Since, Now, cards, approvals, events);

        digest.Sections.Select(s => s.Title).Should().Equal("What finished", "What shipped", "What is stuck, and why", "What needs you first");
        digest.Finished.Items.Select(i => (i.Text, i.Detail)).Should().Equal(("Delivery dates", "Ready to ship"), ("Invoices", "Blocked: the test database is down"));
        digest.Shipped.Items.Select(i => i.Text).Should().Equal("SHOP-41: Merged PR #41.", "SHOP-41: Deployed to production.");
        digest.Stuck.Items.Select(i => i.Detail).Should().Equal(
            "Blocked: the test database is down", "PR #9 · failed: ui", "Paused by the kill switch: no trigger starts new work until you resume.");
        digest.NeedsYou.Items.Select(i => i.Text).Should().Equal("Publish the image", "Keychain", "Screenshots");
        digest.NeedsYou.Items[0].Detail.Should().Be("Never without you: push: Bash: git push origin x");
        digest.NeedsYou.Items[1].SessionId.Should().Be("asks");
        digest.Headline(Now).Should().EndWith("2 finished, 2 shipped, 3 stuck, 3 need you.");
    }

    [Test]
    public void With_nothing_new_every_part_says_so()
    {
        var digest = AwayDigest.Build(Since, Now, [Card("busy")], [], []);

        digest.IsEmpty.Should().BeTrue();
        digest.Sections.Select(s => s.Heading).Should().Equal("What finished", "What shipped", "What is stuck, and why", "What needs you first");
        digest.Stuck.EmptyText.Should().Be("Nothing is stuck.");
    }

    [Test]
    public void The_first_digest_starts_half_a_day_back_and_the_next_from_when_you_read_it()
    {
        new DigestSettings().Since(Now).Should().Be(Now.AddHours(-12));
        new DigestSettings { LastRead = Now.AddMinutes(-5) }.Since(Now).Should().Be(Now.AddMinutes(-5));
    }

    [Test]
    public void A_summary_waiting_for_your_go_ahead_says_so()
    {
        var digest = AwayDigest.Build(Since, Now, [Card("s", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, AwaitsGoAhead = true }], [], []);

        digest.NeedsYou.Items.Single().Detail.Should().Be("Summarized; waits for your go-ahead");
    }
}
