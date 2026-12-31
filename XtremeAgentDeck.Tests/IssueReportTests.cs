using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Reporting a problem from inside the app: it becomes a ticket in the app's own project, and shows in the feed.</summary>
public class IssueReportTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public void A_report_is_masked_and_carries_only_the_last_log_lines()
    {
        var token = SampleSecrets.GitHubToken;
        var log = Enumerable.Range(1, 60).Select(n => $"line {n}").Append($"Signing in with {token}");

        var report = IssueReport.Masked("Feed shows a ticket twice", $"I pasted {token} into the box", "1.2.3", "Board", log, SecretMasker.Default);

        report.WhatHappened.Should().NotContain(token).And.Contain("[hidden:");
        report.LogLines.Should().HaveCount(IssueReport.MaxLogLines);
        report.LogLines.Last().Should().NotContain(token);
        report.LogLines.First().Should().Be("line 22", "the last forty of sixty-one lines");
        report.IncludedText.Should().Be("Also sent: version 1.2.3, the screen (Board) and the last 40 log lines, masked.");
    }

    [Test]
    public void Recent_log_keeps_the_last_lines_only()
    {
        var log = new RecentLog(capacity: 3);
        foreach (var n in Enumerable.Range(1, 5))
        {
            log.Add($"l{n}");
        }

        log.Last(10).Should().Equal("l3", "l4", "l5");
        log.Last(2).Should().Equal("l4", "l5");
    }

    [Test]
    public async Task Jira_files_a_bug_in_the_project_for_reports_and_the_ticket_shows_in_the_feed()
    {
        var created = new List<JsonElement>();
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/myself"))
            {
                return (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }""");
            }

            if (path.EndsWith("/rest/api/3/issue"))
            {
                created.Add(JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.Clone());
                return (HttpStatusCode.Created, """{ "id": "100", "key": "DECK-77" }""");
            }

            return (HttpStatusCode.OK, created.Count == 0
                ? """{ "issues": [], "isLast": true }"""
                : """{ "issues": [ { "key": "DECK-77", "fields": { "summary": "Feed shows a ticket twice", "status": { "name": "To Do" }, "updated": "2026-05-01T12:00:00.000+0000" } } ], "isLast": true }""");
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "SHOP, DECK", CancellationToken.None);
        await service.SaveJiraReportProjectAsync("deck", CancellationToken.None);
        var hub = new FeedHub([new JiraFeedSource(service, new JiraClient(new HttpClient(handler)))], new FeedHubTests.SettableTime(Now));
        (await hub.RefreshAsync(false, CancellationToken.None)).Items.Should().BeEmpty();

        var report = new IssueReport("Feed shows a ticket twice", "I opened the feed.\n\nDECK-26 was there twice.", "1.2.3", "Board", ["10:00 Info Feed: fetched"]);
        var filed = await hub.FileIssueAsync(report, CancellationToken.None);

        filed.Should().Be(new IssueFiled(true, "Filed DECK-77. It shows in the feed, ready to start work on.", "DECK-77", "https://example.atlassian.net/browse/DECK-77") { Source = "jira" },
            "the hub says which source filed it, so starting work on it finds the ticket by the id the feed will know it by");
        var fields = created.Single().GetProperty("fields");
        fields.GetProperty("project").GetProperty("key").GetString().Should().Be("DECK");
        fields.GetProperty("issuetype").GetProperty("name").GetString().Should().Be("Bug");
        fields.GetProperty("labels")[0].GetString().Should().Be("reported-from-app");
        var description = fields.GetProperty("description").GetRawText();
        description.Should().Contain("DECK-26 was there twice.").And.Contain("Version 1.2.3").And.Contain("10:00 Info Feed: fetched");
        (await hub.RefreshAsync(false, CancellationToken.None)).Items.Select(i => i.Key).Should().Equal("DECK-77");
    }

    [Test]
    public async Task Where_jira_refuses_a_bug_it_files_a_task()
    {
        var types = new List<string>();
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/myself"))
            {
                return (HttpStatusCode.OK, """{ "accountId": "acc-ana" }""");
            }

            var type = JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("fields").GetProperty("issuetype").GetProperty("name").GetString()!;
            types.Add(type);
            return type == "Bug"
                ? (HttpStatusCode.BadRequest, """{ "errors": { "issuetype": "Specify a valid issue type" } }""")
                : (HttpStatusCode.Created, """{ "key": "DECK-78" }""");
        });
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "DECK", CancellationToken.None);

        var filed = await new JiraFeedSource(service, new JiraClient(new HttpClient(handler))).FileAsync(
            new IssueReport("x", "", "1", "Board", []), CancellationToken.None);

        filed.Key.Should().Be("DECK-78");
        types.Should().Equal("Bug", "Task");
    }

    [Test]
    public async Task With_no_project_for_reports_it_says_where_to_choose_one()
    {
        var handler = new FakeHandler(_ => (HttpStatusCode.OK, """{ "accountId": "acc-ana" }"""));
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None);

        var filed = await new JiraFeedSource(service, new JiraClient(new HttpClient(handler))).FileAsync(new IssueReport("x", "", "1", "Board", []), CancellationToken.None);

        filed.Succeeded.Should().BeFalse();
        filed.Message.Should().Be("Choose the project for reports in Settings > Connections > Jira.");
    }

    [Test]
    public async Task With_no_source_that_files_tickets_the_hub_says_so()
    {
        var filed = await new FeedHub([], TimeProvider.System).FileIssueAsync(new IssueReport("x", "", "1", "Board", []), CancellationToken.None);

        filed.Succeeded.Should().BeFalse();
    }

    [Test]
    public async Task A_sample_report_shows_in_the_sample_feed()
    {
        var source = new SampleFeedSource(new FeedHubTests.SettableTime(Now));

        var filed = await source.FileAsync(new IssueReport("The feed flickers", "When I scroll.", "1", "Board", []), CancellationToken.None);

        filed.Key.Should().Be("DECK-50");
        var items = (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items;
        items.Should().Contain(i => i.Key == "DECK-50" && i.Title == "The feed flickers" && i.Body == "When I scroll.");
        FeedColumn.Waiting(items, []).Should().Contain(i => i.Key == "DECK-50", "it is ready to start work on");
    }
}

public class FeedHubLogTests
{
    [Test]
    public async Task The_hub_notes_when_a_source_changes_or_fails_but_not_every_fetch()
    {
        var log = new RecentLog();
        var source = new FeedHubTests.FakeSource("jira", new FeedItem("j:1", "jira", "J-1", "x", "", DateTimeOffset.Now, ""));
        var hub = new FeedHub([source], TimeProvider.System) { Log = log };

        await hub.RefreshAsync(true, CancellationToken.None);
        await hub.RefreshAsync(true, CancellationToken.None);
        source.Throw = new HttpRequestException("The site did not answer.");
        await hub.RefreshAsync(true, CancellationToken.None);

        log.Last(10).Select(l => l[9..]).Should().Equal("Feed jira: 1 items", "Feed jira: The site did not answer.");
    }
}
