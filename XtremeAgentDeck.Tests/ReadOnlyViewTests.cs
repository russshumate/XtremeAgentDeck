using XtremeAgentDeck.Core.Remote;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;

namespace XtremeAgentDeck.Tests;

/// <summary>A teammate's read-only view: another person's companion sees a scoped board, and can never act.</summary>
public class ReadOnlyViewTests
{
    private static readonly BoardScope Relay = new("Relay", ["~/code/agent-deck-relay"], []);

    private static DeviceRef Viewer(BoardScope? shares = null) => new("v1", "Kim's laptop") { Access = DeviceAccess.ReadOnly, Shares = shares ?? Relay };

    private static async Task<HostEngine> Engine(CancellationToken ct)
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var engine = new HostEngine(samples, new FakeStarter(), new SampleAgentControl(samples, time));
        _ = engine.RunAsync(ct);
        await WaitUntil(() => engine.Cards.Count > 0);
        return engine;
    }

    [Test]
    public async Task The_host_refuses_every_command_from_a_read_only_device_and_logs_it()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var engine = await Engine(cts.Token);
        HostCommand[] commands =
        [
            new ReplyCommand("s12", "Go ahead"), new SteerCommand("s6", "Stop that"), new InterruptCommand("s6"),
            new StartCommand("~/code/agent-deck-relay", "Do something", null), new StopAllCommand(), new AwayCommand(true),
            new DecideCommand("any", true),
        ];

        foreach (var command in commands)
        {
            var result = await engine.ExecuteAsync(Viewer(), command, cts.Token);
            result.Succeeded.Should().BeFalse($"{command.GetType().Name} must be refused");
            result.Message.Should().Be("This device can only look at the board. Ask its owner to act on it.");
        }

        engine.Cards.Single(c => c.Id == "s12").Status.Should().Be(SessionStatus.NeedsYou, "nothing was answered");
        ((InMemoryAuditLog)engine.Audit).Entries.Should().HaveCount(commands.Length).And.OnlyContain(e => !e.Succeeded && e.DeviceName == "Kim's laptop");
    }

    [Test]
    public async Task A_read_only_device_sees_only_the_shared_scope_and_no_decisions()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var engine = await Engine(cts.Token);

        var first = new List<HostMessage>();
        await foreach (var message in engine.WatchAsync(Viewer(), 0, cts.Token))
        {
            first.Add(message);
            if (first.Count == 3)
            {
                break;
            }
        }

        first.OfType<BoardSnapshot>().Single().Cards.Select(c => c.Id).Should().BeEquivalentTo(["s12", "s6", "s8"]);
        first.OfType<ApprovalsUpdate>().Single().Approvals.Should().BeEmpty("a viewer can't decide, so it isn't shown decisions");
        ((InMemoryAuditLog)engine.Audit).Entries.Should().Contain(e => e.Action == "Viewed the board" && e.Detail == "shared: Relay");
    }

    [Test]
    public async Task Details_outside_the_shared_scope_are_not_given_and_every_look_is_logged()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var engine = await Engine(cts.Token);

        (await engine.GetDetailsAsync(Viewer(), "s12", cts.Token)).Should().NotBeNull();
        (await engine.GetDetailsAsync(Viewer(), "s1", cts.Token)).Should().BeNull("s1 is in another project");

        ((InMemoryAuditLog)engine.Audit).Entries.Should().ContainSingle(e => e.Action == "Viewed a session" && e.SessionId == "s12");
    }

    [Test]
    public void Read_only_notices_are_held_back_but_a_revoke_gets_through()
    {
        var engine = new HostEngine(new SampleSessionSource(), new FakeStarter());

        engine.ForViewer(Viewer(), new HostNotice(HostNotice.Notify, "s1 needs you")).Should().BeNull();
        engine.ForViewer(Viewer(), new HostNotice(HostNotice.Revoked, "Removed")).Should().NotBeNull();
        engine.ForViewer(new DeviceRef("p", "Phone"), new HostNotice(HostNotice.Notify, "s1 needs you")).Should().NotBeNull("full control sees everything");
    }

    [Test]
    public async Task A_teammate_paired_read_only_sees_the_scoped_board_live_cannot_act_and_loses_access_when_removed()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;
        var engine = await Engine(ct);
        await using var server = await PairingTests.StartHost(engine);

        server.Pairing.Open(DeviceAccess.ReadOnly, Relay);
        var me = new CompanionIdentity(DeviceKeys.Create(), "Kim's laptop", "Windows");
        var host = await CompanionPairing.PairAsync(PairingInvite.Parse(server.Invite(server.Addresses())!.ToLink())!, me, PairingTests.WebSockets, ct);
        host.ReadOnly.Should().BeTrue();
        host.SharedScope.Should().Be("Relay");
        server.Devices.Devices.Single().AccessText.Should().Be("Read-only: Relay");

        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(50) };
        var board = new LinkedSessionSource(link);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var _ in board.WatchAsync(ct))
                {
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);

        await WaitUntil(() => board.GetSessionsAsync(ct).Result.Count == 3);
        link.IsReadOnly.Should().BeTrue();
        link.Status.Text.Should().Be("Viewing Studio desktop, read-only (Relay)");
        (await link.GetDetailsAsync("s8", ct)).Should().NotBeNull("details are live too");
        (await link.SendAsync(new ReplyCommand("s12", "Go ahead"), ct)).Succeeded.Should().BeFalse();

        (await server.RevokeAsync(host.DeviceId, ct)).Should().BeTrue();
        await WaitUntil(() => link.Status.State == LinkState.Refused);
        await cts.CancelAsync();
    }
}
