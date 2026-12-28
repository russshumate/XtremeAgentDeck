namespace XtremeAgentDeck.Tests;

/// <summary>Searching and filtering the feed: the board's search box, by source, and unread only.</summary>
public class FeedSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static FeedItem Item(string id, string source, string title, int minutesAgo = 10) =>
        new(id, source, "", title, "Kim", Now.AddMinutes(-minutesAgo), FeedReasons.Open) { Status = "To Do", Body = "Some text" };

    [Test]
    public void The_search_box_matches_every_word_anywhere_on_the_item()
    {
        var item = Item("jira:SHOP-1", "Jira", "Show delivery dates") with { Key = "SHOP-1", Body = "At checkout" };

        FeedSearch.Matches(item, "delivery checkout").Should().BeTrue();
        FeedSearch.Matches(item, "shop-1 jira").Should().BeTrue();
        FeedSearch.Matches(item, "kim").Should().BeTrue();
        FeedSearch.Matches(item, "delivery invoice").Should().BeFalse();
        FeedSearch.Matches(item, "  ").Should().BeTrue();
    }

    [Test]
    public void Filters_by_source_and_lists_each_source_with_its_count()
    {
        FeedItem[] items = [Item("a", "Jira", "One"), Item("b", "Jira", "Two"), Item("c", "Outlook", "Three")];

        FeedSearch.Apply(items, "Outlook", false, "").Select(i => i.Id).Should().Equal("c");
        FeedSearch.Apply(items, FeedSourceChoice.AllName, false, "").Should().HaveCount(3);
        FeedSearch.Sources(items, "Jira").Select(s => (s.Text, s.IsActive)).Should().Equal(
            ("All sources (3)", false), ("Jira (2)", true), ("Outlook (1)", false));
    }

    [Test]
    public void An_item_is_unread_until_seen_and_again_after_it_changes()
    {
        var seen = FeedSeen.StartingAt(Now.AddHours(-1));
        var fresh = Item("a", "Jira", "Fresh", minutesAgo: 10);
        var old = Item("b", "Jira", "Old", minutesAgo: 120);

        seen.IsUnread(fresh).Should().BeTrue();
        seen.IsUnread(old).Should().BeFalse("it is older than the list");

        seen = seen.MarkSeen(fresh);
        seen.IsUnread(fresh).Should().BeFalse();
        seen.IsUnread(fresh with { When = Now }).Should().BeTrue("it changed after you saw it");

        FeedSearch.Apply(FeedSearch.MarkUnread([fresh with { When = Now }, old], seen), null, true, null).Select(i => i.Id).Should().Equal("a");
        FeedSeen.AllRead(Now).IsUnread(fresh with { When = Now }).Should().BeFalse();
    }

    [Test]
    public async Task The_first_run_starts_the_list_so_nothing_older_is_unread_and_it_is_kept()
    {
        var path = Path.Combine(Path.GetTempPath(), "agentdeck-seen-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonFileFeedSeenStore(path, new FeedHubTests.SettableTime(Now));
            var first = await store.LoadAsync(CancellationToken.None);
            first.Since.Should().Be(Now);

            await store.SaveAsync(first.MarkSeen(Item("a", "Jira", "x", minutesAgo: -5)), CancellationToken.None);
            var again = await new JsonFileFeedSeenStore(path, new FeedHubTests.SettableTime(Now.AddDays(1))).LoadAsync(CancellationToken.None);

            again.Since.Should().Be(Now);
            again.Seen.Should().ContainKey("a");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
