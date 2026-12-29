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
