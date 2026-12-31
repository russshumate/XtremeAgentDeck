using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Core.Board;

/// <summary>What one agent slot shows.</summary>
public enum SlotState
{
    /// <summary>Nothing holds it: new work can start.</summary>
    Free,

    /// <summary>An agent is at work in it.</summary>
    Running,
}

/// <summary>
/// The pools of agent slots, each with its own size, so work of one kind never uses up the slots of another.
/// </summary>
public enum SlotPool
{
    /// <summary>Sessions you start: from the board, a ticket or a feed item; and any the app can't tell apart (one started outside it).</summary>
    Start,

    /// <summary>Long-lasting sessions: those you moved to the Shelf. Moving one there frees its Start or Auto slot.</summary>
    Long,

    /// <summary>Sessions the Autopilot started from its trigger rules.</summary>
    Auto,
}

/// <summary>One dot of a pool's pill: a slot, and the session holding it, if any.</summary>
/// <param name="Number">The slot's number in its pool, from 1.</param>
/// <param name="Max">How many slots the pool has.</param>
/// <param name="Card">The session holding it; null when it is free.</param>
/// <param name="Pool">The pool it belongs to.</param>
public sealed record SlotDot(int Number, int Max, SessionCard? Card, SlotPool Pool = SlotPool.Start)
{
    /// <summary>Free or running: only an agent at work holds a slot.</summary>
    public SlotState State => Card is null ? SlotState.Free : SlotState.Running;

    public bool IsFree => State == SlotState.Free;

    /// <summary>True when a session holds it, so the dot leads to its card.</summary>
    public bool IsTaken => Card is not null;

    public bool IsRunning => State == SlotState.Running;

    /// <summary>The pool's colour key, the same as its cards' edges: "Start", "Long", "Auto".</summary>
    public string SlotKind => Pool.ToString();

    /// <summary>The session's id, for going to its card; blank when the slot is free.</summary>
    public string SessionId => Card?.Id ?? "";

    /// <summary>What the dot says to a screen reader and in its tooltip: "Auto slot 2 of 10: running, Fix the login page".</summary>
    public string Name => State switch
    {
        SlotState.Free => $"{Pool} slot {Number} of {Max}: free",
        _ => $"{Pool} slot {Number} of {Max}: running, {Card!.Title}",
    };
}

/// <summary>
/// One pool's pill in the header: one dot per slot, up to the pool's size, and the sessions of that pool running over
/// it. Built with <see cref="AgentSlots.Assign"/>.
/// </summary>
/// <param name="Dots">One per slot, in order.</param>
/// <param name="Over">The sessions holding a slot beyond the pool's size, oldest first.</param>
/// <param name="Slots">Which slot each session holds, by session id; sessions over the limit have none.</param>
/// <param name="Pool">The pool.</param>
public sealed record CapacityStrip(ImmutableList<SlotDot> Dots, ImmutableList<SessionCard> Over, ImmutableDictionary<string, int> Slots, SlotPool Pool = SlotPool.Start)
{
    public static readonly CapacityStrip Empty = new([], [], ImmutableDictionary<string, int>.Empty);

    /// <summary>An empty pill for a pool.</summary>
    public static CapacityStrip EmptyOf(SlotPool pool) => Empty with { Pool = pool };

    public int Max => Dots.Count;

    /// <summary>How many slots are taken.</summary>
    public int Used => Dots.Count(d => !d.IsFree);

    /// <summary>How many sessions hold a slot, the overflow included: what the limit counts.</summary>
    public int Running => Used + Over.Count;

    /// <summary>How many more can start now.</summary>
    public int FreeCount => Max - Used;

    public bool HasOverflow => !Over.IsEmpty;

    /// <summary>The pool's name on its pill: "Start", "Long", "Auto".</summary>
    public string Title => Pool.ToString();

    /// <summary>The count of taken slots: "2 of 3", or "3 of 3 + 16 over".</summary>
    public string Text => HasOverflow ? $"{Used} of {Max} + {Over.Count} over" : $"{Used} of {Max}";

    /// <summary>The words after the dots: "2 free".</summary>
    public string FreeText => $"{FreeCount} free";

    /// <summary>The overflow after them: "+ 3 over"; blank when none run over.</summary>
    public string OverflowText => HasOverflow ? $"+ {Over.Count} over" : "";

    /// <summary>The pill's name for a screen reader and its tooltip. Free means no agent is at work in the slot now.</summary>
    public string Name => HasOverflow
        ? $"{Pool} slots: all {Max} in use, and {Over.Count} more running over the limit"
        : FreeCount == 0
            ? $"{Pool} slots: all {Max} in use{WaitsText}"
            : $"{Pool} slots: {Used} of {Max} in use, {FreeCount} free (no agent at work in them now)";

    private string WaitsText => Pool switch
    {
        SlotPool.Start => ", new work you start waits for a free slot",
        SlotPool.Auto => ", new Autopilot work waits for a free slot",
        _ => "",
    };

    /// <summary>The overflow's own words, for its tooltip: who runs over the limit.</summary>
    public string OverText => HasOverflow
        ? $"{Over.Count} running over the {Pool} limit of {Max}: {string.Join(", ", Over.Take(5).Select(c => c.Title))}{(Over.Count > 5 ? ", …" : "")}"
        : "";

    /// <summary>
    /// Equal when the pill would show the same: the same pool, and the same sessions in the same slots, in the same
    /// state, and over the limit. A list on screen then keeps a pill that didn't change instead of drawing it again.
    /// </summary>
    public bool Equals(CapacityStrip? other) =>
        other is not null && Pool == other.Pool
        && Dots.Select(Shown).SequenceEqual(other.Dots.Select(Shown))
        && Over.Select(c => (c.Id, c.Title)).SequenceEqual(other.Over.Select(c => (c.Id, c.Title)));

    public override int GetHashCode() => HashCode.Combine(Pool, Dots.Count, Over.Count, Used);

    private static (int, int, SlotState, string, string) Shown(SlotDot d) => (d.Number, d.Max, d.State, d.SessionId, d.Card?.Title ?? "");

    /// <summary>The cards with the slot each holds in this pool marked on it; cards of other pools are left as they are.</summary>
    public ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards) => new SlotPools(this, EmptyOf(SlotPool.Long), EmptyOf(SlotPool.Auto)).Mark(cards);
}

/// <summary>The three pools' pills, shown Auto, Start, Long. Built with <see cref="AgentSlots.AssignPools"/>.</summary>
public sealed record SlotPools(CapacityStrip Start, CapacityStrip Long, CapacityStrip Auto)
{
    public static readonly SlotPools Empty = new(CapacityStrip.EmptyOf(SlotPool.Start), CapacityStrip.EmptyOf(SlotPool.Long), CapacityStrip.EmptyOf(SlotPool.Auto));

    /// <summary>The order the pools are shown and named in everywhere: the Autopilot's work first, then yours.</summary>
    public static readonly ImmutableArray<SlotPool> Order = [SlotPool.Auto, SlotPool.Start, SlotPool.Long];

    /// <summary>The pills in the order the header shows them.</summary>
    public ImmutableList<CapacityStrip> All => [.. Order.Select(Of)];

    /// <summary>One pool's pill.</summary>
    public CapacityStrip Of(SlotPool pool) => pool switch
    {
        SlotPool.Long => Long,
        SlotPool.Auto => Auto,
        _ => Start,
    };

    /// <summary>How many sessions hold a slot in any pool, the overflow included.</summary>
    public int Running => All.Sum(p => p.Running);

    /// <summary>The pills' name together, for a screen reader: "Agent slots: Auto 3 of 3 + 1 over, Start 4 of 6, Long 2 of 4".</summary>
    public string Name => "Agent slots: " + string.Join(", ", All.Select(p => $"{p.Pool} {p.Text}"));

    /// <summary>True when any pool runs over its size.</summary>
    public bool HasOverflow => All.Any(p => p.HasOverflow);

    /// <summary>The cards with the pool and slot each holds marked on it, so every card can show it.</summary>
    public ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards)
    {
        var held = new Dictionary<string, (int Slot, int Max, bool Over)>(StringComparer.Ordinal);
        foreach (var strip in All)
        {
            foreach (var (id, slot) in strip.Slots)
            {
                held[id] = (slot, strip.Max, false);
            }

            foreach (var over in strip.Over)
            {
                held.TryAdd(over.Id, (0, strip.Max, true));
            }
        }

        return [.. cards.Select(c =>
        {
            var (slot, max, over) = held.TryGetValue(c.Id, out var h) ? h : (0, 0, false);
            return c.Slot == slot && c.SlotMax == max && c.IsOverLimit == over
                ? c
                : c with { Slot = slot, SlotMax = max, IsOverLimit = over };
        })];
    }
}

/// <summary>
/// The one rule for what takes an agent slot, and which pool it is in, used by the limits, the "more than you allow"
/// warning and the header's pills alike. A session holds a slot only while its agent is at work. One stopped mid-turn on
/// you, on a permission prompt or a question, holds none: its slot frees up until you answer and it works again. Neither
/// does a session whose turn has ended, even when its agent tool keeps the process open for the next prompt, work
/// waiting for a free slot, a session you paused, or one you archived.
/// </summary>
public static class AgentSlots
{
    /// <summary>True when the session takes one of the agent slots: its agent is at work.</summary>
    public static bool HoldsSlot(SessionCard card) =>
        !card.IsArchived && !card.IsQueued && !card.IsPaused && card.Status == SessionStatus.Working && !card.IsUrgent;

    /// <summary>
    /// The pool a session counts against, by these rules in order. On the Shelf: Long, whoever started it. Started by
    /// the Autopilot from a trigger rule: Auto. Its folder or worktree is named <c>auto-N</c>, <c>long-N</c> or
    /// <c>start-N</c>, or matches one of the Limits' folder patterns (marked on the card by <see cref="FolderPools.Mark"/>):
    /// that pool. Anything else is Start: sessions you start from the
    /// board, a ticket or a feed item, and those the app can't classify, such as one started outside it, since someone
    /// at the desk started those too.
    /// </summary>
    public static SlotPool PoolOf(SessionCard card) =>
        card.IsShelved ? SlotPool.Long : card.HasTrigger ? SlotPool.Auto : card.FolderPool ?? SlotPool.Start;

    /// <summary>How many sessions hold a slot.</summary>
    public static int Count(IEnumerable<SessionCard> cards) => cards.Count(HoldsSlot);

    /// <summary>How many sessions hold a slot in one pool.</summary>
    public static int Count(IEnumerable<SessionCard> cards, SlotPool pool) => cards.Count(c => HoldsSlot(c) && PoolOf(c) == pool);

    /// <summary>
    /// Gives each session that holds a slot a numbered one in its pool, each pool up to its own size. A session keeps
    /// its slot while it stays in the same pool; one that moves (shelved, or put back) takes a slot in its new pool.
    /// </summary>
    public static SlotPools AssignPools(IEnumerable<SessionCard> cards, LimitSettings limits, SlotPools? previous = null)
    {
        var all = cards.ToList();
        CapacityStrip Pool(SlotPool pool) =>
            Assign(all.Where(c => PoolOf(c) == pool), limits.SizeOf(pool), previous?.Of(pool).Slots, pool);
        return new SlotPools(Pool(SlotPool.Start), Pool(SlotPool.Long), Pool(SlotPool.Auto));
    }

    /// <summary>
    /// The slot a session's folder name asks for in <paramref name="pool"/>: 3 for a worktree named <c>auto-3</c> when it
    /// counts in Auto; 0 when it asks for none, or its folder's pool isn't the one it counts in (a shelved <c>auto-2</c>
    /// counts as Long, in no particular Long slot).
    /// </summary>
    public static int WantedSlot(SessionCard card, SlotPool pool) =>
        card.FolderSlot > 0 && card.FolderPool == pool && PoolOf(card) == pool ? card.FolderSlot : 0;

    /// <summary>
    /// Gives each session that holds a slot a numbered one, up to <paramref name="max"/>. A session whose folder name
    /// asks for a slot within the size (<see cref="WantedSlot"/>) holds that one; of two that ask for the same, the one
    /// already in it keeps it, else the one that did something first. Then a session keeps the slot it had in
    /// <paramref name="previous"/>; newcomers, and any whose number was taken or beyond the size, take the lowest free
    /// slots, in the order they last did something (oldest first); any left over run over the limit. A slot frees up as soon as its session no longer holds one: it ends its turn, is archived,
    /// paused or gone.
    /// </summary>
    public static CapacityStrip Assign(IEnumerable<SessionCard> cards, int max, IReadOnlyDictionary<string, int>? previous = null, SlotPool pool = SlotPool.Start)
    {
        max = Math.Max(0, max);
        var holders = cards.Where(HoldsSlot).GroupBy(c => c.Id).Select(g => g.First())
            .OrderBy(c => c.LastActivity).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var bySlot = new SessionCard?[max + 1];
        var waiting = new List<SessionCard>();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        bool Had(SessionCard card, int slot) => previous is not null && previous.TryGetValue(card.Id, out var had) && had == slot;
        foreach (var card in holders.Where(c => WantedSlot(c, pool) is var n && n >= 1 && n <= max)
                     .OrderBy(c => Had(c, WantedSlot(c, pool)) ? 0 : 1))
        {
            var wanted = WantedSlot(card, pool);
            if (bySlot[wanted] is null)
            {
                bySlot[wanted] = card;
                placed.Add(card.Id);
            }
        }

        foreach (var card in holders.Where(c => !placed.Contains(c.Id)))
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

        var dots = Enumerable.Range(1, max).Select(n => new SlotDot(n, max, bySlot[n], pool)).ToImmutableList();
        var slots = dots.Where(d => d.Card is not null).ToImmutableDictionary(d => d.Card!.Id, d => d.Number);
        return new CapacityStrip(dots, over.ToImmutable(), slots, pool);
    }
}
