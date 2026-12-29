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

    /// <summary>
    /// XAD-88: tickets opened and closed each day, and the open backlog at the end of each day as a line, so you can see
    /// whether work is finished faster than it arrives.
    /// </summary>
    internal static DashboardReport WithOpenedClosed(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        int OpenedOn(DateOnly day) => history.Tickets.Count(t => HistoryDays.DayOf(t.OpenedAt, zone) == day);
        int ClosedOn(DateOnly day) => history.Tickets.Count(t => t.ClosedAt is { } c && HistoryDays.DayOf(c, zone) == day);
        int OpenAtEndOf(DateOnly day)
        {
            var end = Start(day.AddDays(1), zone);
            var at = end > input.Now ? input.Now : end;
            return history.Tickets.Count(t => t.OpenAt(at.AddTicks(-1)));
        }

        var chart = Chart.Daily("Opened and closed, and the backlog", range, [new ChartSeries("Opened"), new ChartSeries("Closed")],
            day => [OpenedOn(day), ClosedOn(day)]);
        var backlog = range.EachDay.Select(day => (double)OpenAtEndOf(day)).ToImmutableList();
        chart = chart with
        {
            Bars = [.. chart.Bars.Select((b, i) => b with { Text = $"{b.Text}, {backlog[i]:0} open at the end of the day" })],
        };
        var opened = chart.Bars.Sum(b => (int)b.Values[0]);
        var closed = chart.Bars.Sum(b => (int)b.Values[1]);
        var before = history.Tickets.Count(t => t.OpenAt(Start(range.From, zone).AddTicks(-1)));
        var after = (int)backlog[^1];
        var trend = closed > opened ? "Work is being finished faster than it arrives."
            : closed < opened ? "Work is arriving faster than it is finished."
            : "Work is being finished as fast as it arrives.";
        return report with
        {
            OpenedClosed = chart with
            {
                Line = backlog,
                LineName = "Open backlog",
                LineFormat = ChartFormat.Count,
                Summary = opened == 0 && closed == 0
                    ? $"No tickets opened or closed in these days. {after} open."
                    : $"{opened} opened, {closed} closed: the backlog went from {before} to {after}. {trend}",
            },
        };
    }

    internal static string Plural(int n, string word) => n == 1 ? word : word + "s";
}
