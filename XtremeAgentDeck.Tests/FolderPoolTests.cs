using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Folder-name patterns in the limits that put sessions started outside the Deck in the Auto or Long pool.</summary>
public class FolderPoolTests
{
    private static readonly LimitSettings Patterns = new() { MaxStart = 2, MaxLong = 2, MaxAuto = 2, AutoFolders = "auto-*", LongFolders = "long-*" };

    private static SessionCard In(string id, string folder) =>
        new SessionCard(id, $"Task {id}", "shop", $"feat/{id}", "Claude Code", SessionStatus.Working, "", Now.AddMinutes(-1))
        {
            Folder = folder,
            Origin = "cli",
        };

    private static SlotPool Pool(SessionCard card, LimitSettings limits) => FolderPools.Mark([card], limits).Single().Pool;

    [Test]
    public void Patterns_match_folder_names_case_ignored_with_stars()
    {
        FolderPools.Matches("auto-*", "auto-1").Should().BeTrue();
        FolderPools.Matches("auto-*", "AUTO-nightly").Should().BeTrue("case doesn't matter");
        FolderPools.Matches("auto-*", "auto-").Should().BeTrue("a star may stand for nothing");
        FolderPools.Matches("auto-*", "my-auto-1").Should().BeFalse("the pattern covers the whole name");
        FolderPools.Matches("*-bot-*", "shop-bot-3").Should().BeTrue();
        FolderPools.Matches("*bot", "robot").Should().BeTrue();
        FolderPools.Matches("a*b*c", "aXXbYYbc").Should().BeTrue("a later star backs up past an early miss");
        FolderPools.Matches("watcher", "Watcher").Should().BeTrue("no star: the name itself");
        FolderPools.Matches("watcher", "watchers").Should().BeFalse();
        FolderPools.Matches("*", "anything").Should().BeTrue();
        FolderPools.Matches("", "x").Should().BeFalse();
    }

    [Test]
    public void A_folder_goes_by_its_own_name_and_its_worktrees()
    {
        FolderPools.NamesOf(@"C:\code\shop\.claude\worktrees\auto-1").Should().Equal("auto-1");
        FolderPools.NamesOf("/code/shop/.claude/worktrees/auto-1/src/web").Should().Equal("web", "auto-1");
        FolderPools.NamesOf("/code/auto-2/").Should().Equal("auto-2");
        FolderPools.NamesOf("").Should().BeEmpty();
    }

    [Test]
    public void Patterns_are_tidied_when_saved()
    {
        FolderPools.Parse(" auto-*, bot-* ;\nAUTO-* ,, ").Should().Equal("auto-*", "bot-*");
        new LimitSettings { AutoFolders = " auto-* ,bot-*", LongFolders = "long-*;" }.Checked()
            .Should().Match<LimitSettings>(l => l.AutoFolders == "auto-*, bot-*" && l.LongFolders == "long-*");
        new LimitSettings().Should().Match<LimitSettings>(l => l.AutoFolders == "" && l.LongFolders == "", "empty by default");
    }

    [Test]
    public void With_no_patterns_a_session_started_outside_the_Deck_counts_as_Start()
    {
        var outside = In("o", "/code/auto-1");

        Pool(outside, new LimitSettings()).Should().Be(SlotPool.Start, "nothing changes until someone sets a pattern");
        FolderPools.Mark([outside], null).Single().FolderPool.Should().BeNull();
        AgentSlots.AssignPools(FolderPools.Mark([outside], new LimitSettings()), new LimitSettings()).Start.Used.Should().Be(1);
    }

    [Test]
    public void A_matching_folder_counts_as_Auto_or_Long_on_its_card_and_its_pill()
    {
        IReadOnlyList<SessionCard> cards = [In("a", "/code/shop/.claude/worktrees/auto-1"), In("l", "/code/long-watch"), In("s", "/code/shop")];

        var marked = FolderPools.Mark(cards, Patterns);
        var pools = AgentSlots.AssignPools(marked, Patterns);
        var shown = pools.Mark(marked);

        pools.Auto.Slots.Keys.Should().Equal("a");
        pools.Long.Slots.Keys.Should().Equal("l");
        pools.Start.Slots.Keys.Should().Equal(["s"], "only the unmatched session counts against Start");
        shown.Single(c => c.Id == "a").SlotText.Should().Be("Auto 1 of 2");
        shown.Single(c => c.Id == "l").SlotText.Should().Be("Long 1 of 2");
        shown.Single(c => c.Id == "s").SlotText.Should().Be("Start 1 of 2");
    }

    [Test]
    public void The_rules_go_Shelf_then_trigger_then_folder_then_Start()
    {
        Pool(In("shelved", "/code/auto-1") with { IsShelved = true }, Patterns)
            .Should().Be(SlotPool.Long, "a shelved session in an auto-* folder stays Long: the Shelf comes first");
        Pool(In("triggered", "/code/long-1") with { Trigger = "Started on its own from SHOP-1" }, Patterns)
            .Should().Be(SlotPool.Auto, "the Autopilot's own trigger comes before the folder patterns");
        Pool(In("both", "/code/x") with { Folder = "/code/worktrees/auto-1/long-1" }, Patterns)
            .Should().Be(SlotPool.Auto, "Auto's patterns are tried before Long's");
        Pool(In("plain", "/code/shop"), Patterns).Should().Be(SlotPool.Start, "no pattern matches");
    }

    [Test]
    public void A_card_keeps_its_mark_when_nothing_changed_and_loses_it_when_the_pattern_goes()
    {
        var marked = FolderPools.Mark([In("a", "/code/auto-1")], Patterns).Single();

        FolderPools.Mark([marked], Patterns).Single().Should().BeSameAs(marked);
        FolderPools.Mark([marked], Patterns with { AutoFolders = "" }).Single().Pool.Should().Be(SlotPool.Start);
    }

    [Test]
    public async Task The_host_counts_a_matching_folder_against_its_pool_and_the_warning_agrees()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 1, MaxAuto = 2 }), CancellationToken.None);
        engine.Publish([Card("mine") with { Folder = "/code/shop" }, Card("bot") with { Folder = "/code/auto-1" }]);

        autopilot.RunningCount(SlotPool.Start).Should().Be(2);
        autopilot.State().Housekeeping.Warnings.Should().ContainSingle().Which.Should().StartWith("2 sessions you started are running, more than the 1 Start slots");

        var saved = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(autopilot.Limits with { AutoFolders = "auto-*" }), CancellationToken.None);

        saved.Message.Should().EndWith("Folders named auto-* count as Auto.");
        autopilot.RunningCount(SlotPool.Start).Should().Be(1);
        autopilot.RunningCount(SlotPool.Auto).Should().Be(1);
        autopilot.State().Housekeeping.Warnings.Should().BeEmpty("the auto-1 session no longer counts against Start");
        autopilot.State().SlotsText.Should().StartWith("Auto 1 of 2 · Start 1 of 1");
    }

    [Test]
    public async Task The_patterns_are_saved_with_the_limits()
    {
        var store = new InMemorySettingsStore();
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        _ = new Autopilot(engine, store);

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { AutoFolders = "auto-*, bot-*", LongFolders = "long-*" }), CancellationToken.None);

        (await store.LoadAsync(LimitSettings.Section, new LimitSettings(), CancellationToken.None))
            .Should().Match<LimitSettings>(l => l.AutoFolders == "auto-*, bot-*" && l.LongFolders == "long-*");
    }
}
