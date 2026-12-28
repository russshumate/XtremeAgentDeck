namespace XtremeAgentDeck.Tests;

public class BoardBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string id, SessionStatus status, int minutesAgo) =>
        new(id, $"Task {id}", "project", "branch", "Claude Code", status, "detail", Now.AddMinutes(-minutesAgo));

    [Test]
    public void Build_ReturnsEveryColumnInBoardOrder_EvenWhenEmpty()
    {
        var columns = BoardBuilder.Build([], Now);

        columns.Select(c => c.Status).Should().Equal(
            SessionStatus.NeedsYou, SessionStatus.Working, SessionStatus.Paused, SessionStatus.ReadyToReview, SessionStatus.ReadyToArchive);
        columns.Should().OnlyContain(c => c.IsEmpty);
        columns[0].Title.Should().Be("Needs you");
    }

    [Test]
    public void Build_PutsTheLongestWaitFirstInNeedsYou()
    {
        var columns = BoardBuilder.Build(
            [Card("recent", SessionStatus.NeedsYou, 5), Card("oldest", SessionStatus.NeedsYou, 90)], Now);

        columns[0].Cards.Select(c => c.Id).Should().Equal("oldest", "recent");
    }

    [Test]
    public void Build_PutsTheMostRecentFirstInOtherColumns()
    {
        var columns = BoardBuilder.Build(
            [Card("older", SessionStatus.ReadyToArchive, 300), Card("newer", SessionStatus.ReadyToArchive, 10)], Now);

        columns[4].Cards.Select(c => c.Id).Should().Equal("newer", "older");
    }

    [Test]
    public void Build_FillsInTheAgeText()
    {
        var columns = BoardBuilder.Build([Card("a", SessionStatus.Working, 42)], Now);

        columns[1].Cards.Single().AgeText.Should().Be("42m");
    }

    [TestCase(0.5, "now")]
    [TestCase(12, "12m")]
    [TestCase(180, "3h")]
    [TestCase(60 * 50, "2d")]
    public void FormatAge_UsesShortUnits(double minutes, string expected) =>
        BoardBuilder.FormatAge(TimeSpan.FromMinutes(minutes)).Should().Be(expected);

    [Test]
    public async Task SampleSource_CoversEveryColumn()
    {
        var sessions = await new SampleSessionSource().GetSessionsAsync(CancellationToken.None);

        sessions.Select(s => s.Status).Distinct().Should().HaveCount(4);
    }
}
