using System.Text.Json.Nodes;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The approvals inbox: every stop only you can decide, ranked, with context, decided from anywhere.</summary>
public class ApprovalsTests
{
    private static Approval Ask(string id, string tool, string request, int minutesAgo) =>
        new(id, "s1", "shop", "Task", tool, request, "", Now.AddMinutes(-minutesAgo), Urgency.Normal);

    [TestCase("Bash", "git push origin main", Urgency.High)]
    [TestCase("Bash", "rm -rf build/", Urgency.High)]
    [TestCase("Bash", "dotnet nuget push pkg.nupkg", Urgency.High)]
    [TestCase("Bash", "psql -c 'DROP TABLE carts'", Urgency.High)]
    [TestCase("Bash", "dotnet test", Urgency.Normal)]
    [TestCase("Edit", "src/Cart.cs", Urgency.Normal)]
    [TestCase("Read", "src/Cart.cs", Urgency.Low)]
    [TestCase("WebFetch", "https://example.com/docs", Urgency.Low)]
    public void Each_request_gets_an_urgency(string tool, string request, Urgency urgency) =>
        ApprovalRanking.UrgencyOf(tool, request).Should().Be(urgency);

    [Test]
    public void The_most_urgent_come_first_then_the_longest_waiting()
    {
        var ranked = ApprovalRanking.Rank([
            Ask("read", "Read", "README.md", 30),
            Ask("test-new", "Bash", "dotnet test", 2),
            Ask("push", "Bash", "git push origin main", 1),
            Ask("test-old", "Bash", "npm test", 20),
        ]);

        ranked.Select(a => a.Id).Should().Equal("push", "test-old", "test-new", "read");
        ranked[0].IsHigh.Should().BeTrue();
    }

    [Test]
    public async Task A_permission_prompt_waits_in_the_inbox_and_an_approval_lets_the_agent_go_on()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses());
        var engine = new HostEngine(new ListSource(), new FakeStarter(), control);
        engine.Publish([Card("s1", SessionStatus.NeedsYou, "Asked to run Bash")]);

        var prompt = broker.HandleAsync(new HookCall("PermissionRequest", "s1", "/code/shop", "Bash", """{"command":"git push origin agent/cart"}"""), CancellationToken.None);
        await WaitUntil(() => engine.ApprovalsNow().Approvals.Count == 1);
        var approval = engine.ApprovalsNow().Approvals.Single();

        approval.Title.Should().Be("Task s1");
        approval.Project.Should().Be("shop");
        approval.Headline.Should().Be("Bash: git push origin agent/cart");
        approval.Context.Should().Be("Asked to run Bash");
        approval.Urgency.Should().Be(Urgency.High);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new DecideCommand(approval.Id, Allow: true), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var decision = JsonNode.Parse(await prompt)!["hookSpecificOutput"]!["decision"]!;
        decision["behavior"]!.GetValue<string>().Should().Be("allow");
        engine.ApprovalsNow().Approvals.Should().BeEmpty();
        ((InMemoryAuditLog)engine.Audit).Entries.Single().Line.Should().Be("Phone: Approved · Task s1");
    }

    [Test]
    public async Task A_denial_tells_the_agent_why()
    {
        var broker = new HookBroker(TimeProvider.System);
        var prompt = broker.HandleAsync(new HookCall("PermissionRequest", "s1", "/code/shop", "Bash", """{"command":"rm -rf data"}"""), CancellationToken.None);
        await WaitUntil(() => broker.Approvals.Count == 1);

        broker.Decide(broker.Approvals[0].Id, allow: false, "Not the data folder").Should().BeTrue();

        var decision = JsonNode.Parse(await prompt)!["hookSpecificOutput"]!["decision"]!;
        decision["behavior"]!.GetValue<string>().Should().Be("deny");
        decision["message"]!.GetValue<string>().Should().Be("Not the data folder");
    }

    [Test]
    public async Task With_no_decision_in_time_the_desktop_prompt_takes_over()
    {
        var broker = new HookBroker(TimeProvider.System) { ApprovalWait = TimeSpan.FromMilliseconds(100) };

        var answer = await broker.HandleAsync(new HookCall("PermissionRequest", "s1", "/code/shop", "Bash", """{"command":"dotnet test"}"""), CancellationToken.None);

        answer.Should().BeEmpty();
        broker.Approvals.Should().BeEmpty();
    }

    [Test]
    public async Task A_decision_already_made_elsewhere_says_so()
    {
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), new FakeProcesses());

        var result = await control.DecideAsync("gone", allow: true, null, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("isn't waiting");
    }

    [Test]
    public async Task A_phone_sees_the_inbox_masked_and_approves_a_sample_step()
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
        var board = new LinkedSessionSource(link);
        var watching = Task.Run(async () =>
        {
            await foreach (var _ in board.WatchAsync(cts.Token))
            {
            }
        }, cts.Token);
        await WaitUntil(() => board.Approvals.Count == 2);

        board.Approvals.Select(a => a.Headline).Should().Equal("Bash: git push origin agent/deck-29-relay-image", "Bash: dotnet test");
        var result = await link.SendAsync(new DecideCommand(board.Approvals[1].Id, Allow: true), cts.Token);
        await WaitUntil(() => board.Approvals.Count == 1);

        result.Succeeded.Should().BeTrue();
        engine.Cards.Single(c => c.Id == "s1").Status.Should().Be(SessionStatus.Working);
        await cts.CancelAsync();
    }
}
