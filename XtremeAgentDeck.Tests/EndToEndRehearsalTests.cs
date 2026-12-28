using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// The phase's end-to-end check, rehearsed on one machine: a laptop and a phone reach the host only through a relay,
/// pair, see the board, answer a waiting session and approve a step; then one is revoked and is cut off, while the
/// other carries on.
/// </summary>
public class EndToEndRehearsalTests
{
    [Test]
    public async Task A_laptop_and_a_phone_through_a_relay_pair_answer_approve_and_one_is_revoked()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = cts.Token;
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var engine = new HostEngine(samples, new FakeStarter(), new SampleAgentControl(samples, time));
        _ = engine.RunAsync(ct);
        await WaitUntil(() => engine.Cards.Count > 0);

        // The relay, and a host with no port of its own: everything comes in through the relay.
        await using var relay = new RelayServer(ListenScope.ThisComputer, 0);
        relay.Start();
        var hostKeys = DeviceKeys.Create();
        var devices = await DeviceRegistry.LoadAsync(new InMemoryDeviceStore(), TimeProvider.System, ct);
        var server = new HostServer(engine, hostKeys, devices, new PairingWindow(TimeProvider.System), "Studio desktop");
        var connector = new RelayConnector(new Uri($"ws://127.0.0.1:{relay.Port}/"), hostKeys, server.ServeAsync, PairingTests.WebSockets);
        _ = connector.RunAsync(ct);
        await WaitUntil(() => connector.Status.IsConnected);

        async Task<(RemoteHostLink Link, LinkedSessionSource Board, PairedHost Host)> PairDevice(string name, string platform)
        {
            server.Pairing.Open();
            var invite = PairingInvite.Parse(server.Invite([connector.CompanionAddress])!.ToLink())!;
            var me = new CompanionIdentity(DeviceKeys.Create(), name, platform);
            var host = await CompanionPairing.PairAsync(invite, me, PairingTests.WebSockets, ct);
            var link = new RemoteHostLink(host, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(50) };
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
            return (link, board, host);
        }

        var laptop = await PairDevice("Laptop on the ship", "Windows");
        var phone = await PairDevice("Phone", "Android");

        // Both see the board.
        await WaitUntil(() => laptop.Board.GetSessionsAsync(ct).Result.Count == 12 && phone.Board.GetSessionsAsync(ct).Result.Count == 12);

        // The phone answers the session that asks a question, and approves the waiting push.
        (await phone.Link.SendAsync(new ReplyCommand("s2", "Use the security tool"), ct)).Succeeded.Should().BeTrue();
        await WaitUntil(() => phone.Board.Approvals.Count == 2);
        var push = phone.Board.Approvals.First(a => a.Request.StartsWith("git push", StringComparison.Ordinal));
        (await phone.Link.SendAsync(new DecideCommand(push.Id, Allow: true), ct)).Succeeded.Should().BeTrue();
        await WaitUntil(() => laptop.Board.GetSessionsAsync(ct).Result.Single(c => c.Id == "s12").Status == SessionStatus.Working);
        laptop.Board.GetSessionsAsync(ct).Result.Single(c => c.Id == "s2").Status.Should().Be(SessionStatus.Working, "the laptop sees what the phone did");

        // Revoke the laptop: it is cut off at once; the phone carries on.
        (await server.RevokeAsync(laptop.Host.DeviceId, ct)).Should().BeTrue();
        await WaitUntil(() => laptop.Link.Status.State == LinkState.Refused);
        (await laptop.Link.SendAsync(new ReplyCommand("s3", "Looks good"), ct)).Succeeded.Should().BeFalse();
        (await phone.Link.SendAsync(new ReplyCommand("s3", "Looks good"), ct)).Succeeded.Should().BeTrue();

        // Every remote action is in the log, with its device.
        var log = ((InMemoryAuditLog)engine.Audit).Entries.Select(e => e.Line).ToList();
        log.Should().Contain(l => l.StartsWith("Phone: Replied", StringComparison.Ordinal));
        log.Should().Contain(l => l.StartsWith("Phone: Approved", StringComparison.Ordinal));
        log.Should().Contain("Laptop on the ship: Removed from the host");
        await cts.CancelAsync();
    }
}
