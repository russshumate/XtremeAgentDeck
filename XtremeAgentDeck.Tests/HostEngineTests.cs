using System.Collections.Immutable;
using System.Text;
using XtremeAgentDeck.Core.Remote;
using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Tests;

/// <summary>The host engine, the messages it sends, and the companion's copy of the board.</summary>
public class HostEngineTests
{
    internal static readonly DateTimeOffset Now = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    internal static SessionCard Card(string id, SessionStatus status = SessionStatus.Working, string detail = "", string project = "shop") =>
        new(id, $"Task {id}", project, $"feat/{id}", "Claude Code", status, detail, Now) { Folder = $"/code/{project}" };

    [Test]
    public void The_first_board_is_one_change_from_version_zero()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());

        var delta = engine.Publish([Card("a"), Card("b")]);

        delta!.FromVersion.Should().Be(0);
        delta.Version.Should().Be(1);
        delta.Changed.Select(c => c.Id).Should().Equal("a", "b");
        engine.Version.Should().Be(1);
    }

    [Test]
    public void A_change_carries_only_the_cards_that_changed_and_the_ones_gone()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a"), Card("b"), Card("c")]);

        var delta = engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou, "Permission: Bash")]);

        delta!.Changed.Should().ContainSingle().Which.Id.Should().Be("b");
        delta.Removed.Should().Equal("c");
        delta.FromVersion.Should().Be(1);
        delta.Version.Should().Be(2);
    }

    [Test]
    public void The_same_board_again_is_no_change()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);

        engine.Publish([Card("a")]).Should().BeNull();
        engine.Version.Should().Be(1);
    }

    [Test]
    public void The_replica_follows_snapshots_and_changes()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var replica = new BoardReplica();
        engine.Publish([Card("a"), Card("b")]);
        replica.Apply(engine.Snapshot()).Should().BeTrue();

        replica.Apply(engine.Publish([Card("b"), Card("c")])!).Should().BeTrue();
        replica.Apply(engine.Publish([Card("b", SessionStatus.Done), Card("c")])!).Should().BeTrue();

        replica.Version.Should().Be(3);
        replica.Cards.Select(c => (c.Id, c.Status)).Should().Equal(("b", SessionStatus.Done), ("c", SessionStatus.Working));
    }

    [Test]
    public void The_replica_refuses_a_change_with_a_gap()
    {
        var replica = new BoardReplica();
        replica.Apply(new BoardSnapshot(4, [CardData.From(Card("a"))]));

        replica.Apply(new BoardDelta(6, 7, [CardData.From(Card("z"))], [])).Should().BeFalse();

        replica.Version.Should().Be(4);
        replica.Cards.Select(c => c.Id).Should().Equal("a");
    }

    [Test]
    public void Messages_survive_the_trip_as_json()
    {
        var card = Card("a", SessionStatus.NeedsYou, "Asks: which database?") with { Wait = WaitKind.Question, FirstPrompt = "Add a cart" };
        HostMessage sent = new BoardDelta(3, 4, [CardData.From(card)], ["gone"]);

        var json = ProtocolCodec.Encode(sent);
        var back = (BoardDelta)ProtocolCodec.DecodeHost(json);

        Encoding.UTF8.GetString(json).Should().Contain("\"t\":\"delta\"").And.Contain("\"wait\":\"Question\"");
        back.Changed.Single().ToCard().Should().Be(card);
        back.Removed.Should().Equal("gone");
        back.Version.Should().Be(4);
    }

    [Test]
    public void Commands_survive_the_trip_as_json()
    {
        CompanionMessage sent = new CommandRequest(7, new ReplyCommand("s1", "Use Postgres"));

        var back = (CommandRequest)ProtocolCodec.DecodeCompanion(ProtocolCodec.Encode(sent));

        back.RequestId.Should().Be(7);
        back.Command.Should().Be(new ReplyCommand("s1", "Use Postgres"));
    }

    [Test]
    public void A_card_on_the_wire_carries_nothing_the_screen_works_out()
    {
        var json = Encoding.UTF8.GetString(ProtocolCodec.Encode(new BoardSnapshot(1, [CardData.From(Card("a"))])));

        json.Should().NotContain("ageText").And.NotContain("waitGlyph").And.NotContain("opacity");
    }

    [Test]
    public async Task A_companion_sees_the_board_and_each_change()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);
        var source = new LinkedSessionSource(new TestLink(engine, DeviceRef.ThisDesktop));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var boards = source.WatchAsync(cts.Token).GetAsyncEnumerator(cts.Token);

        (await boards.MoveNextAsync()).Should().BeTrue();
        boards.Current.Select(c => c.Id).Should().Equal("a");

        engine.Publish([Card("a"), Card("b", SessionStatus.NeedsYou)]);
        (await boards.MoveNextAsync()).Should().BeTrue();
        boards.Current.Select(c => (c.Id, c.Status)).Should().Equal(("a", SessionStatus.Working), ("b", SessionStatus.NeedsYou));

        await cts.CancelAsync();
        await boards.DisposeAsync();
    }

    [Test]
    public async Task The_engine_watches_its_source()
    {
        var source = new ListSource([Card("a")], [Card("a"), Card("b")]);
        var engine = new HostEngine(source, new FakeStarter());

        await engine.RunAsync(CancellationToken.None);

        engine.Cards.Select(c => c.Id).Should().Equal("a", "b");
        engine.Version.Should().Be(2);
    }

    [Test]
    public async Task A_companion_starts_a_session_on_the_host()
    {
        var starter = new FakeStarter();
        var engine = new HostEngine(new ListSource(), starter);

        var result = await new LinkedSessionStarter(new TestLink(engine, DeviceRef.ThisDesktop))
            .StartAsync(new NewSessionRequest("/code/shop", "Add a cart page"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        starter.Requests.Should().ContainSingle().Which.Task.Should().Be("Add a cart page");
    }

    [Test]
    public async Task A_command_for_a_session_the_host_lacks_fails()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReplyCommand("nope", "hi"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("isn't on the host");
    }

    [Test]
    public async Task Details_come_from_the_host()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a")]);

        var details = await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "a", CancellationToken.None);
        var missing = await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "z", CancellationToken.None);

        details!.Card.Id.Should().Be("a");
        missing.Should().BeNull();
    }
}

/// <summary>A source that yields each list it was given, then stops.</summary>
internal sealed class ListSource(params IReadOnlyList<SessionCard>[] boards) : ISessionSource
{
    public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
        ValueTask.FromResult(boards.LastOrDefault() ?? []);

    public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var board in boards)
        {
            await Task.Yield();
            yield return board;
        }
    }
}

/// <summary>Records what it was asked to start.</summary>
internal sealed class FakeStarter : ISessionStarter
{
    public List<NewSessionRequest> Requests { get; } = [];

    public bool IsSupported => true;

    public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        return ValueTask.FromResult(new NewSessionResult(true, $"Started on {Worktrees.BranchFor(request.Task)}"));
    }
}

/// <summary>A companion's link straight into an engine.</summary>
internal sealed class TestLink(HostEngine engine, DeviceRef device) : IHostLink
{
    public IAsyncEnumerable<HostMessage> WatchAsync(long sinceVersion, CancellationToken ct) => engine.WatchAsync(device, sinceVersion, ct);

    public ValueTask<SessionDetails?> GetDetailsAsync(string sessionId, CancellationToken ct) => engine.GetDetailsAsync(device, sessionId, ct);

    public ValueTask<CommandResult> SendAsync(HostCommand command, CancellationToken ct) => engine.ExecuteAsync(device, command, ct);
}
