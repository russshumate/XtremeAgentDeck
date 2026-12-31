using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The capacity strip, and the one rule for what takes an agent slot that it shares with the limit.</summary>
public class AgentSlotsTests
{
    private static SessionCard At(string id, int minutesAgo, SessionStatus status = SessionStatus.Working, WaitKind wait = WaitKind.None) =>
        new SessionCard(id, $"Task {id}", "shop", $"feat/{id}", "Claude Code", status, "", Now.AddMinutes(-minutesAgo)) { Wait = wait };

    [Test]
    public void Only_agents_at_work_take_a_slot()
    {
        AgentSlots.HoldsSlot(At("a", 1)).Should().BeTrue("it is at work");
        AgentSlots.HoldsSlot(At("b", 1, SessionStatus.NeedsYou, WaitKind.Permission)).Should().BeFalse("it waits mid-turn for a permission: no agent at work");
        AgentSlots.HoldsSlot(At("c", 1, SessionStatus.NeedsYou, WaitKind.Question)).Should().BeFalse("it waits mid-turn for an answer: no agent at work");

        AgentSlots.HoldsSlot(At("d", 1, SessionStatus.NeedsYou, WaitKind.TurnEnded) with { ProcessId = 42 })
            .Should().BeFalse("its turn ended: an open process alone is not an agent at work");
        AgentSlots.HoldsSlot(At("e", 1, SessionStatus.ReadyToReview) with { ProcessId = 42 }).Should().BeFalse();
        AgentSlots.HoldsSlot(At("f", 1) with { Waiting = WaitingFor.FreeSlot }).Should().BeFalse("it waits for a slot, so it holds none");
        AgentSlots.HoldsSlot(At("g", 1) with { Waiting = WaitingFor.BuildSlot }).Should().BeTrue("an agent waiting for a build is still at work");
        AgentSlots.HoldsSlot(At("h", 1, SessionStatus.NeedsYou, WaitKind.Permission) with { IsArchived = true }).Should().BeFalse("archived");
        AgentSlots.HoldsSlot(At("i", 1, SessionStatus.Paused) with { PausedAt = Now }).Should().BeFalse("paused");
    }

    [Test]
    public void Each_running_session_gets_a_slot_and_the_rest_are_free()
    {
        var strip = AgentSlots.Assign([At("old", 30), At("new", 5), At("done", 1, SessionStatus.ReadyToReview)], max: 3);

        strip.Dots.Select(d => (d.Number, d.SessionId, d.State)).Should().Equal(
            (1, "old", SlotState.Running), (2, "new", SlotState.Running), (3, "", SlotState.Free));
        strip.Text.Should().Be("2 of 3");
        strip.FreeCount.Should().Be(1);
        strip.Name.Should().Be("Start slots: 2 of 3 in use, 1 free (no agent at work in them now)");
        strip.FreeText.Should().Be("1 free");
        strip.OverflowText.Should().BeEmpty();
        strip.Dots[1].Name.Should().Be("Start slot 2 of 3: running, Task new");
        strip.Dots[2].Name.Should().Be("Start slot 3 of 3: free");
    }

    [Test]
    public void A_session_waiting_on_your_question_holds_no_slot_in_any_pool()
    {
        var ask = At("ask", 3, SessionStatus.NeedsYou, WaitKind.Question);
        IReadOnlyList<SessionCard> cards =
        [
            ask,
            ask with { Id = "auto-ask", Trigger = "Started on its own from SHOP-1" },
            ask with { Id = "long-ask", IsShelved = true },
            ask with { Id = "folder-ask", FolderPool = SlotPool.Auto },
            At("perm", 2, SessionStatus.NeedsYou, WaitKind.Permission),
        ];

        var pools = AgentSlots.AssignPools(cards, Sizes);

        pools.Running.Should().Be(0);
        pools.All.Should().OnlyContain(p => p.Used == 0 && !p.HasOverflow);
        pools.Mark(cards).Should().OnlyContain(c => !c.ShowsSlot && c.SlotText == "" && c.SlotKind == SessionCard.NoSlot, "a waiting card says no \u201CStart N of M\u201D");
        foreach (var pool in Enum.GetValues<SlotPool>())
        {
            AgentSlots.Count(cards, pool).Should().Be(0);
        }
    }

    [Test]
    public void A_session_frees_its_slot_when_it_stops_on_you_and_takes_one_again_when_it_works()
    {
        var before = AgentSlots.Assign([At("a", 10), At("b", 5)], max: 2);
        before.Slots.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });

        var asking = AgentSlots.Assign([At("a", 10, SessionStatus.NeedsYou, WaitKind.Question), At("b", 5), At("c", 1)], max: 2, before.Slots);

        asking.Slots.Should().Equal(new Dictionary<string, int> { ["b"] = 2, ["c"] = 1 }, "its slot went to the next one at work");
        asking.HasOverflow.Should().BeFalse();
    }

    [Test]
    public void A_session_keeps_its_slot_while_others_come_and_go()
    {
        var first = AgentSlots.Assign([At("a", 30), At("b", 20), At("c", 10)], max: 3);
        first.Slots.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2, ["c"] = 3 });

        // "a" ends its turn: its slot frees, and the others stay where they were.
        var second = AgentSlots.Assign([At("a", 1, SessionStatus.ReadyToReview), At("b", 20), At("c", 10)], max: 3, first.Slots);
        second.Slots.Should().Equal(new Dictionary<string, int> { ["b"] = 2, ["c"] = 3 });
        second.Dots[0].IsFree.Should().BeTrue();

        // A newcomer takes the lowest free slot, even though it is newer than the rest.
        var third = AgentSlots.Assign([At("b", 20), At("c", 10), At("d", 0)], max: 3, second.Slots);
        third.Slots.Should().Equal(new Dictionary<string, int> { ["b"] = 2, ["c"] = 3, ["d"] = 1 });
    }

    [Test]
    public void Archiving_a_session_frees_its_slot()
    {
        var blocked = At("a", 10);
        var before = AgentSlots.Assign([blocked, At("b", 5)], max: 2);
        before.Slots["a"].Should().Be(1);

        var after = AgentSlots.Assign([blocked with { IsArchived = true }, At("b", 5)], max: 2, before.Slots);

        after.Dots[0].IsFree.Should().BeTrue();
        after.Slots.Should().Equal(new Dictionary<string, int> { ["b"] = 2 });
    }

    [Test]
    public void More_running_than_slots_shows_the_overflow_instead_of_more_dots()
    {
        var cards = Enumerable.Range(1, 19).Select(i => At($"s{i}", 100 - i)).ToList();

        var strip = AgentSlots.Assign(cards, max: 3);

        strip.Dots.Should().HaveCount(3);
        strip.Dots.Should().OnlyContain(d => d.IsRunning);
        strip.Over.Should().HaveCount(16);
        strip.Running.Should().Be(19);
        strip.Text.Should().Be("3 of 3 + 16 over");
        strip.Name.Should().Be("Start slots: all 3 in use, and 16 more running over the limit");
        strip.OverflowText.Should().Be("+ 16 over");
        strip.OverText.Should().StartWith("16 running over the Start limit of 3: Task s4, Task s5,").And.EndWith(", …");
    }

    [Test]
    public void When_a_slot_frees_up_the_oldest_over_the_limit_moves_in()
    {
        var first = AgentSlots.Assign([At("a", 30), At("b", 20), At("c", 10)], max: 2);
        first.Over.Select(c => c.Id).Should().Equal("c");

        var second = AgentSlots.Assign([At("b", 20), At("c", 10)], max: 2, first.Slots);

        second.Slots.Should().Equal(new Dictionary<string, int> { ["b"] = 2, ["c"] = 1 });
        second.HasOverflow.Should().BeFalse();
        second.Text.Should().Be("2 of 2");
    }

    [Test]
    public void A_lower_limit_moves_the_sessions_in_the_slots_that_went_away()
    {
        var wide = AgentSlots.Assign([At("a", 30), At("b", 20), At("c", 10)], max: 3);

        var narrow = AgentSlots.Assign([At("a", 30), At("b", 20), At("c", 10)], max: 2, wide.Slots);

        narrow.Slots.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 });
        narrow.Over.Select(c => c.Id).Should().Equal("c");
    }

    [Test]
    public void Every_card_shows_the_slot_it_holds_or_that_it_runs_over_the_limit()
    {
        IReadOnlyList<SessionCard> cards = [At("a", 30), At("b", 20), At("idle", 5, SessionStatus.NeedsYou, WaitKind.TurnEnded)];
        var strip = AgentSlots.Assign(cards, max: 1);

        var marked = strip.Mark(cards);

        marked[0].SlotText.Should().Be("Start 1 of 1");
        marked[0].SlotSpoken.Should().Be("Start slot 1 of 1");
        marked[1].SlotText.Should().Be("Over the limit");
        marked[1].IsOverLimit.Should().BeTrue();
        marked[2].ShowsSlot.Should().BeFalse();
        marked[2].SlotText.Should().BeEmpty();
        strip.Mark(marked).Should().Equal(marked, "marking again changes nothing");
    }

    [Test]
    public void The_same_session_twice_takes_one_slot()
    {
        AgentSlots.Assign([At("a", 3), At("a", 3)], max: 2).Used.Should().Be(1);
    }

    [Test]
    public async Task Idle_sessions_with_their_process_open_leave_the_limit_free()
    {
        // Claude Desktop keeps a process open for every session it has open, at work or not. Nineteen of them, none at
        // work: the board says 0 working, so the limit must say so too, and no warning may claim 19 agents run.
        var (engine, autopilot, _) = await AutoStartTests.Host(AutoStartTests.StartRule);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 3 }), CancellationToken.None);
        engine.Publish([.. Enumerable.Range(1, 19).Select(i => Card($"s{i}", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, ProcessId = 100 + i })]);

        autopilot.RunningCount().Should().Be(0);
        autopilot.State().SlotsText.Should().StartWith("Auto 0 of 3 · Start 0 of 3 · Long 0 of 5");
        Housekeeping.Warnings(-1, new HousekeepingSettings(), [new(SlotPool.Start, autopilot.RunningCount(SlotPool.Start), 3)]).Should().BeEmpty();
        engine.Running().Should().HaveCount(19, "the kill switch still stops every live process");

        // Two of them get to work: the limit, the warning and the strip count the same two.
        engine.Publish([.. Enumerable.Range(1, 19).Select(i => i <= 2
            ? Card($"s{i}") with { ProcessId = 100 + i }
            : Card($"s{i}", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, ProcessId = 100 + i })]);
        autopilot.RunningCount().Should().Be(2);
        AgentSlots.Assign(engine.Cards, 3).Running.Should().Be(2);
    }

    [Test]
    public async Task An_archived_session_gives_its_slot_back_to_the_limit()
    {
        var archived = new HashSet<string>();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            ArchivedSessions = _ => ValueTask.FromResult<IReadOnlySet<string>>(archived),
        };
        engine.Publish([Card("busy"), Card("ask", SessionStatus.NeedsYou) with { Wait = WaitKind.Permission }]);
        autopilot.RunningCount().Should().Be(1, "only the agent at work holds a slot; the one stopped on you holds none");

        archived.Add("busy");
        await autopilot.ReadArchivedAsync(CancellationToken.None);

        autopilot.RunningCount().Should().Be(0);
    }

    // ── Pools: Start, Long and Auto ──────────────────────────────────────────────────

    private static SessionCard Auto(string id, int minutesAgo, SessionStatus status = SessionStatus.Working, WaitKind wait = WaitKind.None) =>
        At(id, minutesAgo, status, wait) with { Trigger = $"Started on its own from SHOP-{id}" };

    private static readonly LimitSettings Sizes = new() { MaxStart = 2, MaxLong = 2, MaxAuto = 3 };

    [Test]
    public void Each_session_counts_against_its_own_pool()
    {
        AgentSlots.PoolOf(At("mine", 1)).Should().Be(SlotPool.Start, "you started it");
        AgentSlots.PoolOf(At("ticket", 1) with { FirstPrompt = "Work on SHOP-4: https://tickets.example.com/browse/SHOP-4" })
            .Should().Be(SlotPool.Start, "you started it from a ticket");
        AgentSlots.PoolOf(At("outside", 1) with { Origin = "cli" }).Should().Be(SlotPool.Start, "started outside the app: someone at the desk started it");
        AgentSlots.PoolOf(Auto("auto", 1)).Should().Be(SlotPool.Auto, "a trigger rule started it");
        AgentSlots.PoolOf(Auto("summary", 1) with { Trigger = "Working on SHOP-9 after your go-ahead" }).Should().Be(SlotPool.Auto);
        AgentSlots.PoolOf(At("watch", 1) with { IsShelved = true }).Should().Be(SlotPool.Long, "it is on the Shelf");
        AgentSlots.PoolOf(Auto("auto-watch", 1) with { IsShelved = true }).Should().Be(SlotPool.Long, "the Shelf wins, whoever started it");
        At("x", 1).Pool.Should().Be(SlotPool.Start);
    }

    [Test]
    public void Each_pool_has_its_own_size_and_its_own_dots()
    {
        IReadOnlyList<SessionCard> cards = [At("a", 30), Auto("b", 20), At("c", 10) with { IsShelved = true }, Auto("d", 5), Auto("e", 2, SessionStatus.NeedsYou, WaitKind.Permission)];

        var pools = AgentSlots.AssignPools(cards, Sizes);

        pools.All.Select(p => (p.Pool, p.Text, p.FreeText)).Should().Equal(
            (SlotPool.Auto, "2 of 3", "1 free"), (SlotPool.Start, "1 of 2", "1 free"), (SlotPool.Long, "1 of 2", "1 free"));
        pools.Auto.Dots.Select(d => d.Name).Should().Equal(
            "Auto slot 1 of 3: running, Task b", "Auto slot 2 of 3: running, Task d", "Auto slot 3 of 3: free");
        pools.Long.Dots[0].Name.Should().Be("Long slot 1 of 2: running, Task c");
        pools.Running.Should().Be(4);
        pools.Name.Should().Be("Agent slots: Auto 2 of 3, Start 1 of 2, Long 1 of 2");
        pools.Auto.Title.Should().Be("Auto");

        var marked = pools.Mark(cards);
        marked.Select(c => c.SlotText).Should().Equal("Start 1 of 2", "Auto 1 of 3", "Long 1 of 2", "Auto 2 of 3", "");
        marked[3].SlotSpoken.Should().Be("Auto slot 2 of 3");
        marked.Select(c => c.SlotKind).Should().Equal(["Start", "Auto", "Long", "Auto", SessionCard.NoSlot], "the card's edge is coloured by its pool; one stopped on you holds none");
        At("done", 1, SessionStatus.ReadyToReview).SlotKind.Should().Be(SessionCard.NoSlot, "a card that holds no slot has a quiet edge");
        pools.Auto.Dots[0].SlotKind.Should().Be("Auto", "a dot matches its card's edge");
        CardView.SpokenNameOf(marked[3]).Should().Contain("Auto slot 2 of 3");
        pools.Mark(marked).Should().Equal(marked, "marking again changes nothing");
    }

    [Test]
    public void A_full_pool_never_takes_room_from_another()
    {
        // Autopilot work fills Auto and runs over it; your Start slots stay free for you.
        IReadOnlyList<SessionCard> cards = [Auto("a", 40), Auto("b", 30), Auto("c", 20), Auto("d", 10), Auto("e", 5)];

        var pools = AgentSlots.AssignPools(cards, Sizes);

        pools.Auto.Text.Should().Be("3 of 3 + 2 over");
        pools.Auto.OverflowText.Should().Be("+ 2 over");
        pools.Auto.Name.Should().Be("Auto slots: all 3 in use, and 2 more running over the limit");
        pools.Auto.OverText.Should().Be("2 running over the Auto limit of 3: Task d, Task e");
        pools.Start.FreeCount.Should().Be(2);
        pools.Start.HasOverflow.Should().BeFalse();
        pools.Long.HasOverflow.Should().BeFalse();
        pools.Mark(cards).Select(c => c.SlotText).Should().Equal("Auto 1 of 3", "Auto 2 of 3", "Auto 3 of 3", "Over the limit", "Over the limit");
    }

    [Test]
    public void A_pill_that_shows_the_same_is_equal_so_the_screen_keeps_it()
    {
        IReadOnlyList<SessionCard> cards = [At("a", 30), Auto("b", 20)];
        var first = AgentSlots.AssignPools(cards, Sizes);

        // The same sessions, a minute on, with new details: the pills show the same.
        var again = AgentSlots.AssignPools([At("a", 29) with { Detail = "Still at it" }, Auto("b", 19)], Sizes, first);

        again.Start.Should().Be(first.Start);
        again.Auto.Should().Be(first.Auto);
        AgentSlots.AssignPools([At("a", 30, SessionStatus.NeedsYou, WaitKind.Question), Auto("b", 20)], Sizes, first).Start
            .Should().NotBe(first.Start, "the dot now needs you");
    }

    [Test]
    public void A_full_pool_says_what_waits()
    {
        AgentSlots.AssignPools([At("a", 2), At("b", 1)], Sizes).Start.Name.Should().Be("Start slots: all 2 in use, new work you start waits for a free slot");
        AgentSlots.AssignPools([Auto("a", 3), Auto("b", 2), Auto("c", 1)], Sizes).Auto.Name.Should().Be("Auto slots: all 3 in use, new Autopilot work waits for a free slot");
        AgentSlots.AssignPools([At("a", 2) with { IsShelved = true }, At("b", 1) with { IsShelved = true }], Sizes).Long.Name.Should().Be("Long slots: all 2 in use");
    }

    [Test]
    public void Shelving_a_session_moves_its_slot_from_Start_to_Long_and_putting_it_back_moves_it_back()
    {
        IReadOnlyList<SessionCard> cards = [At("a", 30), At("watch", 20), At("c", 10)];
        var before = AgentSlots.AssignPools(cards, Sizes);
        before.Start.Text.Should().Be("2 of 2 + 1 over");
        before.Start.Slots.Should().ContainKey("watch");

        // Shelved: it frees its Start slot, which the one over the limit takes, and holds a Long slot.
        var shelved = AgentSlots.AssignPools(SessionShelf.Mark(cards, SessionShelf.Shelve(SessionShelf.Empty, "watch", Now)), Sizes, before);
        shelved.Start.Text.Should().Be("2 of 2");
        shelved.Start.Slots.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["c"] = 2 });
        shelved.Long.Slots.Should().Equal(new Dictionary<string, int> { ["watch"] = 1 });
        shelved.Mark(SessionShelf.Mark(cards, SessionShelf.Shelve(SessionShelf.Empty, "watch", Now)))[1].SlotText.Should().Be("Long 1 of 2");

        // Put back on the board: it leaves Long and counts against Start again, over the limit now that Start is full.
        var back = AgentSlots.AssignPools(SessionShelf.Mark(cards, SessionShelf.Empty), Sizes, shelved);
        back.Long.Used.Should().Be(0);
        back.Start.Slots.Should().Equal(new Dictionary<string, int> { ["a"] = 1, ["c"] = 2 }, "the others keep their slots");
        back.Start.Over.Select(c => c.Id).Should().Equal("watch");
    }

    [Test]
    public void Settings_saved_with_one_agent_limit_carry_it_over_as_the_Start_size()
    {
        var old = System.Text.Json.JsonSerializer.Deserialize<LimitSettings>(
            """{ "maxAgents": 7, "maxHeavyJobs": 3, "dailySpendLimit": 10 }""",
            new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase })!.Checked();

        old.Should().Be(new LimitSettings { MaxStart = 7, MaxLong = 5, MaxAuto = 3, MaxHeavyJobs = 3, DailySpendLimit = 10 });
        new LimitSettings().Should().Match<LimitSettings>(l => l.MaxStart == 3 && l.MaxLong == 5 && l.MaxAuto == 3);
    }

    [Test]
    public async Task Old_settings_load_on_the_host_with_their_limit_as_Start()
    {
        var folder = Directory.CreateTempSubdirectory("slots-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            await File.WriteAllTextAsync(path, """{ "limits": { "maxAgents": 6, "maxHeavyJobs": 2, "dailySpendLimit": 25 } }""");
            var store = new JsonFileSettingsStore(path);
            var autopilot = new Autopilot(new HostEngine(new ListSource(), new FakeStarter()), store);

            await autopilot.LoadAsync(CancellationToken.None);

            autopilot.Limits.Should().Be(new LimitSettings { MaxStart = 6, MaxLong = 5, MaxAuto = 3 });
            await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(autopilot.Limits), CancellationToken.None);
            (await File.ReadAllTextAsync(path)).Should().Contain("\"maxStart\": 6").And.NotContain("maxAgents");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task The_host_counts_each_pool_and_moves_a_session_to_Long_when_it_is_shelved()
    {
        var shelved = new HashSet<string>();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            ShelvedSessions = _ => ValueTask.FromResult<IReadOnlySet<string>>(shelved),
        };
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 1, MaxLong = 2, MaxAuto = 2 }), CancellationToken.None);
        engine.Publish([Card("mine"), Card("watch"), Card("auto") with { Trigger = "Started on its own from SHOP-1" }]);

        autopilot.RunningCount(SlotPool.Start).Should().Be(2);
        autopilot.RunningCount(SlotPool.Auto).Should().Be(1);
        autopilot.State().Housekeeping.Warnings.Should().ContainSingle().Which.Should().StartWith("2 sessions you started are running, more than the 1 Start slots");

        shelved.Add("watch");
        await autopilot.ReadArchivedAsync(CancellationToken.None);

        autopilot.RunningCount(SlotPool.Start).Should().Be(1);
        autopilot.RunningCount(SlotPool.Long).Should().Be(1);
        autopilot.RunningCount().Should().Be(3);
        var state = autopilot.State();
        state.SlotsText.Should().StartWith("Auto 1 of 2 · Start 1 of 1 · Long 1 of 2");
        state.Housekeeping.Warnings.Should().BeEmpty();
    }

    [Test]
    public async Task Autopilot_work_waits_for_an_Auto_slot_while_work_you_start_still_starts()
    {
        var (engine, autopilot, starter) = await AutoStartTests.Host(AutoStartTests.StartRule);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 2, MaxAuto = 1 }), CancellationToken.None);
        engine.Publish([Card("auto") with { Trigger = "Started on its own from SHOP-1" }]);

        // The one Auto slot is taken: the new ticket waits.
        await autopilot.OnFeedAsync(AutoStartTests.Feed(AutoStartTests.New("SHOP-41", "agent-ok")), CancellationToken.None);
        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Queue.Should().ContainSingle().Which.Key.Should().Be("SHOP-41");
        autopilot.Memory.Journal.Last().Text.Should().Be("Queued: waiting for a free Auto slot (1 of 1 Auto slots taken).");

        // Work you start takes a Start slot all the same.
        var mine = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Add a cart page"), CancellationToken.None);
        mine.Message.Should().NotStartWith("Queued");
        starter.Requests.Should().ContainSingle().Which.Task.Should().Be("Add a cart page");
        autopilot.Memory.Queue.Should().ContainSingle("the Autopilot's work still waits for its own pool");
    }

    [Test]
    public async Task Work_you_start_waits_for_a_Start_slot_and_is_not_held_up_by_a_full_Auto_pool()
    {
        var (engine, autopilot, starter) = await AutoStartTests.Host(AutoStartTests.StartRule);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 1, MaxAuto = 1 }), CancellationToken.None);
        engine.Publish([Card("auto") with { Trigger = "Started on its own from SHOP-1" }, Card("mine")]);
        await autopilot.OnFeedAsync(AutoStartTests.Feed(AutoStartTests.New("SHOP-41", "agent-ok")), CancellationToken.None);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Add a cart page"), CancellationToken.None);
        autopilot.Memory.Queue.Should().HaveCount(2, "both pools are full");

        // Your session ends its turn: your waiting work starts, and the Autopilot's keeps waiting.
        engine.Publish([Card("auto") with { Trigger = "Started on its own from SHOP-1" }, Card("mine", SessionStatus.ReadyToReview)]);
        await Eventually(() => starter.Requests.Count == 1);
        starter.Requests[0].Task.Should().Be("Add a cart page");
        autopilot.Memory.Queue.Should().ContainSingle().Which.Key.Should().Be("SHOP-41");
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }
}
