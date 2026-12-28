using System.Collections.Immutable;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Pauses live on the host, so a session paused from any device is paused on every device.</summary>
public class SharedPausesTests
{
    private static readonly DeviceRef Phone = new("phone-1", "Phone");

    [Test]
    public async Task A_pause_from_a_phone_puts_the_card_in_Paused_on_the_host_and_keeps_it()
    {
        var store = new MemoryPauseStore();
        var engine = new HostEngine(new ListSource(), new FakeStarter()) { PauseStore = store };
        engine.Publish([Card("a", SessionStatus.NeedsYou) with { Wait = WaitKind.Question }, Card("b")]);

        var result = await engine.ExecuteAsync(Phone, new PauseCommand("a", "  the customer's answer "), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var card = engine.Cards.Single(c => c.Id == "a");
        card.Status.Should().Be(SessionStatus.Paused);
        card.Wait.Should().Be(WaitKind.None);
        card.PauseNote.Should().Be("the customer's answer");
        card.PausedAt.Should().NotBeNull();
        engine.Cards.Single(c => c.Id == "b").Status.Should().Be(SessionStatus.Working, "only the paused session moves");
        store.Saved.Should().ContainKey("a");
        ((InMemoryAuditLog)engine.Audit).Entries.Single().Line.Should().StartWith("Phone: Paused");
    }

    [Test]
    public async Task Resume_puts_the_card_back_in_its_own_column()
    {
        var store = new MemoryPauseStore();
        var engine = new HostEngine(new ListSource(), new FakeStarter()) { PauseStore = store };
        engine.Publish([Card("a", SessionStatus.ReadyToReview)]);
        await engine.ExecuteAsync(Phone, new PauseCommand("a"), CancellationToken.None);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ResumeCommand("a"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        engine.Cards.Single().Status.Should().Be(SessionStatus.ReadyToReview);
        engine.Cards.Single().IsPaused.Should().BeFalse();
        store.Saved.Should().BeEmpty();
        (await engine.ExecuteAsync(Phone, new ResumeCommand("a"), CancellationToken.None)).Message.Should().Be("That session isn't paused.");
    }

    [Test]
    public async Task New_work_after_the_pause_ends_it()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var card = Card("a");
        engine.Publish([card]);
        await engine.ExecuteAsync(Phone, new PauseCommand("a"), CancellationToken.None);
        engine.Cards.Single().Status.Should().Be(SessionStatus.Paused);

        engine.Publish([card with { LastPromptAt = DateTimeOffset.UtcNow.AddMinutes(1) }]);

        engine.Cards.Single().Status.Should().Be(SessionStatus.Working);
    }

    [Test]
    public async Task The_host_reads_its_pauses_when_it_starts()
    {
        var store = new MemoryPauseStore { Saved = SessionPauses.Empty.Add("a", new PauseEntry(Now, "design review")) };
        var engine = new HostEngine(new ListSource([Card("a"), Card("b")]), new FakeStarter()) { PauseStore = store };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        _ = engine.RunAsync(cts.Token);
        await WaitUntil(() => engine.Cards.Count == 2);

        engine.Cards.Single(c => c.Id == "a").Should().Match<SessionCard>(c => c.Status == SessionStatus.Paused && c.PauseNote == "design review");
        await cts.CancelAsync();
    }

    [Test]
    public async Task The_kill_switch_still_stops_a_paused_session_that_is_at_work()
    {
        var processes = new FakeProcesses(11);
        var engine = new HostEngine(new ListSource(), new FakeStarter(),
            new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), processes));
        engine.Publish([Card("a") with { ProcessId = 11 }]);
        await engine.ExecuteAsync(Phone, new PauseCommand("a"), CancellationToken.None);

        await engine.ExecuteAsync(Phone, new StopAllCommand(), CancellationToken.None);

        processes.Stopped.Should().Equal(11);
    }

    [Test]
    public async Task A_reply_to_a_paused_session_at_work_is_queued_like_any_other()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter(),
            new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), new FakeProcesses(11)));
        engine.Publish([Card("a") with { ProcessId = 11 }]);
        await engine.ExecuteAsync(Phone, new PauseCommand("a"), CancellationToken.None);

        var result = await engine.ExecuteAsync(Phone, new ReplyCommand("a", "Go on."), CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Message.Should().StartWith("Queued");
    }

    [Test]
    public async Task A_read_only_teammate_sees_the_pause_but_not_its_note_and_cannot_pause()
    {
        var engine = new HostEngine(new ListSource([Card("a")]), new FakeStarter());
        engine.Publish([Card("a")]);
        var teammate = new DeviceRef("t-1", "Teammate") { Access = DeviceAccess.ReadOnly };
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new PauseCommand("a", "a private note"), CancellationToken.None);

        var board = engine.ForViewer(teammate, engine.Snapshot()).Should().BeOfType<BoardSnapshot>().Subject;
        var details = await engine.GetDetailsAsync(teammate, "a", CancellationToken.None);

        board.Cards.Single().Status.Should().Be(SessionStatus.Paused);
        board.Cards.Single().PauseNote.Should().BeEmpty();
        details!.Card.PauseNote.Should().BeEmpty();
        engine.Cards.Single().PauseNote.Should().Be("a private note", "your own devices still see it");
        (await engine.ExecuteAsync(teammate, new ResumeCommand("a"), CancellationToken.None)).Succeeded.Should().BeFalse();
        engine.Cards.Single().IsPaused.Should().BeTrue();
    }

    [Test]
    public async Task A_pause_from_one_device_shows_on_another_with_the_note_masked()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Card("a", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded }]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, phone) = await PairingTests.Pair(server, "Phone");
        var (_, laptop) = await PairingTests.Pair(server, "Laptop");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var phoneLink = new RemoteHostLink(host, phone, PairingTests.WebSockets);
        await using var laptopLink = new RemoteHostLink(host, laptop, PairingTests.WebSockets);
        await using var phoneBoard = new LinkedSessionSource(phoneLink).WatchAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        await using var laptopBoard = new LinkedSessionSource(laptopLink).WatchAsync(cts.Token).GetAsyncEnumerator(cts.Token);
        (await phoneBoard.MoveNextAsync()).Should().BeTrue("the phone is connected");
        (await laptopBoard.MoveNextAsync()).Should().BeTrue();
        laptopBoard.Current.Single().Status.Should().Be(SessionStatus.NeedsYou);

        var result = await phoneLink.SendAsync(new PauseCommand("a", "the reply from Password=hunter2hunter2"), cts.Token);

        result.Succeeded.Should().BeTrue(result.Message);
        IReadOnlyList<SessionCard> seen = laptopBoard.Current;
        while (seen.Single().Status != SessionStatus.Paused)
        {
            (await laptopBoard.MoveNextAsync()).Should().BeTrue();
            seen = laptopBoard.Current;
        }

        seen.Single().PausedAt.Should().NotBeNull();
        seen.Single().PauseNote.Should().Contain("[hidden: password]").And.NotContain("hunter2");
        engine.Cards.Single().PauseNote.Should().Contain("hunter2", "the desktop itself sees what you typed");
    }

    private sealed class MemoryPauseStore : IPauseStore
    {
        public IImmutableDictionary<string, PauseEntry> Saved { get; set; } = SessionPauses.Empty;

        public ValueTask<IImmutableDictionary<string, PauseEntry>> LoadAsync(CancellationToken ct) => ValueTask.FromResult(Saved);

        public ValueTask SaveAsync(IImmutableDictionary<string, PauseEntry> pauses, CancellationToken ct)
        {
            Saved = pauses;
            return ValueTask.CompletedTask;
        }
    }
}
