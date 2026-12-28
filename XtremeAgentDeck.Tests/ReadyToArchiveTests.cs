using System.Diagnostics;
using System.Text.Json;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Tests;

/// <summary>Only work that has nothing left to do reaches Ready to archive.</summary>
public class ReadyToArchiveTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-archive-" + Guid.NewGuid().ToString("N"))).FullName;

    [TearDown]
    public void TearDown()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void The_column_is_called_ready_to_archive()
    {
        BoardBuilder.TitleOf(SessionStatus.ReadyToArchive).Should().Be("Ready to archive");
        BoardBuilder.ColumnOrder[^1].Should().Be(SessionStatus.ReadyToArchive);
    }

    [Test]
    public void Merged_work_is_ready_to_archive()
    {
        var transcript = new TranscriptSummary { Folder = _root, Branch = "agent/cart-page" };

        Status(transcript, merged: true).Should().Be(SessionStatus.ReadyToArchive);
    }

    [Test]
    public void Uncommitted_changes_keep_work_in_review_even_on_a_branch_git_calls_merged()
    {
        // A new branch with no commits of its own is "merged" as far as git is concerned.
        var transcript = new TranscriptSummary { Folder = _root, Branch = "agent/cart-page" };

        Status(transcript, merged: true, dirty: true).Should().Be(SessionStatus.ReadyToReview);
    }

    [Test]
    public void Unmerged_commits_keep_work_in_review()
    {
        var transcript = new TranscriptSummary { Folder = _root, Branch = "agent/cart-page" };

        Status(transcript, merged: false).Should().Be(SessionStatus.ReadyToReview);
    }

    [Test]
    public void On_the_main_branch_uncommitted_or_unpushed_work_stays_in_review()
    {
        var transcript = new TranscriptSummary { Folder = _root, Branch = "main" };

        Status(transcript).Should().Be(SessionStatus.ReadyToArchive, "nothing is left to do");
        Status(transcript, dirty: true).Should().Be(SessionStatus.ReadyToReview);
        Status(transcript, ahead: true).Should().Be(SessionStatus.ReadyToReview);
    }

    [Test]
    public void A_folder_that_is_gone_is_ready_to_archive()
    {
        var transcript = new TranscriptSummary { Folder = Path.Combine(_root, "gone"), Branch = "agent/cart-page" };

        SessionRules.StatusOf(null, transcript, _ => false, (_, _) => false, _ => true, (_, _) => true)
            .Should().Be(SessionStatus.ReadyToArchive);
    }

    [Test]
    public void The_card_says_why_it_waits_for_a_review()
    {
        var main = new TranscriptSummary { Folder = _root, Branch = "main" };

        SessionRules.ReviewReasonOf(main, _ => true).Should().Be("Uncommitted changes");
        SessionRules.ReviewReasonOf(main, _ => false, (_, _) => true).Should().Be("Commits not pushed yet");
        SessionRules.ReviewReasonOf(main, _ => false, (_, _) => false).Should().BeNull();
    }

    [Test]
    public void Git_sees_uncommitted_changes_on_a_new_branch_with_no_commits()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "shop")).FullName;
        Git(repo, "init", "--quiet", "--initial-branch=main");
        Commit(repo, "readme.md", "first");
        Git(repo, "switch", "--quiet", "-c", "agent/cart-page");

        var check = new GitMergeCheck(new FixedTime(Now));
        check.IsMerged(repo, "agent/cart-page").Should().BeTrue("git counts a branch with no commits as merged");
        check.HasUncommittedChanges(repo).Should().BeFalse();

        File.WriteAllText(Path.Combine(repo, "cart.cs"), "// work in progress");
        new GitMergeCheck(new FixedTime(Now)).HasUncommittedChanges(repo).Should().BeTrue("a new file nobody committed is unfinished work");
    }

    [Test]
    public void Git_says_which_branches_are_ahead_of_their_upstream()
    {
        var check = new GitMergeCheck(new FixedTime(Now), git: (_, args) => args[0] switch
        {
            "rev-parse" => "/repo/.git\n",
            "for-each-ref" when args[1].StartsWith("--format") => "refs/heads/main\t[ahead 1]\nrefs/heads/feat/a\t[ahead 2, behind 1]\nrefs/heads/feat/b\t\n",
            _ => "",
        });

        check.HasUnpushedCommits(_root, "main").Should().BeTrue();
        check.HasUnpushedCommits(_root, "feat/a").Should().BeTrue();
        check.HasUnpushedCommits(_root, "feat/b").Should().BeFalse();
    }

    [Test]
    public void Git_status_runs_without_taking_the_index_lock()
    {
        string[]? asked = null;
        var check = new GitMergeCheck(new FixedTime(Now), git: (_, args) =>
        {
            if (args.Contains("status"))
            {
                asked = args;
            }

            return "";
        });

        check.HasUncommittedChanges(_root);

        asked.Should().NotBeNull();
        asked![0].Should().Be("--no-optional-locks");
    }

    [Test]
    public async Task The_source_puts_a_dirty_session_in_review_and_says_why()
    {
        var home = Path.Combine(_root, "home");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "shop")).FullName;
        var dir = Directory.CreateDirectory(Path.Combine(home, "projects", ClaudeCodeSessionSource.EncodeFolder(repo))).FullName;
        var line = JsonSerializer.Serialize(new
        {
            type = "user", cwd = repo, gitBranch = "main", timestamp = Now.AddMinutes(-30).ToString("O"),
            message = new { role = "user", content = "Fix the typo" },
        });
        File.WriteAllLines(Path.Combine(dir, "typo.jsonl"), [line]);
        File.SetLastWriteTimeUtc(Path.Combine(dir, "typo.jsonl"), Now.UtcDateTime.AddMinutes(-1));

        var source = new ClaudeCodeSessionSource(new ClaudeCodeOptions { Home = home }, new FixedTime(Now), _ => false, new DirtyCheck());
        var card = (await source.GetSessionsAsync(CancellationToken.None)).Single();

        card.Status.Should().Be(SessionStatus.ReadyToReview);
        card.Detail.Should().StartWith("Uncommitted changes");
    }

    [Test]
    public void An_open_ticket_keeps_work_out_of_ready_to_archive()
    {
        var byLink = Card("a", "agent/cart") with { FirstPrompt = WorkLink.TaskFor("SHOP-41", "Cart", "", "https://tickets.example.com/browse/SHOP-41") };
        var byBranch = Card("b", "agent/shop-44-fix-totals");
        var other = Card("c", "agent/shop-4-old-work");
        var closed = Card("d", "agent/shop-50-done-work");

        var settled = TicketLinks.Settle(
            [byLink, byBranch, other, closed],
            [Ticket("SHOP-41"), Ticket("SHOP-44"), Ticket("SHOP-50", done: true)]);

        settled.Single(c => c.Id == "a").Status.Should().Be(SessionStatus.ReadyToReview);
        settled.Single(c => c.Id == "a").Detail.Should().StartWith("SHOP-41 is still open");
        settled.Single(c => c.Id == "b").Status.Should().Be(SessionStatus.ReadyToReview);
        settled.Single(c => c.Id == "c").Status.Should().Be(SessionStatus.ReadyToArchive, "SHOP-4 is not SHOP-44");
        settled.Single(c => c.Id == "d").Status.Should().Be(SessionStatus.ReadyToArchive, "its ticket is closed");
    }

    [TestCase("agent/shop-41-show-dates", "SHOP-41", true)]
    [TestCase("SHOP-41", "SHOP-41", true)]
    [TestCase("feature/shop-41_dates", "SHOP-41", true)]
    [TestCase("agent/shop-411-other", "SHOP-41", false)]
    [TestCase("agent/workshop-41-x", "SHOP-41", false)]
    [TestCase("", "SHOP-41", false)]
    public void A_branch_names_its_ticket(string branch, string key, bool expected) =>
        TicketLinks.BranchNames(branch, key).Should().Be(expected);

    [Test]
    public void Cards_ready_to_archive_offer_archive_on_their_face()
    {
        Card("a", "x").OffersArchive.Should().BeTrue();
        (Card("a", "x") with { IsArchived = true }).OffersArchive.Should().BeFalse();
        (Card("a", "x") with { Status = SessionStatus.ReadyToReview }).OffersArchive.Should().BeFalse();
    }

    [Test]
    public void Jira_says_when_a_ticket_is_done()
    {
        using var json = JsonDocument.Parse("""
            { "issues": [
              { "key": "SHOP-1", "fields": { "summary": "a", "status": { "name": "Closed", "statusCategory": { "key": "done" } } } },
              { "key": "SHOP-2", "fields": { "summary": "b", "status": { "name": "In Review", "statusCategory": { "key": "indeterminate" } } } }
            ] }
            """);

        var issues = JiraSearch.ReadIssues(json.RootElement);

        issues.Single(i => i.Key == "SHOP-1").IsDone.Should().BeTrue();
        issues.Single(i => i.Key == "SHOP-2").IsDone.Should().BeFalse();
    }

    private SessionStatus Status(TranscriptSummary transcript, bool merged = false, bool dirty = false, bool ahead = false) =>
        SessionRules.StatusOf(null, transcript, _ => true, (_, _) => merged, _ => dirty, (_, _) => ahead);

    private static SessionCard Card(string id, string branch) =>
        new(id, "Work", "shop", branch, "Claude Code", SessionStatus.ReadyToArchive, "Finished.", Now.AddHours(-1));

    private static FeedItem Ticket(string key, bool done = false) =>
        new($"jira:{key}", "Jira", key, "A ticket", "Sam", Now, "Assigned to you") { IsDone = done };

    private static void Commit(string repo, string file, string message)
    {
        File.WriteAllText(Path.Combine(repo, file), message);
        Git(repo, "add", file);
        Git(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", message);
    }

    private static void Git(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(folder);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var p = Process.Start(info)!;
        var error = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        p.ExitCode.Should().Be(0, $"git {string.Join(' ', args)} failed: {error}");
    }

    private sealed class DirtyCheck : IMergeCheck
    {
        public bool IsMerged(string folder, string branch) => false;

        public bool HasUncommittedChanges(string folder) => true;
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
