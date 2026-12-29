using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Ranks the decisions waiting: steps that are hard to undo or reach outside the machine first (pushes, deploys,
/// deletions, publishing), then other commands and edits, then reading and searching. Within the same urgency, the
/// one waiting longest comes first. A step an agent never takes without you comes first of all.
/// </summary>
public static partial class ApprovalRanking
{
    /// <summary>How urgent one request is.</summary>
    public static Urgency UrgencyOf(string tool, string request)
    {
        if (tool is "Read" or "Grep" or "Glob" or "LS" or "WebSearch" or "WebFetch" or "TodoWrite" or "NotebookRead")
        {
            return Urgency.Low;
        }

        return Risky().IsMatch(request) ? Urgency.High : Urgency.Normal;
    }

    /// <summary>The approvals, most urgent first, then longest waiting first.</summary>
    public static ImmutableList<Approval> Rank(IEnumerable<Approval> approvals) =>
        [.. approvals
            .Select(a => a with { Urgency = a.IsGuarded ? Urgency.High : UrgencyOf(a.Tool, a.Request) })
            .OrderByDescending(a => a.Urgency)
            .ThenByDescending(a => a.IsGuarded)
            .ThenBy(a => a.AskedAt)];

    [GeneratedRegex(@"(?ix)\b(git\s+push|push\s+--force|--force\b|reset\s+--hard|rm\s+-r|rm\s+-rf|rmdir|del\s+/|Remove-Item|drop\s+(table|database)|truncate\s|delete\s+from|deploy|publish|release|kubectl|terraform\s+(apply|destroy)|az\s|aws\s|gcloud\s|npm\s+publish|dotnet\s+nuget\s+push|docker\s+push|curl\s.*-X\s*(POST|PUT|DELETE)|shutdown|format\s|mkfs|chmod\s+-R|sudo\b|send-?mail|gh\s+(pr\s+merge|release))", RegexOptions.None, 200)]
    private static partial Regex Risky();
}
