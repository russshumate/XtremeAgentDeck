using System.Net;
using XtremeAgentDeck.Core.Remote;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Pairing a device with the host, and the host's network door.</summary>
public class PairingTests
{
    internal static CancellationToken Soon => new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token;

    internal static FrameConnector WebSockets => async (address, ct) => await WebSocketFrameChannel.ConnectAsync(address, ct);

    internal static async Task<HostServer> StartHost(HostEngine engine, TimeProvider? time = null)
    {
        var devices = await DeviceRegistry.LoadAsync(new InMemoryDeviceStore(), time ?? TimeProvider.System, CancellationToken.None);
        var server = new HostServer(engine, DeviceKeys.Create(), devices, new PairingWindow(time ?? TimeProvider.System), "Studio desktop");
        server.Start(ListenScope.ThisComputer, port: 0);
        return server;
    }

    internal static async Task<(PairedHost Host, CompanionIdentity Me)> Pair(HostServer server, string name = "Ana's laptop")
    {
        server.Pairing.Open();
        var me = new CompanionIdentity(DeviceKeys.Create(), name, "Windows");
        var invite = server.Invite(server.Addresses())!;
        return (await CompanionPairing.PairAsync(PairingInvite.Parse(invite.ToLink())!, me, WebSockets, Soon), me);
    }

    [Test]
    public void An_invite_survives_the_trip_through_a_link()
    {
        var key = Convert.ToBase64String(DeviceKeys.Create().PublicKey);
        var invite = new PairingInvite(["192.168.1.20:47615", "10.0.0.4:47615"], key, "K7QM-3XTP", "Studio desktop");

        var back = PairingInvite.Parse(invite.ToLink());

        invite.ToLink().Should().StartWith("agentdeck://pair?");
        back.Should().NotBeNull();
        back!.Addresses.Should().Equal(invite.Addresses);
        back.HostKey.Should().Be(key);
        back.Code.Should().Be("K7QM-3XTP");
        back.HostName.Should().Be("Studio desktop");
    }

    [TestCase("")]
    [TestCase("https://example.com/pair?a=x&c=K7QM3XTP")]
    [TestCase("agentdeck://pair?c=K7QM3XTP")]
    [TestCase("agentdeck://pair?a=1.2.3.4:1&c=SHORT")]
    [TestCase("agentdeck://pair?a=1.2.3.4:1&c=K7QM3XTP&k=bm90LWEta2V5")]
    public void Text_that_is_not_an_invite_is_refused(string text) =>
        PairingInvite.Parse(text).Should().BeNull();

    [Test]
    public void A_code_works_once_and_only_while_it_is_on_screen()
    {
        var time = new ManualTime();
        var window = new PairingWindow(time);
        var code = window.Open();

        window.TryUse(code.ToLowerInvariant()).Should().BeTrue();
        window.TryUse(code).Should().BeFalse();

        code = window.Open();
        time.Advance(PairingWindow.Lifetime + TimeSpan.FromSeconds(1));
        window.IsOpen.Should().BeFalse();
        window.TryUse(code).Should().BeFalse();
    }

    [Test]
    public void Wrong_tries_close_the_window()
    {
        var window = new PairingWindow(new ManualTime());
        window.Open();

        for (var i = 0; i < PairingWindow.MaxFailures; i++)
        {
            window.Fail();
        }

        window.IsOpen.Should().BeFalse();
        window.Code.Should().BeNull();
    }

    [Test]
    public async Task A_device_pairs_with_the_code_and_then_sees_the_board()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou)]);
        await using var server = await StartHost(engine);

        var (host, me) = await Pair(server);

        host.HostName.Should().Be("Studio desktop");
        host.HostKeyBytes.Should().Equal(server.PublicKey);
        server.Devices.Devices.Should().ContainSingle().Which.Name.Should().Be("Ana's laptop");
        server.Pairing.IsOpen.Should().BeFalse("the code is used up");

        await using var link = new RemoteHostLink(host, me, WebSockets);
        var board = new LinkedSessionSource(link);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await foreach (var cards in board.WatchAsync(cts.Token))
        {
            cards.Select(c => c.Id).Should().Equal("a", "b");
            break;
        }

        link.Status.IsConnected.Should().BeTrue();
        var details = await link.GetDetailsAsync("b", cts.Token);
        details!.Card.Status.Should().Be(SessionStatus.NeedsYou);
        server.Devices.Devices.Single().LastSeen.Should().NotBeNull();
    }

    [Test]
    public async Task A_paired_device_starts_a_session_on_the_host()
    {
        var starter = new FakeStarter();
        var engine = new HostEngine(new ListSource(), starter);
        await using var server = await StartHost(engine);
        var (host, me) = await Pair(server);
        await using var link = new RemoteHostLink(host, me, WebSockets);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var watch = link.WatchAsync(0, cts.Token).GetAsyncEnumerator(cts.Token);
        await watch.MoveNextAsync();

        var result = await new LinkedSessionStarter(link).StartAsync(new NewSessionRequest("/code/shop", "Show delivery dates"), cts.Token);

        result.Succeeded.Should().BeTrue();
        starter.Requests.Should().ContainSingle().Which.Repository.Should().Be("/code/shop");
    }

    [Test]
    public async Task Pairing_needs_the_window_open()
    {
        await using var server = await StartHost(new HostEngine(new ListSource(), new FakeStarter()));
        server.Pairing.Open();
        var invite = server.Invite(server.Addresses())!;
        server.Pairing.Close();

        await FluentActions.Awaiting(() => CompanionPairing.PairAsync(invite, new CompanionIdentity(DeviceKeys.Create(), "Phone", "Android"), WebSockets, Soon))
            .Should().ThrowAsync<HandshakeException>();
        server.Devices.Devices.Should().BeEmpty();
    }

    [Test]
    public async Task A_wrong_code_does_not_pair_and_counts_against_the_window()
    {
        await using var server = await StartHost(new HostEngine(new ListSource(), new FakeStarter()));
        server.Pairing.Open();
        var invite = server.Invite(server.Addresses())! with { Code = "AAAA-AAAA" };

        await FluentActions.Awaiting(() => CompanionPairing.PairAsync(invite, new CompanionIdentity(DeviceKeys.Create(), "Phone", "Android"), WebSockets, Soon))
            .Should().ThrowAsync<HandshakeException>();

        server.Devices.Devices.Should().BeEmpty();
        server.Pairing.IsOpen.Should().BeTrue("one wrong try is not enough to close it");
    }

    [Test]
    public async Task A_device_that_never_paired_is_refused_and_stops_trying()
    {
        await using var server = await StartHost(new HostEngine(new ListSource(), new FakeStarter()));
        var host = new PairedHost([.. server.Addresses()], Convert.ToBase64String(server.PublicKey), "Studio desktop", "x");
        await using var link = new RemoteHostLink(host, new CompanionIdentity(DeviceKeys.Create(), "Stranger", "Linux"), WebSockets);

        await foreach (var _ in link.WatchAsync(0, Soon))
        {
        }

        link.Status.State.Should().Be(LinkState.Refused);
        link.Status.Text.Should().Contain("doesn't know this device");
    }

    [Test]
    public async Task Anything_but_a_websocket_gets_a_not_found()
    {
        await using var server = await StartHost(new HostEngine(new ListSource(), new FakeStarter()));
        using var http = new HttpClient();

        var response = await http.GetAsync($"http://127.0.0.1:{server.Port}/", Soon);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [TestCase("127.0.0.1", true)]
    [TestCase("10.1.2.3", true)]
    [TestCase("172.20.0.5", true)]
    [TestCase("192.168.1.20", true)]
    [TestCase("172.32.0.1", false)]
    [TestCase("8.8.8.8", false)]
    [TestCase("100.64.0.1", false)]
    [TestCase("fe80::1", true)]
    [TestCase("2001:db8::1", false)]
    public void Only_local_addresses_count_as_the_local_network(string address, bool isPrivate) =>
        WebSocketListener.IsPrivate(IPAddress.Parse(address)).Should().Be(isPrivate);

    [Test]
    public async Task A_host_for_this_computer_only_turns_away_other_addresses()
    {
        await using var listener = new WebSocketListener(ListenScope.ThisComputer, 0);

        listener.IsAllowed(new IPEndPoint(IPAddress.Loopback, 5000)).Should().BeTrue();
        listener.IsAllowed(new IPEndPoint(IPAddress.Parse("192.168.1.20"), 5000)).Should().BeFalse();
        new WebSocketListener(ListenScope.LocalNetwork, 0).IsAllowed(new IPEndPoint(IPAddress.Parse("203.0.113.9"), 5000)).Should().BeFalse();
    }
}

/// <summary>A clock the test moves by hand.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>The list of paired devices, and revoking one.</summary>
public class RevokeTests
{
    [Test]
    public async Task Revoking_a_device_cuts_it_off_mid_session()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(50) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var messages = new List<HostMessage>();

        await foreach (var message in link.WatchAsync(0, cts.Token))
        {
            messages.Add(message);
            if (message is BoardSnapshot)
            {
                server.ConnectedDeviceIds.Should().ContainSingle();
                (await server.RevokeAsync(host.DeviceId, cts.Token)).Should().BeTrue();
            }
        }

        messages.OfType<HostNotice>().Should().ContainSingle().Which.Kind.Should().Be(HostNotice.Revoked);
        link.Status.State.Should().Be(LinkState.Refused);
        server.Devices.Devices.Should().BeEmpty();
        (await link.SendAsync(new StartCommand("/code/shop", "x"), cts.Token)).Succeeded.Should().BeFalse();
    }

    [Test]
    public async Task A_revoked_device_cannot_connect_again()
    {
        await using var server = await PairingTests.StartHost(new HostEngine(new ListSource(), new FakeStarter()));
        var (host, me) = await PairingTests.Pair(server);
        await server.RevokeAsync(host.DeviceId, CancellationToken.None);
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets);

        await foreach (var _ in link.WatchAsync(0, PairingTests.Soon))
        {
        }

        link.Status.State.Should().Be(LinkState.Refused);
        link.Connections.Should().Be(0);
    }

    [Test]
    public async Task Revoking_one_device_leaves_the_others_connected()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        await using var server = await PairingTests.StartHost(engine);
        var (laptop, laptopKeys) = await PairingTests.Pair(server, "Laptop");
        var (phone, _) = await PairingTests.Pair(server, "Phone");
        await using var link = new RemoteHostLink(laptop, laptopKeys, PairingTests.WebSockets);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var watch = link.WatchAsync(0, cts.Token).GetAsyncEnumerator(cts.Token);
        await watch.MoveNextAsync();

        await server.RevokeAsync(phone.DeviceId, cts.Token);
        engine.Publish([Card("a"), Card("b")]);

        do
        {
            (await watch.MoveNextAsync()).Should().BeTrue();
        }
        while (watch.Current is HostStatus or ApprovalsUpdate);

        watch.Current.Should().BeOfType<BoardDelta>();
        server.Devices.Devices.Select(d => d.Name).Should().Equal("Laptop");
    }

    [Test]
    public async Task Devices_are_kept_between_runs_with_when_they_were_last_seen()
    {
        var path = Path.Combine(Path.GetTempPath(), $"devices-{Guid.NewGuid():N}.json");
        try
        {
            var time = new ManualTime();
            var registry = await DeviceRegistry.LoadAsync(new JsonFileDeviceStore(path), time, CancellationToken.None);
            var key = DeviceKeys.Create().PublicKey;
            var device = await registry.AddAsync(key, "Ana's phone\n", "Android", CancellationToken.None);
            time.Advance(TimeSpan.FromHours(2));
            await registry.TouchAsync(device.Id, CancellationToken.None);

            var again = await DeviceRegistry.LoadAsync(new JsonFileDeviceStore(path), time, CancellationToken.None);

            var kept = again.Find(key)!;
            kept.Name.Should().Be("Ana's phone");
            kept.LastSeen.Should().Be(time.GetUtcNow());
            kept.PairedAt.Should().Be(time.GetUtcNow() - TimeSpan.FromHours(2));
            File.ReadAllText(path).Should().NotContain("private");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
