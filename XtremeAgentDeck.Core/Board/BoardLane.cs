using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>One project's row on the board: its cards, split into the board's columns.</summary>
/// <param name="Project">The project or repository the lane is for.</param>
/// <param name="Columns">Every column, in board order, holding only this project's cards.</param>
/// <param name="IsFolded">True when the lane shows only its header.</param>
public sealed record BoardLane(string Project, ImmutableList<BoardColumn> Columns, bool IsFolded)
{
    /// <summary>The number of cards in the lane.</summary>
    public int Count => Columns.Sum(c => c.Count);

    /// <summary>The number of cards waiting for you.</summary>
    public int NeedsYouCount => Columns.Where(c => c.Status == SessionStatus.NeedsYou).Sum(c => c.Count);

    /// <summary>True when the lane shows its cards.</summary>
    public bool IsOpen => !IsFolded;

    /// <summary>The lane's columns that have cards, for layouts that stack them.</summary>
    public ImmutableList<BoardColumn> NonEmptyColumns => Columns.Where(c => !c.IsEmpty).ToImmutableList();

    /// <summary>Short text for the lane header, such as "6 sessions · 2 need you".</summary>
    public string CountsText
    {
        get
        {
            var sessions = Count == 1 ? "1 session" : $"{Count} sessions";
            return NeedsYouCount switch
            {
                0 => sessions,
                1 => $"{sessions} · 1 needs you",
                var n => $"{sessions} · {n} need you",
            };
        }
    }

    /// <summary>The glyph for the fold button: a chevron pointing down when open, right when folded.</summary>
    public string FoldGlyph => IsFolded ? "\uE76C" : "\uE70D";
}
