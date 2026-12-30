using System.Text.Json;

namespace XtremeAgentDeck.Tests;

/// <summary>The details panel's conversation: prompts, replies and tool calls grouped into turns.</summary>
public class ConversationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly SessionCard Card =
        new("s1", "Cart page", "shop", "feat/cart", "Claude Code", SessionStatus.NeedsYou, "Want a pull request?", Now);

    [Test]
    public void Prompts_and_replies_become_turns_oldest_first_with_tool_runs_folded_into_the_reply()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("Add a cart page", 60),
            Assistant(59, Text("I'll start with the model.")),
            Assistant(58, Tool("t1", "Read", new { file_path = "C:\\code\\shop\\Cart.cs" })),
            Assistant(58, Tool("t2", "Bash", new { command = "dotnet test", description = "Run the tests" })),
            Assistant(57, Tool("t3", "Bash", new { command = "dotnet build" })),
            Assistant(50, Text("The cart page is **done**. Want a pull request?")),
            User("Yes, open one", 49),
        ], Card, partial: false);

        var turns = details.Conversation;

        turns.Select(t => (t.Role, t.Who)).Should().Equal(
            (ChatRole.You, "You"), (ChatRole.Agent, "Claude Code"), (ChatRole.You, "You"));
        turns[0].Text.Should().Be("Add a cart page");
        turns[1].Parts.Select(p => p.Kind).Should().Equal(ChatPartKind.Text, ChatPartKind.Tools, ChatPartKind.Text);
        turns[1].Parts[1].Text.Should().Be("Read 1 file, ran 2 commands");
        turns[1].Parts[1].Steps.Select(s => s.Text).Should().Equal("Read: Cart.cs", "Bash: Run the tests", "Bash: dotnet build");
        turns[1].Parts[2].Text.Should().Be("The cart page is **done**. Want a pull request?", "the words come in full, with their markdown");
        turns[1].At.Should().Be(Now.AddMinutes(-59));
        turns[2].Text.Should().Be("Yes, open one");
    }

    [Test]
    public void A_run_of_one_kind_says_how_many()
    {
        var steps = Enumerable.Range(0, 12).Select(i => new ToolStep(Now, "PowerShell", $"step {i}")).ToList();

        Conversation.Summarize(steps).Should().Be("Ran 12 commands");
        Conversation.Summarize([new ToolStep(Now, "Bash", "x")]).Should().Be("Ran 1 command");
        Conversation.Summarize([new ToolStep(Now, "Grep", "x"), new ToolStep(Now, "Glob", "y")]).Should().Be("Searched twice");
        Conversation.Summarize([new ToolStep(Now, "Edit", "a"), new ToolStep(Now, "Write", "b"), new ToolStep(Now, "Edit", "c")])
            .Should().Be("Edited 3 files");
        Conversation.Summarize([new ToolStep(Now, "SendMessage", ""), new ToolStep(Now, "SendMessage", "")]).Should().Be("Used SendMessage twice");
        Conversation.Summarize([new ToolStep(Now, "Bash", "x"), new ToolStep(Now, "jira_search", ""), new ToolStep(Now, "slack_post", "")])
            .Should().Be("Ran 1 command, used 2 other tools");
        Conversation.Summarize([]).Should().Be("");
    }

    [Test]
    public void Failed_tool_calls_are_marked_and_counted_and_stay_in_view()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("Run the tests", 30),
            Assistant(29, Tool("t1", "Bash", new { command = "dotnet test", description = "Run the tests" })),
            ToolResultError("t1", "Exit code 1: 2 tests failed", 29),
            Assistant(28, Tool("t2", "Bash", new { command = "dotnet test", description = "Run the tests again" })),
            Assistant(27, Text("Two tests fail.")),
        ], Card, partial: false);

        details.Timeline.Single(e => e.Text == "Bash: Run the tests").Failed.Should().BeTrue();
        details.Timeline.Single(e => e.Text == "Bash: Run the tests again").Failed.Should().BeFalse();
        var run = details.Conversation[1].Parts[0];
        run.Text.Should().Be("Ran 2 commands, 1 failed");
        run.HasFailures.Should().BeTrue();
        run.Failures.Select(s => s.Name).Should().Equal("Bash: Run the tests. Failed");
    }

    [Test]
    public void A_turned_down_tool_is_a_note_not_a_failure()
    {
        var details = TranscriptDetailsReader.Build(
        [
            User("Push it", 10),
            Assistant(9, Tool("t9", "Bash", new { command = "git push" })),
            ToolResultError("t9", "The user doesn't want to proceed with this tool use.", 9),
        ], Card, partial: false);

        var agent = details.Conversation[1];
        agent.Parts.Select(p => (p.Kind, p.Text)).Should().Equal(
            (ChatPartKind.Tools, "Ran 1 command"), (ChatPartKind.Note, "You turned down Bash"));
        agent.Parts[0].HasFailures.Should().BeFalse();
    }

    [Test]
    public void Waits_interruptions_and_compaction_are_quiet_notes()
    {
        var timeline = new TimelineEntry[]
        {
            new(Now.AddMinutes(-1), TimelineKind.Prompt, "Carry on"),
            new(Now.AddMinutes(-40), TimelineKind.Wait, "Waited 39m for you"),
            new(Now.AddMinutes(-40), TimelineKind.Reply, "Done."),
            new(Now.AddMinutes(-45), TimelineKind.Note, "You interrupted the agent"),
            new(Now.AddMinutes(-50), TimelineKind.ToolRun, "Bash: build"),
            new(Now.AddMinutes(-55), TimelineKind.Prompt, "Build it"),
            new(Now.AddMinutes(-60), TimelineKind.Note, "Conversation compacted"),
        };

        var turns = Conversation.Build(timeline, []);

        turns.Select(t => t.Role).Should().Equal(ChatRole.Note, ChatRole.You, ChatRole.Agent, ChatRole.You);
        turns[0].Name.Should().Be("Conversation compacted");
        turns[2].Parts.Select(p => (p.Kind, p.Text)).Should().Equal(
            (ChatPartKind.Tools, "Ran 1 command"),
            (ChatPartKind.Note, "You interrupted the agent"),
            (ChatPartKind.Text, "Done."),
            (ChatPartKind.Note, "Waited 39m for you"));
        turns[2].Who.Should().Be("Agent", "with no name, the agent is the agent");
    }

    [Test]
    public void A_partial_transcript_shows_older_words_as_their_first_line_and_newer_ones_in_full()
    {
        // As a long session arrives: the timeline goes back further than the messages sent in full.
        var timeline = new TimelineEntry[]
        {
            new(Now.AddMinutes(-1), TimelineKind.Reply, "All done"),
            new(Now.AddMinutes(-2), TimelineKind.ToolRun, "Edit: Cart.cs"),
            new(Now.AddMinutes(-3), TimelineKind.Prompt, "Now the page"),
            new(Now.AddMinutes(-9), TimelineKind.Reply, "The model is in"),
            new(Now.AddMinutes(-10), TimelineKind.ToolRun, "Write: Cart.cs"),
        };
        var messages = new SessionMessage[]
        {
            new(Now.AddMinutes(-1), MessageRole.Agent, "All done\n\n- page\n- tests"),
            new(Now.AddMinutes(-3), MessageRole.You, "Now the page"),
        };

        var turns = Conversation.Build(timeline, messages, "Claude Code");

        turns.Select(t => t.Role).Should().Equal(ChatRole.Agent, ChatRole.You, ChatRole.Agent);
        turns[0].Parts.Select(p => p.Kind).Should().Equal(ChatPartKind.Tools, ChatPartKind.Text);
        turns[0].Parts[1].IsFull.Should().BeFalse();
        turns[0].Parts[1].Text.Should().Be("The model is in");
        turns[2].Parts[^1].IsFull.Should().BeTrue();
        turns[2].Parts[^1].Text.Should().Be("All done\n\n- page\n- tests");
    }

    [Test]
    public void Messages_the_timeline_lacks_still_take_their_place()
    {
        var messages = new SessionMessage[]
        {
            new(Now, MessageRole.Agent, "from the host"),
            new(Now.AddMinutes(-5), MessageRole.You, "asked"),
        };

        var turns = Conversation.Build([], messages);

        turns.Select(t => (t.Role, t.Parts.Single().Text)).Should().Equal((ChatRole.You, "asked"), (ChatRole.Agent, "from the host"));
    }

    [Test]
    public void Keys_stay_the_same_as_the_conversation_grows()
    {
        var before = Conversation.Build(
        [
            new(Now.AddMinutes(-2), TimelineKind.ToolRun, "Bash: test"),
            new(Now.AddMinutes(-3), TimelineKind.Prompt, "Go"),
        ], []);
        var after = Conversation.Build(
        [
            new(Now, TimelineKind.Reply, "Done"),
            new(Now.AddMinutes(-1), TimelineKind.ToolRun, "Bash: test again"),
            new(Now.AddMinutes(-2), TimelineKind.ToolRun, "Bash: test"),
            new(Now.AddMinutes(-3), TimelineKind.Prompt, "Go"),
        ], []);

        after.Select(t => t.Key).Should().Equal(before.Select(t => t.Key));
        after[1].Parts[0].Key.Should().Be(before[1].Parts[0].Key, "the run stays the same part, so an unfolded run stays unfolded");
        after[1].Signature.Should().NotBe(before[1].Signature);
        after[0].Signature.Should().Be(before[0].Signature);
    }

    [Test]
    public void Two_prompts_at_the_same_moment_keep_keys_of_their_own()
    {
        var turns = Conversation.Build([], [new(Now, MessageRole.You, "b"), new(Now, MessageRole.You, "a")]);

        turns.Select(t => t.Key).Distinct().Should().HaveCount(2);
    }

    [Test]
    public void Each_turn_is_named_for_who_said_it_and_when()
    {
        var at = new DateTimeOffset(2026, 12, 23, 9, 5, 0, TimeSpan.Zero);
        var turn = Conversation.Build([], [new(at, MessageRole.You, "hi")]).Single();

        turn.Name.Should().Be($"You, {Conversation.TimeOf(at, DateTimeOffset.Now)}");
        Conversation.TimeOf(at, at.AddHours(1)).Should().Be(at.ToLocalTime().ToString("HH:mm"));
        Conversation.TimeOf(at, at.AddDays(3)).Should().Be(at.ToLocalTime().ToString("MMM d, HH:mm", System.Globalization.CultureInfo.InvariantCulture));
    }

    [Test]
    public void The_failed_flag_travels_to_companions_and_older_hosts_still_read()
    {
        var details = new SessionDetails(Card,
            [new(Now, TimelineKind.ToolRun, "Bash: test") { Failed = true }, new(Now.AddMinutes(-1), TimelineKind.ToolRun, "Bash: build")],
            []);

        var json = JsonSerializer.Serialize<HostMessage>(new DetailsReply(1, DetailsData.From(details)), ProtocolJson.Default.HostMessage);
        var back = ((DetailsReply)JsonSerializer.Deserialize(json, ProtocolJson.Default.HostMessage)!).Details!.ToDetails();

        back.Timeline.Select(e => e.Failed).Should().Equal(true, false);
        json.Split("\"failed\"").Length.Should().Be(2, "a step that didn't fail sends nothing extra");

        // An older host never sends the flag: its steps read as not failed.
        var old = json.Replace("\"failed\":true,", "").Replace(",\"failed\":true", "");
        ((DetailsReply)JsonSerializer.Deserialize(old, ProtocolJson.Default.HostMessage)!).Details!.ToDetails()
            .Conversation.Single().Parts.Single().Text.Should().Be("Ran 2 commands");
    }

    [Test]
    public void The_sample_sessions_read_as_a_conversation()
    {
        var source = new SampleSessionSource();
        foreach (var card in source.GetSessionsAsync(CancellationToken.None).Result)
        {
            var turns = source.GetDetailsAsync(card, CancellationToken.None).Result.Conversation;
            turns[0].Role.Should().Be(ChatRole.You, card.Title);
            turns.Should().Contain(t => t.Parts.Any(p => p.IsTools), card.Title);
            turns[^1].Role.Should().Be(ChatRole.Agent, card.Title);
        }
    }

    private static string Stamp(int minutesAgo) => Now.AddMinutes(-minutesAgo).ToString("O");

    private static string User(string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = Stamp(minutesAgo), message = new { role = "user", content = text },
    });

    private static string ToolResultError(string id, string text, int minutesAgo) => JsonSerializer.Serialize(new
    {
        type = "user", timestamp = Stamp(minutesAgo),
        message = new { role = "user", content = new object[] { new { type = "tool_result", tool_use_id = id, is_error = true, content = text } } },
    });

    private static string Assistant(int minutesAgo, params object[] parts) => JsonSerializer.Serialize(new
    {
        type = "assistant", timestamp = Stamp(minutesAgo), message = new { role = "assistant", content = parts },
    });

    private static object Text(string text) => new { type = "text", text };

    private static object Tool(string id, string name, object input) => new { type = "tool_use", id, name, input };
}
