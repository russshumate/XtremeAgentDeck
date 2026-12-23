using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>A column of the board and the cards in it.</summary>
public sealed record BoardColumn(SessionStatus Status, string Title, ImmutableList<SessionCard> Cards)
{
    /// <summary>The number of cards in the column.</summary>
    public int Count => Cards.Count;

    /// <summary>True when the column has no cards.</summary>
    public bool IsEmpty => Cards.IsEmpty;
}
