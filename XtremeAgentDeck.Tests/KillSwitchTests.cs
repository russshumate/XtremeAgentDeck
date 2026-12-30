using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The kill switch: one action stops every running agent.</summary>
public class KillSwitchTests
{
    [Test]
    public async Task It_stops_every_agent_process_and_only_those()
    {
        var processes = new FakeProcesses(11, 12, 13);
        var engine = new HostEngine(new ListSource(), new FakeStarter(),
            new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), processes));
        engine.Publish([
            Card("a") with { ProcessId = 11 },
            Card("b", SessionStatus.NeedsYou) with { ProcessId = 12, Wait = WaitKind.TurnEnded },
            Card("c", SessionStatus.ReadyToArchive),
            Card("d", SessionStatus.ReadyToReview) with { ProcessId = 99 },
        ]);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new StopAllCommand(), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be("Stopped all 2 running agents.");
        processes.Stopped.Should().BeEquivalentTo([11, 12]);
        ((InMemoryAuditLog)engine.Audit).Entries.Single().Line.Should().Be("Phone: Stopped every agent");
    }

    [Test]
    public async Task It_ends_away_mode_so_nothing_waits_for_a_reply()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses());

        await control.StopAllAsync([], CancellationToken.None);

        broker.Away.Should().BeFalse();
    }

    [Test]
    public async Task With_nothing_running_it_says_so()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter(),
            new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), new FakeProcesses()));
        engine.Publish([Card("c", SessionStatus.ReadyToArchive)]);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new StopAllCommand(), CancellationToken.None);

        result.Message.Should().Be("No agent was running.");
    }

    [Test]
    public async Task A_phone_stops_every_sample_agent()
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var engine = new HostEngine(samples, new FakeStarter(), new SampleAgentControl(samples, time));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _ = engine.RunAsync(cts.Token);
        await WaitUntil(() => engine.Cards.Count > 0);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets);
        await using var watch = link.WatchAsync(0, cts.Token).GetAsyncEnumerator(cts.Token);
        await watch.MoveNextAsync();

        var result = await link.SendAsync(new StopAllCommand(), cts.Token);
        await WaitUntil(() => engine.Cards.All(c => c.Status != SessionStatus.Working));

        result.Succeeded.Should().BeTrue();
        engine.Cards.Count(c => c.Detail == "Stopped by you").Should().Be(8, "five at work (two of them long-lasting, on the Shelf), two at permission prompts and one asking a question");
        await cts.CancelAsync();
    }
}
