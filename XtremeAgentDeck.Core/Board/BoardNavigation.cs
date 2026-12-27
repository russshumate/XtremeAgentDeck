namespace XtremeAgentDeck.Core.Board;

/// <summary>An arrow key.</summary>
public enum MoveDirection
{
    Up,
    Down,
    Left,
    Right,
}

/// <summary>
/// Where an arrow key moves the focus on the board. On wide screens the board is a grid: up and down
/// move within a column and on into the lanes above and below; left and right move to the next column
/// that has cards. On phones the board is one list, so every arrow moves through it in order.
/// Folded lanes are skipped.
/// </summary>
public static class BoardNavigation
{
    /// <summary>The id of the card to move to; the current id when there is nowhere to go; the first card when none has focus.</summary>
    public static string? Next(BoardView board, string? currentId, MoveDirection direction, bool narrow = false) =>
        Next(board.Lanes, currentId, direction, narrow);

    /// <inheritdoc cref="Next(BoardView, string?, MoveDirection, bool)"/>
    public static string? Next(IEnumerable<LaneView> boardLanes, string? currentId, MoveDirection direction, bool narrow = false)
    {
        var lanes = boardLanes.Where(l => l.IsOpen && l.Columns.Any(c => !c.IsEmpty)).ToList();
        if (lanes.Count == 0)
        {
            return null;
        }

        if (narrow)
        {
            return NextInList(lanes, currentId, direction);
        }

        if (Find(lanes, currentId) is not var (lane, column, row))
        {
            return First(lanes);
        }

        var columns = lanes[lane].Columns;
        switch (direction)
        {
            case MoveDirection.Up when row > 0:
                return columns[column].Cards[row - 1].Id;
            case MoveDirection.Down when row < columns[column].Cards.Count - 1:
                return columns[column].Cards[row + 1].Id;
            case MoveDirection.Up:
                return lane > 0 ? Nearest(lanes[lane - 1], column, last: true) : currentId;
            case MoveDirection.Down:
                return lane < lanes.Count - 1 ? Nearest(lanes[lane + 1], column, last: false) : currentId;
            case MoveDirection.Left or MoveDirection.Right:
                var step = direction == MoveDirection.Left ? -1 : 1;
                for (var c = column + step; c >= 0 && c < columns.Count; c += step)
                {
                    if (!columns[c].IsEmpty)
                    {
                        return columns[c].Cards[Math.Min(row, columns[c].Cards.Count - 1)].Id;
                    }
                }

                return currentId;
            default:
                return currentId;
        }
    }

    private static string? NextInList(List<LaneView> lanes, string? currentId, MoveDirection direction)
    {
        var order = lanes.SelectMany(l => l.NonEmptyColumns).SelectMany(c => c.Cards).Select(c => c.Id).ToList();
        var at = currentId is null ? -1 : order.IndexOf(currentId);
        if (at < 0)
        {
            return order.FirstOrDefault();
        }

        var next = direction is MoveDirection.Up or MoveDirection.Left ? at - 1 : at + 1;
        return next >= 0 && next < order.Count ? order[next] : currentId;
    }

    private static (int Lane, int Column, int Row)? Find(List<LaneView> lanes, string? id)
    {
        if (id is null)
        {
            return null;
        }

        for (var l = 0; l < lanes.Count; l++)
        {
            for (var c = 0; c < lanes[l].Columns.Count; c++)
            {
                var cards = lanes[l].Columns[c].Cards;
                for (var r = 0; r < cards.Count; r++)
                {
                    if (cards[r].Id == id)
                    {
                        return (l, c, r);
                    }
                }
            }
        }

        return null;
    }

    private static string First(List<LaneView> lanes) => lanes[0].Columns.First(c => !c.IsEmpty).Cards[0].Id;

    /// <summary>A card in the lane, in the same column if it has cards, otherwise the closest column that does.</summary>
    private static string Nearest(LaneView lane, int column, bool last)
    {
        var target = lane.Columns
            .Select((c, i) => (Column: c, Distance: Math.Abs(i - column), Index: i))
            .Where(x => !x.Column.IsEmpty)
            .OrderBy(x => x.Distance)
            .ThenBy(x => x.Index)
            .First().Column;
        return last ? target.Cards[^1].Id : target.Cards[0].Id;
    }
}
