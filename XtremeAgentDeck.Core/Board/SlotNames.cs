using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The names of numbered slots and of the sessions in them. While a session works in a numbered slot's folder its name
/// starts with the slot, so Claude Desktop's sidebar says which slot is doing what: "start-2 · SHOP-12 Fix the login".
/// When the slot frees up, the name goes back to the plain "Start slot 2".
/// </summary>
public static class SlotNames
{
    /// <summary>About how long a working name may be before it is cut with an ellipsis (the " (auto)" mark comes after).</summary>
    public const int MaxLength = 55;

    /// <summary>What ends the name of work in an Auto slot.</summary>
    public const string AutoMark = " (auto)";

    /// <summary>A numbered slot's folder name: "start-2", "auto-3"; blank for no pool or no number.</summary>
    public static string FolderName(SlotPool? pool, int slot) =>
        pool is { } p && slot > 0 ? $"{p.ToString().ToLowerInvariant()}-{slot}" : "";

    /// <summary>A free slot's plain name: "Start slot 2", "Auto slot 3", "Long slot 1".</summary>
    public static string Plain(SlotPool pool, int slot) => $"{pool} slot {slot}";

    /// <summary>
    /// The name of work in a slot: the slot, then the ticket's key and summary (or, with no ticket, what the session
    /// works on), cut to about <see cref="MaxLength"/> characters with an ellipsis. Work in an Auto slot ends " (auto)".
    /// "start-2 · SHOP-12 Fix the login", "auto-1 · SHOP-7 Nightly price import (auto)".
    /// </summary>
    public static string Working(SlotPool pool, int slot, string? key, string? summary)
    {
        var work = string.Join(" ", new[] { key?.Trim() ?? "", Clean(summary, key) }.Where(p => p.Length > 0));
        var name = Cut(work.Length > 0 ? $"{FolderName(pool, slot)} \u00B7 {work}" : FolderName(pool, slot), MaxLength);
        return pool == SlotPool.Auto ? name + AutoMark : name;
    }

    /// <summary>
    /// The name the session should have in Claude Desktop, by its slot: its working name while it holds the slot, the
    /// plain slot name once the slot is free (it is archived). Null when it doesn't work in a numbered slot.
    /// </summary>
    /// <param name="card">The card, with its folder's pool and slot and whether it is archived marked.</param>
    /// <param name="ticketTitle">A ticket's summary by its key, when the feed knows it.</param>
    public static string? Wanted(SessionCard card, Func<string, string?>? ticketTitle = null)
    {
        if (card.FolderPool is not { } pool || card.FolderSlot <= 0)
        {
            return null;
        }

        if (card.IsArchived)
        {
            return Plain(pool, card.FolderSlot);
        }

        var key = Feed.TicketKeys.In(card).FirstOrDefault();
        var summary = key is null ? card.Title
            : ticketTitle?.Invoke(key) is { Length: > 0 } title ? title
            : card.Tickets.FirstOrDefault(t => t.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Title is { Length: > 0 } known ? known
            : card.Title;
        return Working(pool, card.FolderSlot, key, summary);
    }

    /// <summary>True when the name is the board's working name for that slot: "start-2 · …".</summary>
    public static bool IsSlotName(string? name, string slot) =>
        slot.Length > 0 && (name ?? "").StartsWith(slot + " \u00B7 ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What a session's name says it works on, without the slot this board put in front of it: "start-2 · SHOP-12 Fix
    /// the login" and "auto-1 · SHOP-7 Nightly (auto)" give "SHOP-12 Fix the login" and "SHOP-7 Nightly"; a free slot's
    /// plain name ("Start slot 2") gives "", since it says nothing about the session. Other names come back trimmed.
    /// </summary>
    public static string WorkOf(string? name)
    {
        var text = (name ?? "").Trim();
        foreach (var pool in Enum.GetValues<SlotPool>())
        {
            var plain = $"{pool} slot ";
            if (text.StartsWith(plain, StringComparison.OrdinalIgnoreCase) && int.TryParse(text[plain.Length..], out var n) && n > 0)
            {
                return "";
            }
        }

        var dot = text.IndexOf(" \u00B7 ", StringComparison.Ordinal);
        if (dot <= 0 || FolderPools.Numbered(text[..dot]) is null)
        {
            return text;
        }

        text = text[(dot + 3)..].Trim();
        return text.EndsWith(AutoMark, StringComparison.Ordinal) ? text[..^AutoMark.Length].TrimEnd() : text;
    }

    /// <summary>The summary without the key it may already start with, nor a name this board gave it before.</summary>
    private static string Clean(string? summary, string? key)
    {
        var text = (summary ?? "").Trim();
        // A title that is already a slot name ("start-2 · SHOP-12 Fix…") keeps only its work.
        var dot = text.IndexOf(" \u00B7 ", StringComparison.Ordinal);
        if (dot > 0 && FolderPools.Numbered(text[..dot]) is not null)
        {
            text = text[(dot + 3)..].Trim();
        }

        if (text.EndsWith(AutoMark, StringComparison.Ordinal))
        {
            text = text[..^AutoMark.Length].TrimEnd();
        }

        if (key is { Length: > 0 } && text.StartsWith(key, StringComparison.OrdinalIgnoreCase))
        {
            text = text[key.Length..].TrimStart(' ', ':', '-', '\u2013', '\u2014').Trim();
        }

        return text;
    }

    /// <summary>The text cut to at most <paramref name="max"/> characters, at a word where one is near, ending in an ellipsis.</summary>
    public static string Cut(string text, int max)
    {
        if (text.Length <= max)
        {
            return text;
        }

        var room = max - 1;
        var space = text.LastIndexOf(' ', room);
        var end = space >= room - 12 && space > 0 ? space : room;
        return text[..end].TrimEnd(' ', '\u00B7', ',', ';', ':', '-') + "\u2026";
    }
}
