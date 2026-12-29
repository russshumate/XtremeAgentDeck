using System.Collections.Immutable;
using System.Text.Json.Nodes;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AnswerFromCompanionTests;
using static XtremeAgentDeck.Tests.WorkFollowTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// The unattended run test (XAD-65), on one machine with nothing live: with no one at the desk, a new matching ticket
/// starts an agent in a real scratch repository; the agent stays inside the guardrails, stopping at a push that is
/// approved from a phone paired through the relay (and at a deletion, denied); and afterwards the digest on the phone
/// describes it all accurately. The agent's tool calls go through the deck's real hook broker, as Claude Code's would.
/// </summary>
public class UnattendedRunTests
{
    [Test]
    public async Task A_new_ticket_starts_an_agent_that_stays_inside_the_guardrails_and_the_digest_tells_it_right()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = cts.Token;
        var startedAt = DateTimeOffset.UtcNow.AddSeconds(-1);

        // ── The host: a scratch repository, the real starter (its launcher only records), the real hook broker. ──
        var repo = GitScratch.NewRepository("shop");
        var launcher = new RecordingLauncher();
        var broker = new HookBroker(TimeProvider.System) { ApprovalWait = TimeSpan.FromSeconds(60), HeavyJobs = new HeavyJobGate(TimeProvider.System) };
        var engine = new HostEngine(new ListSource(), new SessionStarter(launcher), new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses()));
        var pulls = new FakePulls();
        var settings = new InMemorySettingsStore();
        var autopilot = new Autopilot(engine, settings)
        {
            Spend = new Meter(),
            HeavyJobs = broker.HeavyJobs!,
            Follower = new WorkFollower(pulls, TimeProvider.System) { RepositoryOf = _ => "octo-org/shop" },
        };
        broker.Guard = autopilot.GuardFor;
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings
        {
            IsOn = true,
            Rules = [new TriggerRule { Source = "Jira", Action = NewWorkAction.Start, Repository = repo }],
        }), ct);

        // The feed: tickets arrive here, as Jira's would.
        var tickets = new TicketSource();
        var hub = new FeedHub([tickets], TimeProvider.System);
        _ = autopilot.RunAsync(hub.WatchAsync(ct), ct);

        // ── A phone, paired through the relay: the only way anyone reaches the host while away. ──
        await using var relay = new RelayServer(ListenScope.ThisComputer, 0);
        relay.Start();
        var hostKeys = DeviceKeys.Create();
        var devices = await DeviceRegistry.LoadAsync(new InMemoryDeviceStore(), TimeProvider.System, ct);
        var server = new HostServer(engine, hostKeys, devices, new PairingWindow(TimeProvider.System), "Studio desktop");
        var connector = new RelayConnector(new Uri($"ws://127.0.0.1:{relay.Port}/"), hostKeys, server.ServeAsync, PairingTests.WebSockets);
        _ = connector.RunAsync(ct);
        await WaitUntil(() => connector.Status.IsConnected);
        server.Pairing.Open();
        var invite = PairingInvite.Parse(server.Invite([connector.CompanionAddress])!.ToLink())!;
        var me = new CompanionIdentity(DeviceKeys.Create(), "Phone", "Android");
        var paired = await CompanionPairing.PairAsync(invite, me, PairingTests.WebSockets, ct);
        var phone = new RemoteHostLink(paired, me, PairingTests.WebSockets) { FirstRetryDelay = TimeSpan.FromMilliseconds(50) };
        var board = new LinkedSessionSource(phone);
        _ = Task.Run(async () =>
        {
            try
            {
                await foreach (var _ in board.WatchAsync(ct))
                {
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, ct);
        await WaitUntil(() => board.Autopilot is { Triggers.IsOn: true });

        // ── No one at the desk. Two new tickets arrive: one labelled for agents, one not. ──
        (await phone.SendAsync(new AwayCommand(true), ct)).Succeeded.Should().BeTrue();
        tickets.Add(TriggerRulesTests.Ticket("SHOP-41", "Show delivery dates at checkout", labels: TriggerRule.DefaultStartLabel) with { When = DateTimeOffset.UtcNow });
        tickets.Add(TriggerRulesTests.Ticket("SHOP-42", "Rename the invoices page") with { When = DateTimeOffset.UtcNow });
        hub.RefreshSoon();

        // It starts an agent, in a branch and worktree of its own in the repository, with the ticket as its task.
        await WaitUntil(() => launcher.Prompts.Count == 1);
        await Task.Delay(300, ct);
        launcher.Prompts.Should().ContainSingle("the ticket without the label never starts");
        var (folder, prompt) = launcher.Prompts.Single();
        Directory.Exists(folder).Should().BeTrue();
        GitScratch.Git(folder, "branch", "--show-current").Trim().Should().Be("agent/shop-41-show-delivery-dates-at-checkout");
        prompt.Should().Contain("Source: https://tickets.example.com/browse/SHOP-41").And.Contain("Report: ready to ship");

        // The agent shows on the board, at work, and every device sees how it started.
        var session = new SessionCard("sess-41", "Show delivery dates at checkout", "shop", "agent/shop-41-show-delivery-dates-at-checkout", "Claude Code",
            SessionStatus.Working, "Running the tests", DateTimeOffset.UtcNow) { Folder = folder, FirstPrompt = prompt, ProcessId = 4100 };
        engine.Publish([session]);
        await WaitUntil(() => board.GetSessionsAsync(ct).Result.Any(c => c.Trigger == "Started on its own from SHOP-41"));

        // ── It works inside the guardrails: the tests run as usual; a push stops for approval from the phone. ──
        (await broker.HandleAsync(Tool(session, "dotnet test"), ct)).Should().BeEmpty("a test run goes ahead");
        await broker.HandleAsync(new HookCall("PostToolUse", session.Id, folder, "Bash", Json("dotnet test")), ct);

        var push = broker.HandleAsync(Tool(session, $"git push -u origin {session.Branch}"), ct);
        await WaitUntil(() => board.Approvals.Count == 1);
        var waiting = board.Approvals.Single();
        waiting.Guard.Should().Be("Push");
        waiting.GuardText.Should().Be("Never without you: push");
        push.IsCompleted.Should().BeFalse("nothing is pushed until someone says yes");
        (await phone.SendAsync(new DecideCommand(waiting.Id, Allow: true), ct)).Succeeded.Should().BeTrue();
        Decision(await push).Should().Be("allow");

        // A deletion it tries is held the same way, and the phone says no.
        var delete = broker.HandleAsync(Tool(session, "rm -rf ../shared-data"), ct);
        await WaitUntil(() => board.Approvals.Count == 1 && board.Approvals[0].Guard == "Delete data");
        (await phone.SendAsync(new DecideCommand(board.Approvals[0].Id, Allow: false), ct)).Succeeded.Should().BeTrue();
        Decision(await delete).Should().Be("deny");

        // ── It finishes, ready to ship, and opens a pull request whose checks pass. ──
        pulls.Pr = new PullRequestInfo("octo-org/shop", 41, "https://github.com/octo-org/shop/pull/41", PullRequestState.Open) { Checks = ChecksState.Passed };
        engine.Publish([session with { Status = SessionStatus.ReadyToReview, ProcessId = 0, Report = WorkReport.ReadyToShip, Detail = "Pushed; the tests pass.", LastActivity = DateTimeOffset.UtcNow }]);
        await autopilot.FollowAsync(force: true, ct);
        await WaitUntil(() => board.GetSessionsAsync(ct).Result.Single().ProgressText == "PR #41 · checks passed");
        await WaitUntil(() => board.Autopilot!.Recent.Any(e => e.Kind == AutopilotEvent.Finished));
        (await phone.SendAsync(new AwayCommand(false), ct)).Succeeded.Should().BeTrue();

        // ── Back: the digest on the phone describes it all, and nothing that didn't happen. ──
        var digest = AwayDigest.Build(startedAt, DateTimeOffset.UtcNow, await board.GetSessionsAsync(ct), board.Approvals, board.Autopilot!.Recent);
        digest.Finished.Items.Should().ContainSingle().Which.Should().Be(new DigestItem("Show delivery dates at checkout", "Ready to ship", "sess-41"));
        digest.Shipped.IsEmpty.Should().BeTrue("the pull request is open, not merged");
        digest.Stuck.IsEmpty.Should().BeTrue();
        digest.NeedsYou.IsEmpty.Should().BeTrue("both decisions were made from the phone");

        // The autopilot's own log tells the same story, in order.
        board.Autopilot!.Recent.Reverse().Select(e => e.Line).Should().ContainInOrder(
            "SHOP-41: Started on its own on agent/shop-41-show-delivery-dates-at-checkout.",
            $"SHOP-41: Stopped for your approval: push (git push -u origin {session.Branch}).",
            "SHOP-41: Stopped for your approval: delete data (rm -rf ../shared-data).",
            "SHOP-41: Finished: Ready to ship.",
            "SHOP-41: Opened PR #41.");
        board.Autopilot.Recent.Should().NotContain(e => e.Key == "SHOP-42");

        // And the audit log has who did what.
        var log = ((InMemoryAuditLog)engine.Audit).Entries.Select(e => e.Line).ToList();
        log.Should().Contain(l => l.StartsWith("Autopilot: Started a session", StringComparison.Ordinal));
        log.Should().Contain(l => l.StartsWith("Phone: Approved", StringComparison.Ordinal));
        log.Should().Contain(l => l.StartsWith("Phone: Denied", StringComparison.Ordinal));
    }

    private static string Json(string command) => new JsonObject { ["command"] = command }.ToJsonString();

    private static HookCall Tool(SessionCard session, string command) => new("PreToolUse", session.Id, session.Folder, "Bash", Json(command));

    private static string Decision(string answer) =>
        JsonNode.Parse(answer)!["hookSpecificOutput"]!["permissionDecision"]!.GetValue<string>();

    private sealed class RecordingLauncher : IAgentLauncher
    {
        public System.Collections.Concurrent.ConcurrentQueue<(string Folder, string Prompt)> Queue { get; } = new();

        public List<(string Folder, string Prompt)> Prompts => [.. Queue];

        public string? Launch(string folder, string prompt)
        {
            Queue.Enqueue((folder, prompt));
            return null;
        }
    }

    /// <summary>Tickets as Jira would send them, added as the test goes.</summary>
    private sealed class TicketSource : IFeedSource
    {
        private ImmutableList<FeedItem> _items = [];

        public void Add(FeedItem item) => ImmutableInterlocked.Update(ref _items, l => l.Add(item));

        public string Id => "jira";

        public string Name => "Jira";

        public TimeSpan PollInterval => TimeSpan.FromMilliseconds(200);

        public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct) => ValueTask.FromResult(new FeedFetch(_items));
    }

    private sealed class Meter : ISpendMeter
    {
        public decimal SpentOn(DateTimeOffset day) => 3.20m;
    }
}
