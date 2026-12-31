using System.Collections.Immutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>A ticket a session works on, as its card shows it: the key, where it stands, and its epic.</summary>
/// <param name="Key">The ticket key, such as "SHOP-41".</param>
public sealed record TicketRef(string Key)
{
    /// <summary>The ticket's title.</summary>
    public string Title { get; init; } = "";

    /// <summary>Its status, such as "In Progress"; blank until it is known.</summary>
    public string Status { get; init; } = "";

    /// <summary>True when it is finished.</summary>
    public bool IsDone { get; init; }

    /// <summary>A link to the ticket.</summary>
    public string Url { get; init; } = "";

    /// <summary>The epic it belongs to, by key; blank when it has none.</summary>
    public string EpicKey { get; init; } = "";

    /// <summary>The epic's title.</summary>
    public string EpicTitle { get; init; } = "";

    /// <summary>The key and status, as the card's chip shows them ("SHOP-41 · In Progress").</summary>
    [JsonIgnore]
    public string Text => Status.Length > 0 ? $"{Key} · {Status}" : Key;

    /// <summary>The epic, as one line ("Epic: Checkout"); blank when there is none.</summary>
    [JsonIgnore]
    public string EpicText => EpicTitle.Length > 0 ? $"Epic: {EpicTitle}" : EpicKey.Length > 0 ? $"Epic: {EpicKey}" : "";

    /// <summary>True when the card names the ticket's epic.</summary>
    [JsonIgnore]
    public bool HasEpic => EpicText.Length > 0;

    /// <summary>The link, when it is a web address.</summary>
    [JsonIgnore]
    public Uri? Link => Uri.TryCreate(Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    /// <summary>The words search looks in.</summary>
    [JsonIgnore]
    public string SearchText => string.Join(' ', Key, Status, Title, EpicKey, EpicTitle);
}

/// <summary>
/// A source that can look tickets up by key, for the cards of sessions that work on them, whether or not they
/// are in the feed. Optional: a source that can't, simply doesn't implement it.
/// </summary>
public interface ITicketDirectory
{
    /// <summary>The tickets it has among the keys; keys it doesn't know are left out. Should not throw.</summary>
    ValueTask<IReadOnlyList<TicketRef>> LookupAsync(IReadOnlyCollection<string> keys, CancellationToken ct);
}

/// <summary>
/// Finds the tickets a session works on, however it was started: the link added when work starts from the
/// feed, a key in its branch name ("agent/shop-41-delivery-dates"), and keys in its title.
/// </summary>
public static partial class TicketKeys
{
    /// <summary>The ticket keys of a session, in that order, then the tickets made from it, each once.</summary>
    public static ImmutableList<string> In(SessionCard card)
    {
        var keys = new List<string>();
        if (card.HasSource && IsKey(card.SourceText.ToUpperInvariant()))
        {
            keys.Add(card.SourceText.ToUpperInvariant());
        }

        keys.AddRange(InBranch(card.Branch));
        keys.AddRange(InText(card.Title));
        keys.AddRange(card.LinkedTickets.Select(t => t.Key));
        return [.. keys.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// The keys a branch is named after: a part of it that starts with a key ("shop-41-delivery-dates",
    /// "SHOP-41", "feature/SHOP-41_and_SHOP-42"). Keys in a branch are often lower case; they come back upper case.
    /// </summary>
    public static IEnumerable<string> InBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            yield break;
        }

        foreach (var part in branch.Split('/'))
        {
            foreach (Match m in BranchKey().Matches(part))
            {
                yield return m.Value.ToUpperInvariant();
            }
        }
    }

    /// <summary>The keys written in a text, in capitals ("Fix SHOP-41 and SHOP-42").</summary>
    public static IEnumerable<string> InText(string? text) =>
        string.IsNullOrEmpty(text) ? [] : TextKey().Matches(text).Select(m => m.Value);

    /// <summary>True when the text is a ticket key, such as "SHOP-41".</summary>
    public static bool IsKey(string text) => WholeKey().IsMatch(text);

    // A key at the start of a branch part, or after an underscore, ending at a dash, underscore or the end.
    [GeneratedRegex(@"(?<=^|_)[A-Za-z]{2}[A-Za-z0-9]{0,8}-\d+(?=$|[-_])")]
    private static partial Regex BranchKey();

    [GeneratedRegex(@"(?<![A-Za-z0-9-])[A-Z]{2}[A-Z0-9]{0,8}-\d+(?![A-Za-z0-9])")]
    private static partial Regex TextKey();

    [GeneratedRegex(@"^[A-Z][A-Z0-9]{1,9}-\d+$")]
    private static partial Regex WholeKey();
}

/// <summary>Puts the tickets each session works on onto its card.</summary>
public static class TicketBook
{
    /// <summary>
    /// The cards with their tickets: what the lookups know of each key, and the feed's newer status when it has
    /// the ticket. A key found only in a branch or title shows once a source knows the ticket, so a branch such as
    /// "fix-3-typos" doesn't show a ticket that isn't one; the key in a Source link, and a ticket made from the
    /// session, always show.
    /// </summary>
    public static ImmutableList<SessionCard> Attach(IEnumerable<SessionCard> cards, FeedSnapshot feed)
    {
        var items = feed.Items.Where(i => i.Key.Length > 0)
            .GroupBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MaxBy(i => i.When)!, StringComparer.OrdinalIgnoreCase);

        // The tickets made from the card at hand, which show whether or not a source knows them yet.
        Dictionary<string, TicketRef> linkedRefs = new(StringComparer.OrdinalIgnoreCase);
        TicketRef Ref(string key)
        {
            var known = feed.Tickets.TryGetValue(key, out var found) ? found : linkedRefs.TryGetValue(key, out var made) ? made : new TicketRef(key);
            if (items.TryGetValue(key, out var item))
            {
                known = known with
                {
                    Title = item.Title.Length > 0 ? item.Title : known.Title,
                    Status = item.Status.Length > 0 ? item.Status : known.Status,
                    IsDone = item.IsDone,
                    Url = known.Url.Length > 0 ? known.Url : item.Url,
                };
            }

            return known;
        }

        return [.. cards.Select(card =>
        {
            linkedRefs = card.LinkedTickets.GroupBy(t => t.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var keys = TicketKeys.In(card);
            if (keys.IsEmpty)
            {
                return card.Tickets.IsEmpty ? card : card with { Tickets = TicketList.Empty };
            }

            var linked = card.HasSource ? card.SourceText : "";
            var shown = keys.Where(k => k.Equals(linked, StringComparison.OrdinalIgnoreCase) || linkedRefs.ContainsKey(k) || feed.Tickets.ContainsKey(k) || items.ContainsKey(k)).ToList();
            if (shown.Count == 0)
            {
                return card.Tickets.IsEmpty ? card : card with { Tickets = TicketList.Empty };
            }

            var tickets = new TicketList([.. shown.Select(Ref)]);
            return tickets.Equals(card.Tickets) ? card : card with { Tickets = tickets };
        })];
    }

    /// <summary>Every ticket key on the cards, to look up.</summary>
    public static ImmutableHashSet<string> KeysOf(IEnumerable<SessionCard> cards) =>
        cards.SelectMany(TicketKeys.In).ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
}
