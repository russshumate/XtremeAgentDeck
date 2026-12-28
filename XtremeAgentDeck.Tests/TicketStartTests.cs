using System.Diagnostics;
using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Starting a ticket leads to the work already under way, and moves the ticket to In Progress.</summary>
public class TicketStartTests
{
    private string _root = "";

    [SetUp]
    public void SetUp() => _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "agentdeck-ticket-" + Guid.NewGuid().ToString("N"))).FullName;

    [TearDown]
    public void TearDown()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    // ── Branches ────────────────────────────────────────────────────────────────

    [Test]
    public async Task A_branch_that_exists_is_offered_not_copied()
    {
        var repo = NewRepo("shop");
        var starter = new SessionStarter(new FakeLauncher());
        (await starter.StartAsync(new NewSessionRequest(repo, "Work on SHOP-41", "agent/shop-41-dates"), CancellationToken.None))
            .Succeeded.Should().BeTrue();

        var again = await starter.StartAsync(new NewSessionRequest(repo, "Work on SHOP-41", "agent/shop-41-dates"), CancellationToken.None);

        again.Succeeded.Should().BeFalse();
        again.ExistingBranch.Should().Be("agent/shop-41-dates");
        again.Message.Should().Contain("already exists");
        Git(repo, "branch", "--list", "agent/shop-41-dates-2").Trim().Should().BeEmpty("a second branch is made only when asked for");
    }

    [Test]
    public async Task A_second_branch_is_made_when_asked_for()
    {
        var repo = NewRepo("shop");
        var starter = new SessionStarter(new FakeLauncher());
        await starter.StartAsync(new NewSessionRequest(repo, "Work", "agent/shop-41-dates"), CancellationToken.None);

        var second = await starter.StartAsync(new NewSessionRequest(repo, "Work", "agent/shop-41-dates") { Use = BranchUse.NewName }, CancellationToken.None);

        second.Succeeded.Should().BeTrue(second.Message);
        second.Branch.Should().Be("agent/shop-41-dates-2");
    }

    [Test]
    public async Task Starting_on_a_checked_out_branch_uses_its_worktree()
    {
        var repo = NewRepo("shop");
        var launcher = new FakeLauncher();
        var starter = new SessionStarter(launcher);
        var first = await starter.StartAsync(new NewSessionRequest(repo, "Work", "agent/shop-41-dates"), CancellationToken.None);

        var again = await starter.StartAsync(new NewSessionRequest(repo, "More work", "agent/shop-41-dates") { Use = BranchUse.Existing }, CancellationToken.None);

        again.Succeeded.Should().BeTrue(again.Message);
        again.Folder.Should().Be(first.Folder);
        launcher.Launches[^1].Should().Be((first.Folder!, "More work"));
    }

    [Test]
    public async Task Starting_on_a_branch_with_no_worktree_checks_it_out_in_one()
    {
        var repo = NewRepo("shop");
        Git(repo, "branch", "agent/shop-41-dates");

        var result = await new SessionStarter(new FakeLauncher())
            .StartAsync(new NewSessionRequest(repo, "Work", "agent/shop-41-dates") { Use = BranchUse.Existing }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Message);
        result.Folder.Should().Be(Path.Combine(repo, ".claude", "worktrees", "shop-41-dates"));
        Git(result.Folder!, "branch", "--show-current").Trim().Should().Be("agent/shop-41-dates");
    }

    [Test]
    public async Task A_teammates_branch_on_origin_is_found_and_tracked()
    {
        var origin = NewRepo("origin");
        Git(origin, "branch", "SHOP-41-handover");
        var repo = Path.Combine(_root, "clone");
        Git(_root, "clone", "--quiet", origin, repo);

        var found = Worktrees.FindFor(repo, "SHOP-41");
        found.Should().ContainSingle().Which.Should().Be(new ExistingBranch("SHOP-41-handover", true, null));

        var result = await new SessionStarter(new FakeLauncher())
            .StartAsync(new NewSessionRequest(repo, "Work", "SHOP-41-handover") { Use = BranchUse.Existing }, CancellationToken.None);

        result.Succeeded.Should().BeTrue(result.Message);
        Git(result.Folder!, "rev-parse", "--abbrev-ref", "@{upstream}").Trim().Should().Be("origin/SHOP-41-handover");
    }

    [Test]
    public void Finding_branches_matches_the_key_and_says_where_each_is()
    {
        var repo = NewRepo("shop");
        Git(repo, "branch", "agent/shop-41-dates");
        Git(repo, "branch", "agent/shop-411-other");
        Git(repo, "worktree", "add", "--quiet", Path.Combine(_root, "wt"), "agent/shop-41-dates");

        var found = Worktrees.FindFor(repo, "SHOP-41");

        found.Should().ContainSingle();
        found[0].Name.Should().Be("agent/shop-41-dates");
        found[0].IsRemoteOnly.Should().BeFalse();
        found[0].Folder.Should().Be(Path.GetFullPath(Path.Combine(_root, "wt")));
        Worktrees.FindFor(Path.Combine(_root, "nowhere"), "SHOP-41").Should().BeEmpty();
    }

    // ── Sessions already on the ticket ─────────────────────────────────────────

    [Test]
    public void Sessions_tied_to_the_ticket_are_found_by_link_or_branch()
    {
        var now = DateTimeOffset.Now;
        var byLink = new SessionCard("a", "Dates", "shop", "agent/cart", "Claude Code", SessionStatus.Working, "", now)
        {
            FirstPrompt = WorkLink.TaskFor("SHOP-41", "Dates", "", "https://tickets.example.com/browse/SHOP-41"),
        };
        var byBranch = new SessionCard("b", "Dates", "shop", "agent/shop-41-dates", "Claude Code", SessionStatus.Working, "", now);
        var other = new SessionCard("c", "Other", "shop", "agent/shop-4-x", "Claude Code", SessionStatus.Working, "", now);

        new[] { byLink, byBranch, other }.Where(c => TicketLinks.WorksOn(c, "SHOP-41")).Select(c => c.Id).Should().Equal("a", "b");
        byLink.StatusTitle.Should().Be("Working");
    }

    // ── Moving the ticket to In Progress ───────────────────────────────────────

    [Test]
    public void The_transition_to_in_progress_is_picked_by_name_then_by_category()
    {
        Pick("""
            { "transitions": [ { "id": "11", "to": { "name": "Selected", "statusCategory": { "key": "new" } } },
                               { "id": "21", "to": { "name": "Doing", "statusCategory": { "key": "indeterminate" } } },
                               { "id": "31", "to": { "name": "In Progress", "statusCategory": { "key": "indeterminate" } } } ] }
            """)
            .Should().Be(("31", "In Progress"));
        Pick("""{ "transitions": [ { "id": "21", "to": { "name": "Doing", "statusCategory": { "key": "indeterminate" } } } ] }""")
            .Should().Be(("21", "Doing"));
        Pick("""{ "transitions": [ { "id": "41", "to": { "name": "Done", "statusCategory": { "key": "done" } } } ] }""")
            .Should().BeNull();
    }

    [Test]
    public async Task Starting_work_moves_the_ticket_to_in_progress()
    {
        var (source, handler) = await Connected(request => (request.Method.Method, request.RequestUri!.AbsolutePath) switch
        {
            ("GET", "/rest/api/3/issue/SHOP-41") => (HttpStatusCode.OK, """{ "fields": { "status": { "name": "To Do", "statusCategory": { "key": "new" } } } }"""),
            ("GET", "/rest/api/3/issue/SHOP-41/transitions") => (HttpStatusCode.OK,
                """{ "transitions": [ { "id": "31", "to": { "name": "In Progress", "statusCategory": { "key": "indeterminate" } } } ] }"""),
            ("POST", "/rest/api/3/issue/SHOP-41/transitions") => (HttpStatusCode.NoContent, ""),
            _ => (HttpStatusCode.NotFound, ""),
        });

        var result = await source.StartedAsync(Ticket("SHOP-41"), CancellationToken.None);

        result.Should().Be(new WorkStarted(true, "Moved SHOP-41 to In Progress."));
        var post = handler.Requests.FindIndex(r => r.Method == HttpMethod.Post);
        JsonDocument.Parse(handler.Bodies[post]).RootElement.GetProperty("transition").GetProperty("id").GetString().Should().Be("31");
    }

    [Test]
    public async Task A_ticket_already_in_progress_is_left_alone()
    {
        var (source, handler) = await Connected(request => request.RequestUri!.AbsolutePath == "/rest/api/3/issue/SHOP-41"
            ? (HttpStatusCode.OK, """{ "fields": { "status": { "name": "In Review", "statusCategory": { "key": "indeterminate" } } } }""")
            : (HttpStatusCode.NotFound, ""));

        var result = await source.StartedAsync(Ticket("SHOP-41"), CancellationToken.None);

        result.Should().Be(new WorkStarted(true, "SHOP-41 is already In Review."));
        handler.Requests.Should().NotContain(r => r.Method == HttpMethod.Post);
    }

    [Test]
    public async Task A_refused_move_is_said_not_thrown()
    {
        var (source, _) = await Connected(request => request.Method == HttpMethod.Post
            ? (HttpStatusCode.Forbidden, "")
            : request.RequestUri!.AbsolutePath.EndsWith("/transitions")
                ? (HttpStatusCode.OK, """{ "transitions": [ { "id": "31", "to": { "name": "In Progress", "statusCategory": { "key": "indeterminate" } } } ] }""")
                : (HttpStatusCode.OK, """{ "fields": { "status": { "name": "To Do", "statusCategory": { "key": "new" } } } }"""));

        var result = await source.StartedAsync(Ticket("SHOP-41"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be("Couldn't move SHOP-41 to In Progress: This account may not change that ticket.");
    }

    [Test]
    public async Task Without_a_connection_the_move_says_why()
    {
        var handler = new FakeHandler("{}");
        var source = new JiraFeedSource(Service(handler), new JiraClient(new HttpClient(handler)));

        var result = await source.StartedAsync(Ticket("SHOP-41"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("isn't connected");
        handler.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task The_hub_tells_the_items_own_source_and_only_one_that_tracks_work()
    {
        var tracker = new Tracker();
        var hub = new FeedHub([tracker, new StaticFeedSource("notes", "Notes", [])], TimeProvider.System);

        (await hub.MarkStartedAsync(Ticket("SHOP-41"), CancellationToken.None)).Should().Be(new WorkStarted(true, "ok SHOP-41"));
        (await hub.MarkStartedAsync(new FeedItem("notes:1", "Notes", "", "x", "", DateTimeOffset.Now, ""), CancellationToken.None)).Should().BeNull();
        tracker.Started.Should().Equal("SHOP-41");
    }

    private static (string, string)? Pick(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return JiraTransitions.PickInProgress(doc.RootElement);
    }

    private static FeedItem Ticket(string key) =>
        new($"jira:{key}", "Jira", key, "Show delivery dates", "Ana", DateTimeOffset.Now, "Assigned to you");

    private static ConnectionService Service(FakeHandler handler) =>
        new(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));

    private static async Task<(JiraFeedSource, FakeHandler)> Connected(Func<HttpRequestMessage, (HttpStatusCode, string)> route)
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/myself")
            ? (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }""")
            : route(request));
        var service = Service(handler);
        (await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "", CancellationToken.None)).Succeeded.Should().BeTrue();
        return (new JiraFeedSource(service, new JiraClient(new HttpClient(handler))), handler);
    }

    private string NewRepo(string name)
    {
        var repo = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        Git(repo, "init", "--quiet", "--initial-branch=main");
        File.WriteAllText(Path.Combine(repo, "readme.md"), name);
        Git(repo, "add", "readme.md");
        Git(repo, "-c", "user.name=Test", "-c", "user.email=test@example.com", "commit", "--quiet", "-m", "first");
        return repo;
    }

    private static string Git(string folder, params string[] args)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true };
        info.ArgumentList.Add("-C");
        info.ArgumentList.Add(folder);
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var p = Process.Start(info)!;
        var output = p.StandardOutput.ReadToEnd();
        var error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        p.ExitCode.Should().Be(0, $"git {string.Join(' ', args)} failed: {error}");
        return output;
    }

    private sealed class FakeLauncher : IAgentLauncher
    {
        public List<(string Folder, string Prompt)> Launches { get; } = [];

        public string? Launch(string folder, string prompt)
        {
            Launches.Add((folder, prompt));
            return null;
        }
    }

    private sealed class Tracker : IFeedSource, IWorkTracker
    {
        public List<string> Started { get; } = [];

        public string Id => "jira";

        public string Name => "Jira";

        public TimeSpan PollInterval => TimeSpan.FromMinutes(1);

        public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct) => ValueTask.FromResult(new FeedFetch([]));

        public ValueTask<WorkStarted> StartedAsync(FeedItem item, CancellationToken ct)
        {
            Started.Add(item.Key);
            return ValueTask.FromResult(new WorkStarted(true, $"ok {item.Key}"));
        }
    }
}
