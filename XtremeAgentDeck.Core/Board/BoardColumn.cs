using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>A column of the board and the cards in it.</summary>
public sealed record BoardColumn(SessionStatus Status, string Title, ImmutableList<SessionCard> Cards)
{
    /// <summary>The number of cards in the column.</summary>
    public int Count => Cards.Count;

    /// <summary>True when the column has no cards.</summary>
    public bool IsEmpty => Cards.IsEmpty;

    /// <summary>What a screen reader says for the column's header: "Review column, 2 cards".</summary>
    public string SpokenName => $"{BoardBuilder.SpokenTitleOf(Status)}, {Count} {(Count == 1 ? "card" : "cards")}";
}
