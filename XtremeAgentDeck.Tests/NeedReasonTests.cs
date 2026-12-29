namespace XtremeAgentDeck.Tests;

/// <summary>Why each session needs you (XAD-145).</summary>
public class NeedReasonTests
{
    private static SessionCard Waiting(WaitKind wait = WaitKind.TurnEnded) =>
        HostEngineTests.Card("a", SessionStatus.NeedsYou) with { Wait = wait };

    [TestCase(WorkReport.ReadyToShip, "Ready to ship")]
    [TestCase(WorkReport.Decision, "Needs a decision")]
    [TestCase(WorkReport.Review, "Needs a review")]
    [TestCase(WorkReport.Findings, "Needs a review")]
    [TestCase(WorkReport.Discuss, "Wants to discuss")]
    [TestCase(WorkReport.Fyi, "For your information")]
    [TestCase(WorkReport.Blocked, "Blocked")]
    [TestCase(WorkReport.None, "Your turn")]
    public void A_finished_turn_says_why_from_its_report_line_and_never_guesses(WorkReport report, string text)
    {
        var card = Waiting() with { Report = report, Detail = "I think this is ready to ship." };

        card.WaitText.Should().Be(text);
        card.WaitGlyph.Should().NotBeEmpty();
        new SessionDetails(card, [], []).StatusText.Should().Be($"Needs you: {text.ToLowerInvariant()}");
    }

    [Test]
    public void Permission_and_question_stay_what_they_were()
    {
        Waiting(WaitKind.Permission).WaitText.Should().Be("Permission");
        Waiting(WaitKind.Question).WaitText.Should().Be("Question");
        Waiting(WaitKind.Question).IsUrgent.Should().BeTrue();
        (Waiting() with { Report = WorkReport.ReadyToShip }).IsUrgent.Should().BeFalse();
    }

    [Test]
    public void A_summary_waiting_for_your_go_ahead_needs_a_decision() =>
        (Waiting() with { AwaitsGoAhead = true, Report = WorkReport.Findings }).WaitText.Should().Be("Needs a decision");

    [Test]
    public void A_card_that_isnt_waiting_has_no_reason() =>
        HostEngineTests.Card("b").Reason.Should().Be(NeedReason.None);

    [TestCase("Report: needs a decision: Postgres or SQLite for the cache?", WorkReport.Decision, "Postgres or SQLite for the cache?")]
    [TestCase("Report: wants to discuss: the API shape", WorkReport.Discuss, "the API shape")]
    [TestCase("Report: FYI: the build is 20% faster now", WorkReport.Fyi, "the build is 20% faster now")]
    [TestCase("Report: for your information", WorkReport.Fyi, "")]
    [TestCase("Report: needs a review", WorkReport.Review, "")]
    public void Any_session_can_say_why_on_its_last_line(string text, WorkReport report, string note) =>
        WorkReports.Parse(text).Should().Be((report, note));

    [Test]
    public void Search_finds_cards_by_their_reason() =>
        BoardBuilder.Matches(Waiting() with { Report = WorkReport.ReadyToShip }, "ready to ship").Should().BeTrue();
}
