using System.Text.Json.Nodes;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Steering, stopping and starting sessions from a companion.</summary>
public class SteerAndStartTests
{
    [Test]
    public async Task Steering_turns_down_the_next_tool_call_with_the_new_direction()
    {
        var broker = new HookBroker(TimeProvider.System);

        broker.Steer("s1", "Use the existing cart table instead").Should().BeFalse();
        var answer = await broker.HandleAsync(new HookCall("PreToolUse", "s1", "/code/shop", "Bash", """{"command":"dotnet ef migrations add Cart"}"""), CancellationToken.None);

        var output = JsonNode.Parse(answer)!["hookSpecificOutput"]!;
        output["permissionDecision"]!.GetValue<string>().Should().Be("deny");
        output["permissionDecisionReason"]!.GetValue<string>().Should().EndWith("Use the existing cart table instead");
        (await broker.HandleAsync(new HookCall("PreToolUse", "s1", "/code/shop", "Bash"), CancellationToken.None)).Should().BeEmpty("steering is given once");
    }

    [Test]
    public async Task Steering_a_session_that_stops_first_is_given_at_the_stop()
    {
        var broker = new HookBroker(TimeProvider.System);
        broker.Steer("s1", "Write the docs too");

        var answer = await broker.HandleAsync(new HookCall("Stop", "s1", "/code/shop"), CancellationToken.None);

        JsonNode.Parse(answer)!["reason"]!.GetValue<string>().Should().EndWith("Write the docs too");
    }

    [Test]
    public async Task Other_sessions_are_not_steered()
    {
        var broker = new HookBroker(TimeProvider.System);
        broker.Steer("s1", "Stop and summarise");

        (await broker.HandleAsync(new HookCall("PreToolUse", "s2", "/code/docs", "Read"), CancellationToken.None)).Should().BeEmpty();
    }

    [Test]
    public async Task Interrupting_stops_the_session_process()
    {
        var processes = new FakeProcesses(42);
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), processes);

        var result = await control.InterruptAsync(Card("s1") with { ProcessId = 42 }, CancellationToken.None);
        var again = await control.InterruptAsync(Card("s1") with { ProcessId = 42 }, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        processes.Stopped.Should().Equal(42);
        again.Succeeded.Should().BeFalse("it isn't running any more");
    }

    [Test]
    public async Task Steering_without_the_hooks_says_how_to_get_them()
    {
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), new FakeProcesses(42));

        var result = await control.SteerAsync(Card("s1") with { ProcessId = 42 }, "Smaller steps", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("Install the deck's hooks");
    }

    [Test]
    public async Task A_companion_steers_and_stops_sample_sessions_over_the_network()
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

        var steer = await link.SendAsync(new SteerCommand("s4", "Run only the keyboard tests"), cts.Token);
        await WaitUntil(() => engine.Cards.Single(c => c.Id == "s4").Detail.Contains("keyboard tests"));
        var stop = await link.SendAsync(new InterruptCommand("s5"), cts.Token);
        await WaitUntil(() => engine.Cards.Single(c => c.Id == "s5").Detail == "Stopped by you");

        steer.Succeeded.Should().BeTrue();
        stop.Succeeded.Should().BeTrue();
        engine.Audit.Should().BeOfType<InMemoryAuditLog>().Which.Entries.Select(e => e.Action).Should().Contain(["Steered", "Interrupted"]);
        await cts.CancelAsync();
    }
}
