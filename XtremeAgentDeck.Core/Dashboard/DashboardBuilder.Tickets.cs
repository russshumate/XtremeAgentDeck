using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Dashboard;

public static partial class DashboardBuilder
{
    /// <summary>XAD-87: tickets closed each day, with the period's average, and each day's tickets.</summary>
    internal static DashboardReport WithTicketsClosed(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var closed = history.Tickets.Where(t => t.ClosedAt is { } at && range.Contains(HistoryDays.DayOf(at, input.Zone)))
            .GroupBy(t => HistoryDays.DayOf(t.ClosedAt!.Value, input.Zone))
            .ToDictionary(g => g.Key, g => g.OrderBy(t => t.ClosedAt).ToList());
        var total = closed.Values.Sum(l => l.Count);
        var average = total / (double)range.Days;
        var chart = Chart.Daily("Tickets closed per day", range, [new ChartSeries("Closed")],
            day => [closed.TryGetValue(day, out var list) ? list.Count : 0],
            day => closed.TryGetValue(day, out var list) ? list.Select(t => $"{t.Key}  {t.Title}") : []);
        var busiest = chart.Bars.MaxBy(b => b.Values[0]);
        return report with
        {
            TicketsClosed = chart with
            {
                Reference = total > 0 ? Math.Round(average, 1) : null,
                ReferenceName = "Average",
                Summary = total == 0
                    ? "No tickets closed in these days."
                    : $"{total} {Plural(total, "ticket")} closed in {range.Days} {Plural(range.Days, "day")}, {Number(average)} a day on average. "
                        + $"Most on {Chart.DayName(busiest!.Day)}: {busiest.Values[0]:0}.",
            },
        };
    }

    internal static string Plural(int n, string word) => n == 1 ? word : word + "s";
}
