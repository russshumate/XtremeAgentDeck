using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Notifications you can act on, with quiet hours and grouping.</summary>
public class NotificationTests
{
    private static NotificationPlanner Planner(ManualTime? time = null) =>
        new(SecretMasker.Default, time ?? new ManualTime()) { Zone = TimeZoneInfo.Utc };

    [Test]
    public void What_was_there_on_connecting_does_not_notify()
    {
        var planner = Planner();

        planner.OnBoard([Card("a", SessionStatus.NeedsYou) with { Wait = WaitKind.Question }]).Should().BeEmpty();
        planner.OnApprovals([new Approval("x", "a", "shop", "Task a", "Bash", "dotnet test", "", Now, Urgency.Normal)]).Should().BeEmpty();
    }

    [Test]
    public void A_session_that_comes_to_need_you_notifies_once()
    {
        var planner = Planner();
        planner.OnBoard([Card("a")]);

        var first = planner.OnBoard([Card("a", SessionStatus.NeedsYou, "Asks: which database?") with { Wait = WaitKind.Question, Reach = ReplyReach.Delivers }]);
        var again = planner.OnBoard([Card("a", SessionStatus.NeedsYou, "Asks: which database?") with { Wait = WaitKind.Question }]);

        first.Should().ContainSingle().Which.Should().Match<DeckNotification>(n =>
            n.Kind == NotificationKind.NeedsYou && n.Title == "Task a asks you" && n.Body == "Asks: which database?" && n.CanReply);
        again.Should().BeEmpty();
    }

    [Test]
    public void Finished_and_failed_work_notifies()
    {
        var planner = Planner();
        planner.OnBoard([Card("a"), Card("b")]);

        var events = planner.OnBoard([Card("a", SessionStatus.ReadyToReview, "Pull request opened"), Card("b", SessionStatus.NeedsYou, "Error: the build failed")]);

        events.Select(e => e.Kind).Should().BeEquivalentTo([NotificationKind.Finished, NotificationKind.Failed]);
        events.Single(e => e.Kind == NotificationKind.Finished).Title.Should().Be("Task a is ready for a review");
    }

    [Test]
    public void A_new_approval_notifies_with_approve_and_deny()
    {
        var planner = Planner();
        planner.OnApprovals([]);

        var events = planner.OnApprovals([new Approval("x", "a", "shop", "Add a cart", "Bash", "git push origin main", "", Now, Urgency.High)]);

        var n = events.Single();
        n.Title.Should().Be("Add a cart wants to run Bash");
        n.Body.Should().Be("git push origin main");
        n.CanApprove.Should().BeTrue();
        n.ApprovalId.Should().Be("x");
    }

    [Test]
    public void A_burst_becomes_one_notification()
    {
        var planner = Planner();
        planner.OnBoard([Card("a"), Card("b"), Card("c")]);

        var events = planner.OnBoard([.. new[] { "a", "b", "c" }.Select(id => Card(id, SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded })]);

        events.Should().ContainSingle().Which.Should().Match<DeckNotification>(n => n.Count == 3 && n.Title == "3 sessions need you" && !n.CanReply);
    }

    [Test]
    public void Kinds_turned_off_and_quiet_hours_are_silent()
    {
        var time = new ManualTime(); // 09:00 UTC
        var planner = Planner(time);
        planner.OnBoard([Card("a"), Card("b")]);
        planner.Settings = new NotificationSettings(Finished: false, QuietHours: true, QuietFrom: 22 * 60, QuietTo: 7 * 60);

        planner.OnBoard([Card("a", SessionStatus.ReadyToArchive), Card("b")]).Should().BeEmpty("finished work is turned off");
        time.Advance(TimeSpan.FromHours(14)); // 23:00
        planner.OnBoard([Card("a", SessionStatus.ReadyToArchive), Card("b", SessionStatus.NeedsYou) with { Wait = WaitKind.Question }]).Should().BeEmpty("it is quiet hours");
    }

    [TestCase(22 * 60, 7 * 60, 23, true)]
    [TestCase(22 * 60, 7 * 60, 6, true)]
    [TestCase(22 * 60, 7 * 60, 12, false)]
    [TestCase(13 * 60, 14 * 60, 13, true)]
    public void Quiet_hours_can_run_past_midnight(int from, int to, int hour, bool quiet) =>
        new NotificationSettings(QuietHours: true, QuietFrom: from, QuietTo: to)
            .IsQuiet(new DateTimeOffset(2026, 12, 27, hour, 30, 0, TimeSpan.Zero), TimeZoneInfo.Utc).Should().Be(quiet);

    [Test]
    public void Notifications_carry_only_masked_text()
    {
        var planner = Planner();
        planner.OnApprovals([]);

        var n = planner.OnApprovals([new Approval("x", "a", "shop", "Deploy", "Bash", "curl -H 'Authorization: Bearer abcdefghijklmnop123456' https://example.com", "", Now, Urgency.High)]).Single();

        n.Body.Should().Contain("[hidden: token]").And.NotContain("abcdefghijklmnop123456");
    }

    [Test]
    public void Notifications_close_together_join_into_one()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);

        stack.Add([new DeckNotification("needs:a", NotificationKind.NeedsYou, "A waits", "", time.GetUtcNow(), "a")]);
        time.Advance(TimeSpan.FromSeconds(5));
        stack.Add([new DeckNotification("needs:b", NotificationKind.NeedsYou, "B waits", "", time.GetUtcNow(), "b")]);
        time.Advance(TimeSpan.FromMinutes(5));
        stack.Add([new DeckNotification("needs:c", NotificationKind.NeedsYou, "C waits", "", time.GetUtcNow(), "c")]);

        stack.Shown.Select(n => n.Title).Should().Equal("C waits", "2 sessions need you");
    }

    [Test]
    public void New_notifications_count_as_unseen_until_you_look_and_clear_all_empties_the_dock()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);
        stack.Add([new DeckNotification("finished:a", NotificationKind.Finished, "A done", "", time.GetUtcNow(), "a")]);
        time.Advance(TimeSpan.FromMinutes(5));
        stack.Add([new DeckNotification("failed:b", NotificationKind.Failed, "B failed", "", time.GetUtcNow(), "b")]);

        stack.Unseen.Should().Be(2);
        stack.MarkSeen();
        stack.Unseen.Should().Be(0);

        time.Advance(TimeSpan.FromMinutes(5));
        stack.Add([new DeckNotification("needs:c", NotificationKind.NeedsYou, "C waits", "", time.GetUtcNow(), "c")]);
        stack.Unseen.Should().Be(1);
        stack.Arrived.Should().Be(3);

        stack.Dismiss("needs:c");
        stack.Unseen.Should().Be(0, "a dismissed notification is no longer new");

        stack.Clear();
        stack.Shown.Should().BeEmpty();
    }

    [Test]
    public async Task The_notification_dock_keeps_its_edge_and_whether_it_is_open()
    {
        var store = new XtremeAgentDeck.Core.Settings.InMemorySettingsStore();
        var dock = (await store.LoadAsync(NotificationDockSettings.Section, new NotificationDockSettings(), CancellationToken.None));
        dock.Edge.Should().Be(NotificationDockSettings.Right);
        dock.Expanded.Should().BeTrue();

        await store.SaveAsync(NotificationDockSettings.Section, dock.Flipped() with { Expanded = false }, CancellationToken.None);
        var again = await store.LoadAsync(NotificationDockSettings.Section, new NotificationDockSettings(), CancellationToken.None);

        again.IsBottom.Should().BeTrue();
        again.Expanded.Should().BeFalse();
        again.Flipped().Edge.Should().Be(NotificationDockSettings.Right);
    }

    [Test]
    public void A_decided_approval_leaves_the_screen()
    {
        var time = new ManualTime();
        var stack = new NotificationStack(time);
        stack.Add([new DeckNotification("approval:x", NotificationKind.Approval, "Push", "", time.GetUtcNow(), "a", "x")]);

        stack.Keep(n => n.ApprovalId != "x");

        stack.Shown.Should().BeEmpty();
    }

    [Test]
    public async Task A_new_sample_permission_prompt_reaches_a_companion_as_a_notification_it_can_approve()
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var control = new SampleAgentControl(samples, TimeProvider.System) { NextAskAfter = TimeSpan.FromMilliseconds(50) };
        var engine = new HostEngine(samples, new FakeStarter(), control);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        _ = engine.RunAsync(cts.Token);
        await AnswerFromCompanionTests.WaitUntil(() => engine.Cards.Count > 0);
        var board = new LinkedSessionSource(new LocalHostLink(engine, new DeviceRef("p", "Phone")));
        var planner = new NotificationPlanner(SecretMasker.Default, time);
        var shown = new List<DeckNotification>();
        board.ApprovalsChanged += (_, list) => shown.AddRange(planner.OnApprovals(list));
        _ = Task.Run(async () =>
        {
            await foreach (var _ in board.WatchAsync(cts.Token))
            {
            }
        }, cts.Token);
        await AnswerFromCompanionTests.WaitUntil(() => board.Approvals.Count == 2);

        await board.Link.SendAsync(new DecideCommand("sample-s1", true), cts.Token);
        await AnswerFromCompanionTests.WaitUntil(() => shown.Any(n => n.Body.Contains("git commit")));
        var notification = shown.Single(n => n.Body.Contains("git commit"));
        var result = await board.Link.SendAsync(new DecideCommand(notification.ApprovalId!, true), cts.Token);

        result.Succeeded.Should().BeTrue();
        await AnswerFromCompanionTests.WaitUntil(() => engine.Cards.Single(c => c.Id == "s1").Status == SessionStatus.Working);
        await cts.CancelAsync();
    }
}
