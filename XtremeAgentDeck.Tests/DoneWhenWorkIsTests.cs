using System.Net;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;
using static XtremeAgentDeck.Tests.WorkFollowTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Following work to the finish: deployed, and its ticket closed (XAD-63).</summary>
public class DoneWhenWorkIsTests
{
    private static readonly PullRequestInfo Merged = new("octo-org/shop", 41, "u", PullRequestState.Merged) { Checks = ChecksState.Passed, MergeCommit = "m1" };

    [Test]
    public async Task Where_the_merge_was_deployed_is_read_from_GitHub()
    {
        var handler = new FakeHandler(request => request.RequestUri!.PathAndQuery switch
        {
            "/user" => (HttpStatusCode.OK, """{"login":"ana"}"""),
            var p when p.StartsWith("/repos/octo-org/shop/pulls?", StringComparison.Ordinal)
                => (HttpStatusCode.OK, """[{"number":41,"state":"closed","merged_at":"2026-12-28T09:00:00Z","merge_commit_sha":"m1","head":{"sha":"h1"}}]"""),
            "/repos/octo-org/shop/deployments?sha=m1&per_page=5" => (HttpStatusCode.OK, """[{"id":7,"environment":"production"}]"""),
            "/repos/octo-org/shop/deployments/7/statuses?per_page=10"
                => (HttpStatusCode.OK, """[{"state":"success","created_at":"2026-12-28T09:30:00Z"},{"state":"in_progress","created_at":"2026-12-28T09:20:00Z"}]"""),
            _ => (HttpStatusCode.OK, "[]"),
        });
        var client = new GitHubClient(new HttpClient(handler));
        var connection = new GitHubConnection(new InMemorySettingsStore(), new InMemorySecretStore(), client);
        await connection.ConnectAsync("not-a-real-token", "", CancellationToken.None);

        var pr = await new GitHubPullRequests(connection, client).FindAsync("octo-org/shop", "agent/shop-41", CancellationToken.None);

        pr!.State.Should().Be(PullRequestState.Merged);
        pr.DeployedTo.Should().Be("production");
        pr.DeployedAt.Should().Be(new DateTimeOffset(2026, 12, 28, 9, 30, 0, TimeSpan.Zero));
    }

    [Test]
    public void A_deployment_still_running_isnt_deployed() =>
        GitHubPullRequests.ReadDeployedAt(System.Text.Json.JsonDocument.Parse("""[{"state":"in_progress","created_at":"2026-12-28T09:20:00Z"}]""").RootElement)
            .Should().BeNull();

    [Test]
    public async Task The_card_shows_deployed_and_ticket_closed_and_both_are_logged_as_shipped()
    {
        var pulls = new FakePulls { Pr = Merged };
        bool? closed = false;
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            Follower = new WorkFollower(pulls, new FixedTime(Now)) { RepositoryOf = _ => "octo-org/shop", TicketOf = _ => ("SHOP-41", closed) },
        };
        engine.Publish([Card("s1", SessionStatus.ReadyToReview) with { Branch = "agent/shop-41" }]);
        await autopilot.FollowAsync(force: true, CancellationToken.None);
        engine.Cards.Single().Status.Should().Be(SessionStatus.ReadyToReview, "its ticket is still open");

        pulls.Pr = Merged with { DeployedTo = "production" };
        closed = true;
        await autopilot.FollowAsync(force: true, CancellationToken.None);
        await Task.Delay(50);

        var card = engine.Cards.Single();
        card.ProgressText.Should().Be("PR #41 · checks passed · merged · deployed to production · SHOP-41 closed");
        card.Status.Should().Be(SessionStatus.ReadyToArchive, "it is done when the work is");
        card.Detail.Should().StartWith("Done: PR #41");
        autopilot.Memory.Journal.Where(e => e.Kind == AutopilotEvent.Shipped).Select(e => e.Text)
            .Should().Contain(["Merged PR #41.", "Deployed to production.", "SHOP-41 was closed."]);
    }

    [Test]
    public void A_session_that_ended_isnt_done_while_its_pull_request_is_open()
    {
        var card = Card("a", SessionStatus.ReadyToArchive) with { Detail = "Branch merged into main" };

        var settled = Autopilot.Settle(card, new WorkProgress { PullRequest = new("o/r", 3, "u", PullRequestState.Open) });

        settled.Status.Should().Be(SessionStatus.ReadyToReview);
        settled.Detail.Should().Be("PR #3 isn't merged yet · Branch merged into main");
    }

    [Test]
    public void Merged_work_with_its_ticket_open_stays_for_review()
    {
        var card = Card("a", SessionStatus.ReadyToArchive);

        Autopilot.Settle(card, new WorkProgress { PullRequest = Merged, TicketKey = "SHOP-41", TicketClosed = false })
            .Detail.Should().StartWith("SHOP-41 is still open");
    }

    [Test]
    public void Uncommitted_changes_keep_a_card_for_review_even_when_its_pull_request_merged()
    {
        var card = Card("a", SessionStatus.ReadyToReview) with { Detail = "Uncommitted changes · fixed it" };

        Autopilot.Settle(card, new WorkProgress { PullRequest = Merged }).Status.Should().Be(SessionStatus.ReadyToReview);
    }

    [Test]
    public void Work_with_no_ticket_is_done_once_merged() =>
        new WorkProgress { PullRequest = Merged }.IsDone.Should().BeTrue();
}
