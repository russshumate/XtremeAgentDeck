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

    /// <summary>
    /// Builds one lane per project. Lanes with cards waiting for you come first (the longest
    /// wait first); the rest follow, most recent activity first.
    /// </summary>
    public static ImmutableList<BoardLane> BuildLanes(
        IEnumerable<SessionCard> sessions, DateTimeOffset now, IReadOnlySet<string>? folded = null)
    {
        return sessions
            .GroupBy(s => s.Project, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                Lane = new BoardLane(g.First().Project, Build(g, now), folded?.Contains(g.Key) == true),
                OldestWait = g.Where(s => s.Status == SessionStatus.NeedsYou).Select(s => (DateTimeOffset?)s.LastActivity).Min(),
                Latest = g.Max(s => s.LastActivity),
            })
            .OrderBy(x => x.OldestWait is null)
            .ThenBy(x => x.OldestWait)
            .ThenByDescending(x => x.Latest)
            .Select(x => x.Lane)
            .ToImmutableList();
    }

    /// <summary>
    /// True when the card matches every word of the search: each word must appear in the title,
    /// project, branch, folder, detail, agent or column name. A blank search matches everything.
    /// </summary>
    public static bool Matches(SessionCard card, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        string[] fields = [card.Title, card.Project, card.Branch, card.Folder, card.Detail, card.Agent, TitleOf(card.Status)];
        return search
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => fields.Any(f => f.Contains(word, StringComparison.OrdinalIgnoreCase)));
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
