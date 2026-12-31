using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// A session whose work has shipped and whose last words only ask to archive it is ready to archive, not a question
/// for you; any other question, or an archive question on work that hasn't shipped, still needs you.
/// </summary>
public class ArchiveQuestionTests
{
    private const string Folder = "C:\\code\\shop\\.claude\\worktrees\\cart";
    private static readonly LiveSession Idle = new(1, "s1", Folder, null, "idle");

    private static TranscriptSummary Said(string text, string branch = "agent/cart-page") =>
        new() { Folder = Folder, Branch = branch, LastAssistantText = text };

    private static SessionStatus Status(TranscriptSummary transcript, bool merged = true, bool dirty = false, bool ahead = false) =>
        SessionRules.StatusOf(Idle, transcript, _ => true, (_, _) => merged, _ => dirty, (_, _) => ahead);

    [TestCase("Archive this session?")]
    [TestCase("The pull request is merged and the ticket is closed. Archive this session?")]
    [TestCase("All done.\n\n**Shall I archive it?**")]
    [TestCase("Do you want me to close this session now?")]
    [TestCase("Ready to archive?")]
    public void Shipped_work_that_only_asks_to_be_archived_is_ready_to_archive(string text)
    {
        var transcript = Said(text);

        SessionRules.AsksToArchive(Idle, transcript).Should().BeTrue();
        Status(transcript).Should().Be(SessionStatus.ReadyToArchive);
    }

    [TestCase("The pull request is merged. Should I also update the release notes?")]
    [TestCase("Should I merge it and archive this session?")]
    [TestCase("Archive this session, or keep it for the follow-up?")]
    [TestCase("Which branch should I archive it to?")]
    public void Shipped_work_with_a_real_question_needs_you(string text)
    {
        var transcript = Said(text);

        SessionRules.AsksToArchive(Idle, transcript).Should().BeFalse();
        Status(transcript).Should().Be(SessionStatus.NeedsYou);
        SessionRules.WaitOf(Idle, transcript).Should().Be(WaitKind.Question);
    }

    [Test]
    public void Unshipped_work_that_asks_to_be_archived_still_needs_you()
    {
        var transcript = Said("Archive this session?");

        Status(transcript, merged: false).Should().Be(SessionStatus.NeedsYou, "its branch isn't merged");
        Status(transcript, dirty: true).Should().Be(SessionStatus.NeedsYou, "it left uncommitted changes");
        Status(Said("Archive this session?", branch: "main"), ahead: true).Should().Be(SessionStatus.NeedsYou, "its commits aren't pushed");
    }

    [Test]
    public void Only_a_session_that_stopped_on_the_question_asks()
    {
        var transcript = Said("Archive this session?");

        SessionRules.AsksToArchive(Idle with { Status = "busy" }, transcript).Should().BeFalse();
        SessionRules.AsksToArchive(null, transcript).Should().BeFalse();
        SessionRules.AsksToArchive(Idle, transcript with { LastToolName = "Bash" }).Should().BeFalse();
        SessionRules.StatusOf(Idle with { Status = "busy" }, transcript).Should().Be(SessionStatus.Working);
    }

    [Test]
    public void An_open_ticket_sends_an_archive_question_back_to_needs_you()
    {
        var card = Card(SessionStatus.ReadyToArchive, "agent/shop-41-cart") with { AsksToArchive = true };

        var settled = TicketLinks.Settle([card], [new FeedItem("jira:SHOP-41", "Jira", "SHOP-41", "Cart", "Sam", DateTimeOffset.UnixEpoch, "Assigned to you")]).Single();

        settled.Status.Should().Be(SessionStatus.NeedsYou);
        settled.Wait.Should().Be(WaitKind.Question);
        settled.Detail.Should().StartWith("SHOP-41 is still open");
    }

    [Test]
    public void A_pull_request_that_isnt_merged_sends_an_archive_question_back_to_needs_you()
    {
        var card = Card(SessionStatus.ReadyToArchive) with { AsksToArchive = true };

        var settled = Autopilot.Settle(card, new WorkProgress { PullRequest = new("o/r", 3, "u", PullRequestState.Open) });

        settled.Status.Should().Be(SessionStatus.NeedsYou);
        settled.Wait.Should().Be(WaitKind.Question);
    }

    [Test]
    public void A_squash_merged_pull_request_moves_an_archive_question_to_ready_to_archive()
    {
        // Git doesn't see a squash merge, so the rules leave the card in Needs you until the pull request says it merged.
        var card = Card(SessionStatus.NeedsYou) with { AsksToArchive = true, Wait = WaitKind.Question };
        var merged = new WorkProgress { PullRequest = new("o/r", 3, "u", PullRequestState.Merged) };

        var settled = Autopilot.Settle(card, merged);

        settled.Status.Should().Be(SessionStatus.ReadyToArchive);
        settled.Wait.Should().Be(WaitKind.None, "it no longer asks you anything");
        Autopilot.Settle(card with { Detail = "Uncommitted changes · Archive this session?" }, merged)
            .Status.Should().Be(SessionStatus.NeedsYou, "it left changes behind");
        Autopilot.Settle(card with { AsksToArchive = false }, merged)
            .Status.Should().Be(SessionStatus.NeedsYou, "a real question still needs you");
    }

    [Test]
    public void The_archive_question_travels_to_a_companion() =>
        CardData.From(Card(SessionStatus.ReadyToArchive) with { AsksToArchive = true }).ToCard().AsksToArchive.Should().BeTrue();

    private static SessionCard Card(SessionStatus status, string branch = "agent/cart-page") =>
        new("s1", "Cart page", "shop", branch, "Claude Code", status, "Archive this session?", DateTimeOffset.UnixEpoch) { Folder = Folder };
}
