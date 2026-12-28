using System.Diagnostics;
using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Tests;

/// <summary>Starting a new session in a branch and worktree of its own.</summary>
public class NewSessionTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-new-" + Guid.NewGuid().ToString("N"))).FullName;

    [TearDown]
    public void TearDown()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [TestCase("Add a cart page with totals", "agent/add-a-cart-page-with-totals")]
    [TestCase("Fix: the \"checkout\" test (flaky!)", "agent/fix-the-checkout-test-flaky")]
    [TestCase("Rewrite the whole billing module so it supports every currency on earth", "agent/rewrite-the-whole-billing-module-so-it")]
    [TestCase("!!!", "agent/task")]
    public void Branches_are_named_after_the_task(string task, string expected)
    {
        var branch = Worktrees.BranchFor(task);

        branch.Should().Be(expected);
        Worktrees.IsValidBranch(branch).Should().BeTrue();
    }

    [TestCase("feat/cart", true)]
    [TestCase("has space", false)]
    [TestCase("a..b", false)]
    [TestCase("ends/", false)]
    [TestCase("-dash", false)]
    public void Branch_names_are_checked(string branch, bool valid) =>
        Worktrees.IsValidBranch(branch).Should().Be(valid);

    [Test]
    public async Task Starting_makes_a_branch_and_worktree_then_launches_the_agent_there()
    {
        var repo = NewRepo();
        var launcher = new FakeLauncher();
        var starter = new SessionStarter(launcher);

        var first = await starter.StartAsync(new NewSessionRequest(repo, "Add a cart page"), CancellationToken.None);
        var second = await starter.StartAsync(new NewSessionRequest(repo, "Add a cart page") { Use = BranchUse.NewName }, CancellationToken.None);

        first.Succeeded.Should().BeTrue(first.Message);
        first.Branch.Should().Be("agent/add-a-cart-page");
        first.Folder.Should().Be(Path.Combine(repo, ".claude", "worktrees", "add-a-cart-page"));
        Git(first.Folder!, "branch", "--show-current").Trim().Should().Be("agent/add-a-cart-page");
        launcher.Launches.Should().Equal((first.Folder!, "Add a cart page"), (second.Folder!, "Add a cart page"));

        second.Branch.Should().Be("agent/add-a-cart-page-2", "the first name is taken and a new branch was asked for");
        SessionRules.RepositoryOf(second.Folder!).Should().Be(repo);
        SessionRules.ProjectOf(second.Folder!).Should().Be(Path.GetFileName(repo));
    }

    [Test]
    public async Task Starting_from_a_worktree_branches_from_the_main_checkout()
    {
        var repo = NewRepo();
        var starter = new SessionStarter(new FakeLauncher());
        var first = await starter.StartAsync(new NewSessionRequest(repo, "One", "feat/one"), CancellationToken.None);

        var second = await starter.StartAsync(new NewSessionRequest(first.Folder!, "Two", "feat/two"), CancellationToken.None);

        second.Succeeded.Should().BeTrue(second.Message);
        second.Folder.Should().Be(Path.Combine(repo, ".claude", "worktrees", "two"));
    }

    [Test]
    public async Task Problems_are_explained_not_thrown()
    {
        var starter = new SessionStarter(new FakeLauncher());

        (await starter.StartAsync(new NewSessionRequest("", "Task"), CancellationToken.None)).Message.Should().Be("Pick a repository.");
        (await starter.StartAsync(new NewSessionRequest(_root, " "), CancellationToken.None)).Message.Should().Be("Describe the task.");
        (await starter.StartAsync(new NewSessionRequest(_root, "Task", "bad name"), CancellationToken.None)).Message.Should().Contain("isn't a valid branch name");
        (await starter.StartAsync(new NewSessionRequest(_root, "Task"), CancellationToken.None)).Message.Should().Contain("isn't in a git repository");
        (await new SessionStarter(new FakeLauncher(), isSupported: false).StartAsync(new NewSessionRequest(_root, "Task"), CancellationToken.None))
            .Succeeded.Should().BeFalse();
    }

    [Test]
    public async Task A_launch_failure_keeps_the_worktree_and_says_where_it_is()
    {
        var repo = NewRepo();
        var result = await new SessionStarter(new FakeLauncher("not installed")).StartAsync(new NewSessionRequest(repo, "Task"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("didn't start: not installed").And.Contain(result.Folder!);
        Directory.Exists(result.Folder).Should().BeTrue();
    }

    [TestCase("plain", "\"plain\"")]
    [TestCase("say \"hi\"", "\"say \\\"hi\\\"\"")]
    [TestCase(@"C:\path\", "\"C:\\path\\\\\"")]
    [TestCase(@"a\\""b", "\"a\\\\\\\\\\\"b\"")]
    public void Windows_arguments_are_quoted_the_standard_way(string arg, string expected) =>
        ClaudeCodeLauncher.WindowsQuote(arg).Should().Be(expected);

    [Test]
    public void Shell_quoting_survives_single_quotes() =>
        ClaudeCodeLauncher.ShellQuote("it's $HOME").Should().Be("'it'\\''s $HOME'");

    [Test]
    public void The_prompt_is_one_argument_of_the_agent()
    {
        var info = new ClaudeCodeLauncher("definitely-not-on-path").StartInfo(_root, "Fix \"it\" & ship");

        if (OperatingSystem.IsWindows())
        {
            info.FileName.Should().Be("definitely-not-on-path");
            info.Arguments.Should().Be("\"Fix \\\"it\\\" & ship\"");
            info.UseShellExecute.Should().BeTrue("a console program then gets a window of its own");
            info.WorkingDirectory.Should().Be(_root);
        }
        else if (OperatingSystem.IsLinux())
        {
            info.ArgumentList.Should().Equal("-e", "definitely-not-on-path", "Fix \"it\" & ship");
        }
    }

    [TestCase(@"C:\code\shop\.claude\worktrees\cart", @"C:\code\shop")]
    [TestCase(@"C:\code\shop\", @"C:\code\shop")]
    [TestCase("/home/dev/api/.claude/worktrees/x", "/home/dev/api")]
    public void Repository_of_a_worktree_is_the_folder_that_holds_it(string folder, string expected) =>
        SessionRules.RepositoryOf(folder).Should().Be(expected);

    private string NewRepo()
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, "shop")).FullName;
        Git(repo, "init", "--quiet", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repo, "readme.md"), "shop");
        Git(repo, "add", "readme.md");
        Git(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", "first");
        return repo;
    }

    private static string Git(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(folder);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        p.ExitCode.Should().Be(0, $"git {string.Join(' ', args)} failed: {error}");
        return output;
    }

    private sealed class FakeLauncher(string? error = null) : IAgentLauncher
    {
        public List<(string Folder, string Prompt)> Launches { get; } = [];

        public string? Launch(string folder, string prompt)
        {
            Launches.Add((folder, prompt));
            return error;
        }
    }
}
