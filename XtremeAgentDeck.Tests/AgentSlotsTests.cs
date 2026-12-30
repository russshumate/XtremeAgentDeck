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
    public void Only_agents_at_work_or_stopped_on_you_take_a_slot()
    {
        AgentSlots.HoldsSlot(At("a", 1)).Should().BeTrue("it is at work");
        AgentSlots.HoldsSlot(At("b", 1, SessionStatus.NeedsYou, WaitKind.Permission)).Should().BeTrue("it waits mid-turn for a permission");
        AgentSlots.HoldsSlot(At("c", 1, SessionStatus.NeedsYou, WaitKind.Question)).Should().BeTrue("it waits mid-turn for an answer");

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
        strip.Name.Should().Be("Agent slots: 2 of 3 in use, 1 free");
        strip.Dots[1].Name.Should().Be("Slot 2 of 3: running, Task new");
        strip.Dots[2].Name.Should().Be("Slot 3 of 3: free");
    }

    [Test]
    public void A_session_blocked_on_you_shows_as_needs_you()
    {
        var strip = AgentSlots.Assign([At("ask", 3, SessionStatus.NeedsYou, WaitKind.Question)], max: 2);

        strip.Dots[0].State.Should().Be(SlotState.NeedsYou);
        strip.Dots[0].Name.Should().Be("Slot 1 of 2: needs you, Task ask");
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
        var blocked = At("a", 10, SessionStatus.NeedsYou, WaitKind.Permission);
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
        strip.Name.Should().Be("Agent slots: all 3 in use, and 16 more running over the limit");
        strip.OverText.Should().StartWith("16 running over the limit of 3: Task s4, Task s5,").And.EndWith(", …");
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

        marked[0].SlotText.Should().Be("Slot 1 of 1");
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
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxAgents = 3 }), CancellationToken.None);
        engine.Publish([.. Enumerable.Range(1, 19).Select(i => Card($"s{i}", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded, ProcessId = 100 + i })]);

        autopilot.RunningCount().Should().Be(0);
        autopilot.State().SlotsText.Should().StartWith("0 of 3 agents running");
        Housekeeping.Warnings(-1, new HousekeepingSettings(), autopilot.RunningCount(), 3).Should().BeEmpty();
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
        engine.Publish([Card("ask", SessionStatus.NeedsYou) with { Wait = WaitKind.Permission }]);
        autopilot.RunningCount().Should().Be(1);

        archived.Add("ask");
        await autopilot.ReadArchivedAsync(CancellationToken.None);

        autopilot.RunningCount().Should().Be(0);
    }
}
