using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;
using static XtremeAgentDeck.Tests.WorkFollowTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Reviewing work in the app: the diff, the pull request beside it, approve and merge, or send back (XAD-103).</summary>
public class ReviewTests
{
    [Test]
    public void The_diff_is_every_file_the_branch_changed_uncommitted_included()
    {
        var repo = GitScratch.NewRepository();
        GitScratch.Git(repo, "checkout", "--quiet", "-b", "agent/shop-41");
        File.WriteAllText(Path.Combine(repo, "cart.cs"), "class Cart\n{\n}\n");
        GitScratch.Commit(repo, "cart");
        File.AppendAllText(Path.Combine(repo, "readme.md"), "delivery dates\n");

        var review = GitDiff.Read(repo)!;

        review.Against.Should().Be("main");
        review.Files.Select(f => f.Path).Should().BeEquivalentTo("cart.cs", "readme.md");
        review.Files.Single(f => f.Path == "cart.cs").Should().Match<ChangedFile>(f => f.Added == 3 && f.Removed == 0 && f.Patch.StartsWith("@@", StringComparison.Ordinal));
        review.Files.Single(f => f.Path == "readme.md").Patch.Should().Contain("+delivery dates");
        review.SummaryText.Should().Be("+4 \u22120 in 2 files, against main");
    }

    [Test]
    public void A_folder_that_isnt_in_git_has_nothing_to_review() =>
        GitDiff.Read(Path.Combine(Path.GetTempPath(), "agent-deck-tests", "nowhere")).Should().BeNull();

    private static (HostEngine Engine, Autopilot Autopilot, FakePulls Pulls, FakeAgents Agents) Host(PullRequestInfo? pr)
    {
        var pulls = new FakePulls { Pr = pr };
        var agents = new FakeAgents();
        var engine = new HostEngine(new ListSource(), new FakeStarter(), agents, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore())
        {
            Follower = new WorkFollower(pulls, new FixedTime(Now)) { RepositoryOf = _ => "octo-org/shop" },
            ChangesOf = card => SampleDiffs.For(card.Branch),
        };
        engine.Publish([Card("s1", SessionStatus.ReadyToReview) with { Branch = "agent/shop-41", Report = WorkReport.ReadyToShip }]);
        return (engine, autopilot, pulls, agents);
    }

    private static readonly PullRequestInfo Ready = new("octo-org/shop", 41, "https://github.com/octo-org/shop/pull/41", PullRequestState.Open)
    {
        Checks = ChecksState.Passed,
        Review = ReviewState.Approved,
        Comments = [new("kim", "Looks good.", Now)],
    };

    [Test]
    public async Task A_finished_sessions_details_carry_its_changes_and_pull_request()
    {
        var (engine, autopilot, _, _) = Host(Ready);
        await autopilot.FollowAsync(force: true, CancellationToken.None);

        var details = await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "s1", CancellationToken.None);

        details!.HasReview.Should().BeTrue();
        details.Review!.Files.Should().HaveCount(3);
        details.Review.PullRequestText.Should().Be("PR #41 · checks passed · approved");
        details.Review.Comments.Single().Body.Should().Be("Looks good.");
        details.CanMerge.Should().BeTrue();
    }

    [Test]
    public async Task A_session_at_work_has_no_review()
    {
        var (engine, _, _, _) = Host(Ready);
        engine.Publish([Card("s1") with { Branch = "agent/shop-41" }]);

        (await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "s1", CancellationToken.None))!.HasReview.Should().BeFalse();
    }

    [Test]
    public async Task The_diff_reaches_a_phone_masked_and_whole()
    {
        var (engine, autopilot, _, _) = Host(Ready);
        var secret = SampleSecrets.GitHubToken;
        var withSecret = new Autopilot(engine, new InMemorySettingsStore())
        {
            Follower = autopilot.Follower,
            ChangesOf = _ => new ReviewData([new ChangedFile("app.config", 1, 0, $"@@ -1 +1 @@\n+token={secret}")], "main"),
        };

        var details = await engine.GetDetailsAsync(new DeviceRef("p", "Phone"), "s1", CancellationToken.None);
        var back = ((DetailsReply)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(new DetailsReply(1, DetailsData.From(details!))))).Details!.ToDetails();

        back.Review!.Files.Single().Patch.Should().NotContain(secret);
        back.Review.Files.Single().Path.Should().Be("app.config");
        withSecret.Should().NotBeNull();
    }

    [Test]
    public async Task Approving_merges_the_pull_request_and_is_logged()
    {
        var (engine, autopilot, pulls, _) = Host(Ready);
        await autopilot.FollowAsync(force: true, CancellationToken.None);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new ReviewCommand("s1", Approve: true), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        pulls.Merged.Should().Equal(41);
        autopilot.Memory.Journal.Should().Contain(e => e.Line == "SHOP-41: You approved and merged PR #41.");
        ((InMemoryAuditLog)engine.Audit).Entries.Should().Contain(e => e.Line.StartsWith("Phone: Approved and merged", StringComparison.Ordinal));
        engine.Cards.Single().ProgressText.Should().Contain("merged");
    }

    [TestCase(ChecksState.Failed, "Its checks failed. Send it back with what to fix.")]
    [TestCase(ChecksState.Running, "Its checks are still running.")]
    public async Task Approving_never_merges_what_isnt_ready(ChecksState checks, string why)
    {
        var (engine, autopilot, pulls, _) = Host(Ready with { Checks = checks });
        await autopilot.FollowAsync(force: true, CancellationToken.None);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReviewCommand("s1", Approve: true), CancellationToken.None);

        result.Should().Be(CommandResult.Failed(why));
        pulls.Merged.Should().BeEmpty();
        (await engine.GetDetailsAsync(DeviceRef.ThisDesktop, "s1", CancellationToken.None))!.MergeBlockedText.Should().Be(why);
    }

    [Test]
    public async Task Without_a_pull_request_there_is_nothing_to_merge()
    {
        var (engine, autopilot, pulls, _) = Host(null);
        await autopilot.FollowAsync(force: true, CancellationToken.None);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReviewCommand("s1", Approve: true), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().StartWith("There is no pull request to merge yet");
        pulls.Merged.Should().BeEmpty();
    }

    [Test]
    public async Task Sending_back_resumes_the_agent_with_your_comment()
    {
        var (engine, autopilot, _, agents) = Host(Ready);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new ReviewCommand("s1", Approve: false, "Show the date in the user's time zone."), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        agents.Replies.Single().Should().Be(("s1", Autopilot.SendBackText("Show the date in the user's time zone.")));
        autopilot.Memory.Journal.Last().Line.Should().Be("SHOP-41: You sent it back: Show the date in the user's time zone.");
    }

    [Test]
    public async Task Sending_back_needs_a_comment()
    {
        var (engine, _, _, agents) = Host(Ready);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new ReviewCommand("s1", Approve: false, "  "), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        agents.Replies.Should().BeEmpty();
    }

    [Test]
    public async Task A_teammate_can_read_the_review_but_not_act_on_it()
    {
        var (engine, autopilot, pulls, _) = Host(Ready);
        await autopilot.FollowAsync(force: true, CancellationToken.None);
        var viewer = new DeviceRef("t", "Teammate") { Access = DeviceAccess.ReadOnly };

        var result = await engine.ExecuteAsync(viewer, new ReviewCommand("s1", Approve: true), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        pulls.Merged.Should().BeEmpty();
    }

    [Test]
    public void Merging_on_GitHub_is_one_PUT_to_the_merge_endpoint()
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath == "/user"
            ? (System.Net.HttpStatusCode.OK, """{"login":"ana"}""")
            : (System.Net.HttpStatusCode.OK, """{"merged":true}"""));
        var client = new Core.Connections.GitHubClient(new HttpClient(handler));
        var connection = new Core.Connections.GitHubConnection(new InMemorySettingsStore(), new Core.Connections.InMemorySecretStore(), client);
        connection.ConnectAsync("not-a-real-token", "", CancellationToken.None).AsTask().Wait();

        var (merged, _) = new GitHubPullRequests(connection, client).MergeAsync("octo-org/shop", 41, CancellationToken.None).AsTask().Result;

        merged.Should().BeTrue();
        handler.Requests.Last().Method.Should().Be(HttpMethod.Put);
        handler.Requests.Last().RequestUri!.AbsolutePath.Should().Be("/repos/octo-org/shop/pulls/41/merge");
    }
}
