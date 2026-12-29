using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>How long something takes over a period: the median, the middle half, and the slowest.</summary>
/// <param name="Name">"Ticket cycle time".</param>
/// <param name="Count">How many were measured.</param>
public sealed record TimeMeasure(string Name, int Count)
{
    public TimeSpan Median { get; init; }

    /// <summary>The quickest of the slowest three quarters: the low end of the middle half.</summary>
    public TimeSpan Low { get; init; }

    /// <summary>The high end of the middle half.</summary>
    public TimeSpan High { get; init; }

    /// <summary>The slowest few, slowest first: "DECK-12 Feed panel: 3 d 4 h".</summary>
    public ImmutableList<string> Slowest { get; init; } = [];

    public string MedianText => Count == 0 ? "–" : Chart.Duration(Median);

    /// <summary>"half took between 2 h and 1 d 3 h".</summary>
    public string SpreadText => Count < 2 ? "" : $"half took between {Chart.Duration(Low)} and {Chart.Duration(High)}";

    /// <summary>The line under the figure: "median of 10; half took between 9 h and 17 h".</summary>
    public string Note => Count == 0 ? "Nothing finished in these days." : $"Median of {Count}" + (SpreadText.Length > 0 ? $"; {SpreadText}." : ".");

    /// <summary>What a screen reader says.</summary>
    public string Text => Count == 0
        ? $"{Name}: nothing finished in these days."
        : $"{Name}: {MedianText} median over {Count}" + (SpreadText.Length > 0 ? $"; {SpreadText}." : ".");

    public bool HasSlowest => !Slowest.IsEmpty;

    /// <summary>The middle value of the sorted spans, and the quarter marks.</summary>
    public static TimeMeasure Of(string name, IReadOnlyList<(string What, TimeSpan Took)> spans, int slowest = 5)
    {
        if (spans.Count == 0)
        {
            return new TimeMeasure(name, 0);
        }

        var sorted = spans.Select(s => s.Took).Order().ToList();
        return new TimeMeasure(name, spans.Count)
        {
            Median = Quantile(sorted, 0.5),
            Low = Quantile(sorted, 0.25),
            High = Quantile(sorted, 0.75),
            Slowest = [.. spans.OrderByDescending(s => s.Took).Take(slowest).Select(s => $"{s.What}: {Chart.Duration(s.Took)}")],
        };
    }

    /// <summary>The value a share of the way along sorted values, between two when it falls between.</summary>
    public static TimeSpan Quantile(IReadOnlyList<TimeSpan> sorted, double share)
    {
        var at = share * (sorted.Count - 1);
        var below = (int)Math.Floor(at);
        var above = (int)Math.Ceiling(at);
        return below == above ? sorted[below] : sorted[below] + ((sorted[above] - sorted[below]) * (at - below));
    }
}

public static partial class DashboardBuilder
{
    /// <summary>
    /// XAD-91: how long a ticket takes from start to done (from the first session on it, else from when it was opened),
    /// and how long sessions run, for those finished in the range: median, middle half, slowest.
    /// </summary>
    internal static DashboardReport WithTimeToFinish(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        var firstSession = history.Sessions.SelectMany(s => s.Tickets.Select(k => (Key: k, s.StartedAt)))
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Min(x => x.StartedAt), StringComparer.OrdinalIgnoreCase);
        var tickets = history.Tickets
            .Where(t => t.ClosedAt is { } c && range.Contains(HistoryDays.DayOf(c, zone)))
            .Select(t =>
            {
                var start = firstSession.TryGetValue(t.Key, out var s) && s < t.ClosedAt ? s : t.OpenedAt;
                return (What: $"{t.Key} {t.Title}", Took: t.ClosedAt!.Value - start);
            })
            .ToList();
        var sessions = history.Sessions
            .Where(s => s.EndedAt is { } e && range.Contains(HistoryDays.DayOf(e, zone)))
            .Select(s => (What: s.Title, Took: s.Length(input.Now)))
            .ToList();

        var cycle = TimeMeasure.Of("Ticket cycle time", tickets);
        var length = TimeMeasure.Of("Session length", sessions);
        return report with
        {
            TicketCycle = cycle,
            SessionLength = length,
            Figures = report.Figures.Add(new KeyFigure("Time to finish a ticket", cycle.MedianText, cycle.Count == 0 ? "none finished" : $"median of {cycle.Count}")),
        };
    }
}
