using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Each new worktree is made ready: the latest main, local files, setup steps and ports of its own.</summary>
public class WorktreeSetupTests
{
    /// <summary>A repository with a remote called "upstream" (not "origin"), cloned from another scratch repository.</summary>
    private static (string Upstream, string Clone) Cloned()
    {
        var upstream = GitScratch.NewRepository("shared");
        var clone = Path.Combine(Path.GetDirectoryName(upstream)!, "shop");
        GitScratch.Git(Path.GetDirectoryName(upstream)!, "clone", "--quiet", "-o", "upstream", upstream, clone);
        return (upstream, clone);
    }

    private static string Head(string folder, string rev = "HEAD") => GitScratch.Git(folder, "rev-parse", rev).Trim();

    private static Task<NewSessionResult> Start(string repo, RepositorySetup? setup, string task = "Add a cart page", string? branch = null, IAgentLauncher? launcher = null)
    {
        var store = new InMemorySettingsStore();
        if (setup is not null)
        {
            store.SaveAsync(RepositorySettings.Section, new RepositorySettings().With(setup), CancellationToken.None).AsTask().Wait();
        }

        return new SessionStarter(launcher ?? new PromptLauncher(), settings: store).StartAsync(new NewSessionRequest(repo, task, branch), CancellationToken.None).AsTask();
    }

    [Test]
    public void The_start_point_is_what_git_reports_the_remote_the_default_branch_tracks()
    {
        var (_, clone) = Cloned();

        StartPoint.Of(clone, null).Should().Be(new StartPoint("upstream", "main"));
        StartPoint.Of(clone, new RepositorySetup(clone) { Remote = "fork", MainBranch = "develop" }).Should().Be(new StartPoint("fork", "develop"));
        StartPoint.Of(GitScratch.NewRepository(), null).Should().Be(new StartPoint(null, null), "a repository with no remote has nothing to fetch");
    }

    [Test]
    public async Task A_new_worktree_starts_from_the_latest_main_branch_of_the_remote()
    {
        var (upstream, clone) = Cloned();
        await File.WriteAllTextAsync(Path.Combine(upstream, "news.md"), "newer\n");
        GitScratch.Commit(upstream, "newer than the clone");
        var stale = Head(clone);

        var result = await Start(clone, null);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Warnings.Should().BeEmpty();
        Head(result.Folder!).Should().Be(Head(upstream)).And.NotBe(stale);
        File.Exists(Path.Combine(result.Folder!, "news.md")).Should().BeTrue();
        GitScratch.Git(result.Folder!, "rev-parse", "--abbrev-ref", "HEAD").Trim().Should().Be("agent/add-a-cart-page");
        GitScratch.Git(clone, "for-each-ref", "--format=%(upstream)", "refs/heads/agent/add-a-cart-page").Trim().Should().BeEmpty("the new branch tracks nothing");
    }

    [Test]
    public async Task The_remote_and_its_branch_can_be_set_per_repository()
    {
        var (upstream, clone) = Cloned();
        GitScratch.Git(upstream, "checkout", "--quiet", "-b", "develop");
        await File.WriteAllTextAsync(Path.Combine(upstream, "develop.md"), "develop\n");
        GitScratch.Commit(upstream, "on develop");
        GitScratch.Git(clone, "remote", "add", "fork", upstream);

        var result = await Start(clone, new RepositorySetup(clone) { Remote = "fork", MainBranch = "develop" });

        result.Succeeded.Should().BeTrue(result.Message);
        Head(result.Folder!).Should().Be(Head(upstream, "develop"));
        result.Message.Should().Contain("Started on agent/add-a-cart-page");
    }

    [Test]
    public async Task When_the_fetch_fails_it_starts_from_what_was_fetched_last_and_says_so()
    {
        var (_, clone) = Cloned();
        GitScratch.Git(clone, "remote", "set-url", "upstream", Path.Combine(Path.GetTempPath(), "agent-deck-tests", "no-such-repository"));
        var launcher = new PromptLauncher();

        var result = await Start(clone, null, launcher: launcher);

        result.Succeeded.Should().BeTrue(result.Message);
        Head(result.Folder!).Should().Be(Head(clone, "refs/remotes/upstream/main"));
        result.Warnings.Should().Contain(w => w.StartsWith("Couldn't fetch upstream", StringComparison.Ordinal) && w.Contains("as last fetched"));
        result.Message.Should().Contain("Setup: Couldn't fetch upstream");
        launcher.Prompt.Should().Contain("Couldn't fetch upstream", "the agent is told too");
    }

    [Test]
    public async Task A_repository_with_no_remote_starts_from_its_current_commit_as_before()
    {
        var repo = GitScratch.NewRepository();

        var result = await Start(repo, null);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Warnings.Should().BeEmpty();
        Head(result.Folder!).Should().Be(Head(repo));
    }

    [Test]
    public async Task Branch_names_take_the_repository_s_prefix_but_a_name_you_chose_stays()
    {
        var repo = GitScratch.NewRepository();
        var setup = new RepositorySetup(repo) { BranchPrefix = "work/" };

        (await Start(repo, setup)).Branch.Should().Be("work/add-a-cart-page");
        (await Start(repo, setup, "Fix the totals", "agent/fix-the-totals")).Branch.Should().Be("work/fix-the-totals", "a name the Deck suggested");
        (await Start(repo, setup, "Fix the tax", "feature/tax")).Branch.Should().Be("feature/tax");
        (await Start(repo, null, "Fix the rounding")).Branch.Should().Be("agent/fix-the-rounding", "today's naming when nothing is set");
    }

    [Test]
    public async Task Listed_local_files_git_ignores_are_copied_from_the_main_checkout()
    {
        var repo = GitScratch.NewRepository();
        await File.WriteAllTextAsync(Path.Combine(repo, ".gitignore"), ".env\nlocal/\n");
        GitScratch.Commit(repo, "ignore local files");
        await File.WriteAllTextAsync(Path.Combine(repo, ".env"), "KEY=dev\n");
        Directory.CreateDirectory(Path.Combine(repo, "local", "certs"));
        await File.WriteAllTextAsync(Path.Combine(repo, "local", "certs", "dev.pem"), "pem\n");
        var setup = new RepositorySetup(repo) { CopyFiles = [".env", "local", "missing.json", "../outside.txt", "readme.md"] };

        var result = await Start(repo, setup);

        result.Succeeded.Should().BeTrue(result.Message);
        (await File.ReadAllTextAsync(Path.Combine(result.Folder!, ".env"))).Should().Be("KEY=dev\n");
        File.Exists(Path.Combine(result.Folder!, "local", "certs", "dev.pem")).Should().BeTrue();
        result.Warnings.Should().Contain("missing.json isn't in the main checkout, so it wasn't copied.");
        result.Warnings.Should().Contain("../outside.txt isn't a path inside the repository, so it wasn't copied.");
        result.Warnings.Should().NotContain(w => w.Contains("readme.md"), "a file git has is already there and left as it is");
        GitScratch.Git(result.Folder!, "status", "--porcelain").Trim().Should().BeEmpty("copied files are ones git ignores");
    }

    [Test]
    public async Task Setup_steps_run_in_order_in_the_worktree_with_its_own_ports()
    {
        var repo = GitScratch.NewRepository();
        string[] steps = OperatingSystem.IsWindows()
            ? ["echo one> steps.txt", "echo %WORKTREE_PORT% %WORKTREE_PORTS%> ports.txt"]
            : ["echo one > steps.txt", "echo $WORKTREE_PORT $WORKTREE_PORTS > ports.txt"];
        var setup = new RepositorySetup(repo) { SetupSteps = [.. steps], FirstPort = 5100, PortsPerWorktree = 3 };
        var launcher = new PromptLauncher();

        var result = await Start(repo, setup, launcher: launcher);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Warnings.Should().BeEmpty();
        (await File.ReadAllTextAsync(Path.Combine(result.Folder!, "steps.txt"))).Trim().Should().Be("one");
        (await File.ReadAllTextAsync(Path.Combine(result.Folder!, "ports.txt"))).Trim().Should().Be("5103 5103,5104,5105");
        result.Ports.Should().Be(new WorktreePorts(5103, 3));
        launcher.Prompt.Should().StartWith("Add a cart page").And.Contain("development ports are 5103\u20135105");
    }

    [Test]
    public async Task A_failed_step_keeps_the_worktree_starts_the_agent_and_says_what_failed()
    {
        var repo = GitScratch.NewRepository();
        var setup = new RepositorySetup(repo)
        {
            SetupSteps = ["git --version", "git no-such-command", OperatingSystem.IsWindows() ? "echo never> never.txt" : "echo never > never.txt"],
        };
        var launcher = new PromptLauncher();

        var result = await Start(repo, setup, launcher: launcher);

        result.Succeeded.Should().BeTrue("the worktree is there, and the agent can pick it up from there");
        Directory.Exists(result.Folder).Should().BeTrue();
        result.Warnings[0].Should().StartWith("Setup step 2 of 3 (git no-such-command) exited with 1");
        result.Warnings.Should().Contain(w => w.StartsWith("The setup log is ", StringComparison.Ordinal) && w.EndsWith("setup.log.", StringComparison.Ordinal));
        File.Exists(Path.Combine(result.Folder!, "never.txt")).Should().BeFalse("the steps after a failed one don't run");
        launcher.Prompt.Should().Contain("Setup step 2 of 3 (git no-such-command) exited with 1");
        GitScratch.Git(result.Folder!, "status", "--porcelain").Trim().Should().BeEmpty("the log is kept outside what git tracks");
    }

    [Test]
    public async Task Each_worktree_gets_ports_of_its_own_and_a_freed_block_is_used_again()
    {
        var repo = GitScratch.NewRepository();
        var setup = new RepositorySetup(repo) { FirstPort = 5100 };

        var first = await Start(repo, setup, "First task");
        var second = await Start(repo, setup, "Second task");
        first.Ports.Should().Be(new WorktreePorts(5110, 10), "the main checkout keeps 5100\u20135109");
        second.Ports.Should().Be(new WorktreePorts(5120, 10));

        GitScratch.Git(repo, "worktree", "remove", "--force", first.Folder!);
        (await Start(repo, setup, "Third task")).Ports.Should().Be(new WorktreePorts(5110, 10));
        (await Start(repo, new RepositorySetup(repo), "No ports")).Ports.Should().BeNull();
    }

    [Test]
    public async Task A_setup_problem_shows_on_the_card_in_the_log_and_as_a_notification()
    {
        var starter = new WarningStarter();
        var engine = new HostEngine(new ListSource(), starter, new FakeAgents(), time: new FixedTime(Now));
        starter.Engine = engine;
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [StartRule] }), CancellationToken.None);
        var planner = new NotificationPlanner(new SecretMasker(), new FixedTime(Now));
        planner.OnBoard(engine.Cards);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.SawProgress.Should().ContainSingle(c => c.Detail == "Setting up the worktree: step 1 of 1, npm ci" && c.Id.StartsWith(Autopilot.PreparingPrefix, StringComparison.Ordinal),
            "while it is set up, the work shows on the board with the step it is on");
        engine.Cards.Should().NotContain(c => c.Id.StartsWith(Autopilot.PreparingPrefix, StringComparison.Ordinal));
        engine.Publish([Card("s1") with { Folder = starter.Folder }]);
        var card = engine.Cards.Single();
        card.HasSetupProblem.Should().BeTrue();
        card.Setup.Should().Be("Setup didn't fully work: Setup step 1 of 1 (npm ci) exited with 1: npm ERR! missing script");
        autopilot.Memory.Journal.Should().Contain(e => e.Kind == AutopilotEvent.Stuck && e.Line.Contains("didn't fully work"));
        var shown = planner.OnBoard(engine.Cards);
        shown.Should().ContainSingle(n => n.Kind == NotificationKind.Failed && n.Title.EndsWith("setup didn't fully work", StringComparison.Ordinal));
        planner.OnBoard(engine.Cards).Should().BeEmpty("it says so once");
        CardData.From(card).ToCard().Setup.Should().Be(card.Setup, "companions see it too");
    }

    /// <summary>Records the prompt the agent got.</summary>
    private sealed class PromptLauncher : IAgentLauncher
    {
        public string Prompt { get; private set; } = "";

        public string? Launch(string folder, string prompt)
        {
            Prompt = prompt;
            return null;
        }
    }

    /// <summary>Makes believe a worktree was made whose setup step failed, reporting progress on the way.</summary>
    private sealed class WarningStarter : ISessionStarter
    {
        public HostEngine? Engine { get; set; }

        public string Folder => "/code/shop/.claude/worktrees/shop-41-show-delivery-dates";

        public List<SessionCard> SawProgress { get; } = [];

        public bool IsSupported => true;

        public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct)
        {
            request.OnProgress?.Invoke("Setting up the worktree: step 1 of 1, npm ci");
            SawProgress.AddRange(Engine?.Cards.Where(c => c.Id.StartsWith(Autopilot.PreparingPrefix, StringComparison.Ordinal)) ?? []);
            return ValueTask.FromResult(new NewSessionResult(true, "Started", Folder, request.Branch)
            {
                Warnings = ImmutableList.Create("Setup step 1 of 1 (npm ci) exited with 1: npm ERR! missing script"),
            });
        }
    }
}
