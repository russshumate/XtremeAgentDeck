namespace XtremeAgentDeck.Tests;

public class FeedColumnTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static FeedItem Ticket(string key, int daysAgo = 0, bool mine = false, bool done = false) =>
        new($"jira:{key}", "Jira", key, $"Title of {key}", "Ana", Now.AddDays(-daysAgo), mine ? FeedReasons.AssignedToYou : FeedReasons.Open)
        {
            IsMine = mine,
            IsDone = done,
        };

    private static SessionCard Card(string id, string branch, string firstPrompt = "") =>
        new(id, "A session", "shop", branch, "Claude Code", SessionStatus.Working, "", Now) { FirstPrompt = firstPrompt };

    [Test]
    public void A_ticket_with_a_session_leaves_the_column()
    {
        var items = new[] { Ticket("SHOP-1"), Ticket("SHOP-2"), Ticket("SHOP-3") };
        var sessions = new[]
        {
            Card("s1", "agent/shop-2-make-it-fast"),
            Card("s2", "main", WorkLink.TaskFor("SHOP-3", "x", "", "https://example.atlassian.net/browse/SHOP-3")),
        };

        FeedColumn.Waiting(items, sessions).Select(i => i.Key).Should().Equal("SHOP-1");
    }

    [Test]
    public void Finished_tickets_are_not_waiting_to_be_started()
    {
        FeedColumn.Waiting([Ticket("SHOP-1", done: true), Ticket("SHOP-2")], []).Select(i => i.Key).Should().Equal("SHOP-2");
    }

    [Test]
    public void Items_with_no_key_stay()
    {
        var mail = new FeedItem("outlook:1", "Outlook", "", "Can you look at this?", "Kim", Now, "To you");

        FeedColumn.Waiting([mail], [Card("s1", "agent/anything")]).Should().ContainSingle();
    }

    [Test]
    public void Every_open_ticket_shows_with_no_cap()
    {
        var items = Enumerable.Range(1, 2500).Select(n => Ticket($"SHOP-{n}")).ToList();

        FeedColumn.Show(items, [], FeedFilter.All, Now).Should().HaveCount(2500);
    }

    [Test]
    public void Assigned_to_you_and_changed_recently_are_filters()
    {
        var items = new[] { Ticket("SHOP-1", daysAgo: 1, mine: true), Ticket("SHOP-2", daysAgo: 30, mine: true), Ticket("SHOP-3", daysAgo: 2), Ticket("SHOP-4", daysAgo: 40) };

        FeedColumn.Show(items, [], FeedFilter.All, Now).Should().HaveCount(4);
        FeedColumn.Show(items, [], FeedFilter.AssignedToYou, Now).Select(i => i.Key).Should().Equal("SHOP-1", "SHOP-2");
        FeedColumn.Show(items, [], FeedFilter.ChangedRecently, Now).Select(i => i.Key).Should().Equal("SHOP-1", "SHOP-3");
    }

    [TestCase("AssignedToYou", FeedFilter.AssignedToYou)]
    [TestCase("changedrecently", FeedFilter.ChangedRecently)]
    [TestCase("nonsense", FeedFilter.All)]
    [TestCase(null, FeedFilter.All)]
    public void Reads_a_filter_by_name(string? name, FeedFilter expected) => FeedColumn.Parse(name).Should().Be(expected);

    [Test]
    public void Labels_say_how_many()
    {
        FeedColumn.Label(FeedFilter.All, 12).Should().Be("All (12)");
        FeedColumn.Label(FeedFilter.AssignedToYou, 2).Should().Be("Mine (2)");
        FeedColumn.Label(FeedFilter.ChangedRecently, 0).Should().Be("Changed (0)");
    }

    [Test]
    public async Task The_sample_feed_leaves_out_the_tickets_the_sample_sessions_work_on()
    {
        var time = new FeedHubTests.SettableTime(Now);
        var items = (await new SampleFeedSource(time).FetchAsync(FeedQuery.All, CancellationToken.None)).Items;
        var sessions = await new SampleSessionSource(time).GetSessionsAsync(CancellationToken.None);

        var waiting = FeedColumn.Waiting(items, sessions);

        waiting.Select(i => i.Key).Should().NotContain(["DECK-23", "DECK-26"]);
        waiting.Should().HaveCount(5);
        waiting.Count(i => i.IsMine).Should().Be(2);
    }
}
