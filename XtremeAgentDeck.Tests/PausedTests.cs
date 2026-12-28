using System.Text.Json;

namespace XtremeAgentDeck.Tests;

/// <summary>Sessions you put on hold sit in Paused until you resume them or send them new work.</summary>
public class PausedTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, SessionStatus status = SessionStatus.ReadyToReview, DateTimeOffset? lastPrompt = null) =>
        new(id, "Ship the cart page", "shop", "agent/cart", "Claude Code", status, "Finished.", Now.AddHours(-2))
        {
            LastPromptAt = lastPrompt ?? Now.AddHours(-3),
            Wait = status == SessionStatus.NeedsYou ? WaitKind.TurnEnded : WaitKind.None,
        };

    [Test]
    public void Paused_sits_between_working_and_ready_to_review()
    {
        BoardBuilder.ColumnOrder.Should().Equal(
            SessionStatus.NeedsYou, SessionStatus.Working, SessionStatus.Paused, SessionStatus.ReadyToReview, SessionStatus.ReadyToArchive);
        BoardBuilder.TitleOf(SessionStatus.Paused).Should().Be("Paused");
    }

    [TestCase(SessionStatus.NeedsYou)]
    [TestCase(SessionStatus.Working)]
    [TestCase(SessionStatus.ReadyToReview)]
    [TestCase(SessionStatus.ReadyToArchive)]
    public void A_paused_session_stays_in_paused_whatever_its_state(SessionStatus status)
    {
        var pauses = SessionPauses.Pause(SessionPauses.Empty, "a", "  An answer from Sam  ", Now.AddHours(-1));

        var card = SessionPauses.Apply([Card("a", status)], pauses).Single();

        card.Status.Should().Be(SessionStatus.Paused);
        card.Wait.Should().Be(WaitKind.None);
        card.PauseNote.Should().Be("An answer from Sam");
        card.IsPaused.Should().BeTrue();
        card.HasPauseNote.Should().BeTrue();
    }

    [Test]
    public void Resuming_sends_it_back_to_its_own_column()
    {
        var pauses = SessionPauses.Pause(SessionPauses.Empty, "a", "", Now.AddHours(-1));
        pauses = SessionPauses.Resume(pauses, "a");

        var card = SessionPauses.Apply([Card("a", SessionStatus.NeedsYou)], pauses).Single();

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.IsPaused.Should().BeFalse();
    }

    [Test]
    public void New_work_after_the_pause_ends_it()
    {
        var pauses = SessionPauses.Pause(SessionPauses.Empty, "a", "", Now.AddHours(-1));

        var before = SessionPauses.Apply([Card("a", SessionStatus.Working, lastPrompt: Now.AddHours(-2))], pauses).Single();
        var after = SessionPauses.Apply([Card("a", SessionStatus.Working, lastPrompt: Now.AddMinutes(-5))], pauses).Single();

        before.Status.Should().Be(SessionStatus.Paused, "the agent finishing what it was doing is not new work");
        after.Status.Should().Be(SessionStatus.Working);
    }

    [Test]
    public void Saving_forgets_pauses_that_are_over()
    {
        var pauses = SessionPauses.Pause(SessionPauses.Empty, "resumed-by-work", "", Now.AddHours(-1));
        pauses = SessionPauses.Pause(pauses, "still-paused", "", Now.AddHours(-1));
        pauses = SessionPauses.Pause(pauses, "ancient", "", Now.AddDays(-100));
        pauses = SessionPauses.Pause(pauses, "off-the-board", "", Now.AddDays(-3));

        var pruned = SessionPauses.Prune(
            pauses,
            [Card("resumed-by-work", lastPrompt: Now.AddMinutes(-1)), Card("still-paused"), Card("ancient")],
            Now);

        pruned.Keys.Should().BeEquivalentTo("still-paused", "off-the-board");
    }

    [Test]
    public void The_card_says_how_long_it_has_been_paused()
    {
        var pauses = SessionPauses.Pause(SessionPauses.Empty, "a", "", Now.AddHours(-2));
        var cards = SessionPauses.Apply([Card("a"), Card("b")], pauses);

        var column = BoardBuilder.Build(cards, Now).Single(c => c.Status == SessionStatus.Paused);

        column.Cards.Single().PausedForText.Should().Be("Paused for 2h");
        BoardBuilder.Build(cards, Now).Single(c => c.Status == SessionStatus.ReadyToReview).Cards.Single().PausedForText.Should().BeEmpty();
        BoardBuilder.PausedFor(TimeSpan.FromSeconds(10)).Should().Be("Paused just now");
    }

    [Test]
    public void Search_finds_a_card_by_what_it_waits_for()
    {
        var card = SessionPauses.Apply([Card("a")], SessionPauses.Pause(SessionPauses.Empty, "a", "legal review", Now)).Single();

        BoardBuilder.Matches(card, "legal").Should().BeTrue();
        BoardBuilder.Matches(card, "paused").Should().BeTrue();
    }

    [Test]
    public void Details_offer_pause_or_resume()
    {
        var open = SessionDetails.FromCard(Card("a"));
        open.CanPause.Should().BeTrue();
        open.CanResume.Should().BeFalse();

        var paused = SessionDetails.FromCard(SessionPauses.Apply([Card("a")], SessionPauses.Pause(SessionPauses.Empty, "a", "Sam's email", Now)).Single());
        paused.CanPause.Should().BeFalse();
        paused.CanResume.Should().BeTrue();
        paused.PauseText.Should().EndWith("Waiting for: Sam's email");

        SessionDetails.FromCard(Card("a") with { IsArchived = true }).CanPause.Should().BeFalse();
    }

    [Test]
    public async Task Pauses_are_remembered_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentdeck-paused-" + Guid.NewGuid().ToString("N"), "paused.json");
        try
        {
            var pauses = SessionPauses.Pause(SessionPauses.Empty, "a", "An answer from Sam", Now);
            await new JsonFilePauseStore(path).SaveAsync(pauses, CancellationToken.None);

            var loaded = await new JsonFilePauseStore(path).LoadAsync(CancellationToken.None);

            loaded["A"].Should().Be(new PauseEntry(Now, "An answer from Sam"), "ids are matched without regard to case");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Test]
    public async Task A_damaged_file_means_nothing_is_paused()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-paused-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var path = Path.Combine(dir, "paused.json");
            await File.WriteAllTextAsync(path, "{ not json");

            (await new JsonFilePauseStore(path).LoadAsync(CancellationToken.None)).Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public void The_transcript_says_when_you_last_typed_a_prompt()
    {
        string Line(object o) => JsonSerializer.Serialize(o);
        var lines = new[]
        {
            Line(new { type = "user", timestamp = Now.AddMinutes(-30).ToString("O"), message = new { role = "user", content = "Build it" } }),
            Line(new { type = "assistant", timestamp = Now.AddMinutes(-29).ToString("O"), message = new { role = "assistant", content = new object[] { new { type = "tool_use", id = "t1", name = "Bash", input = new { } } } } }),
            Line(new { type = "user", timestamp = Now.AddMinutes(-28).ToString("O"), message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = "t1", content = "ok" } } } }),
            Line(new { type = "user", isMeta = true, timestamp = Now.AddMinutes(-20).ToString("O"), message = new { role = "user", content = "system note" } }),
            Line(new { type = "user", timestamp = Now.AddMinutes(-10).ToString("O"), message = new { role = "user", content = new object[] { new { type = "text", text = "Now the tests" } } } }),
            Line(new { type = "assistant", timestamp = Now.AddMinutes(-5).ToString("O"), message = new { role = "assistant", content = new object[] { new { type = "text", text = "Done." } } } }),
        };

        var summary = TranscriptReader.Scan(lines, new TranscriptSummary(), fromHead: true);

        summary.LastPromptAt.Should().Be(Now.AddMinutes(-10));
    }
}
