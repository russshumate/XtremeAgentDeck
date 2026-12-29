using System.Collections.Immutable;
using System.Globalization;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>Which days the dashboard looks at.</summary>
public enum RangeKind
{
    ThisWeek,
    Last7Days,
    Last30Days,

    /// <summary>The project's own period (the contest, a sprint): set in the settings, else all the history there is.</summary>
    Period,
    Custom,
}

/// <summary>The dashboard's own settings: the named period it can look at.</summary>
public sealed record DashboardSettings
{
    public const string Section = "dashboard";

    /// <summary>The period's name in the range picker.</summary>
    public string PeriodName { get; init; } = "Contest period";

    /// <summary>Its first day; all the history there is when not set.</summary>
    public DateOnly? PeriodStart { get; init; }

    /// <summary>Its last day; today when not set (or still to come).</summary>
    public DateOnly? PeriodEnd { get; init; }
}

/// <summary>A run of whole days, first and last included.</summary>
public sealed record DashboardRange(RangeKind Kind, DateOnly From, DateOnly To)
{
    /// <summary>The longest range the dashboard draws.</summary>
    public const int MaxDays = 400;

    public int Days => To.DayNumber - From.DayNumber + 1;

    public IEnumerable<DateOnly> EachDay => Enumerable.Range(0, Days).Select(From.AddDays);

    public bool Contains(DateOnly day) => day >= From && day <= To;

    /// <summary>"Dec 23 – Dec 29", or one day.</summary>
    public string Text => From == To ? Short(From) : $"{Short(From)} – {Short(To)}";

    public static string Short(DateOnly day) => day.ToString("MMM d", CultureInfo.InvariantCulture);

    /// <summary>The names in the range picker, in order.</summary>
    public static ImmutableList<string> Names(DashboardSettings settings) =>
        ["This week", "Last 7 days", "Last 30 days", settings.PeriodName, "Custom"];

    public static RangeKind KindOf(string? name, DashboardSettings settings) => name switch
    {
        "This week" => RangeKind.ThisWeek,
        "Last 30 days" => RangeKind.Last30Days,
        "Custom" => RangeKind.Custom,
        _ when name == settings.PeriodName => RangeKind.Period,
        _ => RangeKind.Last7Days,
    };

    /// <summary>
    /// The days a choice covers, as of <paramref name="today"/>. A week starts on Monday. The period runs from its start
    /// (else the first day the history has) to its end (else today). A custom range is put the right way round and
    /// kept to <see cref="MaxDays"/>.
    /// </summary>
    public static DashboardRange For(
        RangeKind kind, DateOnly today, DashboardSettings? settings = null, DateOnly? firstDay = null, DateOnly? from = null, DateOnly? to = null)
    {
        settings ??= new DashboardSettings();
        var range = kind switch
        {
            RangeKind.ThisWeek => new DashboardRange(kind, today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today),
            RangeKind.Last30Days => new DashboardRange(kind, today.AddDays(-29), today),
            RangeKind.Period => new DashboardRange(kind, settings.PeriodStart ?? firstDay ?? today.AddDays(-29),
                settings.PeriodEnd is { } end && end < today ? end : today),
            RangeKind.Custom => new DashboardRange(kind, from ?? today.AddDays(-6), to ?? today),
            _ => new DashboardRange(RangeKind.Last7Days, today.AddDays(-6), today),
        };

        if (range.From > range.To)
        {
            range = range with { From = range.To, To = range.From };
        }

        return range.Days > MaxDays ? range with { From = range.To.AddDays(-(MaxDays - 1)) } : range;
    }
}

/// <summary>A key figure at the top of the dashboard: "Tickets closed 17 (2.4 a day)".</summary>
public sealed record KeyFigure(string Label, string Value, string Note)
{
    /// <summary>What a screen reader says.</summary>
    public string Name => Note.Length > 0 ? $"{Label}: {Value}, {Note}" : $"{Label}: {Value}";
}

/// <summary>Everything the dashboard shows for a range and scope.</summary>
public sealed record DashboardReport(DashboardRange Range, string ScopeName)
{
    public ImmutableList<KeyFigure> Figures { get; init; } = [];

    /// <summary>"Last 7 days, Dec 23 – Dec 29, All sessions".</summary>
    public string Heading { get; init; } = "";

    /// <summary>True when nothing at all happened in the range.</summary>
    public bool IsEmpty { get; init; }

    /// <summary>XAD-87: tickets closed each day, with the average.</summary>
    public Chart TicketsClosed { get; init; } = Chart.Empty;

    /// <summary>XAD-88: tickets opened and closed each day, with the open backlog as a line.</summary>
    public Chart OpenedClosed { get; init; } = Chart.Empty;

    /// <summary>XAD-89: sessions started and finished each day, with the most at once as a line.</summary>
    public Chart Sessions { get; init; } = Chart.Empty;

    /// <summary>XAD-89: how the sessions that ended in the range ended, and how many still run.</summary>
    public ImmutableList<Breakdown> SessionEndings { get; init; } = [];

    /// <summary>XAD-90: pull requests opened and merged each day.</summary>
    public Chart PullRequests { get; init; } = Chart.Empty;

    /// <summary>XAD-90: how often checks passed on the first run, in percent; null when none finished.</summary>
    public double? CheckPassRate { get; init; }

    public string CheckPassText { get; init; } = "";

    /// <summary>XAD-91: how long a ticket takes from start to done.</summary>
    public TimeMeasure TicketCycle { get; init; } = new("Ticket cycle time", 0);

    /// <summary>XAD-91: how long sessions run.</summary>
    public TimeMeasure SessionLength { get; init; } = new("Session length", 0);

    /// <summary>XAD-92: how long sessions waited on you each day.</summary>
    public Chart Waiting { get; init; } = Chart.Empty;

    /// <summary>XAD-92: the sessions that waited on you longest in the range.</summary>
    public ImmutableList<string> LongestWaits { get; init; } = [];

    public bool HasLongestWaits => !LongestWaits.IsEmpty;

    /// <summary>XAD-93: what the agents cost each day, with the daily limit, and their working hours as a line.</summary>
    public Chart Cost { get; init; } = Chart.Empty;

    /// <summary>XAD-93: the cost per project, highest first.</summary>
    public ImmutableList<Breakdown> CostByProject { get; init; } = [];

    /// <summary>XAD-94: the same measures split by project, busiest first.</summary>
    public ImmutableList<ProjectRow> Projects { get; init; } = [];

    /// <summary>XAD-95: the range in a few lines of text, to copy into a check-in.</summary>
    public string Summary { get; init; } = "";

    public string EmptyText => IsEmpty ? "Nothing happened in these days yet. The host records tickets, sessions and pull requests as they go." : "";
}

/// <summary>Works out the dashboard from the host's history.</summary>
public static partial class DashboardBuilder
{
    /// <summary>The report for a range, in a scope, as of <paramref name="now"/>.</summary>
    public static DashboardReport Build(DashboardInput input)
    {
        var history = input.History.In(input.Scope);
        var range = input.Range;
        var zone = input.Zone;
        bool In(DateTimeOffset? at) => at is { } a && range.Contains(HistoryDays.DayOf(a, zone));

        var closed = history.Tickets.Count(t => In(t.ClosedAt));
        var started = history.Sessions.Count(s => In(s.StartedAt));
        var merged = history.PullRequests.Count(p => In(p.MergedAt));
        var cost = history.Sessions.Sum(s => s.Days.Where(d => range.Contains(d.Day)).Sum(d => d.Cost));
        var report = new DashboardReport(range, input.Scope.Name)
        {
            Heading = $"{input.RangeName}, {range.Text}, {input.Scope.Name}",
            IsEmpty = closed == 0 && started == 0 && merged == 0 && cost == 0
                && !history.Tickets.Any(t => In(t.OpenedAt)) && !history.Sessions.Any(s => s.RanDuring(Start(range.From, zone), Start(range.To.AddDays(1), zone))),
            Figures =
            [
                new KeyFigure("Tickets closed", Count(closed), PerDay(closed, range)),
                new KeyFigure("Sessions run", Count(started), PerDay(started, range)),
                new KeyFigure("Pull requests merged", Count(merged), PerDay(merged, range)),
                new KeyFigure("Agent cost", SessionCard.Money(cost), PerDayMoney(cost, range)),
            ],
        };

        // The sections below the key figures, each adding its part.
        report = WithTicketsClosed(report, history, input);
        report = WithOpenedClosed(report, history, input);
        report = WithSessions(report, history, input);
        report = WithPullRequests(report, history, input);
        report = WithTimeToFinish(report, history, input);
        report = WithWaiting(report, history, input);
        report = WithCost(report, history, input);
        report = WithProjects(report, history, input);
        report = WithSummary(report, history, input);
        return report;
    }

    internal static DateTimeOffset Start(DateOnly day, TimeZoneInfo zone) => HistoryDays.StartOf(day, zone);

    internal static string Count(int n) => n.ToString(CultureInfo.InvariantCulture);

    internal static string PerDay(double n, DashboardRange range) => range.Days <= 1 ? "" : $"{Number(n / range.Days)} a day";

    internal static string PerDayMoney(decimal n, DashboardRange range) => range.Days <= 1 ? "" : $"{SessionCard.Money(n / range.Days)} a day";

    /// <summary>"2.4", "12", "0.3".</summary>
    internal static string Number(double n) => n.ToString(n >= 10 || n == Math.Round(n) ? "0" : "0.0", CultureInfo.InvariantCulture);
}

/// <summary>What the dashboard is worked out from.</summary>
/// <param name="RangeName">The range's name as picked: "Last 7 days".</param>
/// <param name="DailyLimit">The daily spend limit; 0 when there is none.</param>
public sealed record DashboardInput(
    DailyHistory History, BoardScope Scope, DashboardRange Range, string RangeName, DateTimeOffset Now, TimeZoneInfo Zone, decimal DailyLimit = 0m);
