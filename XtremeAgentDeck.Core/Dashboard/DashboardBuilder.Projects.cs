using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>One project's share of the range: XAD-94.</summary>
public sealed record ProjectRow(string Project, int TicketsClosed, int Sessions, int PullRequestsMerged, double AgentHours, decimal Cost)
{
    public string HoursText => Chart.Show(AgentHours, ChartFormat.Hours);

    public string CostText => SessionCard.Money(Cost);

    /// <summary>The row's figures in a line: "12 tickets closed · 30 sessions · 20 pull requests merged · 31 h · $36.40".</summary>
    public string Line => string.Join(" · ",
        $"{TicketsClosed} {DashboardBuilder.Plural(TicketsClosed, "ticket")} closed",
        $"{Sessions} {DashboardBuilder.Plural(Sessions, "session")}",
        $"{PullRequestsMerged} {DashboardBuilder.Plural(PullRequestsMerged, "pull request")} merged",
        $"{HoursText} of agent time",
        CostText);

    /// <summary>What a screen reader says for the row.</summary>
    public string Name =>
        $"{Project}: {TicketsClosed} tickets closed, {Sessions} sessions, {PullRequestsMerged} pull requests merged, {HoursText} of agent time, {CostText}";
}

public static partial class DashboardBuilder
{
    /// <summary>XAD-94: the same measures split by project, busiest first.</summary>
    internal static DashboardReport WithProjects(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        bool In(DateTimeOffset? at) => at is { } a && range.Contains(HistoryDays.DayOf(a, zone));
        var projects = history.Tickets.Select(t => t.Project)
            .Concat(history.Sessions.Select(s => s.Project))
            .Concat(history.PullRequests.Select(p => p.Project))
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var rows = projects.Select(project =>
            {
                bool Is(string p) => string.Equals(p, project, StringComparison.OrdinalIgnoreCase);
                var sessions = history.Sessions.Where(s => Is(s.Project)).ToList();
                return new ProjectRow(
                    project,
                    history.Tickets.Count(t => Is(t.Project) && In(t.ClosedAt)),
                    sessions.Count(s => In(s.StartedAt)),
                    history.PullRequests.Count(p => Is(p.Project) && In(p.MergedAt)),
                    Math.Round(sessions.Sum(s => s.Days.Where(d => range.Contains(d.Day)).Sum(d => d.WorkingMinutes)) / 60, 1),
                    sessions.Sum(s => s.Days.Where(d => range.Contains(d.Day)).Sum(d => d.Cost)));
            })
            .Where(r => r.TicketsClosed + r.Sessions + r.PullRequestsMerged > 0 || r.Cost > 0)
            .OrderByDescending(r => r.AgentHours).ThenByDescending(r => r.TicketsClosed).ThenBy(r => r.Project, StringComparer.OrdinalIgnoreCase)
            .ToImmutableList();
        return report with { Projects = rows };
    }
}
