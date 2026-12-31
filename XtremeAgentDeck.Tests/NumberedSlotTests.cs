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
    public void A_shelved_auto_2_keeps_Auto_slot_2_because_its_folder_still_holds_it()
    {
        var (pools, cards) = Board([In("a2", Worktree("auto-2")) with { IsShelved = true }]);

        pools.Long.Used.Should().Be(0);
        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a2"] = 2 }, "the numbered folder comes before the Shelf");
        Shown(cards, "a2").SlotText.Should().Be("Auto 2 of 10");
    }

    [Test]
    public void A_numbered_folder_comes_before_the_Autopilots_trigger()
    {
        var (pools, _) = Board([In("t", "/code/long-3") with { Trigger = "Started on its own from SHOP-1" }, In("a4", Worktree("auto-4")) with { Trigger = "Started on its own from SHOP-2" }]);

        pools.Long.Slots.Should().Equal(new Dictionary<string, int> { ["t"] = 3 }, "a long-3 folder holds Long slot 3, whoever started it");
        pools.Auto.Slots.Should().Equal(new Dictionary<string, int> { ["a4"] = 4 });
    }

    [Test]
    public void A_numbered_session_holds_its_slot_while_it_waits_on_you_or_on_someone_else()
    {
        var question = In("q", Worktree("start-1"), 5) with { Status = SessionStatus.NeedsYou, Wait = WaitKind.Question };
        var turnEnded = In("t", Worktree("start-2"), 30) with { Status = SessionStatus.NeedsYou, Wait = WaitKind.TurnEnded };
        var review = In("r", Worktree("start-3"), 60) with { Status = SessionStatus.ReadyToReview };

        var (pools, cards) = Board([question, turnEnded, review]);

        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["q"] = 1, ["t"] = 2, ["r"] = 3 });
        pools.Start.FreeText.Should().Be("3 free");
        Shown(cards, "t").SlotText.Should().Be("Start 2 of 6 · waiting");
        Shown(cards, "t").SlotSpoken.Should().Be("Start slot 2 of 6, held, waiting");
        pools.Start.Dots[1].Name.Should().Be("Start slot 2 of 6: held, waiting, Task t");
    }

    [Test]
    public void A_numbered_session_holds_its_slot_after_its_process_ends_paused_or_finished()
    {
        var ended = In("e", Worktree("start-1"), 60 * 24 * 8) with { Status = SessionStatus.ReadyToArchive };
        var paused = In("p", Worktree("long-2"), 10) with { Status = SessionStatus.Paused, PausedAt = Now };

        var (pools, cards) = Board([ended, paused]);

        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["e"] = 1 }, "a week-old finished session still holds start-1 until it is archived");
        pools.Long.Slots.Should().Equal(new Dictionary<string, int> { ["p"] = 2 }, "pausing doesn't free a numbered slot");
        Shown(cards, "e").SlotText.Should().Be("Start 1 of 6 · archive to free");
        Shown(cards, "p").SlotText.Should().Be("Long 2 of 4 · paused");
    }

    [Test]
    public void A_numbered_slot_frees_once_its_session_is_archived()
    {
        var idle = In("i", Worktree("start-1")) with { Status = SessionStatus.NeedsYou, Wait = WaitKind.TurnEnded };
        var (before, _) = Board([idle]);

        var (after, cards) = Board([idle with { IsArchived = true }], previous: before);

        before.Start.Used.Should().Be(1);
        after.Start.Used.Should().Be(0);
        Shown(cards, "i").SlotText.Should().BeEmpty();
    }

    [Test]
    public void An_unnumbered_session_still_frees_its_slot_when_it_stops()
    {
        var waiting = In("w", "/code/shop") with { Status = SessionStatus.NeedsYou, Wait = WaitKind.TurnEnded };

        var (pools, cards) = Board([waiting, In("busy", "/code/other")]);

        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["busy"] = 1 });
        Shown(cards, "w").SlotText.Should().BeEmpty();
        Shown(cards, "busy").SlotText.Should().Be("Start 1 of 6", "a session at work says no more than its slot");
    }

    [Test]
    public void Sessions_open_in_the_same_numbered_folder_share_its_one_slot_shown_by_the_one_at_work()
    {
        var older = In("older", Worktree("start-2"), 90) with { Status = SessionStatus.ReadyToArchive };
        var newer = In("newer", Worktree("start-2") + @"", 30) with { Status = SessionStatus.NeedsYou, Wait = WaitKind.TurnEnded };
        var working = In("working", Worktree("START-2"), 60);

        var (pools, cards) = Board([older, newer, working]);

        pools.Start.Used.Should().Be(1, "one folder, one slot");
        pools.Start.Dots[1].SessionId.Should().Be("working");
        pools.Start.Slots.Should().Equal(new Dictionary<string, int> { ["working"] = 2, ["newer"] = 2, ["older"] = 2 });
        Shown(cards, "older").SlotText.Should().Be("Start 2 of 6 · archive to free");
        AgentSlots.Count(FolderPools.Mark([older, newer, working], Sizes), SlotPool.Start).Should().Be(1);
    }

    [Test]
    public void With_none_at_work_the_folders_slot_shows_its_latest_session()
    {
        var older = In("older", Worktree("start-2"), 90) with { Status = SessionStatus.ReadyToArchive };
        var newer = In("newer", Worktree("start-2"), 30) with { Status = SessionStatus.NeedsYou, Wait = WaitKind.TurnEnded };

        var (pools, _) = Board([older, newer]);

        pools.Start.Dots[1].SessionId.Should().Be("newer");
    }

    [Test]
    public void Work_waiting_for_a_free_slot_never_holds_one_even_in_a_numbered_folder()
    {
        var (pools, _) = Board([In("q", Worktree("auto-1")) with { Waiting = WaitingFor.FreeSlot }]);

        pools.Auto.Used.Should().Be(0);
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

    [Test]
    public void The_Autopilots_limits_count_numbered_slots_held_by_idle_sessions()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());

        engine.Publish([
            Card("idle-1", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, Folder = Worktree("auto-1") },
            Card("idle-1b", SessionStatus.ReadyToArchive) with { Folder = Worktree("auto-1") },
            Card("done-2", SessionStatus.ReadyToArchive) with { Folder = Worktree("auto-2") },
            Card("plain", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, Folder = "/code/shop" },
        ]);

        autopilot.RunningCount(SlotPool.Auto).Should().Be(2, "auto-1 and auto-2 are held though nothing works in them, and two sessions in auto-1 hold one slot");
        autopilot.RunningCount(SlotPool.Start).Should().Be(0, "a plain folder's idle session holds none");
    }
}
