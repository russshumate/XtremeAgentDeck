using System.Text.Json;
using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Tests;

/// <summary>Session discovery against a made-up Claude Code data folder.</summary>
public class ClaudeCodeSessionSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private string _home = "";

    [SetUp]
    public void SetUp()
    {
        _home = Path.Combine(Path.GetTempPath(), "agentdeck-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_home, "sessions"));
        Directory.CreateDirectory(Path.Combine(_home, "projects"));
    }

    [TearDown]
    public void TearDown()
    {
        // Git marks some object files read-only.
        foreach (var file in Directory.EnumerateFiles(_home, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_home, recursive: true);
    }

    [Test]
    public void Reader_takes_title_folder_branch_and_last_words()
    {
        var path = WriteTranscript("C:\\code\\shop", "s1", "feat/cart",
            User("Add a cart page\nwith totals", 30),
            Assistant("I'll start with the model.", 25),
            Title("Cart page"),
            Assistant("The cart page is done. Want me to open a pull request?", 20));

        var summary = TranscriptReader.Read(path);

        summary.SessionId.Should().Be("s1");
        summary.Title.Should().Be("Cart page");
        summary.FirstPrompt.Should().StartWith("Add a cart page");
        summary.Folder.Should().Be("C:\\code\\shop");
        summary.Branch.Should().Be("feat/cart");
        summary.LastAssistantText.Should().StartWith("The cart page is done");
        summary.LastActivity.Should().Be(Now.AddMinutes(-20));
    }

    [Test]
    public void Reader_skips_subagent_lines_and_broken_lines()
    {
        var path = WriteTranscript("C:\\code\\shop", "s2", "main",
            User("Tidy the README", 10),
            Assistant("Done.", 9),
            Sidechain(Assistant("subagent chatter", 1)),
            "{\"type\":\"assistant\",\"message\":{\"content\":[{\"ty");

        var summary = TranscriptReader.Read(path);

        summary.LastAssistantText.Should().Be("Done.");
        summary.LastActivity.Should().Be(Now.AddMinutes(-9));
    }

    [Test]
    public void Reader_remembers_the_tool_a_busy_session_is_using()
    {
        var path = WriteTranscript("C:\\code\\shop", "s3", "main",
            User("Run the tests", 5),
            ToolUse("Bash", 4));

        TranscriptReader.Read(path).LastToolName.Should().Be("Bash");
    }

    [Test]
    public async Task Running_sessions_go_to_working_or_needs_you()
    {
        WriteTranscript("C:\\code\\shop", "busy-one", "feat/a", User("Build it", 3), ToolUse("Edit", 1));
        WriteTranscript("C:\\code\\shop", "idle-one", "feat/b", User("Plan it", 9), Assistant("Here is the plan. Go ahead?", 8));
        WriteLive(101, "busy-one", "C:\\code\\shop", "Build the thing", "busy");
        WriteLive(102, "idle-one", "C:\\code\\shop", null, "idle");

        var cards = await Source(running: [101, 102]).GetSessionsAsync(CancellationToken.None);

        var busy = cards.Single(c => c.Id == "busy-one");
        busy.Status.Should().Be(SessionStatus.Working);
        busy.Title.Should().Be("Build the thing");
        busy.Detail.Should().Be("Using Edit");

        var idle = cards.Single(c => c.Id == "idle-one");
        idle.Status.Should().Be(SessionStatus.NeedsYou);
        idle.Title.Should().Be("Plan it");
        idle.Detail.Should().Be("Here is the plan. Go ahead?");
        idle.Project.Should().Be("shop");
    }

    [TestCase("merged", "idle", "Merged and done.", SessionStatus.ReadyToArchive, WaitKind.None)]
    [TestCase("merged", "idle", "Merged. Anything else?", SessionStatus.NeedsYou, WaitKind.Question)]
    [TestCase("merged", "idle", "Merged and done.\n\nArchive this session?", SessionStatus.ReadyToArchive, WaitKind.None)]
    [TestCase("unmerged", "idle", "Finished.\n\nArchive this session?", SessionStatus.NeedsYou, WaitKind.Question)]
    [TestCase("merged", "waiting", "Merged and done.", SessionStatus.NeedsYou, WaitKind.Permission)]
    [TestCase("merged", "busy", "Merged and done.", SessionStatus.Working, WaitKind.None)]
    [TestCase("dirty", "idle", "Merged and done.", SessionStatus.NeedsYou, WaitKind.TurnEnded)]
    [TestCase("unmerged", "idle", "Finished.", SessionStatus.NeedsYou, WaitKind.TurnEnded)]
    [TestCase("fresh", "idle", "Here is what I think.", SessionStatus.NeedsYou, WaitKind.TurnEnded)]
    public async Task A_running_session_is_ready_to_archive_only_when_its_own_work_is_merged(
        string work, string live, string lastReply, SessionStatus status, WaitKind wait)
    {
        var repo = RepoWith(work);
        WriteTranscript(repo, "s1", "feat/a", User("Feature A", 60), Assistant(lastReply, 50));
        WriteLive(101, "s1", repo, null, live);

        var card = (await Source(running: [101]).GetSessionsAsync(CancellationToken.None)).Single();

        card.Status.Should().Be(status);
        card.Wait.Should().Be(wait);
        card.ProcessId.Should().Be(101, "what removes its folder must know a process runs there");
    }

    [Test]
    public async Task A_running_merged_session_with_a_tool_call_waiting_stays_in_needs_you()
    {
        var repo = RepoWith("merged");
        WriteTranscript(repo, "s1", "feat/a", User("Feature A", 60), ToolUse("Bash", 50).Replace("\"name\":", "\"id\":\"t1\",\"name\":"));
        WriteLive(101, "s1", repo, null, "idle");

        var card = (await Source(running: [101]).GetSessionsAsync(CancellationToken.None)).Single();

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.Wait.Should().Be(WaitKind.Permission);
    }

    [Test]
    public async Task A_running_merged_session_with_an_open_ticket_goes_to_review()
    {
        var repo = RepoWith("merged", "agent/shop-41-dates");
        WriteTranscript(repo, "s1", "agent/shop-41-dates", User("Dates", 60), Assistant("Merged and done.", 50));
        WriteLive(101, "s1", repo, null, "idle");
        var cards = await Source(running: [101]).GetSessionsAsync(CancellationToken.None);
        cards.Single().Status.Should().Be(SessionStatus.ReadyToArchive);

        var settled = TicketLinks.Settle(cards, [new FeedItem("jira:SHOP-41", "Jira", "SHOP-41", "Dates", "Sam", Now, "Assigned to you")]);

        settled.Single().Status.Should().Be(SessionStatus.ReadyToReview);
        settled.Single().Detail.Should().StartWith("SHOP-41 is still open");
    }

    [Test]
    public async Task Another_message_takes_a_merged_session_back_to_working_and_then_to_the_right_column()
    {
        var repo = RepoWith("merged");
        var time = new FixedTime(Now);
        var source = new ClaudeCodeSessionSource(new ClaudeCodeOptions { Home = _home }, time, pid => pid == 101);
        var start = new[] { User("Feature A", 60), Assistant("Merged and done.", 50) };
        async Task<SessionStatus> Next(string live, params string[] more)
        {
            WriteTranscript(repo, "s1", "feat/a", [.. start, .. more]);
            WriteLive(101, "s1", repo, null, live);
            return (await source.GetSessionsAsync(CancellationToken.None)).Single().Status;
        }

        (await Next("idle")).Should().Be(SessionStatus.ReadyToArchive);
        (await Next("busy", User("One more thing", 0))).Should().Be(SessionStatus.Working);

        // Within the time git's answers are kept: the short turn left a change behind.
        File.WriteAllText(Path.Combine(repo, "more.txt"), "more");
        time.Now = Now.AddSeconds(20);
        (await Next("idle", User("One more thing", 0), At(Assistant("Changed it.", 0), Now.AddSeconds(10)))).Should().Be(SessionStatus.NeedsYou);

        // Then it commits it, which isn't merged yet.
        GitScratch.Commit(repo, "more");
        time.Now = Now.AddSeconds(40);
        (await Next("idle", At(Assistant("Committed it.", 0), Now.AddSeconds(30)))).Should().Be(SessionStatus.NeedsYou);

        GitScratch.Git(repo, "branch", "--force", "main", "feat/a");
        time.Now = Now.AddSeconds(60);
        (await Next("idle", At(Assistant("Merged that too.", 0), Now.AddSeconds(50)))).Should().Be(SessionStatus.ReadyToArchive);
    }

    /// <summary>A scratch repository in the test's folder, on a work branch: merged, dirty (merged, then changed), unmerged or fresh.</summary>
    private string RepoWith(string work, string branch = "feat/a")
    {
        var repo = Directory.CreateDirectory(Path.Combine(_home, "shop")).FullName;
        GitScratch.Git(repo, "init", "--quiet", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repo, "readme.md"), "shop");
        GitScratch.Commit(repo, "first");
        GitScratch.Git(repo, "switch", "--quiet", "-c", branch);
        if (work != "fresh")
        {
            File.WriteAllText(Path.Combine(repo, "a.txt"), "feature a");
            GitScratch.Commit(repo, "feature a");
        }

        if (work is "merged" or "dirty")
        {
            GitScratch.Git(repo, "branch", "--force", "main", branch);
        }

        if (work == "dirty")
        {
            File.WriteAllText(Path.Combine(repo, "a.txt"), "changed since");
        }

        return repo;
    }

    private static string At(string line, DateTimeOffset at) => line.Replace(Stamp(0), at.ToString("O"));

    [Test]
    public async Task Ended_sessions_go_to_review_or_done_by_branch()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_home, "shop")).FullName;
        WriteTranscript(repo, "on-branch", "feat/c", User("Feature C", 60), Assistant("Finished.", 50));
        WriteTranscript(repo, "on-main", "main", User("Typo fix", 60), Assistant("Fixed.", 40));
        WriteTranscript(Path.Combine(_home, "removed-worktree"), "shipped", "feat/d", User("Feature D", 60), Assistant("Merged.", 30));
        WriteLive(103, "on-branch", repo, null, "idle"); // Its process has exited.

        var cards = await Source(running: []).GetSessionsAsync(CancellationToken.None);

        cards.Single(c => c.Id == "on-branch").Status.Should().Be(SessionStatus.ReadyToReview);
        cards.Single(c => c.Id == "on-main").Status.Should().Be(SessionStatus.ReadyToArchive);
        cards.Single(c => c.Id == "shipped").Status.Should().Be(SessionStatus.ReadyToArchive, "its folder no longer exists");
    }

    [Test]
    public async Task A_file_that_cant_be_read_shows_as_such_on_the_board()
    {
        WriteTranscript("C:\\code\\shop", "good", "main", User("Typo fix", 60), Assistant("Fixed.", 40));
        var bad = Path.Combine(_home, "projects", "C--code-shop", "broken.jsonl");
        File.WriteAllLines(bad, ["not json", "{\"kind\":\"turn\"}"]);
        File.SetLastWriteTimeUtc(bad, Now.UtcDateTime.AddMinutes(-5));

        var cards = await Source(running: []).GetSessionsAsync(CancellationToken.None);

        cards.Single(c => c.Id == "good").HasReadProblem.Should().BeFalse();
        var broken = cards.Single(c => c.Id == "broken");
        broken.HasReadProblem.Should().BeTrue();
        broken.Status.Should().Be(SessionStatus.ReadyToReview, "it needs a look, not an archive");
        broken.ReadProblemText.Should().StartWith("Couldn't read this session: ");
        broken.LastActivity.Should().Be(Now.AddMinutes(-5), "with no times inside, the file's own time dates it");
    }

    [Test]
    public async Task A_card_carries_the_claude_code_version()
    {
        WriteTranscript("C:\\code\\shop", "versioned", "main", User("Typo fix", 60).Replace("{\"type\":", "{\"version\":\"2.1.358\",\"type\":"));

        var card = (await Source(running: []).GetSessionsAsync(CancellationToken.None)).Single();

        card.ToolVersion.Should().Be("2.1.358");
        CardData.From(card).ToCard().ToolVersion.Should().Be("2.1.358", "it travels to companions");
    }

    [Test]
    public async Task Old_ended_sessions_stay_off_the_board()
    {
        var path = WriteTranscript("C:\\code\\shop", "old", "main", User("Long ago", 60), Assistant("Ok.", 59));
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddDays(-30));

        var cards = await Source(running: []).GetSessionsAsync(CancellationToken.None);

        cards.Should().NotContain(c => c.Id == "old");
    }

    [TestCase("C:\\code\\shop", "shop")]
    [TestCase("C:\\code\\shop\\.claude\\worktrees\\cart-page", "shop")]
    [TestCase("/home/dev/src/api/", "api")]
    [TestCase("", "Unknown project")]
    public void Project_is_the_repository_folder(string folder, string expected) =>
        SessionRules.ProjectOf(folder).Should().Be(expected);

    [Test]
    public void Transcript_folder_names_follow_claude_code() =>
        ClaudeCodeSessionSource.EncodeFolder("C:\\Users\\dev\\source\\repos\\shop").Should().Be("C--Users-dev-source-repos-shop");

    [Test]
    public void One_line_takes_the_first_real_line_and_cuts_it()
    {
        SessionRules.OneLine("\n## Summary\nmore", 50).Should().Be("Summary");
        SessionRules.OneLine(new string('x', 20), 10).Should().Be(new string('x', 9) + "…");
        SessionRules.OneLine("   ", 10).Should().BeNull();
        SessionRules.OneLine("Merged in [PR #12](https://example.com/12), see `Foo.cs` **now**", 80)
            .Should().Be("Merged in PR #12, see Foo.cs now");
    }

    [TestCase("Bash", "Bash")]
    [TestCase("mcp__uno-app__uno_app_find_elements", "uno_app_find_elements")]
    public void Tool_names_are_shortened(string tool, string expected) =>
        SessionRules.ToolOf(tool).Should().Be(expected);

    private ClaudeCodeSessionSource Source(int[] running)
    {
        var time = new FixedTime(Now);
        return new ClaudeCodeSessionSource(new ClaudeCodeOptions { Home = _home }, time, pid => running.Contains(pid));
    }

    private string WriteTranscript(string folder, string sessionId, string branch, params string[] lines)
    {
        var dir = Path.Combine(_home, "projects", ClaudeCodeSessionSource.EncodeFolder(folder));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, sessionId + ".jsonl");
        var stamped = lines.Select(l => l.Replace("$CWD", JsonEncodedText.Encode(folder).ToString()).Replace("$BRANCH", branch));
        File.WriteAllLines(path, stamped);
        File.SetLastWriteTimeUtc(path, Now.UtcDateTime.AddMinutes(-1));
        return path;
    }

    private void WriteLive(int pid, string sessionId, string folder, string? name, string status) =>
        File.WriteAllText(Path.Combine(_home, "sessions", pid + ".json"), JsonSerializer.Serialize(new
        {
            pid, sessionId, cwd = folder, name, status,
        }));

    private static string Stamp(int minutesAgo) => Now.AddMinutes(-minutesAgo).ToString("O");

    private static string User(string text, int minutesAgo) =>
        $$$"""{"type":"user","cwd":"$CWD","gitBranch":"$BRANCH","timestamp":"{{{Stamp(minutesAgo)}}}","message":{"role":"user","content":{{{JsonSerializer.Serialize(text)}}}}}""";

    private static string Assistant(string text, int minutesAgo) =>
        $$$"""{"type":"assistant","cwd":"$CWD","gitBranch":"$BRANCH","timestamp":"{{{Stamp(minutesAgo)}}}","message":{"role":"assistant","content":[{"type":"text","text":{{{JsonSerializer.Serialize(text)}}}}]}}""";

    private static string ToolUse(string tool, int minutesAgo) =>
        $$$"""{"type":"assistant","cwd":"$CWD","gitBranch":"$BRANCH","timestamp":"{{{Stamp(minutesAgo)}}}","message":{"role":"assistant","content":[{"type":"tool_use","name":"{{{tool}}}","input":{}}]}}""";

    private static string Title(string title) =>
        $$$"""{"type":"custom-title","customTitle":{{{JsonSerializer.Serialize(title)}}}}""";

    private static string Sidechain(string line) => line.Replace("{\"type\":", "{\"isSidechain\":true,\"type\":");

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
