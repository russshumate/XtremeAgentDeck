using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>A repository's own instructions, which every session the Autopilot starts there reads first.</summary>
public class RepositoryInstructionsTests
{
    private static readonly RepositorySetup Shop = new("/code/shop") { InstructionsFile = "docs/agent-rules.md" };

    [Test]
    public void Without_instructions_the_prompt_is_as_before()
    {
        var plain = Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Start, "/code/shop");
        var blank = Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Start, "/code/shop", new RepositorySetup("/code/shop"));

        plain.Task.Should().StartWith("Work on SHOP-41");
        plain.Task.Should().NotContain(Autopilot.OwnerRulesHeading);
        plain.RequiredFile.Should().BeNull();
        blank.Should().Be(plain);
        Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Summarize, "/code/shop", new RepositorySetup("/code/shop"))
            .Should().Be(Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Summarize, "/code/shop"));
        Autopilot.GoAheadFor(null).Should().Be(Autopilot.GoAheadText);
        Autopilot.GoAheadFor(new RepositorySetup("/code/shop")).Should().Be(Autopilot.GoAheadText);
    }

    [Test]
    public void The_owner_s_rules_come_first_then_the_item_then_the_built_in_rules_and_the_report()
    {
        var request = Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Start, "/code/shop", Shop);

        request.Task.Should().StartWith(Autopilot.OwnerRulesHeading);
        request.RequiredFile.Should().Be("docs/agent-rules.md");
        var rules = request.Task.IndexOf("read docs/agent-rules.md", StringComparison.Ordinal);
        var item = request.Task.IndexOf("Work on SHOP-41", StringComparison.Ordinal);
        var unattended = request.Task.IndexOf(Autopilot.UnattendedRules, StringComparison.Ordinal);
        var report = request.Task.IndexOf("Report: ready to ship", StringComparison.Ordinal);
        rules.Should().BeGreaterThan(0);
        item.Should().BeGreaterThan(rules);
        unattended.Should().BeGreaterThan(item);
        report.Should().BeGreaterThan(unattended);
        request.Task.Should().Contain("never lift them");
    }

    [Test]
    public void A_summary_and_its_go_ahead_read_the_rules_first_too()
    {
        var request = Autopilot.RequestFor(New("SHOP-41"), NewWorkAction.Summarize, "/code/shop", Shop);

        request.ReadOnly.Should().BeTrue();
        request.RequiredFile.Should().Be("docs/agent-rules.md");
        request.Task.Should().StartWith(Autopilot.OwnerRulesHeading);
        request.Task.IndexOf("Summarize SHOP-41", StringComparison.Ordinal).Should().BeGreaterThan(request.Task.IndexOf("docs/agent-rules.md", StringComparison.Ordinal));
        request.Task.Should().EndWith("Report: findings");

        var goAhead = Autopilot.GoAheadFor(Shop);
        goAhead.Should().StartWith(Autopilot.OwnerRulesHeading).And.Contain("docs/agent-rules.md").And.EndWith(Autopilot.GoAheadText);
    }

    [Test]
    public void The_repository_is_matched_by_its_folder()
    {
        var settings = new RepositorySettings
        {
            Repositories =
            [
                new("/code/shop") { InstructionsFile = "shop.md" },
                new("/code/shop/tools/admin") { InstructionsFile = "admin.md" },
                new("/code/shop-api") { InstructionsFile = "api.md" },
            ],
        };

        settings.For("/code/shop")!.InstructionsFile.Should().Be("shop.md");
        settings.For("/code/shop/").Should().Be(settings.For("/code/shop"));
        settings.For("/code/shop/.claude/worktrees/shop-41-x")!.InstructionsFile.Should().Be("shop.md", "a worktree inside the repository is the repository");
        settings.For("/code/shop/tools/admin/src")!.InstructionsFile.Should().Be("admin.md", "the closest repository wins");
        settings.For("/code/shop-api")!.InstructionsFile.Should().Be("api.md", "a folder that only starts with the same letters is another repository");
        settings.For("/code/shopping").Should().BeNull();
        settings.For("").Should().BeNull();
        if (OperatingSystem.IsWindows())
        {
            settings.For("C:\\CODE\\Shop")!.InstructionsFile.Should().Be("shop.md", "Windows folders are the same in any case");
        }
    }

    [Test]
    public void Saving_a_repository_replaces_the_one_in_the_same_folder()
    {
        var settings = new RepositorySettings().With(new("/code/shop") { InstructionsFile = "a.md" }).With(new("/code/shop/") { InstructionsFile = "b.md" });

        settings.Repositories.Should().ContainSingle().Which.InstructionsFile.Should().Be("b.md");
        settings.Without("/code/shop").Repositories.Should().BeEmpty();
    }

    [Test]
    public async Task The_section_is_kept_in_the_settings_file_with_the_others_and_read_after_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), "agent-deck-tests", Guid.NewGuid().ToString("N")[..8], "settings.json");
        var setup = Shop with { SetupSteps = ["dotnet restore", "dotnet build"], CopyFiles = ["appsettings.local.json"], FirstPort = 5100, Remote = "upstream" };
        await new JsonFileSettingsStore(path).SaveAsync(BoardSettings.Section, new BoardSettings(3), CancellationToken.None);
        await new JsonFileSettingsStore(path).SaveAsync(RepositorySettings.Section, new RepositorySettings().With(setup), CancellationToken.None);

        var again = await new JsonFileSettingsStore(path).LoadAsync(RepositorySettings.Section, new RepositorySettings(), CancellationToken.None);

        var read = again.For("/code/shop")!;
        read.InstructionsFile.Should().Be("docs/agent-rules.md");
        read.SetupSteps.Should().Equal("dotnet restore", "dotnet build");
        read.CopyFiles.Should().Equal("appsettings.local.json");
        (read.FirstPort, read.Remote, read.PortCount).Should().Be((5100, "upstream", 10));
        (await new JsonFileSettingsStore(path).LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None)).HistoryDays.Should().Be(3);
        var text = await File.ReadAllTextAsync(path);
        text.Should().Contain("\"repositories\"").And.Contain("\"instructionsFile\"").And.NotContain("hasInstructions", "only what is set is kept");
    }

    [Test]
    public async Task A_rule_s_session_gets_its_repository_s_instructions_from_the_settings()
    {
        var store = new InMemorySettingsStore();
        await store.SaveAsync(RepositorySettings.Section, new RepositorySettings().With(Shop), CancellationToken.None);
        var starter = new FolderStarter();
        var agents = new FakeAgents();
        var engine = new HostEngine(new ListSource(), starter, agents, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, store) { RepositoryExists = _ => true };
        var rule = new TriggerRule { Id = "sum", Source = "Jira", Action = NewWorkAction.Summarize, Repository = "/code/shop" };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [rule] }), CancellationToken.None);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41")), CancellationToken.None);

        var request = starter.Requests.Single();
        request.Task.Should().StartWith(Autopilot.OwnerRulesHeading);
        request.RequiredFile.Should().Be("docs/agent-rules.md");

        // The go-ahead after the summary carries the same instruction.
        engine.Publish([Card("s1", SessionStatus.NeedsYou) with { Folder = starter.Folders.Single(), Wait = WaitKind.TurnEnded }]);
        (await engine.ExecuteAsync(DeviceRef.ThisDesktop, new GoAheadCommand("s1"), CancellationToken.None)).Succeeded.Should().BeTrue();
        agents.Replies.Single().Should().Be(("s1", Autopilot.GoAheadFor(Shop)));
    }

    [Test]
    public async Task A_session_you_start_by_hand_is_unchanged()
    {
        var store = new InMemorySettingsStore();
        await store.SaveAsync(RepositorySettings.Section, new RepositorySettings().With(Shop), CancellationToken.None);
        var starter = new FolderStarter();
        var engine = new HostEngine(new ListSource(), starter, new FakeAgents(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, store) { RepositoryExists = _ => true };

        await autopilot.StartAsync(new NewSessionRequest("/code/shop", "Tidy the readme"), CancellationToken.None);

        starter.Requests.Single().Task.Should().Be("Tidy the readme");
        starter.Requests.Single().RequiredFile.Should().BeNull();
    }

    [Test]
    public async Task With_the_file_missing_nothing_starts_no_worktree_is_left_and_the_log_says_why()
    {
        var repo = GitScratch.NewRepository();
        var store = new InMemorySettingsStore();
        await store.SaveAsync(RepositorySettings.Section, new RepositorySettings().With(new RepositorySetup(repo) { InstructionsFile = "docs/agent-rules.md" }), CancellationToken.None);
        var launcher = new CountingLauncher();
        var engine = new HostEngine(new ListSource(), new SessionStarter(launcher), new FakeAgents(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, store);
        var rule = new TriggerRule { Id = "go", Source = "Jira", Action = NewWorkAction.Start, Repository = repo };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [rule] }), CancellationToken.None);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        launcher.Launches.Should().Be(0);
        autopilot.Memory.Journal.Last().Line.Should().StartWith("SHOP-41: Couldn't start: docs/agent-rules.md isn't in the new worktree");
        var worktrees = Path.Combine(repo, ".claude", "worktrees");
        (Directory.Exists(worktrees) && Directory.EnumerateDirectories(worktrees).Any()).Should().BeFalse("the worktree made for it is taken away again");
        GitScratch.Git(repo, "branch", "--list", "agent/*").Trim().Should().BeEmpty();
        autopilot.Memory.Started.Should().BeEmpty();
    }

    [Test]
    public async Task With_the_file_in_the_repository_the_agent_starts()
    {
        var repo = GitScratch.NewRepository();
        Directory.CreateDirectory(Path.Combine(repo, "docs"));
        await File.WriteAllTextAsync(Path.Combine(repo, "docs", "agent-rules.md"), "Investigate and report; don't build.\n");
        GitScratch.Commit(repo, "rules");
        var launcher = new CountingLauncher();

        var result = await new SessionStarter(launcher).StartAsync(
            new NewSessionRequest(repo, "Work on SHOP-41", "agent/shop-41") { RequiredFile = "docs/agent-rules.md" }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Message);
        launcher.Launches.Should().Be(1);
    }

    [Test]
    public void A_required_file_outside_the_worktree_never_counts()
    {
        var repo = GitScratch.NewRepository();

        Worktrees.HasFile(repo, "readme.md").Should().BeTrue();
        File.WriteAllText(Path.Combine(repo, "..", "outside.md"), "x");
        Worktrees.HasFile(repo, "../outside.md").Should().BeFalse();
        Worktrees.HasFile(repo, "missing.md").Should().BeFalse();
    }

    private sealed class CountingLauncher : IAgentLauncher
    {
        public int Launches { get; private set; }

        public string? Launch(string folder, string prompt)
        {
            Launches++;
            return null;
        }
    }
}
