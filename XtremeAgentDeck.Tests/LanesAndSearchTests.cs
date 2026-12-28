using System.Collections.Immutable;

namespace XtremeAgentDeck.Tests;

public class LanesAndSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, string project, SessionStatus status, int minutesAgo,
        string title = "A task", string branch = "feat/x", string detail = "") =>
        new(id, title, project, branch, "Claude Code", status, detail, Now.AddMinutes(-minutesAgo));

    [Test]
    public void One_lane_per_project_with_every_column()
    {
        var lanes = BoardBuilder.BuildLanes(
        [
            Card("1", "shop", SessionStatus.Working, 5),
            Card("2", "Shop", SessionStatus.ReadyToArchive, 50),
            Card("3", "docs", SessionStatus.ReadyToArchive, 1),
        ], Now);

        lanes.Select(l => l.Project).Should().BeEquivalentTo(["shop", "docs"]);
        lanes.Should().AllSatisfy(l => l.Columns.Select(c => c.Status).Should().Equal(BoardBuilder.ColumnOrder));
        lanes.Single(l => l.Project == "shop").Count.Should().Be(2, "project names are matched without case");
    }

    [Test]
    public void Lanes_waiting_on_you_come_first_longest_wait_first()
    {
        var lanes = BoardBuilder.BuildLanes(
        [
            Card("1", "busy", SessionStatus.Working, 1),
            Card("2", "waits-a-bit", SessionStatus.NeedsYou, 10),
            Card("3", "waits-long", SessionStatus.NeedsYou, 90),
            Card("4", "quiet", SessionStatus.ReadyToArchive, 300),
        ], Now);

        lanes.Select(l => l.Project).Should().Equal("waits-long", "waits-a-bit", "busy", "quiet");
    }

    [Test]
    public void Folded_lanes_are_marked_and_counted()
    {
        var lanes = BoardBuilder.BuildLanes(
        [
            Card("1", "shop", SessionStatus.NeedsYou, 5),
            Card("2", "shop", SessionStatus.NeedsYou, 6),
            Card("3", "shop", SessionStatus.ReadyToArchive, 7),
        ], Now, ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "SHOP"));

        var lane = lanes.Single();
        lane.IsFolded.Should().BeTrue();
        lane.CountsText.Should().Be("3 sessions · 2 need you");
        lane.NonEmptyColumns.Select(c => c.Status).Should().Equal(SessionStatus.NeedsYou, SessionStatus.ReadyToArchive);
    }

    [TestCase("", true)]
    [TestCase("cart", true)]
    [TestCase("CART shop", true)]
    [TestCase("feat/cart", true)]
    [TestCase("needs", true)]
    [TestCase("tests failing", true)]
    [TestCase("cart billing", false)]
    public void Search_matches_every_word_somewhere_on_the_card(string search, bool expected)
    {
        var card = Card("1", "shop", SessionStatus.NeedsYou, 5, title: "Cart page", branch: "feat/cart", detail: "Two tests failing");

        BoardBuilder.Matches(card, search).Should().Be(expected);
    }
}
