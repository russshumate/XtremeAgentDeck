using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Core.Dashboard;

public static partial class DashboardBuilder
{
    /// <summary>XAD-90: pull requests opened and merged each day, and how often their checks passed on the first run.</summary>
    internal static DashboardReport WithPullRequests(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        bool On(DateTimeOffset? at, DateOnly day) => at is { } a && HistoryDays.DayOf(a, zone) == day;
        var chart = Chart.Daily("Pull requests per day", range, [new ChartSeries("Opened"), new ChartSeries("Merged")],
            day => [history.PullRequests.Count(p => On(p.OpenedAt, day)), history.PullRequests.Count(p => On(p.MergedAt, day))],
            day => history.PullRequests.Where(p => On(p.MergedAt, day)).OrderBy(p => p.MergedAt)
                .Select(p => $"#{p.Number}  {p.Title} (merged)"));

        // The first run of the checks, for the pull requests opened in the range.
        var checkedOnce = history.PullRequests
            .Where(p => range.Contains(HistoryDays.DayOf(p.OpenedAt, zone)) && p.FirstChecks is ChecksState.Passed or ChecksState.Failed)
            .ToList();
        var passed = checkedOnce.Count(p => p.FirstChecks == ChecksState.Passed);
        var rate = checkedOnce.Count == 0 ? (double?)null : 100.0 * passed / checkedOnce.Count;
        var opened = chart.Bars.Sum(b => (int)b.Values[0]);
        var merged = chart.Bars.Sum(b => (int)b.Values[1]);
        var passText = rate is { } r
            ? $"Checks passed on the first run for {passed} of {checkedOnce.Count} ({r:0}%)."
            : "No checks finished on pull requests opened in these days.";
        return report with
        {
            PullRequests = chart with
            {
                Summary = opened == 0 && merged == 0 ? "No pull requests opened or merged in these days." : $"{opened} opened, {merged} merged. {passText}",
            },
            CheckPassRate = rate,
            CheckPassText = passText,
            Figures = report.Figures.Add(new KeyFigure("Checks passed first time", rate is { } p ? $"{p:0}%" : "–",
                checkedOnce.Count == 0 ? "no checks yet" : $"{passed} of {checkedOnce.Count}")),
        };
    }
}
