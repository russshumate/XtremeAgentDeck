using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Dashboard;

namespace XtremeAgentDeck.Tests;

/// <summary>The dashboard's figures, worked out from the host's history (XAD-86 to XAD-95).</summary>
public partial class DashboardTests
{
    internal static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;

    /// <summary>Tuesday, Dec 29 2026, 15:00.</summary>
    internal static readonly DateTimeOffset Now = new(2026, 12, 29, 15, 0, 0, TimeSpan.Zero);

    internal static readonly DateOnly Today = new(2026, 12, 29);

    internal static DateTimeOffset At(int daysAgo, int hour = 10, int minute = 0) =>
        new DateTimeOffset(Today.AddDays(-daysAgo).ToDateTime(new TimeOnly(hour, minute)), TimeSpan.Zero);

    internal static DashboardReport Report(DailyHistory history, BoardScope? scope = null, DashboardRange? range = null, decimal limit = 0m) =>
        DashboardBuilder.Build(new DashboardInput(history, scope ?? BoardScope.All, range ?? DashboardRange.For(RangeKind.Last7Days, Today), "Last 7 days", Now, Utc, limit));

    internal static SessionFact Session(string id, DateTimeOffset start, DateTimeOffset? end = null, string project = "shop", SessionEnding ending = SessionEnding.Merged) =>
        new(id, $"Task {id}", project, start)
        {
            EndedAt = end,
            Ending = end is null ? SessionEnding.Running : ending,
            Folder = $"/code/{project}",
            Branch = $"agent/{id}",
        };

    internal static TicketFact Ticket(string key, DateTimeOffset opened, DateTimeOffset? closed = null, string project = "SHOP") =>
        new(key, $"Ticket {key}", "Jira", project, opened) { ClosedAt = closed };

    internal static PullRequestFact Pr(int number, DateTimeOffset opened, DateTimeOffset? merged = null, ChecksState checks = ChecksState.Passed, string project = "shop") =>
        new("o/" + project, number, $"PR {number}", project, opened) { MergedAt = merged, FirstChecks = checks, Folder = $"/code/{project}", Branch = $"agent/{number}" };

    // ── XAD-86: range, scope and key figures ────────────────────────────────────

    [Test]
    public void The_ranges_cover_the_days_they_say()
    {
        DashboardRange.For(RangeKind.Last7Days, Today).Should().Be(new DashboardRange(RangeKind.Last7Days, new(2026, 12, 23), Today));
        DashboardRange.For(RangeKind.Last30Days, Today).Days.Should().Be(30);
        DashboardRange.For(RangeKind.ThisWeek, Today).From.Should().Be(new DateOnly(2026, 12, 28), "the week starts on Monday");
        DashboardRange.For(RangeKind.ThisWeek, new DateOnly(2027, 1, 3)).From.Should().Be(new DateOnly(2026, 12, 28), "Sunday ends it");
    }

    [Test]
    public void The_period_runs_from_its_start_or_the_first_day_of_history_to_its_end_or_today()
    {
        var settings = new DashboardSettings { PeriodStart = new(2026, 12, 1), PeriodEnd = new(2027, 1, 27) };
        DashboardRange.For(RangeKind.Period, Today, settings).Should().Be(new DashboardRange(RangeKind.Period, new(2026, 12, 1), Today));
        DashboardRange.For(RangeKind.Period, Today, new DashboardSettings(), firstDay: new(2026, 11, 20)).From.Should().Be(new DateOnly(2026, 11, 20));
        DashboardRange.Names(settings).Should().Contain("Contest period");
        DashboardRange.KindOf("Contest period", settings).Should().Be(RangeKind.Period);
    }

    [Test]
    public void A_custom_range_is_put_the_right_way_round_and_kept_short_enough()
    {
        DashboardRange.For(RangeKind.Custom, Today, from: Today, to: Today.AddDays(-3)).Should()
            .Be(new DashboardRange(RangeKind.Custom, Today.AddDays(-3), Today));
        DashboardRange.For(RangeKind.Custom, Today, from: Today.AddDays(-1000), to: Today).Days.Should().Be(DashboardRange.MaxDays);
        new DashboardRange(RangeKind.Custom, new(2026, 12, 23), Today).Text.Should().Be("Dec 23 – Dec 29");
    }

    [Test]
    public void The_key_figures_count_the_range_only()
    {
        var history = new DailyHistory
        {
            Tickets = [Ticket("SHOP-1", At(10), At(2)), Ticket("SHOP-2", At(10), At(9)), Ticket("SHOP-3", At(3))],
            Sessions = [Session("a", At(1), At(1, 12)) with { Days = [new SessionDay(Today.AddDays(-1), 3.5m, 100)] }, Session("b", At(20), At(19))],
            PullRequests = [Pr(1, At(2), At(1)), Pr(2, At(30), At(25))],
        };

        var report = Report(history);

        report.Figures.Select(f => (f.Label, f.Value)).Should().StartWith(
        [
            ("Tickets closed", "1"),
            ("Sessions run", "1"),
            ("Pull requests merged", "1"),
            ("Agent cost", "$3.50"),
        ]);
        report.Figures[3].Note.Should().Be("$0.50 a day");
        report.Figures[0].Name.Should().Be("Tickets closed: 1, 0.1 a day");
        report.IsEmpty.Should().BeFalse();
        report.Heading.Should().Be("Last 7 days, Dec 23 – Dec 29, All sessions");
    }

    [Test]
    public void The_scope_is_the_boards()
    {
        var history = new DailyHistory
        {
            Tickets = [Ticket("SHOP-1", At(3), At(1)), Ticket("BLOG-1", At(3), At(1), "BLOG")],
            Sessions = [Session("a", At(1), project: "shop"), Session("b", At(1), project: "blog")],
        };
        var shop = new BoardScope("Shop", ["/code/shop"], ["SHOP-"]);

        var report = Report(history, shop);

        report.Figures[0].Value.Should().Be("1");
        report.Figures[1].Value.Should().Be("1");
        report.ScopeName.Should().Be("Shop");
    }

    [Test]
    public void Nothing_in_the_range_says_so()
    {
        var report = Report(new DailyHistory { Sessions = [Session("old", At(40), At(39))] });

        report.IsEmpty.Should().BeTrue();
        report.EmptyText.Should().NotBeEmpty();
    }

    [Test]
    public void The_samples_fill_the_dashboard()
    {
        var report = Report(SampleHistory.Make(Now, Utc));

        report.IsEmpty.Should().BeFalse();
        report.Figures.Should().OnlyContain(f => f.Value != "0" && f.Value != "$0.00");
    }
}

/// <summary>XAD-87: tickets closed per day.</summary>
public partial class DashboardTests
{
    [Test]
    public void Tickets_closed_each_day_with_the_average_and_the_days_tickets()
    {
        var history = new DailyHistory
        {
            Tickets =
            [
                Ticket("SHOP-1", At(9), At(1, 9)), Ticket("SHOP-2", At(9), At(1, 16)), Ticket("SHOP-3", At(9), At(3)),
                Ticket("SHOP-4", At(9), At(9)), Ticket("SHOP-5", At(2)),
            ],
        };

        var chart = Report(history).TicketsClosed;

        chart.Bars.Select(b => b.Values[0]).Should().Equal(0, 0, 0, 1, 0, 2, 0);
        chart.Reference.Should().Be(0.4);
        chart.ReferenceName.Should().Be("Average");
        chart.Bars[5].Items.Should().Equal("SHOP-1  Ticket SHOP-1", "SHOP-2  Ticket SHOP-2");
        chart.Bars[5].Text.Should().Be("Mon Dec 28: 2 closed");
        chart.Summary.Should().Be("3 tickets closed in 7 days, 0.4 a day on average. Most on Mon Dec 28: 2.");
    }

    [Test]
    public void No_tickets_closed_has_no_average_line()
    {
        var chart = Report(new DailyHistory()).TicketsClosed;

        chart.Bars.Should().HaveCount(7);
        chart.Reference.Should().BeNull();
        chart.Summary.Should().Be("No tickets closed in these days.");
    }

    [Test]
    public void Numbers_read_the_way_the_chart_counts_them()
    {
        Chart.Show(3, ChartFormat.Count).Should().Be("3");
        Chart.Show(12.5, ChartFormat.Money).Should().Be("$12.50");
        Chart.Show(95, ChartFormat.Minutes).Should().Be("1 h 35 min");
        Chart.Show(60 * 30, ChartFormat.Minutes).Should().Be("1 d 6 h");
        Chart.Show(83.4, ChartFormat.Percent).Should().Be("83%");
        Chart.Duration(TimeSpan.FromMinutes(12)).Should().Be("12 min");
    }
}

/// <summary>XAD-88: opened versus closed, and the backlog.</summary>
public partial class DashboardTests
{
    [Test]
    public void Opened_and_closed_each_day_with_the_backlog_at_the_end_of_each_day()
    {
        var history = new DailyHistory
        {
            Tickets =
            [
                Ticket("SHOP-1", At(20)), Ticket("SHOP-2", At(20), At(5)),
                Ticket("SHOP-3", At(4), At(1)), Ticket("SHOP-4", At(4)), Ticket("SHOP-5", At(0, 9)),
            ],
        };

        var chart = Report(history).OpenedClosed;

        chart.Bars.Select(b => (b.Values[0], b.Values[1])).Should().Equal((0, 0), (0, 1), (2, 0), (0, 0), (0, 0), (0, 1), (1, 0));
        chart.Line.Should().Equal(2, 1, 3, 3, 3, 2, 3);
        chart.LineName.Should().Be("Open backlog");
        chart.Bars[1].Text.Should().Be("Thu Dec 24: 0 opened, 1 closed, 1 open at the end of the day");
        chart.Summary.Should().Be("3 opened, 2 closed: the backlog went from 2 to 3. Work is arriving faster than it is finished.");
    }

    [Test]
    public void Closing_more_than_opening_says_so()
    {
        var history = new DailyHistory { Tickets = [Ticket("SHOP-1", At(20), At(2)), Ticket("SHOP-2", At(20), At(1))] };

        Report(history).OpenedClosed.Summary.Should().EndWith("Work is being finished faster than it arrives.");
    }
}

/// <summary>XAD-89: agent sessions per day.</summary>
public partial class DashboardTests
{
    [Test]
    public void Sessions_started_and_finished_each_day_the_most_at_once_and_how_they_ended()
    {
        var history = new DailyHistory
        {
            Sessions =
            [
                Session("a", At(2, 9), At(2, 12), ending: SessionEnding.Merged),
                Session("b", At(2, 10), At(2, 11), ending: SessionEnding.Abandoned),
                Session("c", At(2, 10, 30), At(1, 9), ending: SessionEnding.Reviewed),
                Session("d", At(0, 8)),
            ],
        };

        var report = Report(history);

        report.Sessions.Bars[4].Values.Should().Equal(3, 2);
        report.Sessions.Bars[5].Values.Should().Equal(0, 1);
        report.Sessions.Line.Should().Equal(0, 0, 0, 0, 3, 1, 1);
        report.Sessions.Bars[4].Items.Should().Equal("Task a (shop)", "Task b (shop)", "Task c (shop)");
        report.SessionEndings.Select(e => e.Text).Should().Equal("Merged 1 (33%)", "Reviewed 1 (33%)", "Abandoned 1 (33%)", "Still running 1");
        report.Sessions.Summary.Should().StartWith("4 started, 3 finished. At most 3 ran at once, on Sun Dec 27.");
    }
}

/// <summary>XAD-90: pull requests merged per day and check pass rate.</summary>
public partial class DashboardTests
{
    [Test]
    public void Pull_requests_opened_and_merged_each_day_and_the_first_run_pass_rate()
    {
        var history = new DailyHistory
        {
            PullRequests =
            [
                Pr(1, At(3), At(2), ChecksState.Passed),
                Pr(2, At(3), At(1), ChecksState.Failed),
                Pr(3, At(1), null, ChecksState.Passed),
                Pr(4, At(1), null, ChecksState.None),
                Pr(5, At(20), At(2), ChecksState.Failed),
            ],
        };

        var report = Report(history);

        report.PullRequests.Bars[3].Values.Should().Equal(2, 0);
        report.PullRequests.Bars[4].Values.Should().Equal(0, 2);
        report.PullRequests.Bars[4].Items.Should().Equal("#1  PR 1 (merged)", "#5  PR 5 (merged)");
        report.CheckPassRate.Should().BeApproximately(66.67, 0.01, "two of the three opened in the range whose checks finished");
        report.CheckPassText.Should().Be("Checks passed on the first run for 2 of 3 (67%).");
        report.PullRequests.Summary.Should().Be("4 opened, 3 merged.");
        report.Figures.Should().Contain(f => f.Label == "Checks passed first time" && f.Value == "67%" && f.Note == "2 of 3");
    }
}

/// <summary>XAD-91: time to finish.</summary>
public partial class DashboardTests
{
    [Test]
    public void A_tickets_time_runs_from_its_first_session_or_its_opening_to_done()
    {
        var history = new DailyHistory
        {
            Tickets = [Ticket("SHOP-1", At(10), At(2, 12)), Ticket("SHOP-2", At(3, 10), At(2, 10)), Ticket("SHOP-3", At(5))],
            Sessions = [Session("a", At(2, 9), At(2, 11)) with { Tickets = ["SHOP-1"] }],
        };

        var cycle = Report(history).TicketCycle;

        cycle.Count.Should().Be(2);
        cycle.Slowest.Should().Equal("SHOP-2 Ticket SHOP-2: 1 d", "SHOP-1 Ticket SHOP-1: 3 h");
        cycle.Median.Should().Be(TimeSpan.FromHours(13.5));
        cycle.Text.Should().Be("Ticket cycle time: 14 h median over 2; half took between 8 h 15 min and 19 h.", "ten hours and up round to the hour");
    }

    [Test]
    public void Session_length_is_measured_for_the_sessions_that_ended_in_the_range()
    {
        var history = new DailyHistory
        {
            Sessions =
            [
                Session("a", At(2, 9), At(2, 10)), Session("b", At(2, 9), At(2, 11)), Session("c", At(2, 9), At(2, 14)),
                Session("d", At(2, 9)), Session("e", At(30, 9), At(30, 10)),
            ],
        };

        var length = Report(history).SessionLength;

        length.Count.Should().Be(3);
        length.MedianText.Should().Be("2 h");
        length.Slowest[0].Should().Be("Task c: 5 h");
    }

    [Test]
    public void The_median_sits_between_the_two_middle_values()
    {
        TimeMeasure.Quantile([TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(20)], 0.5).Should().Be(TimeSpan.FromMinutes(15));
        TimeMeasure.Of("x", []).Text.Should().Be("x: nothing finished in these days.");
    }
}

/// <summary>XAD-92: time waiting on you.</summary>
public partial class DashboardTests
{
    [Test]
    public void Waits_on_you_count_per_day_and_per_session()
    {
        var history = new DailyHistory
        {
            Sessions =
            [
                Session("a", At(2, 9), At(2, 18)) with
                {
                    Waits = [new WaitSpan(At(2, 10), At(2, 10, 30)), new WaitSpan(At(2, 23, 30), At(1, 0, 30))],
                },
                Session("b", At(0, 9)) with { Waits = [new WaitSpan(At(0, 14), null)] },
                Session("c", At(20, 9), At(20, 10)) with { Waits = [new WaitSpan(At(20, 9, 30), At(20, 9, 40))] },
            ],
        };

        var report = Report(history);

        report.Waiting.Bars.Select(b => b.Values[0]).Should().Equal(0, 0, 0, 0, 60, 30, 60);
        report.Waiting.Bars[4].Items.Should().Equal("Task a: 1 h");
        report.LongestWaits.Should().Equal("Task a: 1 h 30 min", "Task b: 1 h");
        report.Waiting.Summary.Should().Be("Sessions waited on you 2 h 30 min in all, 3 times; a wait took 1 h at the median (half took between 45 min and 1 h).");
        report.Figures.Should().Contain(f => f.Label == "Waiting on you" && f.Value == "2 h 30 min" && f.Note == "median wait 1 h");
    }

    [Test]
    public void No_waits_say_so()
    {
        Report(new DailyHistory()).Waiting.Summary.Should().Be("No session waited on you in these days.");
    }
}

/// <summary>XAD-93: agent usage and cost per day.</summary>
public partial class DashboardTests
{
    [Test]
    public void Cost_each_day_with_the_limit_the_hours_and_the_cost_per_project()
    {
        var history = new DailyHistory
        {
            Sessions =
            [
                Session("a", At(2)) with { Days = [new SessionDay(Today.AddDays(-2), 30m, 120), new SessionDay(Today.AddDays(-1), 5m, 30)] },
                Session("b", At(1), project: "blog") with { Days = [new SessionDay(Today.AddDays(-1), 15m, 90)] },
                Session("c", At(20)) with { Days = [new SessionDay(Today.AddDays(-20), 99m, 600)] },
            ],
        };

        var report = Report(history, limit: 25m);

        report.Cost.Bars.Select(b => b.Values[0]).Should().Equal(0, 0, 0, 0, 30, 20, 0);
        report.Cost.Line.Should().Equal(0, 0, 0, 0, 2, 2, 0);
        report.Cost.Reference.Should().Be(25);
        report.Cost.ReferenceName.Should().Be("Daily limit");
        report.Cost.Bars[4].Text.Should().Be("Sun Dec 27: $30.00 cost, 2.0 h of agent work");
        report.Cost.Bars[5].Items.Should().Equal("Task b: $15.00", "Task a: $5.00");
        report.Cost.Summary.Should().Be("$50.00 in 7 days, $7.14 a day, for 4.0 h of agent work. Over the daily limit of $25.00 on 1 day.");
        report.CostByProject.Select(p => p.Text).Should().Equal("shop $35.00 (70%)", "blog $15.00 (30%)");
    }

    [Test]
    public void With_no_limit_the_cost_says_so()
    {
        var history = new DailyHistory { Sessions = [Session("a", At(1)) with { Days = [new SessionDay(Today.AddDays(-1), 2m, 30)] }] };

        var report = Report(history);

        report.Cost.Reference.Should().BeNull();
        report.Cost.Summary.Should().EndWith("No daily spend limit is set.");
    }
}

/// <summary>XAD-94: breakdown by project.</summary>
public partial class DashboardTests
{
    [Test]
    public void The_measures_split_by_project_busiest_first()
    {
        var history = new DailyHistory
        {
            Tickets = [Ticket("SHOP-1", At(5), At(1), "shop"), Ticket("BLOG-1", At(5), At(1), "blog"), Ticket("BLOG-2", At(5), At(2), "blog")],
            Sessions =
            [
                Session("a", At(1)) with { Days = [new SessionDay(Today.AddDays(-1), 4m, 180)] },
                Session("b", At(1), project: "blog") with { Days = [new SessionDay(Today.AddDays(-1), 1m, 60)] },
                Session("c", At(30), At(30), project: "old"),
            ],
            PullRequests = [Pr(1, At(2), At(1))],
        };

        var rows = Report(history).Projects;

        rows.Select(r => r.Project).Should().Equal("shop", "blog");
        rows[0].Should().Be(new ProjectRow("shop", 1, 1, 1, 3, 4m));
        rows[1].Line.Should().Be("2 tickets closed · 1 session · 0 pull requests merged · 1.0 h of agent time · $1.00");
        rows[0].Name.Should().Be("shop: 1 tickets closed, 1 sessions, 1 pull requests merged, 3.0 h of agent time, $4.00");
    }
}

/// <summary>XAD-95: weekly summary.</summary>
public partial class DashboardTests
{
    [Test]
    public void The_week_sums_up_as_text_to_paste_into_a_check_in()
    {
        var history = new DailyHistory
        {
            Tickets = [Ticket("SHOP-1", At(20), At(2)), Ticket("SHOP-2", At(20), At(1)), Ticket("SHOP-3", At(3))],
            Sessions =
            [
                Session("a", At(2, 9), At(2, 11)) with
                {
                    Branch = "agent/shop-1-fix", Tickets = ["SHOP-1"], Days = [new SessionDay(Today.AddDays(-2), 3.25m, 100)],
                    Waits = [new WaitSpan(At(2, 10), At(2, 10, 20))],
                },
                Session("b", At(1, 9), At(1, 10), ending: SessionEnding.Abandoned),
            ],
            PullRequests = [Pr(7, At(2, 10), At(2, 12)) with { Title = "Fix the checkout", Branch = "agent/shop-1-fix" }],
        };

        var summary = Report(history).Summary;

        summary.Should().Be(string.Join(Environment.NewLine,
            "Week of Dec 23 – Dec 29 (All sessions)",
            "",
            "- 2 tickets closed, 1 opened (backlog 2 → 1)",
            "- 2 agent sessions run; 2 finished: 1 merged, 1 abandoned",
            "- 1 pull request merged; checks passed first time on 100%",
            "- Time to finish a ticket: 9 d 12 h (median); a session: 1 h 30 min",
            "- Waiting on me: 20 min in all, median wait 20 min",
            "- Agent cost: $3.25",
            "",
            "Shipped:",
            "- Fix the checkout (#7)",
            "- SHOP-2 Ticket SHOP-2"));
    }

    [Test]
    public void A_long_list_of_what_shipped_is_cut_short()
    {
        var history = new DailyHistory { Tickets = [.. Enumerable.Range(1, 14).Select(i => Ticket($"SHOP-{i}", At(10), At(1)))] };

        var summary = Report(history).Summary;

        summary.Should().Contain("- SHOP-10 Ticket SHOP-10").And.NotContain("SHOP-11 ").And.EndWith("- and 4 more");
    }
}
