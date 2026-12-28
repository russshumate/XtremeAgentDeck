using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

public class JiraFeedSourceTests
{
    private const string Myself = """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }""";

    private static string Recorded(string name) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", name));

    [Test]
    public async Task Not_connected_fetches_nothing()
    {
        var handler = new FakeHandler("{}");
        var source = new JiraFeedSource(Service(handler), new JiraClient(new HttpClient(handler)));

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Should().Be(FeedFetch.NotConnected);
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task Reads_the_recorded_search_into_feed_items()
    {
        var (source, handler) = await Connected(Recorded("jira-search.json"));

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Problem.Should().BeNull();
        fetch.Items.Select(i => i.Key).Should().Equal("SHOP-41", "SHOP-38", "SHOP-44");
        var first = fetch.Items[0];
        first.Should().BeEquivalentTo(new
        {
            Id = "jira:SHOP-41",
            Source = "Jira",
            Title = "Show delivery dates at checkout",
            Who = "Ana Ruiz",
            Reason = "Assigned to you",
            Status = "To Do",
            Url = "https://example.atlassian.net/browse/SHOP-41",
            When = new DateTimeOffset(2026, 5, 1, 11, 48, 0, TimeSpan.Zero),
        });
        first.Body.Should().Be(
            "Customers want to see when an order will arrive before they pay.\n\n- Show the date on the checkout page\n- Ask @Kim Tan for the carrier rules");
        first.IsMine.Should().BeTrue();
        fetch.Items[1].Reason.Should().Be("Changed", "it changed within the week");
        fetch.Items[1].IsMine.Should().BeFalse();
        fetch.Items[2].Reason.Should().Be("Changed");
        fetch.Items[1].When.Should().Be(new DateTimeOffset(2026, 5, 1, 16, 5, 0, TimeSpan.Zero));
        fetch.Items[2].Who.Should().Be("Kim Tan", "with no assignee the reporter is shown");
        handler.Requests.Last().RequestUri!.ToString().Should().Be("https://example.atlassian.net/rest/api/3/search/jql");
        handler.Requests.Last().Method.Should().Be(HttpMethod.Post);
    }

    [Test]
    public async Task Asks_only_for_the_scopes_projects()
    {
        var (source, handler) = await Connected(Recorded("jira-search.json"), projects: "BILL");

        await source.FetchAsync(new FeedQuery(new BoardScope("Shop", [], ["SHOP-", "ops-"])), CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Bodies.Last());
        body.RootElement.GetProperty("jql").GetString().Should().StartWith("project in (SHOP, OPS) AND ");
        body.RootElement.GetProperty("maxResults").GetInt32().Should().Be(JiraSearch.PageSize);
        body.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).Should().Contain(["summary", "updated", "description"]);
    }

    [Test]
    public async Task With_no_scope_asks_for_the_connections_projects()
    {
        var (source, handler) = await Connected(Recorded("jira-search.json"), projects: "BILL");

        await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        JsonDocument.Parse(handler.Bodies.Last()).RootElement.GetProperty("jql").GetString().Should().StartWith("project in (BILL) AND ");
    }

    [Test]
    public async Task Reads_every_page_until_jira_says_it_was_the_last()
    {
        var pages = new Queue<string>([Page(1, 100, "page-2"), Page(101, 100, "page-3"), Page(201, 27, null)]);
        var (source, handler) = await Connected(request => pages.Dequeue());

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().HaveCount(227);
        fetch.Items.Select(i => i.Key).Should().OnlyHaveUniqueItems().And.StartWith("SHOP-1").And.EndWith("SHOP-227");
        var searches = handler.Bodies.Where(b => b.Contains("\"jql\"")).Select(b => JsonDocument.Parse(b).RootElement).ToList();
        searches.Should().HaveCount(3);
        searches[0].TryGetProperty("nextPageToken", out _).Should().BeFalse();
        searches[1].GetProperty("nextPageToken").GetString().Should().Be("page-2");
        searches[2].GetProperty("nextPageToken").GetString().Should().Be("page-3");
    }

    [Test]
    public async Task Stops_at_the_most_tickets_one_fetch_reads()
    {
        var next = 1;
        var (source, handler) = await Connected(request =>
        {
            var page = Page(next, 100, $"after-{next}");
            next += 100;
            return page;
        });

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().HaveCount(JiraFeedSource.MaxTickets);
        handler.Bodies.Count(b => b.Contains("\"jql\"")).Should().Be(JiraFeedSource.MaxTickets / JiraSearch.PageSize);
    }

    private static string Page(int first, int count, string? nextPageToken)
    {
        var issues = Enumerable.Range(first, count).Select(n => new
        {
            key = $"SHOP-{n}",
            fields = new { summary = $"Ticket {n}", status = new { name = "To Do" }, updated = "2026-05-01T09:30:00.000+0000" },
        });
        return nextPageToken is null
            ? JsonSerializer.Serialize(new { issues, isLast = true })
            : JsonSerializer.Serialize(new { issues, nextPageToken, isLast = false });
    }

    [Test]
    public void With_no_project_the_query_asks_for_open_tickets_assigned_to_you_and_watched_tickets_that_changed()
    {
        JiraFeedSource.Jql([], 7).Should().Be(
            "((assignee = currentUser() AND statusCategory != Done) OR (watcher = currentUser() AND updated >= -7d)) ORDER BY updated DESC");
    }

    [Test]
    public void In_projects_the_query_asks_for_every_open_ticket_whoever_has_it()
    {
        JiraFeedSource.Jql(["SHOP", "OPS"], 7).Should().Be(
            "project in (SHOP, OPS) AND (statusCategory != Done OR (watcher = currentUser() AND updated >= -7d)) ORDER BY updated DESC");
    }

    [Test]
    public void A_ticket_says_why_it_is_in_the_feed()
    {
        var connection = new JiraConnection("https://example.atlassian.net", "ana@example.com") { AccountId = "acc-ana" };
        var now = new DateTimeOffset(2026, 5, 10, 12, 0, 0, TimeSpan.Zero);
        JiraIssue Issue(string assignee, int daysAgo) => new("SHOP-1", "x", "To Do", assignee, "Someone", "", now.AddDays(-daysAgo), "");

        JiraFeedSource.ToItem(Issue("acc-ana", 30), connection, now).Reason.Should().Be("Assigned to you");
        JiraFeedSource.ToItem(Issue("acc-kim", 2), connection, now).Reason.Should().Be("Changed");
        JiraFeedSource.ToItem(Issue("", 30), connection, now).Reason.Should().Be("Open");
    }

    [Test]
    public void Nothing_typed_can_change_the_query()
    {
        JiraFeedSource.Jql(["SHOP", "X) OR project = SECRET", "ok"], 7).Should().StartWith("project in (SHOP) AND ");
    }

    [Test]
    public async Task A_refused_token_is_a_problem_not_a_crash()
    {
        var (source, _) = await Connected("", status: HttpStatusCode.Unauthorized);

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Items.Should().BeEmpty();
        fetch.Problem.Should().Be("Jira did not accept the email and API token.");
    }

    [Test]
    public async Task An_answer_that_is_not_json_is_a_problem()
    {
        var (source, _) = await Connected("<html>Sign in</html>");

        var fetch = await source.FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Problem.Should().Contain("did not answer like a Jira site");
    }

    [TestCase("2026-05-01T09:30:00.000+0000", "2026-05-01T09:30:00+00:00")]
    [TestCase("2026-05-01T09:30:00.000-0500", "2026-05-01T14:30:00+00:00")]
    [TestCase("not a time", "0001-01-01T00:00:00+00:00")]
    public void Reads_jira_times(string text, string expected) =>
        JiraSearch.ParseTime(text).ToUniversalTime().Should().Be(DateTimeOffset.Parse(expected));

    [Test]
    public void A_long_description_is_cut()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new string('x', 5000)));

        JiraSearch.AdfText(doc.RootElement, 100).Should().HaveLength(101).And.EndWith("…");
    }

    [Test]
    public async Task The_hub_shows_jira_items_and_drops_them_when_disconnected()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/myself")
            ? (HttpStatusCode.OK, Myself)
            : (HttpStatusCode.OK, Recorded("jira-search.json")));
        var service = Service(handler);
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None);
        var hub = new FeedHub([new JiraFeedSource(service, new JiraClient(new HttpClient(handler)))], TimeProvider.System);

        (await hub.RefreshAsync(false, CancellationToken.None)).Items.Should().HaveCount(3);

        await service.DisconnectJiraAsync(CancellationToken.None);
        var after = await hub.RefreshAsync(force: true, CancellationToken.None);
        after.Items.Should().BeEmpty();
        after.Sources.Single().Text.Should().Be("Jira: not connected. Connect it in Settings.");
    }

    private static ConnectionService Service(FakeHandler handler) =>
        new(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));

    private static Task<(JiraFeedSource, FakeHandler)> Connected(string searchBody, string projects = "", HttpStatusCode status = HttpStatusCode.OK) =>
        Connected(_ => searchBody, projects, status);

    private static async Task<(JiraFeedSource, FakeHandler)> Connected(
        Func<HttpRequestMessage, string> search, string projects = "", HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/myself")
            ? (HttpStatusCode.OK, Myself)
            : (status, search(request)));
        var service = Service(handler);
        var result = await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", projects, CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        // The recorded tickets changed on 2026-05-01; read them two days later.
        var time = new FeedHubTests.SettableTime(new DateTimeOffset(2026, 5, 3, 12, 0, 0, TimeSpan.Zero));
        return (new JiraFeedSource(service, new JiraClient(new HttpClient(handler))) { Time = time }, handler);
    }
}
