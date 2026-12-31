using System.Text.Json;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// Go ahead and Stop here on a "needs you" notification: offered only when the reply can reach the session, never
/// picking a Claude Desktop session up in a terminal, with the whole question, and gone once the session no longer waits.
/// </summary>
public class NotificationReplyTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 31, 9, 0, 0, TimeSpan.Zero);

    // A command that is never there: should a reply ever try to start the agent, it fails instead of opening a terminal.
    private static ClaudeCodeLauncher NoLauncher() => new("no-such-agent-command-for-tests");

    private static HookCall Stop(string session = "s1") => new("Stop", session, "/code/shop");

    /// <summary>A session started in Claude Desktop that waits for you there.</summary>
    private static SessionCard DesktopCard(int pid = 42, string folder = "/code/shop") =>
        Card("s1", SessionStatus.NeedsYou) with
        {
            Wait = WaitKind.TurnEnded,
            Origin = SessionCard.DesktopOrigin,
            DesktopSessionId = pid > 0 ? "local_0b1c2d3e" : "",
            ProcessId = pid,
            Folder = folder,
        };

    /// <summary>A session started in a terminal that waits for you.</summary>
    private static SessionCard TerminalCard(int pid = 42, string folder = "/code/shop") =>
        Card("s1", SessionStatus.NeedsYou) with { Wait = WaitKind.Question, Origin = "cli", ProcessId = pid, Folder = folder };

    private static DeckNotification NotificationFor(SessionCard card, bool canOpen = true)
    {
        var planner = new NotificationPlanner(SecretMasker.Default, new ManualTime()) { Zone = TimeZoneInfo.Utc };
        planner.OnBoard([card with { Status = SessionStatus.Working, Wait = WaitKind.None }]);
        var stack = new NotificationStack(new ManualTime()) { CanOpenSessions = canOpen };
        stack.Follow([card]);
        stack.Add(planner.OnBoard([card]));
        return stack.Shown.Should().ContainSingle().Subject;
    }

    [Test]
    public async Task A_session_open_in_Claude_Desktop_without_the_hooks_offers_Claude_Desktop_and_sends_nothing()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, NoLauncher(), new FakeProcesses(running: [42]));
        var card = DesktopCard();

        control.ReachOf(card).Should().Be(ReplyReach.None);
        var shown = NotificationFor(card with { Reach = control.ReachOf(card) });
        shown.CanReply.Should().BeFalse("Go ahead and Stop here would never arrive");
        shown.CanOpenInDesktop.Should().BeTrue();
        shown.ReplyNote.Should().Contain("Claude Desktop");
        shown.CanOpen.Should().BeTrue("the card can always be opened");

        var result = await control.ReplyAsync(card, "Yes, go ahead.", CancellationToken.None);
        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(ClaudeCodeControl.AnswerInDesktop);
        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty("nothing was kept to turn up later");
    }

    [Test]
    public async Task A_session_open_in_Claude_Desktop_that_the_hooks_hold_takes_the_reply()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var control = new ClaudeCodeControl(broker, NoLauncher(), new FakeProcesses(running: [42]));
        var card = DesktopCard();
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1"));

        control.ReachOf(card).Should().Be(ReplyReach.Delivers);
        var shown = NotificationFor(card with { Reach = control.ReachOf(card) });
        shown.CanReply.Should().BeTrue();
        shown.CanOpenInDesktop.Should().BeFalse("the reply reaches it from here");

        (await control.ReplyAsync(card, "Yes, go ahead.", CancellationToken.None)).Succeeded.Should().BeTrue();
        (await stop).Should().Contain("Yes, go ahead.");
    }

    [Test]
    public async Task An_ended_Claude_Desktop_session_is_never_resumed_in_a_terminal()
    {
        var folder = Directory.CreateTempSubdirectory("deck-reply-").FullName;
        try
        {
            var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), NoLauncher(), new FakeProcesses());
            var card = DesktopCard(pid: 0, folder: folder);

            control.ReachOf(card).Should().Be(ReplyReach.None);
            NotificationFor(card with { Reach = ReplyReach.None }).Should().Match<DeckNotification>(n => !n.CanReply && n.CanOpenInDesktop);

            // Every reply route: a notification's quick reply and the details' reply box send the same command.
            var result = await control.ReplyAsync(card, "Stop here for now, and sum up where things stand.", CancellationToken.None);
            result.Succeeded.Should().BeFalse();
            result.Message.Should().Be(ClaudeCodeControl.AnswerInDesktop, "it was not picked up anywhere");
            (card with { Reach = control.ReachOf(card) }).AnswersInDesktopOnly.Should().BeTrue("the details offer Claude Desktop instead of the reply box");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task An_ended_terminal_session_is_still_picked_up_again_with_the_reply()
    {
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), NoLauncher(), new FakeProcesses());
        var card = TerminalCard(pid: 0, folder: "/no/such/folder");

        control.ReachOf(card).Should().Be(ReplyReach.Resumes);
        var shown = NotificationFor(card with { Reach = ReplyReach.Resumes });
        shown.CanReply.Should().BeTrue();
        shown.CanOpenInDesktop.Should().BeFalse();
        (card with { Reach = ReplyReach.Resumes }).AnswersInDesktopOnly.Should().BeFalse();

        // The way it always was: resumed from its folder (here gone, so it says so instead of starting anything).
        var result = await control.ReplyAsync(card, "Yes, go ahead.", CancellationToken.None);
        result.Message.Should().Contain("can't be resumed");
    }

    [Test]
    public void A_terminal_session_waiting_in_its_window_offers_no_quick_reply_and_no_Claude_Desktop()
    {
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), NoLauncher(), new FakeProcesses(running: [42]));
        var card = TerminalCard();

        control.ReachOf(card).Should().Be(ReplyReach.None);
        var shown = NotificationFor(card with { Reach = ReplyReach.None });
        shown.CanReply.Should().BeFalse();
        shown.CanOpenInDesktop.Should().BeFalse("it isn't Claude Desktop's");
        shown.ReplyNote.Should().Contain("where it runs");
    }

    [Test]
    public void A_companion_away_from_the_host_offers_no_Claude_Desktop_but_says_where_to_answer()
    {
        var shown = NotificationFor(DesktopCard(pid: 0), canOpen: false);

        shown.CanReply.Should().BeFalse();
        shown.CanOpenInDesktop.Should().BeFalse("only the desktop that runs the sessions can open them");
        shown.ReplyNote.Should().Contain("Claude Desktop");
    }

    [Test]
    public void A_notification_shows_the_whole_question()
    {
        var question = string.Join(" ", Enumerable.Repeat("Which of the two ways should the cache be warmed, and when?", 12));
        var card = TerminalCard() with { Reach = ReplyReach.Delivers, Detail = "Asks: Which of the two ways…", Question = question };

        NotificationFor(card).Body.Should().Be(question);
    }

    [Test]
    public void The_whole_question_is_read_from_the_transcript_and_a_very_long_one_says_where_it_was_cut()
    {
        var asked = new string('q', 200) + "?";
        var transcript = new TranscriptSummary { SessionId = "s1", LastAssistantText = "Done.", PendingTools = [new PendingTool("t1", "AskUserQuestion", asked)] };
        SessionRules.QuestionOf(SessionStatus.NeedsYou, WaitKind.Question, transcript).Should().Be(asked);
        SessionRules.QuestionOf(SessionStatus.Working, WaitKind.None, transcript).Should().BeEmpty();

        var report = new string('w', SessionRules.MaxQuestion + 50);
        var ended = new TranscriptSummary { SessionId = "s1", LastAssistantText = report };
        SessionRules.QuestionOf(SessionStatus.NeedsYou, WaitKind.TurnEnded, ended).Should().StartWith(new string('w', 100)).And.EndWith("open the card for the rest)");
    }

    [Test]
    public void A_notification_goes_once_its_session_no_longer_waits_or_its_process_ends()
    {
        var card = TerminalCard() with { Reach = ReplyReach.Delivers };
        var stack = new NotificationStack(new ManualTime());
        var planner = new NotificationPlanner(SecretMasker.Default, new ManualTime()) { Zone = TimeZoneInfo.Utc };
        planner.OnBoard([card with { Status = SessionStatus.Working, Wait = WaitKind.None }]);
        stack.Follow([card]);
        stack.Add(planner.OnBoard([card]));
        stack.Shown.Should().ContainSingle();

        // The hooks no longer hold it: the buttons go, the notification stays.
        stack.Follow([card with { Reach = ReplyReach.None }]);
        stack.Shown.Should().ContainSingle().Which.CanReply.Should().BeFalse();
        stack.Follow([card]);
        stack.Shown.Single().CanReply.Should().BeTrue();

        // Its process ended: gone.
        stack.Follow([card with { ProcessId = 0, Reach = ReplyReach.Resumes }]);
        stack.Shown.Should().BeEmpty();

        // Answered somewhere else, or the session is gone: gone too.
        stack.Follow([card]);
        stack.Add([new DeckNotification("needs:s1", NotificationKind.NeedsYou, "Task s1 asks you", "Which?", At, "s1", ProcessId: 42)]);
        stack.Shown.Should().ContainSingle();
        stack.Follow([card with { Status = SessionStatus.Working, Wait = WaitKind.None }]);
        stack.Shown.Should().BeEmpty();
        stack.Add([new DeckNotification("needs:s1", NotificationKind.NeedsYou, "Task s1 asks you", "Which?", At, "s1", ProcessId: 42)]);
        stack.Shown.Should().BeEmpty("added after the session moved on, it is out of date at once");
        stack.Follow([]);
        stack.Shown.Should().BeEmpty();
    }

    [Test]
    public async Task An_old_notification_sends_nothing_when_its_button_is_pressed()
    {
        var waiting = TerminalCard() with { Folder = "/no/such/folder" };
        var source = new ListSource();
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var engine = new HostEngine(source, new FakeStarter(), new ClaudeCodeControl(broker, NoLauncher(), new FakeProcesses(running: [42, 43])));
        engine.Publish([waiting]);
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1") && engine.Cards.Single().Reach == ReplyReach.Delivers);

        // Answered somewhere else: the session is at work again.
        engine.Publish([waiting with { Status = SessionStatus.Working, Wait = WaitKind.None }]);
        var late = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReplyCommand("s1", "Yes, go ahead.", ForProcess: 42), CancellationToken.None);
        late.Succeeded.Should().BeFalse();
        late.Message.Should().Contain("nothing was sent");

        // Waiting again, but in a process started since the notification came.
        engine.Publish([waiting with { ProcessId = 43 }]);
        var restarted = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReplyCommand("s1", "Yes, go ahead.", ForProcess: 42), CancellationToken.None);
        restarted.Succeeded.Should().BeFalse();
        restarted.Message.Should().Contain("ended or started again");
        stop.IsCompleted.Should().BeFalse("neither reply reached the session");

        // The notification of now goes through.
        engine.Publish([waiting]);
        (await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReplyCommand("s1", "Yes, go ahead.", ForProcess: 42), CancellationToken.None)).Succeeded.Should().BeTrue();
        (await stop).Should().Contain("Yes, go ahead.");
    }

    [Test]
    public async Task The_host_tells_every_device_whether_a_reply_reaches_a_session_and_the_whole_question()
    {
        var broker = new HookBroker(TimeProvider.System);
        var engine = new HostEngine(new ListSource(), new FakeStarter(), new ClaudeCodeControl(broker, NoLauncher(), new FakeProcesses(running: [42])));
        var question = "Keep the old cache, or warm a new one on start?";
        var delta = engine.Publish([
            DesktopCard(pid: 0) with { Question = question },
            TerminalCard(pid: 0) with { Id = "s2" },
            Card("s3", SessionStatus.Working) with { Question = "Not sent while it works" },
        ])!;

        // As it travels to a companion on another machine, and back.
        var json = JsonSerializer.Serialize<HostMessage>(new BoardSnapshot(delta.Version, delta.Changed), ProtocolJson.Default.HostMessage);
        var cards = ((BoardSnapshot)JsonSerializer.Deserialize(json, ProtocolJson.Default.HostMessage)!).Cards.Select(c => c.ToCard()).ToList();
        cards[0].Should().Match<SessionCard>(c => c.Reach == ReplyReach.None && c.AnswersInDesktopOnly && c.Question == question);
        cards[1].Reach.Should().Be(ReplyReach.Resumes);
        cards[2].Question.Should().BeEmpty();
        json.Should().NotContain("Not sent while it works");

        // The hooks come to hold the desktop session: every device hears that a reply reaches it now.
        var changes = new List<BoardDelta>();
        engine.BoardChanged += (_, d) => changes.Add(d);
        broker.Away = true;
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => changes.Any(d => d.Changed.Any(c => c.Id == "s1" && c.Reach == ReplyReach.Delivers)));
        broker.Away = false;
        await stop;
    }

    [Test]
    public async Task A_sample_session_of_Claude_Desktop_that_has_ended_is_answered_there()
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var control = new SampleAgentControl(samples, time);
        var board = await samples.GetSessionsAsync(CancellationToken.None);

        control.ReachOf(board.Single(c => c.Id == "s3")).Should().Be(ReplyReach.None);
        control.ReachOf(board.Single(c => c.Id == "s2")).Should().Be(ReplyReach.Delivers);
        (await control.ReplyAsync(board.Single(c => c.Id == "s3"), "Yes", CancellationToken.None)).Succeeded.Should().BeFalse();
    }

    private static DeckNotification Needs(string id, DateTimeOffset at) =>
        new($"needs:{id}", NotificationKind.NeedsYou, $"Task {id} waits for you", "Go on?", at, id, Reach: ReplyReach.Delivers);

    /// <summary>Every session the notifications on screen stand for, once for each time it shows.</summary>
    private static List<string?> SessionsShown(NotificationStack stack) => [.. stack.Shown.SelectMany(n => n.Parts).Select(p => p.SessionId)];

    [Test]
    public void A_session_with_its_own_notification_is_left_out_of_the_folded_one()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);
        stack.Add([Needs("a", time.GetUtcNow())]);
        stack.Add([Needs("b", time.GetUtcNow())]);
        stack.Shown.Should().ContainSingle().Which.Title.Should().Be("2 sessions need you");

        // Later, a asks again on its own: its own notification, with its buttons, and the fold keeps only b.
        time.Advance(TimeSpan.FromMinutes(1));
        stack.Add([Needs("a", time.GetUtcNow())]);

        SessionsShown(stack).Should().BeEquivalentTo(["a", "b"]);
        stack.Shown.Should().Contain(n => n.SessionId == "a" && n.CanReply);
        stack.Shown.Should().NotContain(n => n.Count > 1, "a fold of one is just that one");
    }

    [Test]
    public void A_burst_that_takes_in_a_session_shown_on_its_own_shows_it_once()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);
        stack.Add([Needs("a", time.GetUtcNow())]);
        time.Advance(TimeSpan.FromMinutes(1));
        stack.Add([NotificationPlanner.Folded(NotificationKind.NeedsYou, [Needs("a", time.GetUtcNow()), Needs("c", time.GetUtcNow())])]);
        time.Advance(TimeSpan.FromSeconds(5));
        stack.Add([Needs("a", time.GetUtcNow()), Needs("d", time.GetUtcNow())]);

        SessionsShown(stack).Should().OnlyHaveUniqueItems().And.BeEquivalentTo(["a", "c", "d"]);
        stack.Shown.Should().ContainSingle().Which.Title.Should().Be("3 sessions need you");
    }

    [Test]
    public void A_folded_notification_drops_the_sessions_that_no_longer_wait()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);
        var a = TerminalCard() with { Id = "a", Reach = ReplyReach.Delivers };
        var b = a with { Id = "b" };
        stack.Follow([a, b]);
        stack.Add([Needs("a", time.GetUtcNow()), Needs("b", time.GetUtcNow())]);
        stack.Shown.Should().ContainSingle().Which.Count.Should().Be(2);

        stack.Follow([a with { Status = SessionStatus.Working, Wait = WaitKind.None }, b]);

        stack.Shown.Should().ContainSingle().Which.Should().Match<DeckNotification>(n => n.SessionId == "b" && n.CanReply);
    }
}
