using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Housekeeping for worktrees, disk space and running agents (XAD-109). Real git, in scratch repositories only.</summary>
public class HousekeepingTests
{
    private static (string Repo, string Merged, string Ahead, string Dirty) ScratchWithWorktrees()
    {
        var repo = GitScratch.NewRepository();
        var merged = Worktrees.Create(repo, "agent/merged-work").Folder!;
        var ahead = Worktrees.Create(repo, "agent/unmerged-work").Folder!;
        File.WriteAllText(Path.Combine(ahead, "cart.cs"), "class Cart {}\n");
        GitScratch.Commit(ahead, "cart");
        var dirty = Worktrees.Create(repo, "agent/dirty-work").Folder!;
        File.WriteAllText(Path.Combine(dirty, "notes.md"), "not committed\n");
        return (repo, merged, ahead, dirty);
    }

    [Test]
    public void Worktrees_made_for_sessions_are_listed_with_branch_size_age_and_whether_they_are_merged()
    {
        var (repo, merged, ahead, dirty) = ScratchWithWorktrees();

        var trees = new GitWorktreeKeeper().Scan([repo]);

        trees.Should().HaveCount(3, "the main checkout isn't a session's worktree");
        var m = trees.Single(t => t.Branch == "agent/merged-work");
        m.IsMerged.Should().BeTrue();
        m.CanClean.Should().BeTrue();
        m.SizeBytes.Should().BeGreaterThan(0);
        var a = trees.Single(t => t.Branch == "agent/unmerged-work");
        a.IsMerged.Should().BeFalse();
        a.CanClean.Should().BeFalse();
        a.UnfinishedText.Should().Be("its branch has commits that aren't merged or pushed");
        var d = trees.Single(t => t.Branch == "agent/dirty-work");
        d.HasChanges.Should().BeTrue();
        d.CanClean.Should().BeFalse("never one with uncommitted changes");
        d.StateText.Should().Be("Has uncommitted changes: kept");
        Path.GetFullPath(d.Path).Should().Be(Path.GetFullPath(dirty));
        merged.Should().NotBeNull();
        ahead.Should().NotBeNull();
    }

    [Test]
    public void Removing_a_merged_worktree_keeps_its_branch_and_one_with_changes_is_refused()
    {
        var (repo, merged, _, dirty) = ScratchWithWorktrees();
        var keeper = new GitWorktreeKeeper();
        var trees = keeper.Scan([repo]);

        keeper.Remove(trees.Single(t => t.Branch == "agent/merged-work")).Should().BeNull();
        keeper.Remove(trees.Single(t => t.Branch == "agent/dirty-work")).Should().Be("It has uncommitted changes, so it stays.");

        Directory.Exists(merged).Should().BeFalse();
        Directory.Exists(dirty).Should().BeTrue();
        GitScratch.Git(repo, "branch", "--list", "agent/merged-work").Should().Contain("agent/merged-work");
    }

    [Test]
    public void Only_folders_under_claude_worktrees_count_as_session_worktrees()
    {
        GitWorktreeKeeper.IsSessionWorktree("/code/shop/.claude/worktrees/cart").Should().BeTrue();
        GitWorktreeKeeper.IsSessionWorktree("/code/shop").Should().BeFalse();
        GitWorktreeKeeper.IsSessionWorktree("/code/shop/worktrees/cart").Should().BeFalse();
    }

    [Test]
    public async Task The_autopilot_lists_them_with_their_sessions_and_cleans_up_only_what_may_go()
    {
        var (repo, merged, ahead, _) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            WorktreeKeeper = new GitWorktreeKeeper(),
            ArchivedSessions = _ => ValueTask.FromResult<IReadOnlySet<string>>(new HashSet<string> { "s2" }),
        };
        engine.Publish([
            Card("s1", SessionStatus.ReadyToArchive) with { Title = "Merged work", Folder = merged },
            Card("s2", SessionStatus.ReadyToReview) with { Title = "Unmerged work", Folder = ahead },
        ]);

        var scan = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ScanWorktreesCommand(), CancellationToken.None);

        scan.Message.Should().StartWith("3 worktrees");
        var report = autopilot.Housekeeping;
        report.Worktrees.Single(w => w.Branch == "agent/merged-work").Session.Should().Be("Merged work");
        report.Worktrees.Single(w => w.Branch == "agent/unmerged-work").IsArchived.Should().BeTrue();
        report.CanCleanCount.Should().Be(2, "merged, or its session archived");

        var clean = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new CleanWorktreesCommand([.. report.Worktrees.Select(w => w.Path)]), CancellationToken.None);

        clean.Message.Should().StartWith("Removed 2 worktrees. Kept: dirty-work (has uncommitted changes: kept)");
        autopilot.Housekeeping.Worktrees.Should().ContainSingle().Which.Branch.Should().Be("agent/dirty-work");
        autopilot.Memory.Journal.Should().Contain(e => e.Text.StartsWith("Cleaned up: the worktree merged-work", StringComparison.Ordinal));
    }

    [Test]
    public async Task When_the_sessions_are_read_after_the_first_look_it_looks_again_at_once()
    {
        var (_, merged, _, _) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = new GitWorktreeKeeper() };
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _ = autopilot.RunAsync(NoFeed(), stop.Token);
        while (autopilot.Housekeeping.At == DateTimeOffset.MinValue)
        {
            await Task.Delay(20, stop.Token);
        }

        autopilot.Housekeeping.Worktrees.Should().BeEmpty("no session has said where to look yet");
        engine.Publish([Card("s1", SessionStatus.ReadyToArchive) with { Folder = merged }]);

        while (autopilot.Housekeeping.Worktrees.Count < 3)
        {
            await Task.Delay(20, stop.Token);
        }

        autopilot.Housekeeping.FreeBytes.Should().BeGreaterThan(0);
        await stop.CancelAsync();

        static async IAsyncEnumerable<FeedSnapshot> NoFeed()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    [Test]
    public async Task Tidy_up_removes_a_finished_cards_worktree_and_does_nothing_with_unfinished_work()
    {
        var (_, merged, ahead, dirty) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        _ = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = new GitWorktreeKeeper() };
        engine.Publish([
            Card("done", SessionStatus.ReadyToArchive) with { Folder = merged },
            Card("ahead", SessionStatus.ReadyToReview) with { Folder = ahead },
            Card("dirty", SessionStatus.ReadyToReview) with { Folder = dirty },
        ]);

        var done = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new TidyUpCommand("done"), CancellationToken.None);
        var unmerged = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new TidyUpCommand("ahead"), CancellationToken.None);
        var changed = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new TidyUpCommand("dirty"), CancellationToken.None);

        done.Succeeded.Should().BeTrue();
        done.Message.Should().StartWith("Removed its worktree");
        Directory.Exists(merged).Should().BeFalse();
        unmerged.Should().Be(CommandResult.Failed("Kept its worktree and didn't archive it: its branch has commits that aren't merged or pushed."));
        changed.Should().Be(CommandResult.Failed("Kept its worktree and didn't archive it: it has uncommitted changes."));
        Directory.Exists(ahead).Should().BeTrue();
        Directory.Exists(dirty).Should().BeTrue();
    }

    [TestCase(SessionStatus.ReadyToArchive)]
    [TestCase(SessionStatus.ReadyToReview)]
    [TestCase(SessionStatus.NeedsYou)]
    [TestCase(SessionStatus.Paused)]
    [TestCase(SessionStatus.Working)]
    public async Task Tidy_up_refuses_a_session_whose_process_still_runs_whatever_its_column(SessionStatus status)
    {
        var (_, merged, _, _) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        _ = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = new GitWorktreeKeeper() };
        engine.Publish([Card("live", status) with { Folder = merged, ProcessId = 101 }]);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new TidyUpCommand("live"), CancellationToken.None);

        result.Should().Be(CommandResult.Failed("That session is still running. Tidy it up once it has finished."));
        Directory.Exists(merged).Should().BeTrue();
    }

    [Test]
    public async Task Tidy_up_refuses_a_worktree_another_session_runs_in()
    {
        var (_, merged, _, _) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        _ = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = new GitWorktreeKeeper() };
        engine.Publish([
            Card("ended", SessionStatus.ReadyToArchive) with { Folder = merged },
            Card("live", SessionStatus.ReadyToArchive) with { Folder = Path.Combine(merged, "src"), ProcessId = 101 },
        ]);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new TidyUpCommand("ended"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("another session is still running in it");
        Directory.Exists(merged).Should().BeTrue();
    }

    [Test]
    public async Task Clean_up_keeps_a_merged_worktree_while_a_session_runs_in_it()
    {
        var (_, merged, _, _) = ScratchWithWorktrees();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now.AddYears(5)));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = new GitWorktreeKeeper() };
        var card = Card("s1", SessionStatus.ReadyToArchive) with { Folder = merged };

        // Asked for by hand, with a list made before the session started again.
        engine.Publish([card]);
        await autopilot.ScanAsync(CancellationToken.None);
        autopilot.Housekeeping.Worktrees.Single(w => w.Branch == "agent/merged-work").CanClean.Should().BeTrue();
        engine.Publish([card with { ProcessId = 101 }]);
        var clean = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new CleanWorktreesCommand([merged]), CancellationToken.None);
        clean.Message.Should().Be("Nothing was removed. Kept: merged-work (its session is still running: kept).");

        // On its own, long after the days set.
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveHousekeepingCommand(new HousekeepingSettings { AutoCleanMergedAfterDays = 1 }), CancellationToken.None);
        await autopilot.ScanAsync(CancellationToken.None);
        Directory.Exists(merged).Should().BeTrue();

        engine.Publish([card]);
        await autopilot.ScanAsync(CancellationToken.None);
        Directory.Exists(merged).Should().BeFalse("its process has ended");
    }

    [Test]
    public void Details_offer_tidy_up_only_once_the_process_has_ended()
    {
        var card = Card("s1", SessionStatus.ReadyToArchive) with { Folder = "/code/shop/.claude/worktrees/cart" };

        SessionDetails.FromCard(card).CanTidyUp.Should().BeTrue();
        SessionDetails.FromCard(card with { ProcessId = 101 }).CanTidyUp.Should().BeFalse();
        SessionDetails.FromCard(card with { ProcessId = 101 }).CanArchive.Should().BeTrue("archiving only takes the card off the board");
    }

    [Test]
    public async Task Merged_worktrees_are_cleaned_up_on_their_own_after_the_days_you_set_and_never_otherwise()
    {
        var keeper = new SampleWorktreeKeeper(new FixedTime(Now));
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { WorktreeKeeper = keeper };

        await autopilot.ScanAsync(CancellationToken.None);
        autopilot.Housekeeping.Worktrees.Should().HaveCount(5, "nothing goes on its own by default");

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveHousekeepingCommand(new HousekeepingSettings { AutoCleanMergedAfterDays = 5 }), CancellationToken.None);
        await autopilot.ScanAsync(CancellationToken.None);

        autopilot.Housekeeping.Worktrees.Select(w => w.Name).Should().NotContain("deck-33-card-reuse", "merged six days ago")
            .And.Contain("deck-35-scopes", "merged four days ago");
        autopilot.Memory.Journal.Should().Contain(e => e.Text.StartsWith("Cleaned up on its own", StringComparison.Ordinal));
    }

    [Test]
    public void Low_disk_space_and_too_many_agents_in_a_pool_raise_a_warning_that_names_the_pool()
    {
        var warnings = Housekeeping.Warnings(3L * 1024 * 1024 * 1024, new HousekeepingSettings { MinFreeGb = 10 },
            [new(SlotPool.Start, 2, 3), new(SlotPool.Long, 1, 5), new(SlotPool.Auto, 5, 3)]);

        warnings.Should().Equal(
            "Low disk space: 3.0 GB free, under the 10 GB you set. Clean up worktrees, or free some room.",
            "5 Autopilot sessions are running, more than the 3 Auto slots you allow. New Autopilot work waits for a free slot until fewer run.");
        Housekeeping.Warnings(-1, new HousekeepingSettings(), [new(SlotPool.Start, 4, 3)]).Should().Equal(
            "4 sessions you started are running, more than the 3 Start slots you allow. New work you start waits for a free slot until fewer run.");
        Housekeeping.Warnings(-1, new HousekeepingSettings(), [new(SlotPool.Long, 6, 5)]).Should().Equal(
            "6 long-lasting sessions are at work, more than the 5 Long slots you allow.");
        Housekeeping.Warnings(50L * 1024 * 1024 * 1024, new HousekeepingSettings(), [new(SlotPool.Start, 3, 3), new(SlotPool.Auto, 2, 3)]).Should().BeEmpty();
    }

    [Test]
    public void The_report_travels_to_companions()
    {
        var state = new AutopilotState { Housekeeping = new HousekeepingReport([new("/x/.claude/worktrees/a", "/x", "agent/a", 1024, Now, true, false)], 99, Now) };

        var back = (AutopilotUpdate)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(new AutopilotUpdate(state)));

        back.State.Housekeeping.Worktrees.Single().CanClean.Should().BeTrue();
    }
}
