using System.Net;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>GitHub as a feed source, against recorded answers. No live calls.</summary>
public class GitHubTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private static string Recorded(string name) =>
        File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Recorded", name));

    private static (GitHubConnection, GitHubClient, FakeHandler, InMemorySecretStore) Make(Func<HttpRequestMessage, (HttpStatusCode, string)>? search = null)
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath == "/user"
            ? (HttpStatusCode.OK, """{ "login": "ana" }""")
            : search?.Invoke(request) ?? (HttpStatusCode.OK, Recorded("github-search.json")));
        var client = new GitHubClient(new HttpClient(handler));
        var secrets = new InMemorySecretStore();
        return (new GitHubConnection(new InMemorySettingsStore(), secrets, client), client, handler, secrets);
    }

    [Test]
    public async Task Connects_with_a_token_kept_in_the_secure_store()
    {
        var (connection, _, handler, secrets) = Make();

        var result = await connection.ConnectAsync(" not-a-real-token ", "octo-org/storefront, https://github.com/octo-org/api.git, not a repo", CancellationToken.None);

        result.Should().Be(new ConnectionResult(true, "Connected as ana."));
        var saved = await connection.LoadAsync(CancellationToken.None);
        saved.Repositories.Should().Equal("octo-org/storefront", "octo-org/api");
        (await secrets.ReadAsync(saved.SecretName, CancellationToken.None)).Should().Be("not-a-real-token");
        handler.Requests.Single().Headers.Authorization!.Scheme.Should().Be("Bearer");
        handler.Requests.Single().Headers.UserAgent.Should().NotBeEmpty("GitHub refuses requests without one");
    }

    [Test]
    public async Task A_refused_token_is_not_kept()
    {
        var handler = new FakeHandler("", HttpStatusCode.Unauthorized);
        var secrets = new InMemorySecretStore();
        var connection = new GitHubConnection(new InMemorySettingsStore(), secrets, new GitHubClient(new HttpClient(handler)));

        var result = await connection.ConnectAsync("not-a-real-token", "", CancellationToken.None);

        result.Should().Be(new ConnectionResult(false, "GitHub did not accept the token."));
        (await connection.LoadAsync(CancellationToken.None)).IsConnected.Should().BeFalse();
    }

    [Test]
    public void Asks_for_assigned_review_requests_mentions_and_recent_changes_in_the_chosen_repositories()
    {
        var searches = GitHubFeedSource.Searches(["octo-org/storefront", "x) OR (y"], Now.AddDays(-7));

        searches.Select(s => s.Query).Should().Equal(
            "is:open assignee:@me repo:octo-org/storefront",
            "is:open is:pr review-requested:@me repo:octo-org/storefront",
            "is:open mentions:@me repo:octo-org/storefront",
            "involves:@me updated:>=2026-04-24 repo:octo-org/storefront");
    }

    [Test]
    public async Task Issues_come_into_the_feed_once_each_with_the_most_telling_reason()
    {
        var (connection, client, handler, _) = Make();
        await connection.ConnectAsync("not-a-real-token", "octo-org/storefront", CancellationToken.None);

        var fetch = await new GitHubFeedSource(connection, client, new FeedHubTests.SettableTime(Now)).FetchAsync(FeedQuery.All, CancellationToken.None);

        fetch.Problem.Should().BeNull();
        fetch.Items.Should().HaveCount(3, "each search found the same three; they show once");
        var dates = fetch.Items.Single(i => i.Title == "Show delivery dates");
        dates.Should().BeEquivalentTo(new
        {
            Id = "github:octo-org/storefront#12",
            Source = "GitHub",
            Key = "storefront-12",
            KeyText = "storefront#12",
            Repository = "octo-org/storefront",
            Reason = "Assigned to you",
            Who = "ana",
            Status = "enhancement",
            Url = "https://github.com/octo-org/storefront/issues/12",
            IsMine = true,
        });
        dates.Heading.Should().Be("storefront#12  Show delivery dates");
        fetch.Items.Single(i => i.Title == "Faster search").Status.Should().Be("Pull request");
        fetch.Items.Single(i => i.Title == "Old bug").IsDone.Should().BeTrue();
        handler.Requests.Count(r => r.RequestUri!.AbsolutePath == "/search/issues").Should().Be(4);
    }

    [Test]
    public async Task Not_connected_fetches_nothing()
    {
        var (connection, client, handler, _) = Make();

        (await new GitHubFeedSource(connection, client).FetchAsync(FeedQuery.All, CancellationToken.None)).Should().Be(FeedFetch.NotConnected);
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public void Starting_work_on_an_issue_names_the_branch_after_it_and_links_back()
    {
        var issue = GitHubFeedSource.ToItem(new GitHubIssue("octo-org/storefront", 12, "Show delivery dates", "Customers want dates.", "open", "kim",
            [], [], Now, "https://github.com/octo-org/storefront/issues/12", false), "Assigned to you");

        var branch = WorkLink.BranchFor(issue.Key, issue.Title);
        var card = new SessionCard("s1", "x", "storefront", branch, "Claude Code", SessionStatus.Working, "", Now)
        {
            FirstPrompt = WorkLink.TaskFor(issue.KeyText, issue.Title, issue.Body, issue.Url),
        };

        branch.Should().Be("agent/storefront-12-show-delivery-dates");
        card.SourceText.Should().Be("storefront#12");
        FeedColumn.Waiting([issue], [card]).Should().BeEmpty("the session's card takes the issue's place");
        FeedColumn.Waiting([issue], [card with { Branch = "main" }]).Should().BeEmpty("its link alone is enough");
    }

    [Test]
    public void An_issues_repository_ties_it_to_the_scope_with_that_repository()
    {
        var issue = new FeedItem("github:octo-org/storefront#12", "GitHub", "storefront-12", "x", "", Now, "") { Repository = "octo-org/storefront" };

        new FeedQuery(new BoardScope("Shop", ["~/code/storefront"], [])).Includes(issue).Should().BeTrue();
        new FeedQuery(new BoardScope("Billing", ["~/code/billing"], ["BILL-"])).Includes(issue).Should().BeFalse();
    }

    [Test]
    public async Task The_sample_issues_are_in_a_made_up_repository()
    {
        var items = (await new SampleGitHubSource(new FeedHubTests.SettableTime(Now)).FetchAsync(FeedQuery.All, CancellationToken.None)).Items;

        items.Should().HaveCount(2).And.OnlyContain(i => i.Repository == SampleGitHubSource.Repository && i.Url.StartsWith(SampleGitHubSource.Site));
    }
}
