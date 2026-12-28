using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Ticket details on every session card, however the session was started.</summary>
public class TicketDetailsTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static SessionCard Card(string title = "A session", string branch = "main", string firstPrompt = "") =>
        new("s1", title, "shop", branch, "Claude Code", SessionStatus.Working, "", Now) { FirstPrompt = firstPrompt };

    [TestCase("agent/shop-41-show-delivery-dates", new[] { "SHOP-41" })]
    [TestCase("SHOP-41", new[] { "SHOP-41" })]
    [TestCase("feature/SHOP-41_and_SHOP-42", new[] { "SHOP-41", "SHOP-42" })]
    [TestCase("feature/SHOP-41_SHOP-42-both", new[] { "SHOP-41", "SHOP-42" })]
    [TestCase("main", new string[0])]
    [TestCase("docs/readme-screenshots", new string[0])]
    [TestCase("release/v2-3", new string[0])]
    public void Finds_keys_in_the_branch(string branch, string[] keys) =>
        TicketKeys.InBranch(branch).Should().Equal(keys);

    [Test]
    public void Finds_keys_in_the_link_the_branch_and_the_title_each_once()
    {
        var card = Card(
            "Fix SHOP-7 and BILL-2 (also see shop-99)",
            "agent/shop-41-dates",
            WorkLink.TaskFor("SHOP-41", "Dates", "", "https://example.atlassian.net/browse/SHOP-41"));

        TicketKeys.In(card).Should().Equal("SHOP-41", "SHOP-7", "BILL-2");
    }

    [Test]
    public void A_card_shows_key_status_and_epic_from_the_lookups_and_the_newer_status_from_the_feed()
    {
        var feed = new FeedSnapshot(
            [new FeedItem("jira:SHOP-41", "Jira", "SHOP-41", "Dates", "Ana", Now, "Changed") { Status = "In Review" }],
            [])
        {
            Tickets = ImmutableDictionary.CreateRange(StringComparer.OrdinalIgnoreCase, new[]
            {
                KeyValuePair.Create("SHOP-41", new TicketRef("SHOP-41") { Status = "In Progress", EpicKey = "SHOP-1", EpicTitle = "Checkout", Url = "https://x/browse/SHOP-41" }),
                KeyValuePair.Create("SHOP-7", new TicketRef("SHOP-7") { Status = "Done", IsDone = true }),
            }),
        };

        var card = TicketBook.Attach([Card("Also SHOP-7 and NOPE-1", "agent/shop-41-dates")], feed).Single();

        card.Tickets.Select(t => t.Text).Should().Equal(["SHOP-41 · In Review", "SHOP-7 · Done"], "NOPE-1 isn't a ticket any source knows");
        card.Tickets[0].EpicText.Should().Be("Epic: Checkout");
        card.Tickets[0].Link!.ToString().Should().Be("https://x/browse/SHOP-41");
        card.HasTickets.Should().BeTrue();
        card.ShowsSourceOnly.Should().BeFalse();
    }

    [Test]
    public void The_key_in_a_source_link_shows_before_it_is_looked_up()
    {
        var card = Card(firstPrompt: WorkLink.TaskFor("SHOP-50", "x", "", "https://example.atlassian.net/browse/SHOP-50"));

        TicketBook.Attach([card], FeedSnapshot.Empty).Single().Tickets.Select(t => t.Text).Should().Equal("SHOP-50");
        TicketBook.Attach([Card(branch: "agent/fix-3-typos")], FeedSnapshot.Empty).Single().HasTickets.Should().BeFalse();
    }

    [Test]
    public void The_same_tickets_keep_the_card_unchanged()
    {
        var feed = FeedSnapshot.Empty with
        {
            Tickets = ImmutableDictionary.CreateRange(StringComparer.OrdinalIgnoreCase, new[] { KeyValuePair.Create("SHOP-41", new TicketRef("SHOP-41") { Status = "To Do" }) }),
        };
        var card = Card(branch: "agent/shop-41-dates");

        TicketBook.Attach([card], feed).Single().Should().Be(TicketBook.Attach([card], feed).Single());
    }

    [Test]
    public void Search_finds_a_card_by_its_ticket_key_and_status()
    {
        var card = Card(branch: "agent/shop-41-dates") with
        {
            Tickets = new TicketList([new TicketRef("SHOP-41") { Status = "In Review", EpicTitle = "Checkout" }]),
        };
        var linked = Card(firstPrompt: WorkLink.TaskFor("SHOP-50", "x", "", "https://example.atlassian.net/browse/SHOP-50"));

        BoardBuilder.Matches(card, "SHOP-41").Should().BeTrue();
        BoardBuilder.Matches(card, "in review").Should().BeTrue();
        BoardBuilder.Matches(card, "checkout").Should().BeTrue();
        BoardBuilder.Matches(linked, "shop-50").Should().BeTrue("the key from its link counts too");
        BoardBuilder.Matches(card, "SHOP-50").Should().BeFalse();
    }

    [Test]
    public async Task The_hub_looks_up_the_tickets_the_board_wants_and_keeps_them_a_while()
    {
        var time = new FeedHubTests.SettableTime(Now);
        var directory = new CountingDirectory();
        var hub = new FeedHub([directory], time);

        hub.WantTickets(["SHOP-1", "SHOP-2"]);
        var snapshot = await hub.RefreshAsync(false, CancellationToken.None);
        await hub.RefreshAsync(false, CancellationToken.None);

        snapshot.Tickets.Keys.Should().BeEquivalentTo(["SHOP-1", "SHOP-2"]);
        directory.Asked.Should().Equal("SHOP-1,SHOP-2");

        time.Now = Now.AddMinutes(6);
        await hub.RefreshAsync(false, CancellationToken.None);
        directory.Asked.Should().HaveCount(2, "after five minutes they are asked again");
    }

    [Test]
    public async Task Jira_looks_up_status_and_the_epic_above_a_subtask()
    {
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/myself"))
            {
                return (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }""");
            }

            var jql = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("jql").GetString()!;
            return jql.Contains("SHOP-3")
                ? (HttpStatusCode.OK, Issues(Issue("SHOP-3", "Checkout flow", "In Progress", "indeterminate", ("SHOP-1", "Checkout", "Epic", 1))))
                : (HttpStatusCode.OK, Issues(
                    Issue("SHOP-41", "Dates", "In Review", "indeterminate", ("SHOP-3", "Checkout flow", "Task", 0)),
                    Issue("SHOP-50", "Coupons", "Done", "done", ("SHOP-1", "Checkout", "Epic", 1))));
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None);
        var source = new JiraFeedSource(service, new JiraClient(new HttpClient(handler)));

        var tickets = await source.LookupAsync(["SHOP-41", "shop-50", "not a key"], CancellationToken.None);

        tickets.Should().HaveCount(2);
        var dates = tickets.Single(t => t.Key == "SHOP-41");
        dates.Status.Should().Be("In Review");
        dates.EpicKey.Should().Be("SHOP-1", "a sub-task's epic is its parent's parent");
        dates.EpicTitle.Should().Be("Checkout");
        dates.Url.Should().Be("https://example.atlassian.net/browse/SHOP-41");
        var coupons = tickets.Single(t => t.Key == "SHOP-50");
        coupons.IsDone.Should().BeTrue();
        coupons.EpicText.Should().Be("Epic: Checkout");
    }

    [Test]
    public async Task One_missing_ticket_does_not_hide_the_others_of_its_project()
    {
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/myself"))
            {
                return (HttpStatusCode.OK, """{ "accountId": "acc-ana" }""");
            }

            var jql = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("jql").GetString()!;
            return jql.Contains("SHOP-9999")
                ? (HttpStatusCode.BadRequest, """{ "errorMessages": ["An issue with key 'SHOP-9999' does not exist for field 'key'."] }""")
                : (HttpStatusCode.OK, Issues(Issue("SHOP-41", "Dates", "To Do", "new", null)));
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None);

        var tickets = await new JiraFeedSource(service, new JiraClient(new HttpClient(handler))).LookupAsync(["SHOP-41", "SHOP-9999"], CancellationToken.None);

        tickets.Select(t => t.Key).Should().Equal("SHOP-41");
    }

    [Test]
    public async Task Jira_leaves_out_keys_of_projects_it_does_not_have()
    {
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/myself"))
            {
                return (HttpStatusCode.OK, """{ "accountId": "acc-ana" }""");
            }

            var jql = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("jql").GetString()!;
            return jql.Contains("WIP-")
                ? (HttpStatusCode.BadRequest, """{ "errorMessages": ["The value 'WIP-2' does not exist for the field 'key'."] }""")
                : (HttpStatusCode.OK, Issues(Issue("SHOP-41", "Dates", "To Do", "new", null)));
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None);

        var tickets = await new JiraFeedSource(service, new JiraClient(new HttpClient(handler))).LookupAsync(["SHOP-41", "WIP-2"], CancellationToken.None);

        tickets.Select(t => t.Key).Should().Equal("SHOP-41");
        tickets[0].HasEpic.Should().BeFalse();
    }

    [Test]
    public async Task The_sample_sessions_tickets_have_status_and_epics()
    {
        var time = new FeedHubTests.SettableTime(Now);
        var sessions = await new SampleSessionSource(time).GetSessionsAsync(CancellationToken.None);
        var found = await new SampleFeedSource(time).LookupAsync(TicketBook.KeysOf(sessions), CancellationToken.None);

        found.Should().HaveCount(10);
        found.Should().OnlyContain(t => t.Status.Length > 0 && t.HasEpic && t.Url.StartsWith(SampleSessionSource.TicketSite));
    }

    private static string Issues(params object[] issues) => JsonSerializer.Serialize(new { issues, isLast = true });

    private static object Issue(string key, string summary, string status, string category, (string Key, string Summary, string Type, int Level)? parent) => new
    {
        key,
        fields = new
        {
            summary,
            status = new { name = status, statusCategory = new { key = category } },
            parent = parent is { } p ? new { key = p.Key, fields = new { summary = p.Summary, issuetype = new { name = p.Type, hierarchyLevel = p.Level } } } : null,
        },
    };

    private sealed class CountingDirectory : IFeedSource, ITicketDirectory
    {
        public List<string> Asked { get; } = [];

        public string Id => "t";

        public string Name => "T";

        public TimeSpan PollInterval => TimeSpan.FromHours(1);

        public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct) => ValueTask.FromResult(new FeedFetch([]));

        public ValueTask<IReadOnlyList<TicketRef>> LookupAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
        {
            Asked.Add(string.Join(",", keys.Order()));
            return ValueTask.FromResult<IReadOnlyList<TicketRef>>([.. keys.Select(k => new TicketRef(k) { Status = "To Do" })]);
        }
    }
}
