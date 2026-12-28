using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>Which part of the Feed column shows.</summary>
public enum FeedFilter
{
    /// <summary>All the open work waiting to be started.</summary>
    All,

    /// <summary>Only what is yours: tickets assigned to you, mail addressed to you.</summary>
    AssignedToYou,

    /// <summary>Only what changed lately.</summary>
    ChangedRecently,
}

/// <summary>
/// The Feed column, the board's first: the open work waiting to be started, from every source. An item whose
/// ticket already has a session on the board leaves the column, and the session's card takes its place.
/// </summary>
public static class FeedColumn
{
    /// <summary>How far back a change counts as recent.</summary>
    public static TimeSpan Recent { get; } = TimeSpan.FromDays(7);

    /// <summary>
    /// The items still waiting to be started: open, and with no session on the board working on them. Items
    /// with no key (an email, a message) can't be matched to a session, so they stay.
    /// </summary>
    public static ImmutableList<FeedItem> Waiting(IEnumerable<FeedItem> items, IEnumerable<SessionCard> sessions)
    {
        var cards = sessions.ToList();
        return [.. items.Where(item => !item.IsDone && (item.Key.Length == 0 || !cards.Any(card => TicketLinks.WorksOn(card, item.Key))))];
    }

    /// <summary>True when the item shows under the filter.</summary>
    public static bool Passes(FeedItem item, FeedFilter filter, DateTimeOffset now) => filter switch
    {
        FeedFilter.AssignedToYou => item.IsMine,
        FeedFilter.ChangedRecently => now - item.When <= Recent,
        _ => true,
    };

    /// <summary>The column's items: waiting to be started, then narrowed by the filter, newest first as they came.</summary>
    public static ImmutableList<FeedItem> Show(IEnumerable<FeedItem> items, IEnumerable<SessionCard> sessions, FeedFilter filter, DateTimeOffset now) =>
        [.. Waiting(items, sessions).Where(i => Passes(i, filter, now))];

    /// <summary>A filter from its name ("All", "AssignedToYou", "ChangedRecently"); anything else is All.</summary>
    public static FeedFilter Parse(string? name) =>
        Enum.TryParse<FeedFilter>(name, ignoreCase: true, out var filter) ? filter : FeedFilter.All;

    /// <summary>The filter's label, with how many items it would show.</summary>
    public static string Label(FeedFilter filter, int count) => filter switch
    {
        FeedFilter.AssignedToYou => $"Mine ({count})",
        FeedFilter.ChangedRecently => $"Changed ({count})",
        _ => $"All ({count})",
    };
}
