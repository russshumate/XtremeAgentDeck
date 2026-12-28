using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Board;

/// <summary>How a session that worked on its own says it finished, on the last line of its last message.</summary>
public enum WorkReport
{
    /// <summary>It said nothing of the kind.</summary>
    None,

    /// <summary>"Report: ready to ship": the work is done and checked.</summary>
    ReadyToShip,

    /// <summary>"Report: findings": it found things for you to read (a summary, an investigation).</summary>
    Findings,

    /// <summary>"Report: blocked: why": it couldn't go on.</summary>
    Blocked,
}

/// <summary>
/// Reads and writes the report line an unattended session ends with. Only an explicit line counts: the card never
/// guesses a report from the agent's prose.
/// </summary>
public static partial class WorkReports
{
    /// <summary>What an unattended session is asked to end with.</summary>
    public const string Instructions =
        "When you finish, end your last message with exactly one of these lines:\n"
        + "Report: ready to ship\n"
        + "Report: findings\n"
        + "Report: blocked: <why, in one sentence>";

    /// <summary>The report in a message, from its last report line; None when it has none.</summary>
    public static (WorkReport Report, string Note) Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return (WorkReport.None, "");
        }

        Match? last = null;
        foreach (Match match in ReportLine().Matches(text))
        {
            last = match;
        }

        if (last is null)
        {
            return (WorkReport.None, "");
        }

        var note = last.Groups["note"].Value.Trim().TrimEnd('*').Trim();
        return last.Groups["kind"].Value.ToLowerInvariant() switch
        {
            "ready to ship" => (WorkReport.ReadyToShip, ""),
            "findings" => (WorkReport.Findings, note),
            _ => (WorkReport.Blocked, note),
        };
    }

    /// <summary>The report in words, for the card: "Ready to ship", "Findings to read", "Blocked: why".</summary>
    public static string TextOf(WorkReport report, string note) => report switch
    {
        WorkReport.ReadyToShip => "Ready to ship",
        WorkReport.Findings => "Findings to read",
        WorkReport.Blocked => note.Length > 0 ? $"Blocked: {note}" : "Blocked",
        _ => "",
    };

    [GeneratedRegex(@"^[\s>*_`-]*Report\**\s*:\**\s*(?<kind>ready to ship|findings|blocked)\b[\s:\u2014\u2013.-]*(?<note>[^\r\n]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ReportLine();
}
