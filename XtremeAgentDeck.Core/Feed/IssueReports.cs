using System.Collections.Immutable;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// The app's last log lines, kept in memory, so a report of a problem can say what the app was doing. Nothing is
/// written to disk; the lines are masked before they go into a report.
/// </summary>
public sealed class RecentLog(int capacity = 200)
{
    private readonly Queue<string> _lines = new();

    /// <summary>The app's own log.</summary>
    public static RecentLog Shared { get; } = new();

    public void Add(string line)
    {
        lock (_lines)
        {
            _lines.Enqueue(line);
            while (_lines.Count > capacity)
            {
                _lines.Dequeue();
            }
        }
    }

    /// <summary>The last lines, oldest first.</summary>
    public ImmutableList<string> Last(int count)
    {
        lock (_lines)
        {
            return [.. _lines.Skip(Math.Max(0, _lines.Count - count))];
        }
    }
}

/// <summary>A problem found while using the app, to file as a ticket in the app's own project.</summary>
/// <param name="Summary">One line on what went wrong.</param>
/// <param name="WhatHappened">What you did, what you expected and what happened instead.</param>
/// <param name="AppVersion">The app's version.</param>
/// <param name="Screen">Where in the app it happened.</param>
/// <param name="LogLines">The last log lines, already masked.</param>
public sealed record IssueReport(string Summary, string WhatHappened, string AppVersion, string Screen, ImmutableList<string> LogLines)
{
    /// <summary>The most log lines a report carries.</summary>
    public const int MaxLogLines = 40;

    /// <summary>
    /// A report with its text and log lines masked like anything that leaves the desktop: keys, tokens, passwords
    /// and your own hidden words become markers.
    /// </summary>
    public static IssueReport Masked(string summary, string whatHappened, string appVersion, string screen, IEnumerable<string> log, SecretMasker masker) =>
        new(masker.Mask(summary.Trim()), masker.Mask(whatHappened.Trim()), appVersion, masker.Mask(screen),
            [.. log.TakeLast(MaxLogLines).Select(l => masker.Mask(l))]);

    /// <summary>
    /// The project to file it in, by key; blank for the project reports go to (Settings > Connections > Jira).
    /// </summary>
    public string Project { get; init; } = "";

    /// <summary>The issue type, such as "Task"; blank for a Bug (or a Task where the project has no Bug type).</summary>
    public string IssueType { get; init; } = "";

    /// <summary>The ticket's labels; null for the label every problem report carries.</summary>
    public ImmutableList<string>? Labels { get; init; }

    /// <summary>True when it is a ticket made from a session rather than a problem with the app.</summary>
    public bool FromSession { get; init; }

    /// <summary>The ticket's title.</summary>
    public string Title => Summary.Length > 0 ? Summary : FromSession ? "Work from an agent session" : "Problem reported from the app";

    /// <summary>What the report will hold besides your words, as one line for the form.</summary>
    public string IncludedText => $"Also sent: version {AppVersion}, the screen ({Screen}) and the last {LogLines.Count} log lines, masked.";
}

/// <summary>How filing a report went.</summary>
/// <param name="Key">The new ticket's key, when it was filed.</param>
public sealed record IssueFiled(bool Succeeded, string Message, string Key = "", string Url = "")
{
    /// <summary>The id of the source that filed it, as its feed items' ids start; blank when unknown.</summary>
    public string Source { get; init; } = "";
}

/// <summary>
/// A source that can file a ticket: a problem with the app in the app's own project, or a session's work in the
/// project it names, with its labels and issue type. Optional, like the others.
/// </summary>
public interface IIssueFiler
{
    /// <summary>Files the report as a ticket. Should not throw: the result says how it went.</summary>
    ValueTask<IssueFiled> FileAsync(IssueReport report, CancellationToken ct);
}
