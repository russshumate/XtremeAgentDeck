using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Tests;

public class FeedKeyLinkTests
{
    private static FeedItem Item(string key, string url) =>
        new("jira:" + key, "Jira", key, "Fix the thing", "Someone", DateTimeOffset.UnixEpoch, "Assigned to you") { Url = url };

    [Test]
    public void A_key_with_a_link_shows_as_a_link_to_its_source()
    {
        var item = Item("SHOP-12", "https://example.atlassian.net/browse/SHOP-12");

        item.KeyLabel.Should().Be("SHOP-12");
        item.HasKeyLink.Should().BeTrue();
        item.HasPlainKey.Should().BeFalse();
        item.Link.Should().Be(new Uri("https://example.atlassian.net/browse/SHOP-12"));
    }

    [Test]
    public void A_key_without_a_link_shows_as_plain_text()
    {
        var item = Item("SHOP-12", "");

        item.HasKeyLink.Should().BeFalse();
        item.HasPlainKey.Should().BeTrue();
    }

    [Test]
    public void An_item_without_a_key_shows_neither()
    {
        var item = Item("", "https://example.com/mail/1");

        item.HasKeyLink.Should().BeFalse();
        item.HasPlainKey.Should().BeFalse();
        item.Heading.Should().Be("Fix the thing");
    }
}
