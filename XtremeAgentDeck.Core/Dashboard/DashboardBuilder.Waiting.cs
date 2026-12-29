using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Dashboard;

public static partial class DashboardBuilder
{
    /// <summary>
    /// XAD-92: how long sessions sat in Needs you before you answered: in total each day, the median wait, and the
    /// sessions that waited longest.
    /// </summary>
    internal static DashboardReport WithWaiting(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        var from = Start(range.From, zone);
        var to = Start(range.To.AddDays(1), zone);
        var perDay = range.EachDay.ToDictionary(d => d, _ => 0.0);
        var perSession = new List<(SessionFact Session, double Minutes)>();
        var waits = new List<(string What, TimeSpan Took)>();
        foreach (var session in history.Sessions)
        {
            var minutes = 0.0;
            foreach (var wait in session.Waits)
            {
                var end = wait.To ?? input.Now;
                if (end <= from || wait.From >= to)
                {
                    continue;
                }

                foreach (var (day, part) in HistoryDays.Split(wait.From < from ? from : wait.From, end > to ? to : end, zone))
                {
                    if (perDay.ContainsKey(day))
                    {
                        perDay[day] += part;
                        minutes += part;
                    }
                }

                if (range.Contains(HistoryDays.DayOf(wait.From, zone)))
                {
                    waits.Add((session.Title, wait.Length(input.Now)));
                }
            }

            if (minutes > 0)
            {
                perSession.Add((session, minutes));
            }
        }

        var chart = Chart.Daily("Time waiting on you", range, [new ChartSeries("Waiting on you")],
            day => [Math.Round(perDay[day])],
            day => perSession.Select(p => (p.Session, Minutes: p.Session.Waits.Sum(w => HistoryDays.Split(w.From, w.To ?? input.Now, zone).Where(x => x.Day == day).Sum(x => x.Minutes))))
                .Where(p => p.Minutes >= 1).OrderByDescending(p => p.Minutes)
                .Select(p => $"{p.Session.Title}: {Chart.Duration(TimeSpan.FromMinutes(p.Minutes))}"),
            ChartFormat.Minutes);
        var total = perDay.Values.Sum();
        var median = TimeMeasure.Of("A wait", waits);
        var longest = perSession.OrderByDescending(p => p.Minutes).Take(5)
            .Select(p => $"{p.Session.Title}: {Chart.Duration(TimeSpan.FromMinutes(p.Minutes))}").ToImmutableList();
        return report with
        {
            Waiting = chart with
            {
                Reference = total > 0 ? Math.Round(total / range.Days) : null,
                ReferenceName = "Average",
                Summary = total < 1
                    ? "No session waited on you in these days."
                    : $"Sessions waited on you {Chart.Duration(TimeSpan.FromMinutes(total))} in all, {waits.Count} {Plural(waits.Count, "time")}; "
                        + $"a wait took {median.MedianText} at the median" + (median.SpreadText.Length > 0 ? $" ({median.SpreadText})." : "."),
            },
            LongestWaits = longest,
            Figures = report.Figures.Add(new KeyFigure("Waiting on you", Chart.Duration(TimeSpan.FromMinutes(total)),
                waits.Count == 0 ? "no waits" : $"median wait {median.MedianText}")),
        };
    }
}
