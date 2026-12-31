using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// Folders and worktrees named auto-N, long-N or start-N: they count in that pool with nothing set, and hold slot N of it.
/// </summary>
public class NumberedSlotTests
{
    private static readonly LimitSettings Sizes = new() { MaxStart = 6, MaxLong = 4, MaxAuto = 10 };

    /// <summary>A session started outside the Deck, at work in a folder, that last did something some minutes ago.</summary>
    private static SessionCard In(string id, string folder, int minutesAgo = 1) =>
        new SessionCard(id, $"Task {id}", "shop", $"feat/{id}", "Claude Code", SessionStatus.Working, "", Now.AddMinutes(-minutesAgo))
        {
            Folder = folder,
            Origin = "cli",
        };

    private static string Worktree(string name) => $@"C:\code\shop\.claude\worktrees\{name}";

    /// <summary>The cards marked and given their slots, as the board shows them.</summary>
    private static (SlotPools Pools, IReadOnlyList<SessionCard> Cards) Board(IEnumerable<SessionCard> cards, LimitSettings? limits = null, SlotPools? previous = null)
    {
        var settings = limits ?? Sizes;
        var marked = FolderPools.Mark(cards, settings);
        var pools = AgentSlots.AssignPools(marked, settings, previous);
        return (pools, pools.Mark(marked));
    }

    private static SessionCard Shown(IReadOnlyList<SessionCard> cards, string id) => cards.Single(c => c.Id == id);

    [Test]
    public void A_built_in_name_gives_the_pool_and_the_slot_case_ignored()
    {
        FolderPools.Numbered(Worktree("auto-3")).Should().Be((SlotPool.Auto, 3));
        FolderPools.Numbered("/code/LONG-1").Should().Be((SlotPool.Long, 1));
        FolderPools.Numbered("/code/Start-12/").Should().Be((SlotPool.Start, 12));
        FolderPools.Numbered("/code/shop/.claude/worktrees/auto-2/src/web").Should().Be((SlotPool.Auto, 2), "a folder inside the worktree goes by the worktree's name too");
        FolderPools.Numbered("/code/auto-").Should().BeNull("no number");
        FolderPools.Numbered("/code/auto-x").Should().BeNull();
        FolderPools.Numbered("/code/my-auto-3").Should().BeNull("the name must be the whole folder name");
        FolderPools.Numbered("/code/auto-3-fix").Should().BeNull();
        FolderPools.Numbered("/code/shop").Should().BeNull();
        FolderPools.Numbered("").Should().BeNull();
    }

    [Test]
    public void An_auto_3_worktree_holds_Auto_slot_3_with_no_pattern_set()
    {
        Sizes.AutoFolders.Should().BeEmpty();
        Sizes.LongFolders.Should().BeEmpty();

        var (pools, cards) = Board([In("a3", Worktree("auto-3"))]);

        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a3"] = 3 });
        pools.Auto.Dots[2].SessionId.Should().Be("a3", "its dot is the third");
        pools.Auto.Dots.Where(d => d.Number != 3).Should().OnlyContain(d => d.IsFree);
        pools.Start.Used.Should().Be(0);
        Shown(cards, "a3").SlotText.Should().Be("Auto 3 of 10");
        Shown(cards, "a3").SlotKind.Should().Be("Auto");
    }

    [Test]
    public void A_long_1_folder_holds_Long_slot_1_and_a_start_2_folder_Start_slot_2()
    {
        var (pools, cards) = Board([In("l1", "/code/long-1"), In("s2", Worktree("start-2"))]);

        pools.Long.Slots.Should().Equal(new Dictionary<string, int> { ["l1"] = 1 });
        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["s2"] = 2 });
        Shown(cards, "l1").SlotText.Should().Be("Long 1 of 4");
        Shown(cards, "s2").SlotText.Should().Be("Start 2 of 6");
    }

    [Test]
    public void A_plain_folder_counts_as_Start_in_the_lowest_free_slot()
    {
        var (pools, cards) = Board([In("p", "/code/shop"), In("w", Worktree("fix-login"))]);

        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["p"] = 1, ["w"] = 2 });
        pools.Auto.Used.Should().Be(0);
        Shown(cards, "p").SlotText.Should().Be("Start 1 of 6");
    }

    [Test]
    public void Sessions_with_no_number_fill_the_lowest_slots_the_numbered_ones_leave()
    {
        var limits = Sizes with { MaxAuto = 4 };
        var triggered = new[] { 5, 4, 3 }.Select(m => In($"t{m}", "/code/shop", m) with { Trigger = "Started on its own from SHOP-1" });

        var (pools, _) = Board([In("a2", Worktree("auto-2"), 9), .. triggered], limits);

        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["t5"] = 1, ["a2"] = 2, ["t4"] = 3, ["t3"] = 4 });
    }

    [Test]
    public void A_numbered_session_takes_its_slot_from_one_with_no_number_that_held_it()
    {
        var plain = In("t", "/code/shop", 5) with { Trigger = "Started on its own from SHOP-1" };
        var (before, _) = Board([In("o", "/code/shop", 6) with { Trigger = "Started on its own from SHOP-2" }, plain]);
        before.Auto.Slots["t"].Should().Be(2);

        var (after, _) = Board([In("o", "/code/shop", 6) with { Trigger = "Started on its own from SHOP-2" }, plain, In("a2", Worktree("auto-2"))], previous: before);

        after.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["o"] = 1, ["a2"] = 2, ["t"] = 3 });
    }

    [Test]
    public void Of_two_sessions_with_the_same_number_the_older_holds_it_and_the_other_takes_the_next_free_slot()
    {
        var (pools, cards) = Board([In("new", "/code/elsewhere/auto-2", 1), In("old", Worktree("auto-2"), 8), In("a1", Worktree("auto-1"), 3)]);

        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a1"] = 1, ["old"] = 2, ["new"] = 3 });
        Shown(cards, "new").SlotText.Should().Be("Auto 3 of 10");
    }

    [Test]
    public void The_session_already_in_a_numbered_slot_keeps_it_when_another_claims_the_same_number()
    {
        var (before, _) = Board([In("first", Worktree("auto-2"), 1)]);

        var (after, _) = Board([In("first", Worktree("auto-2"), 1), In("second", "/code/elsewhere/auto-2", 30)], previous: before);

        after.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["first"] = 2, ["second"] = 1 }, "the one already in slot 2 keeps it, though the other is older");
    }

    [Test]
    public void A_number_beyond_the_size_takes_the_next_free_slot_or_runs_over()
    {
        var limits = Sizes with { MaxAuto = 3 };

        var (pools, cards) = Board([In("a7", Worktree("auto-7"), 5), In("a1", Worktree("auto-1"), 4)], limits);

        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a1"] = 1, ["a7"] = 2 });
        Shown(cards, "a7").SlotText.Should().Be("Auto 2 of 3");

        var (full, fullCards) = Board([In("a1", Worktree("auto-1"), 9), In("a2", Worktree("auto-2"), 8), In("a3", Worktree("auto-3"), 7), In("a9", Worktree("auto-9"), 6), In("b3", "/code/b/auto-3", 5)], limits);

        full.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a1"] = 1, ["a2"] = 2, ["a3"] = 3 });
        full.Auto.Over.Select(c => c.Id).Should().Equal("a9", "b3");
        full.Auto.Text.Should().Be("3 of 3 + 2 over");
        Shown(fullCards, "b3").SlotText.Should().Be("Over the limit");
    }

    [Test]
    public void A_shelved_auto_2_counts_as_Long_in_no_particular_slot()
    {
        var (pools, cards) = Board([In("a2", Worktree("auto-2")) with { IsShelved = true }]);

        pools.Auto.Used.Should().Be(0);
        pools.Long.Slots.Should().Equal(new Dictionary<string, int> { ["a2"] = 1 }, "the Shelf comes first, and the number is Auto's");
        Shown(cards, "a2").SlotText.Should().Be("Long 1 of 4");
    }

    [Test]
    public void The_Autopilots_trigger_comes_before_the_name_and_a_long_name_with_a_trigger_is_Auto_in_no_particular_slot()
    {
        var (pools, _) = Board([In("t", "/code/long-3") with { Trigger = "Started on its own from SHOP-1" }, In("a4", Worktree("auto-4")) with { Trigger = "Started on its own from SHOP-2" }]);

        pools.Long.Used.Should().Be(0);
        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["t"] = 1, ["a4"] = 4 }, "an Autopilot session in an auto-4 worktree still holds slot 4");
    }

    [Test]
    public void The_users_patterns_still_work_and_a_built_in_name_comes_before_them()
    {
        var limits = Sizes with { AutoFolders = "bot-*", LongFolders = "watch-*, long-*" };

        var (pools, cards) = Board([In("bot", "/code/bot-nightly", 3), In("watch", "/code/watch-docs"), In("a2", Worktree("auto-2"), 2), In("l3", Worktree("long-3"))], limits);

        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["bot"] = 1, ["a2"] = 2 });
        pools.Long.Slots.Should().Equal(new Dictionary<string, int> { ["watch"] = 1, ["l3"] = 3 }, "long-3 matches a pattern too, but its own number still counts");
        Shown(cards, "bot").SlotText.Should().Be("Auto 1 of 10");

        Board([In("x", "/code/start-2")], Sizes with { AutoFolders = "*" }).Pools.Start.Slots
            .Should().Equal(new Dictionary<string, int> { ["x"] = 2 }, "the built-in name wins over a pattern that matches everything");
    }

    [Test]
    public void A_card_keeps_its_mark_when_nothing_changed()
    {
        var marked = FolderPools.Mark([In("a", Worktree("auto-3"))], Sizes).Single();

        marked.FolderPool.Should().Be(SlotPool.Auto);
        marked.FolderSlot.Should().Be(3);
        FolderPools.Mark([marked], Sizes).Single().Should().BeSameAs(marked);
    }

    [Test]
    public void The_host_counts_an_auto_N_worktree_against_Auto_with_no_pattern_set()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());

        engine.Publish([Card("mine") with { Folder = "/code/shop" }, Card("scheduled") with { Folder = Worktree("auto-2") }]);

        autopilot.Limits.AutoFolders.Should().BeEmpty();
        autopilot.RunningCount(SlotPool.Start).Should().Be(1);
        autopilot.RunningCount(SlotPool.Auto).Should().Be(1);
    }
}
