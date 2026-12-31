using System.Collections;
using System.Collections.Immutable;
using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Core.Board;

/// <summary>The tickets on a card. Two lists with the same tickets are equal, so an unchanged card stays unchanged.</summary>
public sealed class TicketList(ImmutableList<TicketRef> items) : IReadOnlyList<TicketRef>, IEquatable<TicketList>
{
    public static TicketList Empty { get; } = new([]);

    private readonly ImmutableList<TicketRef> _items = items;

    public int Count => _items.Count;

    public bool IsEmpty => _items.IsEmpty;

    /// <summary>The tickets, as the list was made from.</summary>
    public ImmutableList<TicketRef> Items => _items;

    public TicketRef this[int index] => _items[index];

    public IEnumerator<TicketRef> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(TicketList? other) => other is not null && _items.SequenceEqual(other._items);

    public override bool Equals(object? obj) => Equals(obj as TicketList);

    public override int GetHashCode() => _items.Aggregate(0, (h, t) => HashCode.Combine(h, t));
}
