using System.Text.Json;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Dashboard;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>The daily history the host keeps for the dashboard (XAD-85).</summary>
public class HistoryTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    private static HistoryRecorder Recorder(ManualTime time, IHistoryStore? store = null) => new(store ?? new InMemoryHistoryStore(), time, Utc);

    [Test]
    public void A_session_is_recorded_from_its_first_prompt_with_its_folder_branch_and_tickets()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        var card = Card("a") with { Title = "Fix DECK-7", LastPromptAt = time.GetUtcNow().AddMinutes(-30) };

        recorder.ObserveBoard([card]);

        var session = recorder.History.Session("a")!;
        session.StartedAt.Should().Be(time.GetUtcNow().AddMinutes(-30));
        session.Folder.Should().Be("/code/shop");
        session.Branch.Should().Be("feat/a");
        session.Tickets.Should().Equal("DECK-7");
        session.EndedAt.Should().BeNull();
        session.Ending.Should().Be(SessionEnding.Running);
    }

    [Test]
    public void Time_working_counts_per_day_and_per_column()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        recorder.ObserveBoard([Card("a")]);
        time.Advance(TimeSpan.FromMinutes(40));
        recorder.ObserveBoard([Card("a", SessionStatus.NeedsYou)]);
        time.Advance(TimeSpan.FromMinutes(10));
        recorder.ObserveBoard([Card("a")]);

        var session = recorder.History.Session("a")!;
        session.DayOf(new DateOnly(2026, 12, 27)).WorkingMinutes.Should().BeApproximately(40, 0.01);
        session.Columns.Single(c => c.Column == SessionStatus.Working).Minutes.Should().BeApproximately(40, 0.01);
        session.Columns.Single(c => c.Column == SessionStatus.NeedsYou).Minutes.Should().BeApproximately(10, 0.01);
    }

    [Test]
    public void A_wait_runs_from_when_the_agent_stopped_until_you_answer()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        var stopped = time.GetUtcNow().AddMinutes(-5);
        recorder.ObserveBoard([Card("a", SessionStatus.NeedsYou) with { LastActivity = stopped, Wait = WaitKind.Question }]);
        recorder.History.Session("a")!.Waits.Should().ContainSingle().Which.To.Should().BeNull("it still waits");

        time.Advance(TimeSpan.FromMinutes(20));
        recorder.ObserveBoard([Card("a")]);

        var wait = recorder.History.Session("a")!.Waits.Should().ContainSingle().Subject;
        wait.From.Should().Be(stopped);
        wait.Length(time.GetUtcNow()).Should().Be(TimeSpan.FromMinutes(25));
    }

    [Test]
    public void A_session_ends_merged_reviewed_or_abandoned()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        var merged = Card("m", SessionStatus.ReadyToArchive) with
        {
            Progress = new WorkProgress { PullRequest = new PullRequestInfo("o/shop", 4, "u", PullRequestState.Merged) { Checks = ChecksState.Passed } },
        };
        var reviewed = Card("r", SessionStatus.ReadyToArchive, "Done, nothing to merge");
        var abandoned = Card("x") with { IsArchived = true };

        recorder.ObserveBoard([merged, reviewed, abandoned]);

        recorder.History.Session("m")!.Ending.Should().Be(SessionEnding.Merged);
        recorder.History.Session("r")!.Ending.Should().Be(SessionEnding.Reviewed);
        recorder.History.Session("x")!.Ending.Should().Be(SessionEnding.Abandoned);
        recorder.History.Sessions.Should().OnlyContain(s => s.EndedAt == Now);
    }

    [Test]
    public void A_session_that_goes_back_to_work_is_running_again()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        recorder.ObserveBoard([Card("a", SessionStatus.ReadyToArchive)]);
        time.Advance(TimeSpan.FromHours(1));

        recorder.ObserveBoard([Card("a") with { LastActivity = time.GetUtcNow() }]);

        recorder.History.Session("a")!.EndedAt.Should().BeNull();
        recorder.History.Session("a")!.Ending.Should().Be(SessionEnding.Running);
    }

    [Test]
    public void A_session_that_leaves_the_board_ends_where_it_was_last_seen()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        recorder.ObserveBoard([Card("a", SessionStatus.ReadyToReview), Card("b")]);
        time.Advance(TimeSpan.FromHours(2));

        recorder.ObserveBoard([Card("b")]);

        var gone = recorder.History.Session("a")!;
        gone.EndedAt.Should().Be(Now);
        gone.Ending.Should().Be(SessionEnding.Reviewed, "it had finished its work");
    }

    [Test]
    public void Queued_work_is_not_a_session_yet()
    {
        var recorder = Recorder(new ManualTime());

        recorder.ObserveBoard([Card(QueuedWork.CardPrefix + "1")]);

        recorder.History.Sessions.Should().BeEmpty();
    }

    [Test]
    public void Cost_goes_to_the_day_it_was_spent()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        recorder.ObserveBoard([Card("a") with { Cost = 1.50m }]);
        time.Advance(TimeSpan.FromDays(1));
        recorder.ObserveBoard([Card("a") with { Cost = 2.25m }]);

        var session = recorder.History.Session("a")!;
        session.DayOf(new DateOnly(2026, 12, 27)).Cost.Should().Be(1.50m);
        session.DayOf(new DateOnly(2026, 12, 28)).Cost.Should().Be(0.75m);
        session.Cost.Should().Be(2.25m);
    }

    [Test]
    public void Cost_by_day_from_the_agent_tool_wins()
    {
        var time = new ManualTime();
        var recorder = new HistoryRecorder(new InMemoryHistoryStore(), time, Utc)
        {
            SpendOf = _ => new Dictionary<DateOnly, decimal> { [new(2026, 12, 25)] = 3m, [new(2026, 12, 26)] = 1.234m },
        };

        recorder.ObserveBoard([Card("a") with { Cost = 4.23m }]);

        recorder.History.Session("a")!.Days.Select(d => (d.Day.Day, d.Cost)).Should().Equal((25, 3m), (26, 1.23m));
    }

    [Test]
    public void A_pull_request_keeps_the_result_of_its_first_checks()
    {
        var time = new ManualTime();
        var recorder = Recorder(time);
        SessionCard With(ChecksState checks, PullRequestState state = PullRequestState.Open) => Card("a") with
        {
            Progress = new WorkProgress { PullRequest = new PullRequestInfo("o/shop", 9, "https://example.com/pr/9", state) { Checks = checks } },
        };

        recorder.ObserveBoard([With(ChecksState.Running)]);
        recorder.ObserveBoard([With(ChecksState.Failed)]);
        time.Advance(TimeSpan.FromHours(1));
        recorder.ObserveBoard([With(ChecksState.Passed, PullRequestState.Merged)]);

        var pr = recorder.History.PullRequests.Should().ContainSingle().Subject;
        pr.FirstChecks.Should().Be(ChecksState.Failed);
        pr.OpenedAt.Should().Be(Now);
        pr.MergedAt.Should().Be(Now.AddHours(1));
        pr.SessionId.Should().Be("a");
    }

    [Test]
    public void Tickets_keep_their_earliest_opening_and_their_latest_closing()
    {
        var recorder = Recorder(new ManualTime());
        recorder.ObserveTickets([new TicketFact("DECK-1", "One", "Jira", "DECK", Now.AddDays(-3))]);
        recorder.ObserveTickets([new TicketFact("DECK-1", "One", "Jira", "DECK", Now.AddDays(-2)) { ClosedAt = Now }]);

        var ticket = recorder.History.Tickets.Should().ContainSingle().Subject;
        ticket.OpenedAt.Should().Be(Now.AddDays(-3));
        ticket.ClosedAt.Should().Be(Now);

        recorder.ObserveTickets([ticket with { ClosedAt = null }]);
        recorder.History.Tickets.Single().IsOpen.Should().BeTrue("a reopened ticket is open again");
    }

    [Test]
    public void Work_counts_towards_its_scope()
    {
        var recorder = Recorder(new ManualTime());
        recorder.Scopes = [new BoardScope("Shop", ["/code/shop"], ["SHOP-"])];

        recorder.ObserveBoard([Card("a"), Card("b", project: "blog")]);
        recorder.ObserveTickets([new TicketFact("SHOP-3", "t", "Jira", "SHOP", Now), new TicketFact("BLOG-1", "t", "Jira", "BLOG", Now)]);

        recorder.History.Session("a")!.Project.Should().Be("Shop");
        recorder.History.Session("b")!.Project.Should().Be("blog");
        recorder.History.Tickets.Select(t => t.Project).Should().Equal("Shop", "BLOG");
    }

    [Test]
    public async Task A_backfill_dates_a_session_from_the_agent_tool()
    {
        var time = new ManualTime();
        var recorder = new HistoryRecorder(new InMemoryHistoryStore(), time, Utc)
        {
            StartOf = (_, _) => ValueTask.FromResult<DateTimeOffset?>(Now.AddHours(-6)),
        };
        recorder.ObserveBoard([Card("a")]);

        await recorder.FillStartsAsync([Card("a")], CancellationToken.None);

        recorder.History.Session("a")!.StartedAt.Should().Be(Now.AddHours(-6));
    }

    [Test]
    public async Task The_history_survives_a_restart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.json");
        try
        {
            var time = new ManualTime();
            var store = new JsonFileHistoryStore(path);
            var recorder = Recorder(time, store);
            recorder.ObserveBoard([Card("a", SessionStatus.NeedsYou) with { Cost = 2m }]);
            recorder.ObserveTickets([new TicketFact("DECK-1", "One", "Jira", "DECK", Now) { ClosedAt = Now.AddHours(1) }]);
            await recorder.SaveIfChangedAsync(CancellationToken.None);

            var again = Recorder(time, new JsonFileHistoryStore(path));
            await again.LoadAsync(CancellationToken.None);

            again.History.Session("a")!.Waits.Should().ContainSingle();
            again.History.Session("a")!.Cost.Should().Be(2m);
            again.History.Tickets.Single().ClosedAt.Should().Be(Now.AddHours(1));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task A_damaged_file_starts_the_history_again()
    {
        var path = Path.Combine(Path.GetTempPath(), $"history-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, "{ not json");
        try
        {
            (await new JsonFileHistoryStore(path).LoadAsync(CancellationToken.None)).IsEmpty.Should().BeTrue();
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void Old_finished_work_is_forgotten_but_open_work_stays()
    {
        var old = Now - DailyHistory.KeepFor - TimeSpan.FromDays(1);
        var history = new DailyHistory().WithTickets(
        [
            new TicketFact("A-1", "old", "Jira", "A", old.AddDays(-1)) { ClosedAt = old },
            new TicketFact("A-2", "open", "Jira", "A", old.AddDays(-1)),
        ]).WithSession(new SessionFact("s", "old", "p", old.AddHours(-1)) { EndedAt = old });

        var pruned = history.Pruned(Now);

        pruned.Tickets.Select(t => t.Key).Should().Equal("A-2");
        pruned.Sessions.Should().BeEmpty();
    }

    [Test]
    public void A_look_from_a_day_on_gets_what_was_open_then_and_everything_since()
    {
        var history = new DailyHistory().WithTickets(
        [
            new TicketFact("A-1", "closed before", "Jira", "A", Now.AddDays(-20)) { ClosedAt = Now.AddDays(-10) },
            new TicketFact("A-2", "open across", "Jira", "A", Now.AddDays(-20)),
            new TicketFact("A-3", "closed after", "Jira", "A", Now.AddDays(-20)) { ClosedAt = Now.AddDays(-1) },
        ]);

        history.Since(Now.AddDays(-7)).Tickets.Select(t => t.Key).Should().Equal("A-2", "A-3");
    }

    [Test]
    public void Days_are_cut_at_midnight()
    {
        var parts = HistoryDays.Split(new DateTimeOffset(2026, 12, 27, 23, 30, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 28, 1, 0, 0, TimeSpan.Zero), Utc).ToList();

        parts.Should().Equal((new DateOnly(2026, 12, 27), 30.0), (new DateOnly(2026, 12, 28), 60.0));
    }

    // ── Through the host ──────────────────────────────────────────────────────

    private static (HostEngine Engine, HistoryRecorder Recorder) Host()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        var recorder = Recorder(new ManualTime());
        engine.History = recorder;
        recorder.ObserveBoard([Card("a") with { Title = "Use " + SampleSecrets.GitHubToken }, Card("b", project: "relay") with { Folder = "~/code/agent-deck-relay" }]);
        return (engine, recorder);
    }

    [Test]
    public async Task This_desktop_reads_the_history_through_its_link()
    {
        var (engine, _) = Host();

        var history = await new LocalHostLink(engine).GetHistoryAsync(Now.AddDays(-7), CancellationToken.None);

        history!.Sessions.Should().HaveCount(2);
        history.Session("a")!.Title.Should().Contain(SampleSecrets.GitHubToken, "this desktop sees its own sessions as they are");
    }

    [Test]
    public async Task Another_device_gets_the_history_masked()
    {
        var (engine, _) = Host();

        var history = await engine.GetHistoryAsync(new DeviceRef("p", "Phone"), Now.AddDays(-7), CancellationToken.None);

        history!.Session("a")!.Title.Should().NotContain(SampleSecrets.GitHubToken);
    }

    [Test]
    public async Task A_read_only_device_gets_only_the_shared_part_and_the_look_is_logged()
    {
        var (engine, _) = Host();
        var viewer = new DeviceRef("v", "Kim's laptop") { Access = DeviceAccess.ReadOnly, Shares = new BoardScope("Relay", ["~/code/agent-deck-relay"], []) };

        var history = await engine.GetHistoryAsync(viewer, Now.AddDays(-7), CancellationToken.None);

        history!.Sessions.Select(s => s.Id).Should().Equal("b");
        (await engine.Audit.RecentAsync(10, CancellationToken.None)).Should().Contain(e => e.Action == "Viewed the dashboard");
    }

    [Test]
    public async Task A_host_that_keeps_no_history_says_so()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());

        (await new LocalHostLink(engine).GetHistoryAsync(Now, CancellationToken.None)).Should().BeNull();
        (await new DeferredHostLink().GetHistoryAsync(Now, CancellationToken.None)).Should().BeNull("no host yet");
    }

    [Test]
    public void The_history_travels_in_the_protocol()
    {
        var (engine, recorder) = Host();
        recorder.ObserveTickets([new TicketFact("DECK-1", "One", "Jira", "DECK", Now) { ClosedAt = Now.AddHours(2) }]);

        var bytes = ProtocolCodec.Encode(new HistoryReply(7, recorder.History));
        var back = (HistoryReply)ProtocolCodec.DecodeHost(bytes);

        back.RequestId.Should().Be(7);
        back.History!.Tickets.Single().ClosedAt.Should().Be(Now.AddHours(2));
        back.History.Sessions.Should().HaveCount(2);
        ((HistoryRequest)ProtocolCodec.DecodeCompanion(ProtocolCodec.Encode(new HistoryRequest(3, Now)))).From.Should().Be(Now);
    }

    [Test]
    public async Task A_paired_device_asks_the_host_for_the_history()
    {
        var (engine, _) = Host();
        engine.Publish([Card("a")]);
        await using var server = await PairingTests.StartHost(engine);
        var (host, me) = await PairingTests.Pair(server);
        await using var link = new RemoteHostLink(host, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(50) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var watching = link.WatchAsync(0, cts.Token).GetAsyncEnumerator(cts.Token);
        await watching.MoveNextAsync();

        var history = await link.GetHistoryAsync(Now.AddDays(-7), cts.Token);

        history!.Sessions.Should().HaveCount(2);
        history.Session("a")!.Title.Should().NotContain(SampleSecrets.GitHubToken);
    }

    // ── From the ticket sources ───────────────────────────────────────────────

    [Test]
    public void Jira_history_asks_for_tickets_opened_or_resolved_since_and_every_open_one()
    {
        JiraFeedSource.HistoryJql(["DECK", "bad key)"], new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero))
            .Should().Be("project in (DECK) AND (created >= \"2026-11-01\" OR resolved >= \"2026-11-01\" OR statusCategory != Done) ORDER BY created ASC");
    }

    [Test]
    public void Jira_history_reads_when_each_ticket_opened_and_was_done()
    {
        using var json = JsonDocument.Parse("""
            { "issues": [
              { "key": "DECK-1", "fields": { "summary": "Done one", "created": "2026-12-01T10:00:00.000+0000",
                "resolutiondate": "2026-12-03T15:30:00.000+0000", "status": { "statusCategory": { "key": "done" } }, "project": { "key": "DECK" } } },
              { "key": "DECK-2", "fields": { "summary": "Done without a resolution", "created": "2026-12-01T10:00:00.000+0000",
                "statuscategorychangedate": "2026-12-04T09:00:00.000+0000", "status": { "statusCategory": { "key": "done" } } } },
              { "key": "DECK-3", "fields": { "summary": "Open", "created": "2026-12-02T10:00:00.000+0000",
                "resolutiondate": null, "status": { "statusCategory": { "key": "indeterminate" } } } },
              { "key": "DECK-4", "fields": { "summary": "No date" } }
            ] }
            """);

        var tickets = JiraSearch.ReadHistory(json.RootElement);

        tickets.Select(t => t.Key).Should().Equal("DECK-1", "DECK-2", "DECK-3");
        tickets[0].ClosedAt.Should().Be(new DateTimeOffset(2026, 12, 3, 15, 30, 0, TimeSpan.Zero));
        tickets[1].ClosedAt.Should().Be(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        tickets[2].IsOpen.Should().BeTrue();
        tickets[0].Project.Should().Be("DECK");
        tickets[1].Project.Should().Be("DECK", "taken from the key when the project isn't given");
    }

    [Test]
    public void GitHub_history_searches_opened_closed_and_open_issues_in_the_watched_repositories()
    {
        GitHubFeedSource.HistorySearches(["o/shop", "not a repo"], new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero)).Should().Equal(
            "is:issue created:>=2026-11-01 repo:o/shop",
            "is:issue closed:>=2026-11-01 repo:o/shop",
            "is:issue is:open repo:o/shop");
        GitHubFeedSource.HistorySearches([], Now).Should().BeEmpty("with no repository, nothing is searched");
    }

    [Test]
    public void A_GitHub_issue_is_kept_under_the_key_its_branch_uses()
    {
        var issue = new Core.Connections.GitHubIssue("o/Shop", 12, "Bug", "", "closed", "me", [], [], Now, "https://example.com/12", false)
        {
            Created = Now.AddDays(-2),
            Closed = Now,
        };

        var fact = GitHubFeedSource.HistoryOf(issue)!;

        fact.Key.Should().Be("shop-12");
        fact.OpenedAt.Should().Be(Now.AddDays(-2));
        fact.ClosedAt.Should().Be(Now);
        fact.Project.Should().Be("Shop");
    }

    // ── Samples ───────────────────────────────────────────────────────────────

    [Test]
    public void The_sample_history_covers_six_weeks_the_same_way_each_time_and_nothing_in_the_future()
    {
        var a = SampleHistory.Make(Now, Utc);
        var b = SampleHistory.Make(Now, Utc);

        a.Sessions.Select(s => s.Id).Should().Equal(b.Sessions.Select(s => s.Id));
        a.Tickets.Should().HaveCountGreaterThan(60);
        a.Sessions.Should().HaveCountGreaterThan(80);
        a.PullRequests.Should().HaveCountGreaterThan(50);
        a.Sessions.Min(s => s.StartedAt).Should().BeOnOrAfter(Now.AddDays(-SampleHistory.Days - 1));
        a.Sessions.Should().OnlyContain(s => s.EndedAt <= Now);
        a.PullRequests.Should().OnlyContain(p => p.MergedAt == null || p.MergedAt <= Now);
        a.Tickets.Should().OnlyContain(t => t.OpenedAt <= Now && (t.ClosedAt == null || t.ClosedAt <= Now));
        a.Tickets.Count(t => t.ClosedAt is not null).Should().BeGreaterThan(40);
        a.Sessions.Select(s => s.Ending).Distinct().Should().BeEquivalentTo([SessionEnding.Merged, SessionEnding.Reviewed, SessionEnding.Abandoned]);
    }
}
