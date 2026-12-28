namespace XtremeAgentDeck.Tests;

/// <summary>Reading Claude Code's own files, which can change with any update, from recorded samples of several versions.</summary>
public class ClaudeCodeFormatTests
{
    private static readonly DateTimeOffset Now = new(2027, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private static string Recorded(string name) =>
        Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", "claude-code", name);

    [TestCase("v2.1.358.jsonl", "2.1.358", "Delivery dates at checkout", "The dates show at checkout. Want me to open a pull request?")]
    [TestCase("v2.0.14.jsonl", "2.0.14", "Fix the cart total rounding", "Fixed, and the tests pass.")]
    [TestCase("v1.0.98.jsonl", "1.0.98", "Add a coupon field to checkout", "Added the field and its check.")]
    public void Reads_the_recorded_files_of_each_version(string file, string version, string title, string lastWords)
    {
        var summary = TranscriptReader.Read(Recorded(file));

        summary.Problem.Should().BeNull();
        summary.Version.Should().Be(version);
        ClaudeCodeFormat.IsChecked(summary.Version).Should().BeTrue();
        SessionRules.TitleOf(null, summary, summary.Folder ?? "").Should().Be(title);
        summary.LastAssistantText.Should().Be(lastWords);
        summary.Folder.Should().Be("C:\\code\\shop");
        summary.LastActivity.Should().NotBeNull();
        summary.UnknownTypes.Should().BeEmpty("every record type in a checked version is known");
    }

    [Test]
    public void The_current_version_finds_the_tool_results_and_the_branch()
    {
        var summary = TranscriptReader.Read(Recorded("v2.1.358.jsonl"));

        summary.PendingTools.Should().BeEmpty("the Read call has its result");
        summary.Branch.Should().Be("agent/shop-41-delivery-dates");
        summary.FirstPrompt.Should().Be("Show delivery dates at checkout (SHOP-41)");
    }

    [Test]
    public void An_unknown_record_type_changes_nothing()
    {
        var path = Recorded("v2.1.358.jsonl");
        var lines = File.ReadAllLines(path).ToList();
        var withNew = lines.SelectMany((l, i) => i % 3 == 0 ? new[] { l, """{"type":"brand-new-record","payload":{"x":[1,2]},"timestamp":"2030-01-01T00:00:00Z"}""" } : [l]).ToList();

        var before = TranscriptReader.Scan(lines, new TranscriptSummary { SessionId = "x" }, fromHead: true);
        var after = TranscriptReader.Scan(withNew, new TranscriptSummary { SessionId = "x" }, fromHead: true);

        after.Should().BeEquivalentTo(before, o => o.Excluding(s => s.UnknownTypes).Excluding(s => s.LinesRead));
        after.UnknownTypes.Should().Equal("brand-new-record");
    }

    [Test]
    public void A_newer_version_with_new_records_is_still_read_and_warned_about()
    {
        var summary = TranscriptReader.Read(Recorded("v2.3.0-new-records.jsonl"));

        summary.Problem.Should().BeNull();
        summary.Title.Should().Be("Faster search page");
        summary.UnknownTypes.Should().BeEquivalentTo(["thought-ledger", "plan-graph"]);
        ClaudeCodeFormat.IsChecked("2.3.0").Should().BeFalse();

        var card = new SessionCard("f", "Faster search page", "shop", "", "Claude Code", SessionStatus.ReadyToReview, "", Now) { ToolVersion = "2.3.0" };
        ClaudeCodeFormat.WarningFor([card]).Should().Be(
            "Claude Code 2.3.0 is newer than the versions this board was checked with (up to 2.1). If a card looks wrong, report it.");
        ClaudeCodeFormat.WarningFor([card with { ToolVersion = "2.1.400" }]).Should().BeNull("a new patch of a checked version is fine");
    }

    [Test]
    public void Missing_fields_fall_back_to_what_can_be_read()
    {
        var lines = new[]
        {
            """{"type":"user","message":{"content":"Tidy the README"}}""",
            """{"type":"assistant","message":{"content":[{"type":"text"},{"type":"tool_use"},{"text":"no type"}]}}""",
            """{"type":"assistant","message":{"content":"a plain string, not a list"},"timestamp":"not a time","cwd":42}""",
            """{"type":"assistant"}""",
        };

        var summary = TranscriptReader.Scan(lines, new TranscriptSummary { SessionId = "x" }, fromHead: true);

        summary.FirstPrompt.Should().Be("Tidy the README");
        summary.MessagesRead.Should().Be(4);
        ClaudeCodeFormat.ProblemOf(summary).Should().BeNull();
    }

    [TestCase("renamed-records.jsonl", "it has no messages the board knows how to read (new kinds of record: turn); Claude Code may have changed its format")]
    [TestCase("not-json.jsonl", "none of its 3 lines could be read")]
    public void A_file_that_cant_be_read_says_why(string file, string problem) =>
        TranscriptReader.Read(Recorded(file)).Problem.Should().Be(problem);

    [Test]
    public void A_file_that_cant_be_opened_says_why()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentdeck-missing-" + Guid.NewGuid().ToString("N") + ".jsonl");

        TranscriptReader.Read(path).Problem.Should().StartWith("its file couldn't be opened");
    }

    [Test]
    public void A_session_that_just_started_is_not_a_problem() =>
        ClaudeCodeFormat.ProblemOf(new TranscriptSummary { SessionId = "new" }).Should().BeNull();

    [Test]
    public void A_file_of_bookkeeping_records_only_is_not_a_problem() =>
        ClaudeCodeFormat.ProblemOf(new TranscriptSummary { SessionId = "notes", LinesRead = 3 }).Should().BeNull();

    [Test]
    public void A_file_with_only_a_summary_line_is_not_a_problem() =>
        ClaudeCodeFormat.ProblemOf(new TranscriptSummary { SessionId = "old", LinesRead = 1, SummaryTitle = "Fix the login" }).Should().BeNull();

    [TestCase("2.1.358", true)]
    [TestCase("2.0.0", true)]
    [TestCase("1.0.98", true)]
    [TestCase("2.2.0", false)]
    [TestCase("3.0.0-beta.1", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void Knows_which_versions_were_checked(string? version, bool expected) =>
        ClaudeCodeFormat.IsChecked(version).Should().Be(expected);
}
