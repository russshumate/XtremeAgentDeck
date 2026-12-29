using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>A part of a whole, in words: "Merged 20 (63%)".</summary>
public sealed record Breakdown(string Name, int Count, string Text);

public static partial class DashboardBuilder
{
    /// <summary>
    /// XAD-89: sessions started and finished each day, the most that ran at once each day as a line, and how the ones
    /// that ended in the range ended.
    /// </summary>
    internal static DashboardReport WithSessions(DashboardReport report, DailyHistory history, DashboardInput input)
    {
        var range = input.Range;
        var zone = input.Zone;
        int StartedOn(DateOnly day) => history.Sessions.Count(s => HistoryDays.DayOf(s.StartedAt, zone) == day);
        int FinishedOn(DateOnly day) => history.Sessions.Count(s => s.EndedAt is { } e && HistoryDays.DayOf(e, zone) == day);

        var chart = Chart.Daily("Agent sessions per day", range, [new ChartSeries("Started"), new ChartSeries("Finished")],
            day => [StartedOn(day), FinishedOn(day)],
            day => history.Sessions.Where(s => HistoryDays.DayOf(s.StartedAt, zone) == day).OrderBy(s => s.StartedAt)
                .Select(s => $"{s.Title} ({s.Project})"));
        var peaks = range.EachDay.Select(day => (double)PeakOn(history.Sessions, day, input)).ToImmutableList();
        chart = chart with
        {
            Bars = [.. chart.Bars.Select((b, i) => b with { Text = $"{b.Text}, at most {peaks[i]:0} at once" })],
            Line = peaks,
            LineName = "Most at once",
            LineFormat = ChartFormat.Count,
        };

        var ended = history.Sessions.Where(s => s.EndedAt is { } e && range.Contains(HistoryDays.DayOf(e, zone))).ToList();
        var running = history.Sessions.Count(s => s.EndedAt is null && HistoryDays.DayOf(s.StartedAt, zone) <= range.To);
        var endings = new[] { (Ending: SessionEnding.Merged, Name: "Merged"), (Ending: SessionEnding.Reviewed, Name: "Reviewed"), (Ending: SessionEnding.Abandoned, Name: "Abandoned") }
            .Select(e => (e.Name, Count: ended.Count(s => s.Ending == e.Ending)))
            .Select(e => new Breakdown(e.Name, e.Count, $"{e.Name} {e.Count}{Percent(e.Count, ended.Count)}"))
            .Append(new Breakdown("Still running", running, $"Still running {running}"))
            .ToImmutableList();
        var started = chart.Bars.Sum(b => (int)b.Values[0]);
        var peak = peaks.DefaultIfEmpty(0).Max();
        return report with
        {
            Sessions = chart with
            {
                Summary = started == 0 && ended.Count == 0
                    ? "No agent sessions in these days."
                    : $"{started} started, {ended.Count} finished. At most {peak:0} ran at once, on {Chart.DayName(range.From.AddDays(peaks.IndexOf(peak)))}. "
                        + string.Join(", ", endings.Take(3).Select(e => e.Text.ToLowerInvariant())) + ".",
            },
            SessionEndings = endings,
        };
    }

    /// <summary>The most sessions that ran at the same moment on a day.</summary>
    internal static int PeakOn(IEnumerable<SessionFact> sessions, DateOnly day, DashboardInput input)
    {
        var from = Start(day, input.Zone);
        var to = Start(day.AddDays(1), input.Zone);
        if (to > input.Now)
        {
            to = input.Now;
        }

        var events = sessions.Where(s => s.RanDuring(from, to))
            .SelectMany(s => new[] { (At: s.StartedAt < from ? from : s.StartedAt, Step: 1), (At: s.EndedAt is { } e && e < to ? e : to, Step: -1) })
            .OrderBy(e => e.At).ThenBy(e => e.Step);
        var now = 0;
        var peak = 0;
        foreach (var e in events)
        {
            now += e.Step;
            peak = Math.Max(peak, now);
        }

        return peak;
    }

    /// <summary>" (63%)", or nothing when there is no whole.</summary>
    internal static string Percent(int part, int whole) => whole == 0 ? "" : $" ({Math.Round(100.0 * part / whole):0}%)";
}
