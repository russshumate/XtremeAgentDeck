using System.Text;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

public static partial class DashboardBuilder
{
    /// <summary>How many shipped items the summary lists.</summary>
    public const int ShippedListed = 10;

    /// <summary>
    /// XAD-95: a short summary of the range (a week, by default) to paste into a check-in or a status update: tickets
    /// closed, sessions run, pull requests merged, the time measures, the cost, and what shipped. Plain text with dashes,
    /// which reads the same in a chat, an email or a ticket.
    /// </summary>
    internal static DashboardReport WithSummary(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        bool In(DateTimeOffset? at) => at is { } a && range.Contains(HistoryDays.DayOf(a, zone));
        var opened = report.OpenedClosed.Bars.Sum(b => (int)b.Values[0]);
        var closed = report.OpenedClosed.Bars.Sum(b => (int)b.Values[1]);
        var started = report.Sessions.Bars.Sum(b => (int)b.Values[0]);
        var merged = report.PullRequests.Bars.Sum(b => (int)b.Values[1]);
        var ended = report.SessionEndings.Where(e => e.Name != "Still running").ToList();
        var cost = history.Sessions.Sum(s => s.Days.Where(d => range.Contains(d.Day)).Sum(d => d.Cost));
        var backlog = report.OpenedClosed.HasLine
            ? $"backlog {history.Tickets.Count(t => t.OpenAt(Start(range.From, zone).AddTicks(-1)))} → {report.OpenedClosed.Line[^1]:0}"
            : "";

        var text = new StringBuilder();
        text.AppendLine(range.Days == 7 ? $"Week of {range.Text} ({input.Scope.Name})" : $"{range.Text} ({input.Scope.Name})");
        text.AppendLine();
        text.AppendLine($"- {closed} {Plural(closed, "ticket")} closed, {opened} opened" + (backlog.Length > 0 ? $" ({backlog})" : ""));
        text.AppendLine($"- {started} agent {Plural(started, "session")} run" + (ended.Sum(e => e.Count) is > 0 and var done
            ? $"; {done} finished: {string.Join(", ", ended.Where(e => e.Count > 0).Select(e => $"{e.Count} {e.Name.ToLowerInvariant()}"))}"
            : ""));
        text.AppendLine($"- {merged} pull {Plural(merged, "request")} merged" + (report.CheckPassRate is { } rate ? $"; checks passed first time on {rate:0}%" : ""));
        if (report.TicketCycle.Count > 0 || report.SessionLength.Count > 0)
        {
            text.AppendLine($"- Time to finish a ticket: {report.TicketCycle.MedianText} (median); a session: {report.SessionLength.MedianText}");
        }

        if (report.Figures.FirstOrDefault(f => f.Label == "Waiting on you") is { } waiting)
        {
            text.AppendLine($"- Waiting on me: {waiting.Value} in all" + (waiting.Note.StartsWith("median", StringComparison.Ordinal) ? $", {waiting.Note}" : ""));
        }

        text.AppendLine($"- Agent cost: {SessionCard.Money(cost)}");

        // What shipped: the pull requests merged, then the tickets closed that no merged pull request names.
        var shipped = history.PullRequests.Where(p => In(p.MergedAt)).OrderBy(p => p.MergedAt)
            .Select(p => $"{p.Title} (#{p.Number})")
            .ToList();
        var named = string.Join(' ', history.PullRequests.Where(p => In(p.MergedAt)).Select(p => $"{p.Title} {p.Branch}"));
        shipped.AddRange(history.Tickets.Where(t => In(t.ClosedAt) && !named.Contains(t.Key, StringComparison.OrdinalIgnoreCase)
                && !history.Sessions.Any(s => s.Tickets.Contains(t.Key, StringComparer.OrdinalIgnoreCase) && named.Contains(s.Branch, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.ClosedAt)
            .Select(t => $"{t.Key} {t.Title}"));
        if (shipped.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("Shipped:");
            foreach (var item in shipped.Take(ShippedListed))
            {
                text.AppendLine($"- {item}");
            }

            if (shipped.Count > ShippedListed)
            {
                text.AppendLine($"- and {shipped.Count - ShippedListed} more");
            }
        }

        return report with { Summary = text.ToString().TrimEnd() };
    }
}
