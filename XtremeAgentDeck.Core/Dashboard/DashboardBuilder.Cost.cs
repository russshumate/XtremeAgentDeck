using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

public static partial class DashboardBuilder
{
    /// <summary>
    /// XAD-93: what the agents cost each day, with the daily spend limit as a line across, their working time as a line
    /// over the bars, and the cost per project.
    /// </summary>
    internal static DashboardReport WithCost(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        double CostOn(DateOnly day) => (double)history.Sessions.Sum(s => s.DayOf(day).Cost);
        double HoursOn(DateOnly day) => Math.Round(history.Sessions.Sum(s => s.DayOf(day).WorkingMinutes) / 60, 1);
        var chart = Chart.Daily("Agent usage and cost per day", range, [new ChartSeries("Cost")],
            day => [CostOn(day)],
            day => history.Sessions.Where(s => s.DayOf(day).Cost > 0).OrderByDescending(s => s.DayOf(day).Cost)
                .Select(s => $"{s.Title}: {SessionCard.Money(s.DayOf(day).Cost)}"),
            ChartFormat.Money);
        var hours = range.EachDay.Select(HoursOn).ToImmutableList();
        chart = chart with
        {
            Bars = [.. chart.Bars.Select((b, i) => b with { Text = $"{b.Text}, {Chart.Show(hours[i], ChartFormat.Hours)} of agent work" })],
            Line = hours,
            LineName = "Agent hours",
            LineFormat = ChartFormat.Hours,
        };

        var limit = (double)input.DailyLimit;
        var total = (decimal)chart.Bars.Sum(b => b.Values[0]);
        var over = limit > 0 ? chart.Bars.Count(b => b.Values[0] > limit) : 0;
        var byProject = history.Sessions
            .GroupBy(s => s.Project, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Project: g.Key, Cost: g.Sum(s => s.Days.Where(d => range.Contains(d.Day)).Sum(d => d.Cost))))
            .Where(p => p.Cost > 0)
            .OrderByDescending(p => p.Cost)
            .Select(p => new Breakdown(p.Project, 0, $"{p.Project} {SessionCard.Money(p.Cost)}{Percent((int)(p.Cost * 100), (int)(total * 100))}"))
            .ToImmutableList();
        var limitText = limit <= 0 ? "No daily spend limit is set."
            : over == 0 ? $"Every day stayed under the daily limit of {SessionCard.Money(input.DailyLimit)}."
            : $"Over the daily limit of {SessionCard.Money(input.DailyLimit)} on {over} {Plural(over, "day")}.";
        return report with
        {
            Cost = chart with
            {
                Reference = limit > 0 ? limit : null,
                ReferenceName = "Daily limit",
                Summary = total == 0
                    ? "No agent cost recorded in these days."
                    : $"{SessionCard.Money(total)} in {range.Days} {Plural(range.Days, "day")}, {SessionCard.Money(total / range.Days)} a day, "
                        + $"for {Chart.Show(hours.Sum(), ChartFormat.Hours)} of agent work. {limitText}",
            },
            CostByProject = byProject,
        };
    }
}
