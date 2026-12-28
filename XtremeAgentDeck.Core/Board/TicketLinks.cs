using System.Collections.Immutable;
using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// Ties sessions to the tickets they work on, by the link in their first prompt or by the ticket key in
/// their branch ("agent/shop-41-show-delivery-dates").
/// </summary>
public static class TicketLinks
{
    /// <summary>True when the session works on the ticket with this key.</summary>
    public static bool WorksOn(SessionCard card, string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        if (card.HasSource && string.Equals(card.SourceText, key, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return BranchNames(card.Branch, key);
    }

    /// <summary>True when the session works on the item: by its key, or by the item's link in the session's first prompt.</summary>
    public static bool WorksOn(SessionCard card, FeedItem item) =>
        WorksOn(card, item.Key)
        || (card.SourceLink is { } link && SameLink(link, item.Url));

    /// <summary>
    /// True when the link and the text are the same address, compared escaped (<see cref="Uri.AbsoluteUri"/>):
    /// <see cref="Uri.ToString"/> unescapes, so "%20" or "%3D" in a mail or message link would never match.
    /// </summary>
    public static bool SameLink(Uri link, string url) =>
        url.Length > 0 && Uri.TryCreate(url, UriKind.Absolute, out var other)
        && string.Equals(link.AbsoluteUri, other.AbsoluteUri, StringComparison.OrdinalIgnoreCase);

    /// <summary>The form a link is compared in: escaped, as <see cref="SameLink"/> does; blank when it isn't one.</summary>
    public static string LinkKey(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsoluteUri : "";

    /// <summary>True when a branch is named after the ticket: its last part is the key, or starts with the key and a dash.</summary>
    public static bool BranchNames(string? branch, string key)
    {
        if (string.IsNullOrWhiteSpace(branch) || key.Length == 0)
        {
            return false;
        }

        var last = branch.Split('/')[^1];
        return last.Equals(key, StringComparison.OrdinalIgnoreCase)
            || (last.Length > key.Length && last.StartsWith(key, StringComparison.OrdinalIgnoreCase) && last[key.Length] is '-' or '_');
    }

    /// <summary>
    /// Keeps work tied to an open ticket out of Ready to archive: such a card goes back to Ready to review,
    /// saying which ticket is still open. Only tickets the feed knows about are checked.
    /// </summary>
    public static ImmutableList<SessionCard> Settle(IEnumerable<SessionCard> cards, IEnumerable<FeedItem> items)
    {
        var open = items.Where(i => i.Key.Length > 0 && !i.IsDone).Select(i => i.Key).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return cards.Select(card =>
        {
            if (card.Status != SessionStatus.ReadyToArchive || open.FirstOrDefault(key => WorksOn(card, key)) is not { } key)
            {
                return card;
            }

            var why = $"{key} is still open";
            return card with { Status = SessionStatus.ReadyToReview, Detail = card.Detail.Length > 0 ? $"{why} · {card.Detail}" : why };
        }).ToImmutableList();
    }
}
