using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Following work to the finish: pull request, checks, merge (XAD-62). Against made-up GitHub answers only.</summary>
public class WorkFollowTests
{
    [TestCase("https://github.com/octo-org/storefront.git", "octo-org/storefront")]
    [TestCase("git@github.com:octo-org/storefront.git", "octo-org/storefront")]
    [TestCase("https://github.com/octo-org/store.front", "octo-org/store.front")]
    [TestCase("https://dev.azure.com/org/project/_git/repo", null)]
    public void The_repository_comes_from_the_origin_remote(string url, string? repository) =>
        WorkFollower.ParseRemote(url).Should().Be(repository);

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement;

    [Test]
    public void A_pull_request_is_read_open_draft_merged_or_closed()
    {
        GitHubPullRequests.ReadPull(Json("""[{"number":12,"html_url":"https://github.com/o/r/pull/12","state":"open","draft":false}]"""), "o/r")!
            .Should().Be(new PullRequestInfo("o/r", 12, "https://github.com/o/r/pull/12", PullRequestState.Open));
        GitHubPullRequests.ReadPull(Json("""[{"number":12,"state":"open","draft":true}]"""), "o/r")!.State.Should().Be(PullRequestState.Draft);
        var merged = GitHubPullRequests.ReadPull(Json("""[{"number":12,"state":"closed","merged_at":"2026-12-28T10:00:00Z","merge_commit_sha":"abc"}]"""), "o/r")!;
        merged.State.Should().Be(PullRequestState.Merged);
        merged.MergeCommit.Should().Be("abc");
        GitHubPullRequests.ReadPull(Json("""[{"number":12,"state":"closed","merged_at":null}]"""), "o/r")!.State.Should().Be(PullRequestState.Closed);
        GitHubPullRequests.ReadPull(Json("[]"), "o/r").Should().BeNull();
    }

    [Test]
    public void Checks_add_up_to_failed_running_or_passed()
    {
        GitHubPullRequests.ReadChecks(Json("""{"check_runs":[{"name":"build","status":"completed","conclusion":"success"},{"name":"ui","status":"completed","conclusion":"failure"}]}"""))
            .Should().BeEquivalentTo((ChecksState.Failed, new[] { "ui" }));
        GitHubPullRequests.ReadChecks(Json("""{"check_runs":[{"name":"build","status":"in_progress"},{"name":"lint","status":"completed","conclusion":"success"}]}""")).State
            .Should().Be(ChecksState.Running);
        GitHubPullRequests.ReadChecks(Json("""{"check_runs":[{"name":"build","status":"completed","conclusion":"success"},{"name":"x","status":"completed","conclusion":"skipped"}]}""")).State
            .Should().Be(ChecksState.Passed);
        GitHubPullRequests.ReadChecks(Json("""{"check_runs":[]}""")).State.Should().Be(ChecksState.None);
    }

    [Test]
    public void Each_reviewers_latest_say_counts()
    {
        GitHubPullRequests.ReadReview(Json("""[{"user":{"login":"kim"},"state":"CHANGES_REQUESTED"},{"user":{"login":"kim"},"state":"APPROVED"}]"""), false)
            .Should().Be(ReviewState.Approved);
        GitHubPullRequests.ReadReview(Json("""[{"user":{"login":"kim"},"state":"APPROVED"},{"user":{"login":"sam"},"state":"CHANGES_REQUESTED"}]"""), false)
            .Should().Be(ReviewState.ChangesRequested);
        GitHubPullRequests.ReadReview(Json("""[{"user":{"login":"kim"},"state":"COMMENTED"}]"""), true).Should().Be(ReviewState.Requested);
    }

    [Test]
    public async Task The_pull_request_is_read_from_GitHub_with_the_connections_token()
    {
        var handler = new FakeHandler(request => request.RequestUri!.PathAndQuery switch
        {
            "/user" => (HttpStatusCode.OK, """{"login":"ana"}"""),
            var p when p.StartsWith("/repos/octo-org/shop/pulls?head=octo-org%3Aagent%2Fshop-41", StringComparison.Ordinal)
                => (HttpStatusCode.OK, """[{"number":41,"html_url":"https://github.com/octo-org/shop/pull/41","state":"open","head":{"sha":"h1"},"requested_reviewers":[{"login":"kim"}]}]"""),
            "/repos/octo-org/shop/commits/h1/check-runs?per_page=100" => (HttpStatusCode.OK, """{"check_runs":[{"name":"build","status":"completed","conclusion":"success"}]}"""),
            "/repos/octo-org/shop/pulls/41/reviews?per_page=100" => (HttpStatusCode.OK, "[]"),
            "/repos/octo-org/shop/issues/41/comments?per_page=50" => (HttpStatusCode.OK, """[{"user":{"login":"kim"},"body":"Nice.","created_at":"2026-12-28T10:00:00Z"}]"""),
            _ => (HttpStatusCode.NotFound, ""),
        });
        var client = new GitHubClient(new HttpClient(handler));
        var connection = new GitHubConnection(new InMemorySettingsStore(), new InMemorySecretStore(), client);
        await connection.ConnectAsync("not-a-real-token", "", CancellationToken.None);

        var pr = await new GitHubPullRequests(connection, client).FindAsync("octo-org/shop", "agent/shop-41", CancellationToken.None);

        pr!.Number.Should().Be(41);
        pr.Checks.Should().Be(ChecksState.Passed);
        pr.Review.Should().Be(ReviewState.Requested);
        pr.Comments.Single().Body.Should().Be("Nice.");
        handler.Requests.Should().OnlyContain(r => r.Method == HttpMethod.Get, "following work only reads");
    }

    [Test]
    public async Task Without_a_GitHub_connection_nothing_is_read()
    {
        var handler = new FakeHandler("", HttpStatusCode.OK);
        var client = new GitHubClient(new HttpClient(handler));

        var pr = await new GitHubPullRequests(new GitHubConnection(new InMemorySettingsStore(), new InMemorySecretStore(), client), client)
            .FindAsync("octo-org/shop", "agent/x", CancellationToken.None);

        pr.Should().BeNull();
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public void The_steps_read_in_order()
    {
        var progress = new WorkProgress
        {
            PullRequest = new PullRequestInfo("o/r", 12, "u", PullRequestState.Merged) { Checks = ChecksState.Passed, Review = ReviewState.Approved, DeployedTo = "production" },
            TicketKey = "SHOP-41",
            TicketClosed = true,
        };

        progress.Text.Should().Be("PR #12 · checks passed · approved · merged · deployed to production · SHOP-41 closed");
        progress.IsDone.Should().BeTrue();
        new WorkProgress { PullRequest = new("o/r", 3, "u", PullRequestState.Open) { Checks = ChecksState.Failed, FailedChecks = ["ui", "lint"] } }
            .Text.Should().Be("PR #3 · failed: ui, lint");
    }

    [Test]
    public async Task Finished_sessions_on_a_branch_are_followed_and_the_steps_are_told_once()
    {
        var pulls = new FakePulls();
        var follower = new WorkFollower(pulls, new FixedTime(Now)) { RepositoryOf = _ => "octo-org/shop" };
        var reached = new List<string>();
        follower.Reached += (_, r) => reached.Add(r.Step);
        var finished = Card("a", SessionStatus.ReadyToReview) with { Branch = "agent/shop-41" };
        pulls.Pr = new("octo-org/shop", 41, "u", PullRequestState.Open) { Checks = ChecksState.Running };

        (await follower.FollowAsync([finished, Card("b"), Card("c", SessionStatus.ReadyToReview) with { Branch = "main" }], CancellationToken.None)).Should().BeTrue();

        pulls.Asked.Should().Equal("agent/shop-41");
        follower.ProgressOf("a")!.Text.Should().Be("PR #41 · checks running");
        reached.Should().Equal("Opened PR #41.");

        pulls.Pr = pulls.Pr with { State = PullRequestState.Merged, Checks = ChecksState.Passed };
        (await follower.FollowAsync([finished], CancellationToken.None)).Should().BeFalse("it was read lately");
        await follower.FollowAsync([finished], CancellationToken.None, force: true);
        reached.Should().Equal("Opened PR #41.", "Merged PR #41.");
    }

    [Test]
    public async Task Work_that_was_done_before_following_began_isnt_told_as_news()
    {
        var pulls = new FakePulls { Pr = new("octo-org/shop", 7, "u", PullRequestState.Merged) };
        var follower = new WorkFollower(pulls, new FixedTime(Now)) { RepositoryOf = _ => "octo-org/shop" };
        var reached = new List<string>();
        follower.Reached += (_, r) => reached.Add(r.Step);

        await follower.FollowAsync([Card("old", SessionStatus.ReadyToArchive) with { Branch = "agent/x", LastActivity = Now.AddDays(-3) }], CancellationToken.None);

        follower.ProgressOf("old")!.Text.Should().Be("PR #7 · merged");
        reached.Should().BeEmpty("it shipped days ago, not while you were away");
    }

    [Test]
    public async Task The_card_shows_its_progress_and_what_shipped_is_logged()
    {
        var pulls = new FakePulls { Pr = new("octo-org/shop", 41, "u", PullRequestState.Merged) { Checks = ChecksState.Passed } };
        var engine = new HostEngine(new ListSource(), new FakeStarter(), time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            Follower = new WorkFollower(pulls, new FixedTime(Now)) { RepositoryOf = _ => "octo-org/shop" },
        };
        engine.Publish([Card("a", SessionStatus.ReadyToReview) with { Branch = "agent/shop-41-x" }]);

        await autopilot.FollowAsync(force: true, CancellationToken.None);
        await Task.Delay(50);

        engine.Cards.Single().ProgressText.Should().Be("PR #41 · checks passed · merged");
        autopilot.Memory.Journal.Should().Contain(e => e.Kind == AutopilotEvent.Shipped && e.Line == "SHOP-41: Merged PR #41.");
        CardData.From(engine.Cards.Single()).ToCard().ProgressText.Should().Be("PR #41 · checks passed · merged");
        var back = (BoardSnapshot)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(engine.Snapshot()));
        back.Cards.Single().ToCard().ProgressText.Should().Be("PR #41 · checks passed · merged");
    }

    [Test]
    public async Task Sample_work_has_made_up_pull_requests()
    {
        var pulls = new SamplePullRequests(TimeProvider.System);

        (await pulls.FindAsync("example/agent-deck", "agent/deck-26-ticket-to-work", CancellationToken.None))!.Review.Should().Be(ReviewState.Approved);
        (await pulls.FindAsync("example/agent-deck", "agent/deck-33-card-reuse", CancellationToken.None))!.DeployedTo.Should().Be("production");
        (await pulls.FindAsync("example/agent-deck", "docs/roadmap", CancellationToken.None)).Should().BeNull();
    }

    internal sealed class FakePulls : IPullRequests
    {
        public PullRequestInfo? Pr { get; set; }

        public List<string> Asked { get; } = [];

        public List<int> Merged { get; } = [];

        public ValueTask<PullRequestInfo?> FindAsync(string repository, string branch, CancellationToken ct)
        {
            Asked.Add(branch);
            return ValueTask.FromResult(Pr);
        }

        public ValueTask<(bool Merged, string Message)> MergeAsync(string repository, int number, CancellationToken ct)
        {
            Merged.Add(number);
            Pr = Pr! with { State = PullRequestState.Merged };
            return ValueTask.FromResult((true, $"Merged {repository}#{number}."));
        }
    }
}
