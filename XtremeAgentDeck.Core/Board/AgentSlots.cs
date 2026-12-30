using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>What one agent slot shows.</summary>
public enum SlotState
{
    /// <summary>Nothing holds it: new work can start.</summary>
    Free,

    /// <summary>An agent is at work in it.</summary>
    Running,

    /// <summary>Its agent stopped mid-turn on a permission prompt or a question.</summary>
    NeedsYou,
}

/// <summary>One dot of the capacity strip: a slot, and the session holding it, if any.</summary>
/// <param name="Number">The slot's number, from 1.</param>
/// <param name="Max">How many slots there are.</param>
/// <param name="Card">The session holding it; null when it is free.</param>
public sealed record SlotDot(int Number, int Max, SessionCard? Card)
{
    /// <summary>Free, running or needs you.</summary>
    public SlotState State => Card is null ? SlotState.Free : AgentSlots.IsBlockedOnYou(Card) ? SlotState.NeedsYou : SlotState.Running;

    public bool IsFree => State == SlotState.Free;

    /// <summary>True when a session holds it, so the dot leads to its card.</summary>
    public bool IsTaken => Card is not null;

    public bool IsRunning => State == SlotState.Running;

    public bool NeedsYou => State == SlotState.NeedsYou;

    /// <summary>The session's id, for going to its card; blank when the slot is free.</summary>
    public string SessionId => Card?.Id ?? "";

    /// <summary>What the dot says to a screen reader and in its tooltip: "Slot 2 of 3: running, Fix the login page".</summary>
    public string Name => State switch
    {
        SlotState.Free => $"Slot {Number} of {Max}: free",
        SlotState.NeedsYou => $"Slot {Number} of {Max}: needs you, {Card!.Title}",
        _ => $"Slot {Number} of {Max}: running, {Card!.Title}",
    };
}

/// <summary>
/// The capacity strip: one dot per agent slot, up to the agent limit, and the sessions running over it. Built with
/// <see cref="AgentSlots.Assign"/>.
/// </summary>
/// <param name="Dots">One per slot, in order.</param>
/// <param name="Over">The sessions holding a slot beyond the limit, oldest first.</param>
/// <param name="Slots">Which slot each session holds, by session id; sessions over the limit have none.</param>
public sealed record CapacityStrip(ImmutableList<SlotDot> Dots, ImmutableList<SessionCard> Over, ImmutableDictionary<string, int> Slots)
{
    public static readonly CapacityStrip Empty = new([], [], ImmutableDictionary<string, int>.Empty);

    public int Max => Dots.Count;

    /// <summary>How many slots are taken.</summary>
    public int Used => Dots.Count(d => !d.IsFree);

    /// <summary>How many sessions hold a slot, the overflow included: what the limit counts.</summary>
    public int Running => Used + Over.Count;

    /// <summary>How many more can start now.</summary>
    public int FreeCount => Max - Used;

    public bool HasOverflow => !Over.IsEmpty;

    /// <summary>The count beside the dots: "2 of 3", or "3 of 3 + 16 over".</summary>
    public string Text => HasOverflow ? $"{Used} of {Max} + {Over.Count} over" : $"{Used} of {Max}";

    /// <summary>The strip's name for a screen reader.</summary>
    public string Name => HasOverflow
        ? $"Agent slots: all {Max} in use, and {Over.Count} more running over the limit"
        : FreeCount == 0
            ? $"Agent slots: all {Max} in use, new work waits for a free slot"
            : $"Agent slots: {Used} of {Max} in use, {FreeCount} free";

    /// <summary>The overflow's own words, for its tooltip: who runs over the limit.</summary>
    public string OverText => HasOverflow
        ? $"{Over.Count} running over the limit of {Max}: {string.Join(", ", Over.Take(5).Select(c => c.Title))}{(Over.Count > 5 ? ", …" : "")}"
        : "";

    /// <summary>The cards with the slot each holds marked on it, so every card can show it.</summary>
    public ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards) =>
        [.. cards.Select(c =>
        {
            var slot = Slots.TryGetValue(c.Id, out var n) ? n : 0;
            var over = slot == 0 && Over.Any(o => o.Id == c.Id);
            return c.Slot == slot && c.SlotMax == (slot > 0 || over ? Max : 0) && c.IsOverLimit == over
                ? c
                : c with { Slot = slot, SlotMax = slot > 0 || over ? Max : 0, IsOverLimit = over };
        })];
}

/// <summary>
/// The one rule for what takes an agent slot, used by the agent limit, the "more than you allow" warning and the
/// capacity strip alike. A session holds a slot while its agent is at work, or stopped mid-turn on a permission prompt
/// or a question. A session whose turn has ended holds none, even when its agent tool keeps the process open for the
/// next prompt; neither does work waiting for a free slot, a session you paused, or one you archived.
/// </summary>
public static class AgentSlots
{
    /// <summary>True when the session takes one of the agent slots.</summary>
    public static bool HoldsSlot(SessionCard card) =>
        !card.IsArchived && !card.IsQueued && !card.IsPaused
        && (card.Status == SessionStatus.Working || IsBlockedOnYou(card));

    /// <summary>True when the agent stopped mid-turn on you: a permission prompt or a question.</summary>
    public static bool IsBlockedOnYou(SessionCard card) => card.Wait is WaitKind.Permission or WaitKind.Question;

    /// <summary>How many sessions hold a slot.</summary>
    public static int Count(IEnumerable<SessionCard> cards) => cards.Count(HoldsSlot);

    /// <summary>
    /// Gives each session that holds a slot a numbered one, up to <paramref name="max"/>. A session keeps the slot it
    /// had in <paramref name="previous"/>; newcomers take the lowest free slots, in the order they last did something (oldest first); any left over
    /// run over the limit. A slot frees up as soon as its session no longer holds one: it ends its turn, is archived,
    /// paused or gone.
    /// </summary>
    public static CapacityStrip Assign(IEnumerable<SessionCard> cards, int max, IReadOnlyDictionary<string, int>? previous = null)
    {
        max = Math.Max(0, max);
        var holders = cards.Where(HoldsSlot).GroupBy(c => c.Id).Select(g => g.First())
            .OrderBy(c => c.LastActivity).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var bySlot = new SessionCard?[max + 1];
        var waiting = new List<SessionCard>();
        foreach (var card in holders)
        {
            if (previous is not null && previous.TryGetValue(card.Id, out var had) && had >= 1 && had <= max && bySlot[had] is null)
            {
                bySlot[had] = card;
            }
            else
            {
                waiting.Add(card);
            }
        }

        var over = ImmutableList.CreateBuilder<SessionCard>();
        var next = 1;
        foreach (var card in waiting)
        {
            while (next <= max && bySlot[next] is not null)
            {
                next++;
            }

            if (next <= max)
            {
                bySlot[next] = card;
            }
            else
            {
                over.Add(card);
            }
        }

        var dots = Enumerable.Range(1, max).Select(n => new SlotDot(n, max, bySlot[n])).ToImmutableList();
        var slots = dots.Where(d => d.Card is not null).ToImmutableDictionary(d => d.Card!.Id, d => d.Number);
        return new CapacityStrip(dots, over.ToImmutable(), slots);
    }
}
