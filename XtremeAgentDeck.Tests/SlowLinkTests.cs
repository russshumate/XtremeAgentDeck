using System.Text;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Working over slow and unreliable connections: small changes, catching up, coming back after dropouts.</summary>
public class SlowLinkTests
{
    private static CancellationToken Soon => new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token;

    [Test]
    public void A_companion_that_missed_changes_gets_only_those()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a"), Card("b"), Card("c")]);
        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou), Card("c")]);
        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou), Card("d")]);

        var update = (BoardDelta)engine.ChangesSince(1)!;

        update.FromVersion.Should().Be(1);
        update.Version.Should().Be(3);
        update.Changed.Select(c => c.Id).Should().Equal("b", "d");
        update.Removed.Should().Equal("c");
    }

    [Test]
    public void An_up_to_date_companion_gets_nothing_and_a_new_one_the_whole_board()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);

        engine.ChangesSince(1).Should().BeNull();
        engine.ChangesSince(0).Should().BeOfType<BoardSnapshot>();
        engine.ChangesSince(99).Should().BeOfType<BoardSnapshot>("a companion from another run of the host starts over");
    }

    [Test]
    public void A_companion_older_than_the_host_remembers_gets_the_whole_board()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter()) { RemovedKept = 2 };
        engine.Publish([Card("a"), Card("b"), Card("c"), Card("d")]);
        engine.Publish([Card("d")]);

        engine.ChangesSince(1).Should().BeOfType<BoardSnapshot>();
        engine.ChangesSince(2).Should().BeNull();
    }

    [Test]
    public void Catching_up_from_any_version_gives_the_same_board()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var random = new Random(7);
        var boards = new List<BoardReplica>();
        for (var v = 0; v < 60; v++)
        {
            var cards = Enumerable.Range(0, 12).Where(_ => random.Next(3) > 0)
                .Select(i => Card($"c{i}", (SessionStatus)random.Next(4))).ToList();
            engine.Publish(cards);
            var replica = new BoardReplica();
            replica.Apply(engine.Snapshot());
            boards.Add(replica);
        }

        for (var from = 0; from < boards.Count; from += 7)
        {
            var replica = boards[from];
            if (engine.ChangesSince(replica.Version) is { } update)
            {
                replica.Apply(update).Should().BeTrue();
            }

            replica.Cards.OrderBy(c => c.Id).Should().Equal(engine.Cards.OrderBy(c => c.Id));
        }
    }

    [Test]
    public async Task A_slow_companion_gets_one_folded_change_not_a_queue()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var watch = engine.WatchAsync(new DeviceRef("p", "Phone"), 0, cts.Token).GetAsyncEnumerator(cts.Token);
        await watch.MoveNextAsync();

        // Twenty changes while the companion isn't reading.
        for (var i = 0; i < 20; i++)
        {
            engine.Publish([Card("a", detail: $"step {i}")]);
        }

        do
        {
            await watch.MoveNextAsync();
        }
        while (watch.Current is HostStatus or ApprovalsUpdate);

        var delta = (BoardDelta)watch.Current;
        delta.FromVersion.Should().Be(1);
        delta.Version.Should().Be(21);
        delta.Changed.Single().Detail.Should().Be("step 19");
    }

    [Test]
    public void A_change_to_one_card_is_a_small_message()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var cards = Enumerable.Range(0, 60).Select(i => Card($"s{i}", detail: $"Working on part {i} of the task")).ToList();
        engine.Publish(cards);
        cards[5] = cards[5] with { Detail = "Running the tests" };

        var whole = ProtocolCodec.Encode(engine.Snapshot()).Length;
        var change = ProtocolCodec.Encode(engine.Publish(cards)!).Length;

        change.Should().BeLessThan(whole / 20);
        change.Should().BeLessThan(400);
    }

    [Test]
    public async Task A_companion_on_a_flaky_link_ends_up_with_the_host_board()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);

        // Every connection is slow, and dies after a few frames.
        var random = new Random(11);
        FrameConnector flaky = async (address, ct) =>
            new FlakyChannel(await WebSocketFrameChannel.ConnectAsync(address, ct), random.Next(3, 8), TimeSpan.FromMilliseconds(30));
        await using var link = new RemoteHostLink(host, me, flaky) { FirstRetryDelay = TimeSpan.FromMilliseconds(20), MaxRetryDelay = TimeSpan.FromMilliseconds(100) };
        var board = new LinkedSessionSource(link);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var changes = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++)
            {
                engine.Publish([Card("a", detail: $"step {i}"), .. Enumerable.Range(0, i % 7).Select(n => Card($"x{n}"))]);
                await Task.Delay(15, cts.Token);
            }
        }, cts.Token);

        IReadOnlyList<SessionCard> last = [];
        await foreach (var cards in board.WatchAsync(cts.Token))
        {
            last = cards;
            if (changes.IsCompleted && cards.OrderBy(c => c.Id).SequenceEqual(engine.Cards.OrderBy(c => c.Id)))
            {
                break;
            }
        }

        last.Single(c => c.Id == "a").Detail.Should().Be("step 39");
        link.Connections.Should().BeGreaterThan(1, "the link dropped and came back");
    }

    /// <summary>A connection that is slow, and drops after a number of frames.</summary>
    private sealed class FlakyChannel(IFrameChannel inner, int framesBeforeDrop, TimeSpan delay) : IFrameChannel
    {
        private int _frames;

        public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
        {
            await Task.Delay(delay, ct);
            await inner.SendAsync(frame, ct);
        }

        public async ValueTask<byte[]?> ReceiveAsync(CancellationToken ct)
        {
            if (Interlocked.Increment(ref _frames) > framesBeforeDrop)
            {
                await inner.DisposeAsync();
                return null;
            }

            await Task.Delay(delay, ct);
            return await inner.ReceiveAsync(ct);
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
