using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Tests;

public class FeedHubTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Merges_every_source_newest_first()
    {
        var a = new FakeSource("a", Item("a:1", "A-1", 30), Item("a:2", "A-2", 5));
        var b = new FakeSource("b", Item("b:1", "B-1", 10));
        var hub = new FeedHub([a, b], new SettableTime(Now));

        var snapshot = await hub.RefreshAsync(force: false, CancellationToken.None);

        snapshot.Items.Select(i => i.Id).Should().Equal("a:2", "b:1", "a:1");
        snapshot.Sources.Select(s => s.Name).Should().Equal("a", "b");
    }

    [Test]
    public async Task Asks_each_source_only_when_it_is_due()
    {
        var time = new SettableTime(Now);
        var fast = new FakeSource("fast", Item("f:1", "F-1", 1)) { PollInterval = TimeSpan.FromMinutes(1) };
        var slow = new FakeSource("slow", Item("s:1", "S-1", 1)) { PollInterval = TimeSpan.FromMinutes(10) };
        var hub = new FeedHub([fast, slow], time);

        await hub.RefreshAsync(false, CancellationToken.None);
        time.Now = Now.AddMinutes(2);
        await hub.RefreshAsync(false, CancellationToken.None);

        fast.Fetches.Should().Be(2);
        slow.Fetches.Should().Be(1);
    }

    [Test]
    public async Task A_source_that_fails_keeps_its_last_items_and_says_why()
    {
        var time = new SettableTime(Now);
        var source = new FakeSource("jira", Item("j:1", "J-1", 1));
        var hub = new FeedHub([source], time);
        await hub.RefreshAsync(false, CancellationToken.None);

        source.Throw = new HttpRequestException("The site did not answer.");
        var snapshot = await hub.RefreshAsync(force: true, CancellationToken.None);

        snapshot.Items.Should().ContainSingle(i => i.Id == "j:1");
        snapshot.Sources.Single().Problem.Should().Be("The site did not answer.");
        snapshot.Sources.Single().Text.Should().Be("jira: The site did not answer.");
    }

    [Test]
    public async Task A_source_that_is_not_connected_has_no_items_and_says_so()
    {
        var source = new FakeSource("Jira") { Result = FeedFetch.NotConnected };
        var hub = new FeedHub([source], new SettableTime(Now));

        var snapshot = await hub.RefreshAsync(false, CancellationToken.None);

        snapshot.Items.Should().BeEmpty();
        snapshot.Sources.Single().IsConnected.Should().BeFalse();
        snapshot.Sources.Single().Text.Should().Contain("not connected");
    }

    [Test]
    public async Task Keeps_only_the_items_in_the_scope()
    {
        var source = new FakeSource("t",
            Item("t:1", "SHOP-1", 1),
            Item("t:2", "BILL-2", 2),
            Item("t:3", "", 3) with { Title = "Follow up on shop-7 with the designer" });
        var hub = new FeedHub([source], new SettableTime(Now));
        hub.SetQuery(new FeedQuery(new BoardScope("Shop", [], ["SHOP-"])));

        var snapshot = await hub.RefreshAsync(false, CancellationToken.None);

        snapshot.Items.Select(i => i.Id).Should().Equal("t:1", "t:3");
    }

    [Test]
    public async Task Changing_the_scope_asks_every_source_again_with_the_new_scope()
    {
        var source = new FakeSource("t", Item("t:1", "SHOP-1", 1)) { PollInterval = TimeSpan.FromHours(1) };
        var hub = new FeedHub([source], new SettableTime(Now));
        await hub.RefreshAsync(false, CancellationToken.None);

        var scope = new FeedQuery(new BoardScope("Shop", [], ["SHOP-"]));
        hub.SetQuery(scope);
        await hub.RefreshAsync(false, CancellationToken.None);

        source.Fetches.Should().Be(2);
        source.LastQuery.Should().Be(scope);
    }

    [Test]
    public async Task The_same_item_from_two_sources_shows_once()
    {
        var a = new FakeSource("a", Item("x:1", "X-1", 30));
        var b = new FakeSource("b", Item("x:1", "X-1", 5));
        var hub = new FeedHub([a, b], new SettableTime(Now));

        var snapshot = await hub.RefreshAsync(false, CancellationToken.None);

        snapshot.Items.Should().ContainSingle().Which.When.Should().Be(Now.AddMinutes(-5));
    }

    [Test]
    public async Task Watch_yields_the_feed_and_again_after_a_refresh_brings_something_new()
    {
        var source = new FakeSource("t", Item("t:1", "T-1", 1));
        var hub = new FeedHub([source], TimeProvider.System) { Tick = TimeSpan.FromMinutes(10) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<FeedSnapshot>();

        await foreach (var snapshot in hub.WatchAsync(cts.Token))
        {
            seen.Add(snapshot);
            if (seen.Count == 1)
            {
                source.Items = [Item("t:1", "T-1", 1), Item("t:2", "T-2", 0)];
                hub.RefreshSoon();
            }
            else
            {
                break;
            }
        }

        seen.Should().HaveCount(2);
        seen[1].Items.Select(i => i.Id).Should().Equal("t:2", "t:1");
    }

    [Test]
    public void The_byline_says_source_reason_who_and_when()
    {
        var item = Item("j:1", "SHOP-1", 1) with { Source = "Jira", Reason = "Assigned to you", Who = "Ana", AgeText = "4m" };

        item.Byline.Should().Be("Jira  ·  Assigned to you  ·  Ana  ·  4m");
        item.Heading.Should().Be("SHOP-1  Title of SHOP-1");
    }

    [Test]
    public async Task The_sample_source_has_items()
    {
        var fetch = await new SampleFeedSource(new SettableTime(Now)).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().NotBeEmpty();
        fetch.Items.Should().OnlyContain(i => i.Url.StartsWith("https://") && i.Body.Length > 0);
    }

    [Test]
    public void The_panel_shows_the_scopes_items_with_their_ages()
    {
        var snapshot = new FeedSnapshot([Item("t:1", "SHOP-1", 4), Item("t:2", "BILL-2", 90)], []);

        var items = snapshot.ItemsIn(new FeedQuery(new BoardScope("Shop", [], ["SHOP-"])), Now);

        items.Should().ContainSingle().Which.AgeText.Should().Be("4m");
        snapshot.ItemsIn(FeedQuery.All, Now).Select(i => i.AgeText).Should().Equal("4m", "1h");
    }

    [Test]
    public void The_panel_says_how_each_source_is_doing_and_what_to_do_when_empty()
    {
        var notConnected = new FeedSnapshot([], [new FeedSourceState("jira", "Jira", false, null, null)]);
        var upToDate = new FeedSnapshot([], [new FeedSourceState("jira", "Jira", true, Now, null)]);

        notConnected.StatusText.Should().Be("Jira: not connected. Connect it in Settings.");
        notConnected.EmptyText.Should().Contain("Connect Jira in Settings");
        upToDate.EmptyText.Should().Be("Nothing new in this scope.");
        FeedSnapshot.Empty.StatusText.Should().Be("No feed sources yet.");
    }

    [TestCase("https://example.atlassian.net/browse/SHOP-1", true)]
    [TestCase("javascript:alert(1)", false)]
    [TestCase("", false)]
    public void Only_web_addresses_become_links(string url, bool isLink) =>
        (Item("t:1", "SHOP-1", 1) with { Url = url }).HasUrl.Should().Be(isLink);

    internal static FeedItem Item(string id, string key, int minutesAgo) =>
        new(id, "test", key, $"Title of {key}", "Someone", Now.AddMinutes(-minutesAgo), "Changed");

    internal sealed class FakeSource(string name, params FeedItem[] items) : IFeedSource
    {
        public ImmutableList<FeedItem> Items { get; set; } = [.. items];

        public FeedFetch? Result { get; set; }

        public Exception? Throw { get; set; }

        public int Fetches { get; private set; }

        public FeedQuery? LastQuery { get; private set; }

        public string Id => name;

        public string Name => name;

        public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(1);

        public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
        {
            Fetches++;
            LastQuery = query;
            if (Throw is not null)
            {
                throw Throw;
            }

            return ValueTask.FromResult(Result ?? new FeedFetch(Items));
        }
    }

    internal sealed class SettableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

public class CompositeSessionSourceTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Puts_every_sources_sessions_on_one_board()
    {
        var composite = new CompositeSessionSource([new ListSource(Card("a1")), new ListSource(Card("b1"), Card("b2"))]);

        var cards = await composite.GetSessionsAsync(CancellationToken.None);

        cards.Select(c => c.Id).Should().Equal("a1", "b1", "b2");
    }

    [Test]
    public async Task Details_come_from_the_source_the_card_came_from()
    {
        var b = new ListSource(Card("b1")) { DetailText = "from b" };
        var composite = new CompositeSessionSource([new ListSource(Card("a1")) { DetailText = "from a" }, b]);
        var cards = await composite.GetSessionsAsync(CancellationToken.None);

        var details = await composite.GetDetailsAsync(cards.Single(c => c.Id == "b1"), CancellationToken.None);

        details.Messages.Single().Text.Should().Be("from b");
    }

    [Test]
    public async Task Watch_waits_for_every_source_then_yields_each_change()
    {
        var slow = new StreamSource();
        var composite = new CompositeSessionSource([new ListSource(Card("a1")), slow]);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var seen = new List<IReadOnlyList<SessionCard>>();

        var watching = Task.Run(async () =>
        {
            await foreach (var cards in composite.WatchAsync(cts.Token))
            {
                seen.Add(cards);
                if (seen.Count == 1)
                {
                    slow.Push([Card("b1"), Card("b2")]);
                }
                else
                {
                    break;
                }
            }
        }, cts.Token);

        slow.Push([Card("b1")]);
        await watching;

        seen[0].Select(c => c.Id).Should().Equal("a1", "b1");
        seen[1].Select(c => c.Id).Should().Equal("a1", "b1", "b2");
    }

    private static SessionCard Card(string id) =>
        new(id, $"Task {id}", "proj", "main", "Agent", SessionStatus.Working, "", Now);

    private sealed class ListSource(params SessionCard[] cards) : ISessionSource
    {
        public string DetailText { get; init; } = "";

        public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<SessionCard>>(cards);

        public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct) =>
            ValueTask.FromResult(new SessionDetails(card, [], [new SessionMessage(Now, MessageRole.Agent, DetailText)]));
    }

    private sealed class StreamSource : ISessionSource
    {
        private readonly System.Threading.Channels.Channel<IReadOnlyList<SessionCard>> _channel =
            System.Threading.Channels.Channel.CreateUnbounded<IReadOnlyList<SessionCard>>();

        public void Push(IReadOnlyList<SessionCard> cards) => _channel.Writer.TryWrite(cards);

        public ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<SessionCard>>([]);

        public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var cards in _channel.Reader.ReadAllAsync(ct))
            {
                yield return cards;
            }
        }
    }
}
