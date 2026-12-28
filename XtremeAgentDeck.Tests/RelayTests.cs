using System.Text;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Reaching the host through a relay that passes messages it cannot read.</summary>
public class RelayTests
{
    private static CancellationToken Soon => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    private static async Task<(RelayServer Relay, HostServer Server, RelayConnector Connector, CancellationTokenSource Stop)> Setup(HostEngine engine, DeviceKeys? hostKeys = null)
    {
        var relay = new RelayServer(ListenScope.ThisComputer, 0);
        relay.Start();
        hostKeys ??= DeviceKeys.Create();
        var devices = await DeviceRegistry.LoadAsync(new InMemoryDeviceStore(), TimeProvider.System, CancellationToken.None);
        // The host listens on no port at all: everything comes through the relay.
        var server = new HostServer(engine, hostKeys, devices, new PairingWindow(TimeProvider.System), "Studio desktop");
        var connector = new RelayConnector(new Uri($"ws://127.0.0.1:{relay.Port}"), hostKeys, server.ServeAsync, PairingTests.WebSockets);
        var stop = new CancellationTokenSource();
        _ = connector.RunAsync(stop.Token);
        for (var i = 0; i < 100 && !connector.Status.IsConnected; i++)
        {
            await Task.Delay(50);
        }

        return (relay, server, connector, stop);
    }

    [Test]
    public async Task A_companion_pairs_and_sees_the_board_through_the_relay()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou, "Permission: Bash · dotnet test")]);
        var (relay, server, connector, stop) = await Setup(engine);
        await using var _ = relay;
        using var __ = stop;
        var seen = new List<byte[]>();
        relay.Forwarded += seen.Add;

        server.Pairing.Open();
        var invite = server.Invite([connector.CompanionAddress])!;
        var me = new CompanionIdentity(DeviceKeys.Create(), "Laptop on the ship", "Windows");
        var host = await CompanionPairing.PairAsync(PairingInvite.Parse(invite.ToLink())!, me, PairingTests.WebSockets, Soon);
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets);
        var board = new LinkedSessionSource(link);
        IReadOnlyList<SessionCard> cards = [];
        await foreach (var list in board.WatchAsync(Soon))
        {
            cards = list;
            break;
        }

        cards.Select(c => c.Id).Should().Equal("a", "b");
        relay.Hosts.Should().Equal(connector.HostId);
        seen.Should().NotBeEmpty();
        var everything = string.Join("|", seen.Select(f => Encoding.UTF8.GetString(f)));
        everything.Should().NotContain("Permission").And.NotContain("dotnet").And.NotContain("Laptop on the ship");
    }

    [Test]
    public async Task The_host_must_prove_its_key_to_take_its_id()
    {
        var relay = new RelayServer(ListenScope.ThisComputer, 0);
        relay.Start();
        await using var _ = relay;
        var real = DeviceKeys.Create();
        var impostor = DeviceKeys.Create();

        // The impostor claims the real host's id, but can only prove its own key.
        var connector = new RelayConnector(new Uri($"ws://127.0.0.1:{relay.Port}/"), impostor, (_, _) => Task.CompletedTask,
            (address, ct) => PairingTests.WebSockets(new Uri(address.ToString().Replace(impostor.Id, real.Id)), ct));
        await connector.RunAsync(Soon);

        connector.Status.State.Should().Be(LinkState.Refused);
        relay.Hosts.Should().BeEmpty();
    }

    [Test]
    public async Task A_companion_for_a_host_that_is_not_there_is_closed()
    {
        var relay = new RelayServer(ListenScope.ThisComputer, 0);
        relay.Start();
        await using var _ = relay;

        await using var frames = await WebSocketFrameChannel.ConnectAsync(new Uri($"ws://127.0.0.1:{relay.Port}/to/nohost"), Soon);

        (await frames.ReceiveAsync(Soon)).Should().BeNull();
    }

    [Test]
    public async Task A_paired_companion_comes_back_through_the_relay_after_the_relay_drops()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        var hostKeys = DeviceKeys.Create();
        var (relay, server, connector, stop) = await Setup(engine, hostKeys);
        using var __ = stop;
        server.Pairing.Open();
        var me = new CompanionIdentity(DeviceKeys.Create(), "Phone", "Android");
        var host = await CompanionPairing.PairAsync(server.Invite([connector.CompanionAddress])!, me, PairingTests.WebSockets, Soon);
        var port = relay.Port;
        await relay.DisposeAsync();

        // A new relay on the same address; the host and the companion find it on their own.
        await using var again = new RelayServer(ListenScope.ThisComputer, port);
        again.Start();
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(100) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await foreach (var message in link.WatchAsync(0, cts.Token))
        {
            message.Should().BeOfType<BoardSnapshot>();
            break;
        }
    }
}
