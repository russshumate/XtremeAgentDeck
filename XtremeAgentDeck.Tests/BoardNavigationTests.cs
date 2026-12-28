namespace XtremeAgentDeck.Tests;

public class BoardNavigationTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    // Lane "a" comes first (an agent is blocked on you): Needs you, two Working, Done.
    // Lane "b": Ready to review and Done.
    private static BoardView Board(params string[] folded)
    {
        SessionCard Card(string id, string project, SessionStatus status, int minutesAgo, WaitKind wait = WaitKind.None) =>
            new(id, id, project, "", "Agent", status, "", Now.AddMinutes(-minutesAgo)) { Wait = wait };

        var board = new BoardView();
        board.Apply(BoardBuilder.BuildLanes(
        [
            Card("a-needs", "a", SessionStatus.NeedsYou, 5, WaitKind.Permission),
            Card("a-work1", "a", SessionStatus.Working, 1),
            Card("a-work2", "a", SessionStatus.Working, 2),
            Card("a-done", "a", SessionStatus.ReadyToArchive, 60),
            Card("b-review", "b", SessionStatus.ReadyToReview, 30),
            Card("b-done", "b", SessionStatus.ReadyToArchive, 90),
        ], Now, new HashSet<string>(folded)));
        return board;
    }

    private static (string First, string Second) Working(BoardView board) =>
        (board.Lanes[0].Columns[1].Cards[0].Id, board.Lanes[0].Columns[1].Cards[1].Id);

    [Test]
    public void With_nothing_focused_an_arrow_goes_to_the_first_card() =>
        BoardNavigation.Next(Board(), null, MoveDirection.Down).Should().Be("a-needs");

    [Test]
    public void Right_goes_to_the_next_column_with_cards()
    {
        var board = Board();

        BoardNavigation.Next(board, "a-needs", MoveDirection.Right).Should().Be(Working(board).First);
    }

    [Test]
    public void Right_skips_empty_columns_and_keeps_the_row_where_it_can()
    {
        var board = Board();

        BoardNavigation.Next(board, Working(board).Second, MoveDirection.Right).Should().Be("a-done");
    }

    [Test]
    public void Down_moves_within_the_column_then_into_the_next_lane()
    {
        var board = Board();
        var (first, second) = Working(board);

        BoardNavigation.Next(board, first, MoveDirection.Down).Should().Be(second);
        BoardNavigation.Next(board, second, MoveDirection.Down).Should().Be("b-review", "the nearest column with cards in the next lane");
    }

    [Test]
    public void Up_from_the_next_lane_lands_on_the_last_card_of_the_nearest_column()
    {
        var board = Board();

        // Ready to review is one column from Ready to archive and two from Working (Paused sits between).
        BoardNavigation.Next(board, "b-review", MoveDirection.Up).Should().Be("a-done");
        BoardNavigation.Next(board, "a-work2", MoveDirection.Down).Should().Be("b-review");
        BoardNavigation.Next(board, "a-needs", MoveDirection.Down).Should().Be("b-review", "the nearest column with cards");
    }

    [Test]
    public void At_an_edge_the_focus_stays()
    {
        var board = Board();

        BoardNavigation.Next(board, "a-needs", MoveDirection.Left).Should().Be("a-needs");
        BoardNavigation.Next(board, "a-needs", MoveDirection.Up).Should().Be("a-needs");
        BoardNavigation.Next(board, "b-done", MoveDirection.Down).Should().Be("b-done");
        BoardNavigation.Next(board, "b-done", MoveDirection.Right).Should().Be("b-done");
    }

    [Test]
    public void Folded_lanes_are_skipped()
    {
        var board = Board("a");

        BoardNavigation.Next(board, null, MoveDirection.Down).Should().Be("b-review");
        BoardNavigation.Next(board, "b-review", MoveDirection.Up).Should().Be("b-review");
    }

    [Test]
    public void On_a_phone_every_arrow_walks_the_list_in_order()
    {
        var board = Board();
        var (first, second) = Working(board);
        var order = new[] { "a-needs", first, second, "a-done", "b-review", "b-done" };

        for (var i = 0; i < order.Length - 1; i++)
        {
            BoardNavigation.Next(board, order[i], MoveDirection.Down, narrow: true).Should().Be(order[i + 1]);
            BoardNavigation.Next(board, order[i + 1], MoveDirection.Left, narrow: true).Should().Be(order[i]);
        }
    }

    [Test]
    public void An_empty_board_has_nowhere_to_go() =>
        BoardNavigation.Next(new BoardView(), null, MoveDirection.Down).Should().BeNull();
}
