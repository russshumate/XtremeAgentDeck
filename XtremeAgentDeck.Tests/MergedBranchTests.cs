using System.Diagnostics;
using System.Text.Json;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Tests;

/// <summary>Ended sessions whose branch is already merged go to Done.</summary>
public class MergedBranchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-git-" + Guid.NewGuid().ToString("N"))).FullName;

    [TearDown]
    public void TearDown()
    {
        // Git marks some object files read-only.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void Git_says_which_branches_are_merged_into_main()
    {
        var repo = Path.Combine(_root, "shop");
        Directory.CreateDirectory(repo);
        Git(repo, "init", "--quiet", "--initial-branch=main");
        Commit(repo, "readme.md", "first");
        Git(repo, "switch", "--quiet", "-c", "feat/merged");
        Commit(repo, "a.txt", "feature a");
        Git(repo, "switch", "--quiet", "main");
        Git(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "merge", "--quiet", "--no-ff", "-m", "Merge feat/merged", "feat/merged");
        Git(repo, "switch", "--quiet", "-c", "feat/open");
        Commit(repo, "b.txt", "feature b");
        Git(repo, "switch", "--quiet", "main");
        var worktree = Path.Combine(_root, "shop-open");
        Git(repo, "worktree", "add", "--quiet", worktree, "feat/open");

        var check = new GitMergeCheck(new FixedTime(Now));

        check.IsMerged(repo, "feat/merged").Should().BeTrue();
        check.IsMerged(repo, "feat/open").Should().BeFalse();
        check.IsMerged(worktree, "feat/merged").Should().BeTrue("a worktree asks the repository that holds it");
        check.IsMerged(repo, "main").Should().BeFalse("the main branch itself is not merged work");
        check.IsMerged(Path.Combine(_root, "not-a-repo"), "feat/merged").Should().BeFalse();
    }

    [Test]
    public void A_branch_whose_upstream_is_gone_counts_as_merged()
    {
        var check = new GitMergeCheck(new FixedTime(Now), git: (_, args) => args[0] switch
        {
            "rev-parse" => "/repo/.git\n",
            "for-each-ref" when args[1].StartsWith("--format") => "refs/heads/main\t\nrefs/heads/feat/squashed\t[gone]\nrefs/heads/feat/open\t[ahead 2]\n",
            _ => "main\n",
        });

        check.IsMerged(_root, "feat/squashed").Should().BeTrue();
        check.IsMerged(_root, "feat/open").Should().BeFalse();
    }

    [Test]
    public void Answers_are_cached_per_repository_for_a_while()
    {
        var calls = 0;
        var time = new FixedTime(Now);
        var check = new GitMergeCheck(time, TimeSpan.FromMinutes(2), (_, args) =>
        {
            if (args[0] == "for-each-ref" && args[1].StartsWith("--format"))
            {
                calls++;
                return "refs/heads/main\t\nrefs/heads/feat/a\t\n";
            }

            return args[0] == "rev-parse" ? "/repo/.git" : "feat/a\n";
        });

        check.IsMerged(_root, "feat/a").Should().BeTrue();
        check.IsMerged(_root, "feat/b").Should().BeFalse();
        calls.Should().Be(1);

        time.Now = Now.AddMinutes(3);
        check.IsMerged(_root, "feat/a");
        calls.Should().Be(2);
    }

    [Test]
    public void Status_rules_send_merged_branches_to_done()
    {
        var transcript = new TranscriptSummary { Folder = _root, Branch = "feat/x" };

        SessionRules.StatusOf(null, transcript, _ => true, (_, _) => true).Should().Be(SessionStatus.ReadyToArchive);
        SessionRules.StatusOf(null, transcript, _ => true, (_, _) => false).Should().Be(SessionStatus.ReadyToReview);
        SessionRules.StatusOf(null, transcript, _ => true).Should().Be(SessionStatus.ReadyToReview);
    }

    [Test]
    public async Task The_source_asks_the_merge_check_for_ended_sessions()
    {
        var home = Path.Combine(_root, "home");
        var repo = Directory.CreateDirectory(Path.Combine(_root, "shop")).FullName;
        var dir = Directory.CreateDirectory(Path.Combine(home, "projects", ClaudeCodeSessionSource.EncodeFolder(repo))).FullName;
        foreach (var (id, branch) in new[] { ("merged", "feat/merged"), ("open", "feat/open") })
        {
            var line = JsonSerializer.Serialize(new
            {
                type = "user", cwd = repo, gitBranch = branch, timestamp = Now.AddMinutes(-30).ToString("O"),
                message = new { role = "user", content = "Do it" },
            });
            File.WriteAllLines(Path.Combine(dir, id + ".jsonl"), [line]);
            File.SetLastWriteTimeUtc(Path.Combine(dir, id + ".jsonl"), Now.UtcDateTime.AddMinutes(-1));
        }

        var source = new ClaudeCodeSessionSource(
            new ClaudeCodeOptions { Home = home }, new FixedTime(Now), _ => false, new FakeMergeCheck("feat/merged"));
        var cards = await source.GetSessionsAsync(CancellationToken.None);

        cards.Single(c => c.Id == "merged").Status.Should().Be(SessionStatus.ReadyToArchive);
        cards.Single(c => c.Id == "open").Status.Should().Be(SessionStatus.ReadyToReview);
    }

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

    private sealed class FakeMergeCheck(params string[] merged) : IMergeCheck
    {
        public bool IsMerged(string folder, string branch) => merged.Contains(branch);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
