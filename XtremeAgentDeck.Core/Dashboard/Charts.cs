using System.Collections.Immutable;
using System.Globalization;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>How a chart's numbers read.</summary>
public enum ChartFormat
{
    Count,
    Money,
    Minutes,
    Hours,
    Percent,
}

/// <summary>One series of bars: "Closed", "Opened".</summary>
public sealed record ChartSeries(string Name);

/// <summary>One day of a chart: a bar for each series, what a screen reader says, and what happened that day.</summary>
public sealed record ChartBar(DateOnly Day, ImmutableList<double> Values)
{
    /// <summary>"Mon Dec 28: 4 closed, 2 opened".</summary>
    public string Text { get; init; } = "";

    /// <summary>What happened that day, listed under the chart when the day is picked: "DECK-101 Feed panel".</summary>
    public ImmutableList<string> Items { get; init; } = [];

    /// <summary>The day under its bar: "Dec 28".</summary>
    public string Label => DashboardRange.Short(Day);
}

/// <summary>
/// A bar chart of days, drawn by the app with plain shapes: a bar per series each day, a reference line across (the
/// average, the daily limit), and a line over the bars (the backlog). Everything it shows is also in words, for screen
/// readers and for a look without the picture.
/// </summary>
public sealed record Chart(string Title, ImmutableList<ChartSeries> Series, ImmutableList<ChartBar> Bars)
{
    public static Chart Empty { get; } = new("", [], []);

    public ChartFormat Format { get; init; }

    /// <summary>A value drawn as a dashed line across: the average, the daily limit.</summary>
    public double? Reference { get; init; }

    /// <summary>"Average", "Daily limit".</summary>
    public string ReferenceName { get; init; } = "";

    /// <summary>A second measure drawn as a line over the bars, one point a day, on its own scale (the backlog).</summary>
    public ImmutableList<double> Line { get; init; } = [];

    public string LineName { get; init; } = "";

    public ChartFormat LineFormat { get; init; }

    /// <summary>The chart in a sentence: what a screen reader says for the whole chart.</summary>
    public string Summary { get; init; } = "";

    public bool HasLine => Line.Count == Bars.Count && Line.Count > 0;

    public bool IsEmpty => Bars.Count == 0;

    /// <summary>The top of the bars' scale: the highest bar or the reference line, whichever is higher.</summary>
    public double Max => Math.Max(Bars.SelectMany(b => b.Values).DefaultIfEmpty(0).Max(), Reference ?? 0);

    /// <summary>A number as this chart writes it.</summary>
    public string Show(double value) => Show(value, Format);

    public static string Show(double value, ChartFormat format) => format switch
    {
        ChartFormat.Money => SessionCard.Money((decimal)value),
        ChartFormat.Minutes => Duration(TimeSpan.FromMinutes(value)),
        ChartFormat.Hours => $"{value.ToString(value >= 10 ? "0" : "0.0", CultureInfo.InvariantCulture)} h",
        ChartFormat.Percent => $"{value.ToString("0", CultureInfo.InvariantCulture)}%",
        _ => value.ToString(value == Math.Round(value) ? "0" : "0.0", CultureInfo.InvariantCulture),
    };

    /// <summary>"45 min", "3 h 20 min", "2 d 4 h".</summary>
    public static string Duration(TimeSpan span) => span.TotalMinutes switch
    {
        < 1 => span.TotalSeconds < 1 ? "0 min" : "under a minute",
        < 60 => $"{Math.Round(span.TotalMinutes):0} min",
        < 24 * 60 => span.Minutes == 0 || span.TotalHours >= 10 ? $"{Math.Round(span.TotalHours):0} h" : $"{(int)span.TotalHours} h {span.Minutes} min",
        _ => span.Hours == 0 ? $"{(int)span.TotalDays} d" : $"{(int)span.TotalDays} d {span.Hours} h",
    };

    /// <summary>"Mon Dec 28".</summary>
    public static string DayName(DateOnly day) => day.ToString("ddd MMM d", CultureInfo.InvariantCulture);

    /// <summary>
    /// A chart of one bar per day: each day's values from <paramref name="valuesOf"/>, its words from the series names
    /// (as "4 closed, 2 opened"), and its list from <paramref name="itemsOf"/>.
    /// </summary>
    public static Chart Daily(
        string title, DashboardRange range, ImmutableList<ChartSeries> series, Func<DateOnly, double[]> valuesOf,
        Func<DateOnly, IEnumerable<string>>? itemsOf = null, ChartFormat format = ChartFormat.Count)
    {
        var bars = range.EachDay.Select(day =>
        {
            var values = valuesOf(day);
            var words = string.Join(", ", series.Select((s, i) => $"{Show(values[i], format)} {s.Name.ToLowerInvariant()}"));
            return new ChartBar(day, [.. values])
            {
                Text = $"{DayName(day)}: {words}",
                Items = itemsOf is null ? [] : [.. itemsOf(day)],
            };
        });
        return new Chart(title, series, [.. bars]) { Format = format };
    }
}
