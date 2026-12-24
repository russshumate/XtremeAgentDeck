using System.Text.Json;

namespace XtremeAgentDeck.Tests;

/// <summary>Telling a permission prompt or a question apart from a finished turn.</summary>
public class WaitKindTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static LiveSession Live(string status) => new(1, "s1", "C:\\code\\shop", null, status);

    [Test]
    public void Idle_with_a_tool_call_unanswered_is_a_permission_prompt()
    {
        var transcript = Read(User("Ship it", 5), ToolUse("t1", "Bash", new { command = "git push origin feat/cart" }, 4));

        SessionRules.WaitOf(Live("idle"), transcript).Should().Be(WaitKind.Permission);
        SessionRules.StatusOf(Live("idle"), transcript).Should().Be(SessionStatus.NeedsYou);
        SessionRules.DetailOf(SessionStatus.NeedsYou, Live("idle"), transcript).Should().Be("Permission: Bash · git push origin feat/cart");
    }

    [Test]
    public void A_tool_call_with_its_result_is_not_pending()
    {
        var transcript = Read(
            ToolUse("t1", "Bash", new { command = "dotnet test" }, 4),
            ToolResult("t1", 3),
            Assistant("All tests pass.", 2));

        transcript.PendingTools.Should().BeEmpty();
        SessionRules.WaitOf(Live("idle"), transcript).Should().Be(WaitKind.TurnEnded);
    }

    [Test]
    public void Busy_with_a_tool_running_is_working()
    {
        var transcript = Read(ToolUse("t1", "Bash", new { command = "dotnet test" }, 1));

        SessionRules.WaitOf(Live("busy"), transcript).Should().Be(WaitKind.None);
        SessionRules.StatusOf(Live("busy"), transcript).Should().Be(SessionStatus.Working);
    }

    [Test]
    public void An_unanswered_question_tool_is_a_question_even_while_busy()
    {
        var transcript = Read(ToolUse("t1", "AskUserQuestion",
            new { questions = new[] { new { question = "Keep the retry or remove the test?" } } }, 1));

        SessionRules.WaitOf(Live("busy"), transcript).Should().Be(WaitKind.Question);
        SessionRules.StatusOf(Live("busy"), transcript).Should().Be(SessionStatus.NeedsYou);
        SessionRules.DetailOf(SessionStatus.NeedsYou, Live("busy"), transcript).Should().Be("Asks: Keep the retry or remove the test?");
    }

    [Test]
    public void A_plan_waiting_for_approval_is_a_question()
    {
        var transcript = Read(ToolUse("t1", "ExitPlanMode", new { plan = "1. Model\n2. Page" }, 1));

        SessionRules.WaitOf(Live("idle"), transcript).Should().Be(WaitKind.Question);
        SessionRules.DetailOf(SessionStatus.NeedsYou, Live("idle"), transcript).Should().Be("Asks you to approve a plan");
    }

    [Test]
    public void A_reply_that_ends_in_a_question_is_a_question()
    {
        var asks = Read(Assistant("The cart page is done.\n\nWant me to open a pull request?", 1));
        var tells = Read(Assistant("The cart page is done. Is it fast? Yes: 40 ms.", 1));

        SessionRules.WaitOf(Live("idle"), asks).Should().Be(WaitKind.Question);
        SessionRules.WaitOf(Live("idle"), tells).Should().Be(WaitKind.TurnEnded);
    }

    [Test]
    public void Another_status_than_busy_or_idle_is_a_permission_prompt()
    {
        var transcript = Read(Assistant("Working on it.", 1));

        SessionRules.WaitOf(Live("waiting"), transcript).Should().Be(WaitKind.Permission);
        SessionRules.DetailOf(SessionStatus.NeedsYou, Live("waiting"), transcript).Should().Be("Waiting: waiting");
    }

    [Test]
    public void Ended_sessions_wait_for_nothing()
    {
        var transcript = Read(ToolUse("t1", "Bash", new { command = "git push" }, 1));

        SessionRules.WaitOf(null, transcript).Should().Be(WaitKind.None);
    }

    [Test]
    public void Blocked_agents_come_before_finished_turns()
    {
        SessionCard Card(string id, int minutesAgo, WaitKind wait, string project = "shop") =>
            new(id, "Task", project, "feat/x", "Claude Code", SessionStatus.NeedsYou, "", Now.AddMinutes(-minutesAgo)) { Wait = wait };

        var column = BoardBuilder.Build(
        [
            Card("turn-old", 90, WaitKind.TurnEnded),
            Card("perm-new", 2, WaitKind.Permission),
            Card("question-old", 30, WaitKind.Question),
        ], Now)[0];

        column.Cards.Select(c => c.Id).Should().Equal("question-old", "perm-new", "turn-old");

        var lanes = BoardBuilder.BuildLanes(
            [Card("a", 90, WaitKind.TurnEnded, "docs"), Card("b", 2, WaitKind.Permission, "api")], Now);
        lanes.Select(l => l.Project).Should().Equal("api", "docs");
    }

    [Test]
    public void Cards_label_their_wait_and_search_finds_it()
    {
        var card = new SessionCard("1", "Task", "shop", "feat/x", "Claude Code", SessionStatus.NeedsYou, "", Now) { Wait = WaitKind.Permission };

        card.WaitText.Should().Be("Permission");
        card.IsUrgent.Should().BeTrue();
        (card with { Wait = WaitKind.TurnEnded }).WaitText.Should().Be("Your turn");
        (card with { Wait = WaitKind.TurnEnded }).IsUrgent.Should().BeFalse();
        BoardBuilder.Matches(card, "permission").Should().BeTrue();
    }

    [Test]
    public void A_long_file_forgets_calls_from_its_head()
    {
        var head = TranscriptReader.Scan([ToolUse("t1", "Bash", new { command = "old" }, 90)], new TranscriptSummary(), fromHead: true);
        var tail = TranscriptReader.Scan([Assistant("Done.", 1)], head, fromHead: false);

        head.PendingTools.Should().ContainSingle();
        tail.PendingTools.Should().BeEmpty();
    }

    private static TranscriptSummary Read(params string[] lines) =>
        TranscriptReader.Scan(lines, new TranscriptSummary { SessionId = "s1" }, fromHead: true);

    private static string Stamp(int minutesAgo) => Now.AddMinutes(-minutesAgo).ToString("O");

    private static string User(string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = Stamp(minutesAgo), message = new { role = "user", content = text },
    });

    private static string ToolResult(string id, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = Stamp(minutesAgo),
        message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = id, content = "ok" } } },
    });

    private static string Assistant(string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "assistant", timestamp = Stamp(minutesAgo),
        message = new { role = "assistant", content = new object[] { new { type = "text", text } } },
    });

    private static string ToolUse(string id, string name, object input, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "assistant", timestamp = Stamp(minutesAgo),
        message = new { role = "assistant", content = new object[] { new { type = "tool_use", id, name, input } } },
    });
}
