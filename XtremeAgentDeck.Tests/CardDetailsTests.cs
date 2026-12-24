using System.Text.Json;

namespace XtremeAgentDeck.Tests;

/// <summary>The details panel's reading of one transcript.</summary>
public class CardDetailsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly SessionCard Card =
        new("s1", "Cart page", "shop", "feat/cart", "Claude Code", SessionStatus.NeedsYou, "Want a pull request?", Now);

    [Test]
    public void Timeline_has_prompts_replies_tool_runs_and_waits_newest_first()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("Add a cart page", 60),
            Assistant(59, Text("I'll start with the model.")),
            Assistant(58, Tool("t1", "Bash", new { command = "dotnet test", description = "Run the tests" })),
            Assistant(57, Tool("t2", "Edit", new { file_path = "C:\\code\\shop\\Cart.cs" })),
            Assistant(50, Text("The cart page is done. Want a pull request?")),
            User("Yes, open one", 20),
        ], Card, partial: false);

        details.Timeline.Select(e => (e.Kind, e.Text)).Should().Equal(
            (TimelineKind.Prompt, "Yes, open one"),
            (TimelineKind.Wait, "Waited 30m for you"),
            (TimelineKind.Reply, "The cart page is done. Want a pull request?"),
            (TimelineKind.ToolRun, "Edit: Cart.cs"),
            (TimelineKind.ToolRun, "Bash: Run the tests"),
            (TimelineKind.Reply, "I'll start with the model."),
            (TimelineKind.Prompt, "Add a cart page"));
        details.StartedAt.Should().Be(Now.AddMinutes(-60));
    }

    [Test]
    public void A_quick_answer_is_not_a_wait()
    {
        var details = TranscriptDetailsReader.Build(
            [User("Go", 10), Assistant(9, Text("Ready?")), User("Yes", 8)], Card, partial: false);

        details.Timeline.Should().NotContain(e => e.Kind == TimelineKind.Wait);
    }

    [Test]
    public void Messages_are_the_latest_in_full_newest_first()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("First\nwith a second line", 30),
            Assistant(29, Text("## Plan\n1. Model\n2. Page")),
        ], Card, partial: false);

        details.Messages.Should().HaveCount(2);
        details.Messages[0].Role.Should().Be(MessageRole.Agent);
        details.Messages[0].Text.Should().Be("## Plan\n1. Model\n2. Page");
        details.Messages[1].Text.Should().Be("First\nwith a second line");
    }

    [Test]
    public void Wrapped_text_is_skipped_but_slash_commands_and_interruptions_show()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("<command-name>/review</command-name>\n<command-args></command-args>", 10),
            User("<local-command-stdout>ok</local-command-stdout>", 9),
            Meta("<system-reminder>ignore me</system-reminder>", 9),
            User("[Request interrupted by user]", 8),
        ], Card, partial: false);

        details.Timeline.Select(e => e.Text).Should().Equal("You interrupted the agent", "/review");
    }

    [Test]
    public void Turned_down_tools_and_compaction_are_noted_and_subagents_skipped()
    {
        var details = TranscriptDetailsReader.Build(
        [
            Assistant(10, Tool("t9", "mcp__git__push", new { })),
            ToolResultError("t9", "The user doesn't want to proceed with this tool use.", 9),
            """{"type":"system","subtype":"compact_boundary","timestamp":"STAMP"}""".Replace("STAMP", Stamp(8)),
            Assistant(7, Text("subagent chatter")).Replace("{\"type\":", "{\"isSidechain\":true,\"type\":"),
        ], Card, partial: false);

        details.Timeline.Select(e => e.Text).Should().Equal("Conversation compacted", "You turned down push", "push");
    }

    [Test]
    public void Tool_inputs_are_described_in_one_short_line()
    {
        Describe(new { command = "git status\ngit log" }).Should().Be("git status");
        Describe(new { pattern = "TODO", path = "src" }).Should().Be("TODO");
        Describe(new { file_path = "/home/dev/app/Program.cs" }).Should().Be("Program.cs");
        Describe(new { other = 3 }).Should().BeNull();

        static string? Describe(object input) =>
            TranscriptDetailsReader.DescribeInput(JsonSerializer.SerializeToElement(input));
    }

    [Test]
    public async Task The_source_reads_details_for_a_card_it_found()
    {
        var home = Path.Combine(Path.GetTempPath(), "agentdeck-details-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(home, "projects", "C--code-shop")).FullName;
            File.WriteAllLines(Path.Combine(dir, "s1.jsonl"), [User("Add a cart page", 30), Assistant(29, Text("On it."))]);
            File.SetLastWriteTimeUtc(Path.Combine(dir, "s1.jsonl"), Now.UtcDateTime.AddMinutes(-1));
            var source = new ClaudeCodeSessionSource(new ClaudeCodeOptions { Home = home }, new FixedTime(Now), _ => false);

            var card = (await source.GetSessionsAsync(CancellationToken.None)).Single();
            var details = await source.GetDetailsAsync(card, CancellationToken.None);

            details.Card.Should().Be(card);
            details.Timeline.Select(e => e.Kind).Should().Equal(TimelineKind.Reply, TimelineKind.Prompt);

            var unknown = await source.GetDetailsAsync(card with { Id = "nope" }, CancellationToken.None);
            unknown.Timeline.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(home, recursive: true);
        }
    }

    [Test]
    public async Task Sample_sessions_have_details_too()
    {
        ISessionSource source = new SampleSessionSource(new FixedTime(Now));
        var card = (await source.GetSessionsAsync(CancellationToken.None)).First(c => c.Status == SessionStatus.NeedsYou);

        var details = await source.GetDetailsAsync(card, CancellationToken.None);

        details.Timeline.Should().NotBeEmpty();
        details.Timeline[0].Kind.Should().Be(TimelineKind.Wait);
        details.Messages.Should().NotBeEmpty();
    }

    [Test]
    public void Details_fill_in_blank_branch_and_folder()
    {
        var details = SessionDetails.FromCard(Card with { Branch = "" });

        details.Branch.Should().Be("No branch");
        details.Folder.Should().Be("Unknown folder");
        details.StatusText.Should().Be("Needs you");
        details.HasTimeline.Should().BeFalse();
    }

    private static string Stamp(int minutesAgo) => Now.AddMinutes(-minutesAgo).ToString("O");

    private static string User(string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", cwd = "C:\\code\\shop", gitBranch = "feat/cart", timestamp = Stamp(minutesAgo),
        message = new { role = "user", content = text },
    });

    private static string Meta(string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", isMeta = true, timestamp = Stamp(minutesAgo), message = new { role = "user", content = text },
    });

    private static string ToolResultError(string id, string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = Stamp(minutesAgo),
        message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = id, is_error = true, content = text } } },
    });

    private static string Assistant(int minutesAgo, params object[] parts) => JsonSerializer.Serialize(new
    {
        type = "assistant", cwd = "C:\\code\\shop", gitBranch = "feat/cart", timestamp = Stamp(minutesAgo),
        message = new { role = "assistant", content = parts },
    });

    private static object Text(string text) => new { type = "text", text };

    private static object Tool(string id, string name, object input) => new { type = "tool_use", id, name, input };

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
