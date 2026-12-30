using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The kill switch also pauses triggers, until you resume them (XAD-61).</summary>
public class KillSwitchTriggersTests
{
    private static async Task<(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter, FixedTime Time, InMemorySettingsStore Store)> Host()
    {
        var starter = new FolderStarter();
        var time = new FixedTime(Now);
        var store = new InMemorySettingsStore();
        var engine = new HostEngine(new ListSource(), starter, new FakeAgents(), time: time);
        var autopilot = new Autopilot(engine, store) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [StartRule] }), CancellationToken.None);
        return (engine, autopilot, starter, time, store);
    }

    [Test]
    public async Task After_the_kill_switch_no_trigger_starts_new_work()
    {
        var (engine, autopilot, starter, _, _) = await Host();

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new StopAllCommand(), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        result.Message.Should().EndWith("Triggers are paused until you resume them.");
        autopilot.Triggers.PausedBy.Should().Be("the kill switch");
        autopilot.Triggers.StateText.Should().Be("Triggers are paused by the kill switch. Nothing starts until you resume them.");
        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Journal.Last().Text.Should().Be("Paused by the kill switch: no trigger starts new work until you resume.");
    }

    [Test]
    public async Task Work_waiting_for_a_slot_stays_waiting()
    {
        var (engine, autopilot, starter, _, _) = await Host();
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxAuto = 1 }), CancellationToken.None);
        engine.Publish([Card("busy") with { ProcessId = 7, Trigger = "Started on its own from SHOP-1" }]);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        autopilot.Memory.Queue.Should().ContainSingle();

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);
        engine.Publish([Card("busy", SessionStatus.ReadyToReview)]);
        await Task.Delay(50);

        result.Message.Should().EndWith("Triggers are paused, and 1 waiting piece of work stays waiting, until you resume them.");
        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Queue.Should().ContainSingle();

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ResumeTriggersCommand(), CancellationToken.None);

        starter.Requests.Should().ContainSingle("resuming lets the waiting work start");
    }

    [Test]
    public async Task Resuming_acts_on_new_work_again_but_not_on_what_came_while_paused()
    {
        var (engine, autopilot, starter, time, _) = await Host();
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);
        time.Now = Now.AddMinutes(10);
        var whilePaused = New("SHOP-41", "agent-ok") with { When = Now.AddMinutes(8) };
        await autopilot.OnFeedAsync(Feed(whilePaused), CancellationToken.None);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new ResumeTriggersCommand(), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(whilePaused, New("SHOP-42", "agent-ok") with { When = Now.AddMinutes(12) }), CancellationToken.None);

        result.Message.Should().Be("Triggers are on, with 1 rule.");
        starter.Requests.Single().Task.Should().Contain("SHOP-42");
        ((InMemoryAuditLog)engine.Audit).Entries.Should().Contain(e => e.Line == "Phone: Resumed triggers");
    }

    [Test]
    public async Task The_pause_is_remembered_after_a_restart()
    {
        var (engine, _, starter, _, store) = await Host();
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);

        var again = new Autopilot(new HostEngine(new ListSource(), starter, time: new FixedTime(Now)), store) { RepositoryExists = _ => true };
        await again.LoadAsync(CancellationToken.None);

        again.Triggers.IsPaused.Should().BeTrue();
        await again.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        starter.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task You_can_still_start_work_by_hand_after_the_kill_switch()
    {
        var (engine, _, starter, _, _) = await Host();
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StartCommand("/code/shop", "Fix the cart"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        starter.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task A_teammate_cant_resume_triggers()
    {
        var (engine, autopilot, _, _, _) = await Host();
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);

        var result = await engine.ExecuteAsync(new DeviceRef("t", "Teammate") { Access = DeviceAccess.ReadOnly }, new ResumeTriggersCommand(), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        autopilot.Triggers.IsPaused.Should().BeTrue();
    }
}
