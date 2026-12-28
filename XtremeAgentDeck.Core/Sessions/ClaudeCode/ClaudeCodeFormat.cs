using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// What the board knows about the files Claude Code writes for itself. They are not a published format and can
/// change with any update, so the reader keeps track of which versions it was checked with, which records it
/// knows, and says plainly when a file can't be read instead of showing a wrong card.
/// </summary>
public static class ClaudeCodeFormat
{
    /// <summary>
    /// The Claude Code versions (major.minor) the reader was checked with, against the recorded files in the
    /// tests. A newer one gets a warning on the board until it is checked and added here.
    /// </summary>
    public static ImmutableList<Version> CheckedVersions { get; } = [new(1, 0), new(2, 0), new(2, 1)];

    /// <summary>
    /// The record types Claude Code writes that the reader knows, whether it uses them or skips them on purpose.
    /// Anything else is new: it is skipped too, and noted.
    /// </summary>
    public static ImmutableHashSet<string> KnownRecordTypes { get; } = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "user", "assistant", "system", "summary", "custom-title", "last-prompt", "attachment", "progress",
        "file-history-snapshot", "file-history-delta", "queue-operation", "agent-name", "mode", "tools-used",
        "derived-from", "bridge-session", "api-request", "api-request-route", "api-request-shape", "api-request-blob",
        "call-started", "data-flow-records", "atis-latch", "cost-state", "pr-link", "artifact-autoreact-ledger");

    /// <summary>The version from its text ("2.1.358"); null when it isn't one.</summary>
    public static Version? Parse(string? text) =>
        System.Version.TryParse(text?.Trim().Split('-', '+')[0], out var version) ? version : null;

    /// <summary>True when a version's major.minor is one the reader was checked with (any patch).</summary>
    public static bool IsChecked(string? text) =>
        Parse(text) is { } version && CheckedVersions.Any(v => v.Major == version.Major && v.Minor == version.Minor);

    /// <summary>The newest version the reader was checked with, as text ("2.1").</summary>
    public static string NewestChecked => CheckedVersions.Max()!.ToString(2);

    /// <summary>
    /// Why a transcript that was read gave nothing to show, or null when it gave something. A file with no
    /// lines at all is a session that just started, and one with only known bookkeeping records is no session:
    /// neither is a problem.
    /// </summary>
    public static string? ProblemOf(TranscriptSummary summary)
    {
        if (summary.MessagesRead > 0 || summary.Title is { Length: > 0 } || summary.SummaryTitle is { Length: > 0 }
            || summary.LinesRead + summary.LinesUnreadable == 0)
        {
            return null;
        }

        if (summary.LinesUnreadable == 0 && summary.UnknownTypes.IsEmpty)
        {
            // Only records the reader knows and skips (file history, queue operations): Claude Code's bookkeeping,
            // not a session to show, and not a problem.
            return null;
        }

        if (summary.LinesRead == 0)
        {
            return $"none of its {summary.LinesUnreadable} lines could be read";
        }

        var newer = summary.UnknownTypes.IsEmpty ? "" : $" (new kinds of record: {string.Join(", ", summary.UnknownTypes.Order().Take(3))})";
        return $"it has no messages the board knows how to read{newer}; Claude Code may have changed its format";
    }

    /// <summary>
    /// A warning for the board when its cards came from a Claude Code newer than any the reader was checked with;
    /// null when every version is a checked one.
    /// </summary>
    public static string? WarningFor(IEnumerable<SessionCard> cards)
    {
        var unchecked_ = cards
            .Where(c => c.Agent == SessionRules.AgentName && c.ToolVersion.Length > 0 && !IsChecked(c.ToolVersion))
            .Select(c => (Text: c.ToolVersion, Version: Parse(c.ToolVersion)))
            .Where(v => v.Version is not null && v.Version > CheckedVersions.Max())
            .OrderByDescending(v => v.Version)
            .Select(v => v.Text)
            .FirstOrDefault();
        return unchecked_ is null
            ? null
            : $"Claude Code {unchecked_} is newer than the versions this board was checked with (up to {NewestChecked}). If a card looks wrong, report it.";
    }
}
