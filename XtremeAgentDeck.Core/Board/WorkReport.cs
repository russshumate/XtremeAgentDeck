using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// How a session says it finished, on the last line of its last message. An unattended session is asked for one of the
/// first three; any session may end with the others, and its card then says why it needs you.
/// </summary>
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

    /// <summary>"Report: needs a review": the work is done and wants your eyes before it goes on.</summary>
    Review,

    /// <summary>"Report: needs a decision: what": it has options and needs you to pick.</summary>
    Decision,

    /// <summary>"Report: wants to discuss: what": something to talk through before going on.</summary>
    Discuss,

    /// <summary>"Report: for your information: what": nothing to do, only to know.</summary>
    Fyi,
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
            "needs a review" or "needs review" => (WorkReport.Review, note),
            "needs a decision" or "needs decision" => (WorkReport.Decision, note),
            "wants to discuss" or "discuss" => (WorkReport.Discuss, note),
            "for your information" or "fyi" => (WorkReport.Fyi, note),
            _ => (WorkReport.Blocked, note),
        };
    }

    /// <summary>The report in words, for the card: "Ready to ship", "Findings to read", "Blocked: why".</summary>
    public static string TextOf(WorkReport report, string note) => report switch
    {
        WorkReport.ReadyToShip => "Ready to ship",
        WorkReport.Findings => "Findings to read",
        WorkReport.Blocked => note.Length > 0 ? $"Blocked: {note}" : "Blocked",
        WorkReport.Review => note.Length > 0 ? $"Needs a review: {note}" : "Needs a review",
        WorkReport.Decision => note.Length > 0 ? $"Needs a decision: {note}" : "Needs a decision",
        WorkReport.Discuss => note.Length > 0 ? $"Wants to discuss: {note}" : "Wants to discuss",
        WorkReport.Fyi => note.Length > 0 ? $"For your information: {note}" : "For your information",
        _ => "",
    };

    [GeneratedRegex(@"^[\s>*_`-]*Report\**\s*:\**\s*(?<kind>ready to ship|findings|blocked|needs a review|needs review|needs a decision|needs decision|wants to discuss|discuss|for your information|fyi)\b[\s:\u2014\u2013.-]*(?<note>[^\r\n]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ReportLine();
}
