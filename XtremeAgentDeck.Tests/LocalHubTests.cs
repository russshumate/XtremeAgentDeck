using System.Net.WebSockets;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>A Deck and a Hub on the same machine, in separate processes as far as either can tell: no pairing, but a secret.</summary>
public class LocalHubTests
{
    private string _folder = "";

    private string InfoPath => Path.Combine(_folder, "hub.json");

    private static CancellationTokenSource Soon() => new(TimeSpan.FromSeconds(20));

    [SetUp]
    public void SetUp() => _folder = Directory.CreateTempSubdirectory("local-hub-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_folder, recursive: true);

    private static HostEngine Engine(params SessionCard[] cards)
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish(cards);
        return engine;
    }

    private LocalHubEndpoint StartHub(HostEngine engine, int protocol = ProtocolVersion.Current)
    {
        var hub = new LocalHubEndpoint(engine, "Desk") { Protocol = protocol };
        hub.Start(InfoPath);
        return hub;
    }

    private LocalHubLink Deck(int protocol = ProtocolVersion.Current) =>
        new(InfoPath) { Protocol = protocol, FirstRetryDelay = TimeSpan.FromMilliseconds(20), MaxRetryDelay = TimeSpan.FromMilliseconds(100) };

    /// <summary>Keeps a board running, as the app does, and gives the last cards it showed.</summary>
    private static Func<IReadOnlyList<SessionCard>> Watch(IHostLink link, CancellationToken ct)
    {
        IReadOnlyList<SessionCard> last = [];
        _ = Task.Run(async () =>
        {
            await foreach (var cards in new LinkedSessionSource(link).WatchAsync(ct))
            {
                last = cards;
            }
        }, ct);
        return () => last;
    }

    [Test]
    public async Task A_deck_shows_the_board_without_pairing_and_answers_a_session()
    {
        using var cts = Soon();
        var processes = new FakeProcesses(11);
        var engine = new HostEngine(new ListSource(), new FakeStarter(),
            new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), processes));
        engine.Publish([Card("a") with { ProcessId = 11 }]);
        await using var hub = StartHub(engine);
        await using var deck = Deck();
        var board = Watch(deck, cts.Token);
        await WaitUntil(() => board().Count == 1);

        var reply = await deck.SendAsync(new ReplyCommand("a", "Go on."), cts.Token);
        var details = await deck.GetDetailsAsync("a", cts.Token);

        deck.Status.IsConnected.Should().BeTrue();
        reply.Succeeded.Should().BeTrue(reply.Message);
        details!.Card.Id.Should().Be("a");
        ((InMemoryAuditLog)engine.Audit).Entries.Single().DeviceId.Should().Be("local", "it is this desktop, not a paired device");
    }

    [Test]
    public async Task The_deck_on_this_machine_sees_text_unmasked()
    {
        using var cts = Soon();
        await using var hub = StartHub(Engine(Card("a", detail: "Password=hunter2hunter2")));
        await using var deck = Deck();
        var board = Watch(deck, cts.Token);

        await WaitUntil(() => board().Count == 1);

        board().Single().Detail.Should().Be("Password=hunter2hunter2");
    }

    [Test]
    public async Task A_deck_opened_first_waits_for_the_hub()
    {
        using var cts = Soon();
        await using var deck = Deck();
        var board = Watch(deck, cts.Token);
        await WaitUntil(() => deck.Status.State == LinkState.Offline);
        deck.Status.Text.Should().StartWith("The Hub isn't running");
        (await deck.SendAsync(new ReplyCommand("a", "Hello"), cts.Token)).Succeeded.Should().BeFalse();

        await using var hub = StartHub(Engine(Card("a")));

        await WaitUntil(() => board().Count == 1);
    }

    [Test]
    public async Task After_a_restart_the_deck_gets_the_new_board_even_at_the_same_version()
    {
        using var cts = Soon();
        await using var deck = Deck();
        var first = StartHub(Engine(Card("old-1"), Card("old-2")));
        var board = Watch(deck, cts.Token);
        await WaitUntil(() => board().Count == 2);
        await first.DisposeAsync();
        await WaitUntil(() => deck.Status.State == LinkState.Offline);

        // Both runs are at version 1: asking only for what changed since 1 would get nothing.
        await using var second = StartHub(Engine(Card("new")));

        await WaitUntil(() => board().Any(c => c.Id == "new"));
        board().Select(c => c.Id).Should().Equal("new");
        deck.Connections.Should().Be(2);
    }

    [Test]
    public async Task A_reconnect_to_the_same_run_asks_only_for_what_it_missed()
    {
        using var cts = Soon();
        var engine = Engine(Card("a"), Card("b"));
        await using var deck = Deck();
        var first = StartHub(engine);
        var updates = new System.Collections.Concurrent.ConcurrentQueue<BoardUpdate>();
        _ = Task.Run(async () =>
        {
            await foreach (var message in deck.WatchAsync(0, cts.Token))
            {
                if (message is BoardUpdate update)
                {
                    updates.Enqueue(update);
                }
            }
        }, cts.Token);
        await WaitUntil(() => updates.Count == 1);
        await first.DisposeAsync();
        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou)]);

        await using var second = StartHub(engine);
        await WaitUntil(() => updates.Count == 2);

        updates.Last().Should().BeOfType<BoardDelta>().Which.Changed.Single().Id.Should().Be("b");
    }

    [Test]
    public async Task Without_the_secret_nothing_gets_in()
    {
        using var cts = Soon();
        await using var hub = StartHub(Engine(Card("a")));
        var info = LocalHubInfo.Read(InfoPath)!;
        var address = new Uri($"ws://127.0.0.1:{info.Port}/deck");
        var key = Convert.FromBase64String(info.HubKey);

        // A wrong secret: the handshake doesn't check out on the caller's side.
        await using (var frames = await WebSocketFrameChannel.ConnectAsync(address, cts.Token))
        {
            await FluentActions.Awaiting(() => SecureChannel.ConnectForPairingAsync(frames, DeviceKeys.Create(), key, new string('A', 48), cts.Token))
                .Should().ThrowAsync<HandshakeException>();
        }

        // No secret at all, as a paired device would.
        await using (var frames = await WebSocketFrameChannel.ConnectAsync(address, cts.Token))
        {
            await FluentActions.Awaiting(() => SecureChannel.ConnectAsync(frames, DeviceKeys.Create(), key, cts.Token))
                .Should().ThrowAsync<HandshakeException>();
        }

        // Plain messages, as a web page could send: the door closes without a word.
        await using (var frames = await WebSocketFrameChannel.ConnectAsync(address, cts.Token))
        {
            await frames.SendAsync(ProtocolCodec.Encode(new Introduce("Page", "")), cts.Token);
            (await frames.ReceiveAsync(cts.Token)).Should().BeNull();
        }
    }

    [Test]
    public async Task A_caller_that_ignores_the_failed_handshake_still_gets_nothing()
    {
        using var cts = Soon();
        await using var hub = StartHub(Engine(Card("a")));
        var info = LocalHubInfo.Read(InfoPath)!;
        await using var frames = await WebSocketFrameChannel.ConnectAsync(new Uri($"ws://127.0.0.1:{info.Port}/deck"), cts.Token);

        // A well-formed hello, then a message sealed with keys that can't be right.
        await frames.SendAsync((byte[])[1, 1, .. DeviceKeys.Create().PublicKey, .. DeviceKeys.Create().PublicKey], cts.Token);
        (await frames.ReceiveAsync(cts.Token)).Should().NotBeNull("the Hub answers the hello before it can tell");
        await frames.SendAsync(new byte[64], cts.Token);

        (await frames.ReceiveAsync(cts.Token)).Should().BeNull();
    }

    [Test]
    public async Task Something_else_on_the_hubs_old_port_is_not_taken_for_the_hub()
    {
        using var cts = Soon();
        await using (StartHub(Engine(Card("real"))))
        {
            File.Copy(InfoPath, InfoPath + ".left");
        }

        // Another program answers, with a key and a secret of its own, where the file says the Hub was.
        await using var other = new LocalHubEndpoint(Engine(Card("fake")), "Other");
        other.Start(Path.Combine(_folder, "other.json"));
        (LocalHubInfo.Read(InfoPath + ".left")! with { Port = other.Port }).Write(InfoPath);
        await using var deck = Deck();
        var board = Watch(deck, cts.Token);

        await WaitUntil(() => deck.Status.State == LinkState.Offline);

        deck.Connections.Should().Be(0);
        board().Should().BeEmpty();
    }

    [TestCase(1, 2, "This app is an older version")]
    [TestCase(2, 1, "The Hub is an older version")]
    public async Task Versions_that_do_not_match_say_which_side_to_update_and_recover(int deckVersion, int hubVersion, string says)
    {
        using var cts = Soon();
        await using var deck = Deck(deckVersion);
        var wrong = StartHub(Engine(Card("a")), hubVersion);
        var board = Watch(deck, cts.Token);
        await WaitUntil(() => deck.Status.State == LinkState.Refused);
        deck.Status.Text.Should().StartWith(says);
        board().Should().BeEmpty();
        await wrong.DisposeAsync();

        await using var right = StartHub(Engine(Card("a")), deckVersion);

        await WaitUntil(() => board().Count == 1);
        deck.Status.IsConnected.Should().BeTrue();
    }

    [Test]
    public async Task The_file_is_private_and_goes_away_with_the_hub()
    {
        var hub = StartHub(Engine());

        if (OperatingSystem.IsWindows())
        {
            var security = new FileInfo(InfoPath).GetAccessControl();
            security.AreAccessRulesProtected.Should().BeTrue("nothing is inherited from the folder");
            var rules = security.GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
            using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            rules.Count.Should().Be(1);
            rules[0]!.IdentityReference.Should().Be(me.User);
        }
        else
        {
            File.GetUnixFileMode(InfoPath).Should().Be(UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        Directory.GetFiles(_folder).Should().Equal(InfoPath);
        LocalHubInfo.Read(InfoPath)!.ToString().Should().NotContain(LocalHubInfo.Read(InfoPath)!.Secret);
        await hub.DisposeAsync();
        File.Exists(InfoPath).Should().BeFalse();
    }

    [Test]
    public async Task A_hub_that_stops_late_leaves_the_file_of_the_one_after_it()
    {
        var old = StartHub(Engine());
        await using var next = StartHub(Engine());

        await old.DisposeAsync();

        LocalHubInfo.Read(InfoPath)!.Port.Should().Be(next.Port);
    }

    [TestCase("")]
    [TestCase("{")]
    [TestCase("{}")]
    [TestCase("{\"port\":99999,\"hubKey\":\"a\",\"secret\":\"b\"}")]
    public void A_damaged_file_reads_as_no_hub(string text)
    {
        File.WriteAllText(InfoPath, text);

        LocalHubInfo.Read(InfoPath).Should().BeNull();
    }
}
