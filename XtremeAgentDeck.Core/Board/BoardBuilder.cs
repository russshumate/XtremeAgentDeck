using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>Arranges sessions into the board's columns.</summary>
public static class BoardBuilder
{
    /// <summary>The columns in board order. <see cref="SessionStatus.NeedsYou"/> always comes first.</summary>
    public static IReadOnlyList<SessionStatus> ColumnOrder { get; } =
        [SessionStatus.NeedsYou, SessionStatus.Working, SessionStatus.ReadyToReview, SessionStatus.Done];

    /// <summary>The display title of a column.</summary>
    public static string TitleOf(SessionStatus status) => status switch
    {
        SessionStatus.NeedsYou => "Needs you",
        SessionStatus.Working => "Working",
        SessionStatus.ReadyToReview => "Ready to review",
        SessionStatus.Done => "Done",
        _ => status.ToString(),
    };

    /// <summary>
    /// Builds every column, empty ones included. In <see cref="SessionStatus.NeedsYou"/> the card that has
    /// waited longest comes first; every other column shows the most recent activity first.
    /// </summary>
    public static ImmutableList<BoardColumn> Build(IEnumerable<SessionCard> sessions, DateTimeOffset now)
    {
        var byStatus = sessions
            .Select(s => s with { AgeText = FormatAge(now - s.LastActivity) })
            .ToLookup(s => s.Status);

        return ColumnOrder
            .Select(status =>
            {
                var cards = status == SessionStatus.NeedsYou
                    ? byStatus[status].OrderBy(s => s.LastActivity)
                    : byStatus[status].OrderByDescending(s => s.LastActivity);
                return new BoardColumn(status, TitleOf(status), cards.ToImmutableList());
            })
            .ToImmutableList();
    }

    /// <summary>Formats an age as short text: "now", "12m", "3h" or "2d".</summary>
    public static string FormatAge(TimeSpan age) => age switch
    {
        { TotalMinutes: < 1 } => "now",
        { TotalHours: < 1 } => $"{(int)age.TotalMinutes}m",
        { TotalDays: < 1 } => $"{(int)age.TotalHours}h",
        _ => $"{(int)age.TotalDays}d",
    };
}
