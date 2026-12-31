using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// A new ticket from the Feed: filed with the choice off it only shows in the Feed; with "Start an agent on it" the host
/// starts work on the new key at once, the way Start work does, and adds the auto-start label when one is set. Every
/// Jira call is a recorded answer: nothing goes over the network.
/// </summary>
public class FeedNewTicketTests
{
    private const string Repo = "/code/shop";

    private static TicketDraft Draft(params string[] labels) =>
        new("Show delivery dates at checkout", "Show the delivery date next to each item.", "SHOP", "Story", [.. labels]);

    /// <summary>
    /// A host with the autopilot and the feed wired as on the desktop: tickets filed and moved to In Progress through a
    /// Jira source whose answers are recorded.
    /// </summary>
    private static async Task<Host> HostAsync(string autoStartLabel = "", RepositorySetup? setup = null, bool triggersOn = false, params TriggerRule[] rules)
    {
        var handler = new FakeHandler(Answer);
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "SHOP", CancellationToken.None);
        var feed = new FeedHub([new JiraFeedSource(service, new JiraClient(new HttpClient(handler)))], new FixedTime(Now));

        var settings = new InMemorySettingsStore();
        if (setup is not null)
        {
            await settings.SaveAsync(RepositorySettings.Section, new RepositorySettings().With(setup), CancellationToken.None);
        }

        var starter = new FolderStarter();
        var engine = new HostEngine(new ListSource(), starter, time: new FixedTime(Now))
        {
            FileTicket = feed.FileIssueAsync,
            MarkTicketStarted = feed.MarkStartedAsync,
        };
        var autopilot = new Autopilot(engine, settings) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop,
            new SaveTriggersCommand(new TriggerSettings { IsOn = triggersOn, Rules = [.. rules], AutoStartLabel = autoStartLabel }), CancellationToken.None);
        return new Host(engine, autopilot, starter, handler);
    }

    private sealed record Host(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter, FakeHandler Handler)
    {
        public IEnumerable<string> Calls => Handler.Requests.Where(r => !r.RequestUri!.AbsolutePath.EndsWith("/myself", StringComparison.Ordinal))
            .Select(r => $"{r.Method} {r.RequestUri!.PathAndQuery}");

        public JsonElement CreatedFields => JsonDocument.Parse(Handler.Bodies[Handler.Requests.FindIndex(r => r.Method == HttpMethod.Post && r.RequestUri!.AbsolutePath == "/rest/api/3/issue")])
            .RootElement.GetProperty("fields");
    }

    // Jira's recorded answers: who you are, the new ticket, where it stands, and the way to In Progress.
    private static (HttpStatusCode, string) Answer(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        return path switch
        {
            _ when path.EndsWith("/myself", StringComparison.Ordinal) => (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }"""),
            "/rest/api/3/issue" => (HttpStatusCode.Created, """{ "id": "101", "key": "SHOP-88" }"""),
            _ when path.EndsWith("/transitions", StringComparison.Ordinal) && request.Method == HttpMethod.Get => (HttpStatusCode.OK, """
                { "transitions": [ { "id": "11", "to": { "name": "Selected", "statusCategory": { "key": "new" } } },
                                   { "id": "21", "to": { "name": "In Progress", "statusCategory": { "key": "indeterminate" } } } ] }
                """),
            _ when path.EndsWith("/transitions", StringComparison.Ordinal) => (HttpStatusCode.NoContent, ""),
            _ when path.EndsWith("/SHOP-88", StringComparison.Ordinal) => (HttpStatusCode.OK, """{ "fields": { "status": { "name": "To Do", "statusCategory": { "key": "new" } } } }"""),
            _ => (HttpStatusCode.NotFound, "{}"),
        };
    }

    // ── Choice off ──────────────────────────────────────────────────────────────

    [Test]
    public async Task With_the_choice_off_the_ticket_is_only_filed_with_the_labels_chosen()
    {
        var host = await HostAsync(autoStartLabel: "agent-ok");

        var result = await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft("needs-review")), CancellationToken.None);

        result.Should().Be(new CommandResult(true, "Created SHOP-88. It shows in the Feed.", "SHOP-88", "https://example.atlassian.net/browse/SHOP-88"));
        host.Calls.Should().Equal("POST /rest/api/3/issue");
        var fields = host.CreatedFields;
        fields.GetProperty("project").GetProperty("key").GetString().Should().Be("SHOP");
        fields.GetProperty("summary").GetString().Should().Be("Show delivery dates at checkout");
        fields.GetProperty("issuetype").GetProperty("name").GetString().Should().Be("Story");
        fields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal(["needs-review"], "the auto-start label goes only with the choice on");
        host.Starter.Requests.Should().BeEmpty();
        host.Autopilot.Memory.Handled.Should().BeEmpty("a trigger rule may still pick it up, as with any ticket");
        ((InMemoryAuditLog)host.Engine.Audit).Entries.Single().Line.Should().Contain("Created a ticket").And.Contain("SHOP-88");
    }

    // ── Choice on ───────────────────────────────────────────────────────────────

    [Test]
    public async Task With_the_choice_on_work_starts_on_the_new_key_with_the_auto_start_label_and_the_ticket_moves_to_in_progress()
    {
        var host = await HostAsync(autoStartLabel: "agent-ok");

        var result = await host.Engine.ExecuteAsync(new DeviceRef("phone-1", "Phone"), new NewTicketCommand(Draft("needs-review"), StartAgent: true, Repository: Repo), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Key.Should().Be("SHOP-88");
        result.Message.Should().Be("Created SHOP-88. Started on agent/shop-88-show-delivery-dates-at-checkout Moved SHOP-88 to In Progress.");

        // The label went with the ticket.
        host.CreatedFields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal("needs-review", "agent-ok");

        // Work started on the new key, the way Start work does: the ticket is the task, in a branch named after it.
        var request = host.Starter.Requests.Should().ContainSingle().Subject;
        request.Repository.Should().Be(Repo);
        request.Branch.Should().Be("agent/shop-88-show-delivery-dates-at-checkout");
        request.Use.Should().Be(BranchUse.NewName);
        request.Task.Should().StartWith("Work on SHOP-88: Show delivery dates at checkout")
            .And.Contain("Show the delivery date next to each item.")
            .And.Contain("https://example.atlassian.net/browse/SHOP-88", "the card links back to the ticket");
        request.Task.Should().NotContain(Autopilot.UnattendedRules, "someone asked for it");

        // Then it moved to In Progress, after the ticket was made.
        host.Calls.Should().Equal(
            "POST /rest/api/3/issue",
            "GET /rest/api/3/issue/SHOP-88?fields=status",
            "GET /rest/api/3/issue/SHOP-88/transitions",
            "POST /rest/api/3/issue/SHOP-88/transitions");
        JsonDocument.Parse(host.Handler.Bodies.Last()).RootElement.GetProperty("transition").GetProperty("id").GetString().Should().Be("21");

        // A Start slot: what you start by hand, never the Autopilot's.
        host.Autopilot.Memory.Journal.Single().Line.Should().Be("SHOP-88: Started what you asked for, on agent/shop-88-show-delivery-dates-at-checkout.");
        ((InMemoryAuditLog)host.Engine.Audit).Entries.Single().Line.Should().Contain("Phone: Created a ticket and started work on it").And.Contain("SHOP-88");
    }

    [Test]
    public async Task A_trigger_rule_for_the_auto_start_label_doesnt_start_it_a_second_time()
    {
        var rule = new TriggerRule { Id = "start", Source = "Jira", Action = NewWorkAction.Start, Label = "agent-ok", Repository = Repo, MineOnly = false };
        var host = await HostAsync(autoStartLabel: "agent-ok", triggersOn: true, rules: rule);

        await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft(), StartAgent: true, Repository: Repo), CancellationToken.None);
        var listed = new FeedItem("jira:SHOP-88", "Jira", "SHOP-88", "Show delivery dates at checkout", "You", Now.AddMinutes(5), FeedReasons.Open) { Labels = ["agent-ok"] };
        rule.Matches(listed).Should().BeTrue("the rule treats it like any ticket with the label");
        await host.Autopilot.OnFeedAsync(new FeedSnapshot([listed], []), CancellationToken.None);

        host.Starter.Requests.Should().ContainSingle();
        host.Autopilot.Memory.Handled.Keys.Should().Equal("jira:SHOP-88");
    }

    [Test]
    public async Task With_every_start_slot_taken_it_waits_for_one_then_starts()
    {
        var host = await HostAsync();
        await host.Autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxStart = 1 }), CancellationToken.None);
        host.Engine.Publish([Card("busy") with { Status = SessionStatus.Working, Folder = "/code/other" }]);

        var result = await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft(), StartAgent: true, Repository: Repo), CancellationToken.None);

        result.Message.Should().StartWith("Created SHOP-88. Queued: waiting for a free Start slot (1 of 1 Start slots taken).");
        host.Starter.Requests.Should().BeEmpty();
        var queued = host.Autopilot.Memory.Queue.Should().ContainSingle().Subject;
        (queued.Key, queued.ItemId, queued.Branch).Should().Be(("SHOP-88", "jira:SHOP-88", "agent/shop-88-show-delivery-dates-at-checkout"));
        Autopilot.PoolOf(queued).Should().Be(SlotPool.Start);

        host.Engine.Publish([Card("busy") with { Status = SessionStatus.ReadyToReview, Folder = "/code/other" }]);
        await host.Autopilot.PumpAsync(CancellationToken.None);

        host.Starter.Requests.Should().ContainSingle().Which.Branch.Should().Be("agent/shop-88-show-delivery-dates-at-checkout");
    }

    [Test]
    public async Task The_repository_instructions_come_first_and_no_label_is_added_when_none_is_set()
    {
        var host = await HostAsync(setup: new RepositorySetup(Repo) { InstructionsFile = "docs/agents.md" });

        await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft("triage"), StartAgent: true, Repository: Repo), CancellationToken.None);

        host.CreatedFields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal("triage");
        host.Starter.Requests.Single().Task.Should().StartWith(Autopilot.OwnerRulesHeading).And.Contain("read docs/agents.md")
            .And.Contain("Work on SHOP-88: Show delivery dates at checkout");
    }

    [Test]
    public async Task With_no_repository_nothing_is_filed_and_a_blank_summary_is_refused()
    {
        var host = await HostAsync();

        var noFolder = await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft(), StartAgent: true, Repository: " "), CancellationToken.None);
        var noSummary = await host.Engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft() with { Title = " " }), CancellationToken.None);

        noFolder.Should().Be(CommandResult.Failed("Pick the repository the agent works in."));
        noSummary.Should().Be(CommandResult.Failed("Give the ticket a summary."));
        host.Calls.Should().BeEmpty();
    }

    [Test]
    public async Task When_work_cant_start_the_ticket_is_kept_and_the_reason_comes_back()
    {
        var engine = new HostEngine(new ListSource(), new RefusingStarter(), time: new FixedTime(Now))
        {
            FileTicket = (_, _) => ValueTask.FromResult(new IssueFiled(true, "Created SHOP-88.", "SHOP-88", "u") { Source = "jira" }),
            MarkTicketStarted = (_, _) => throw new InvalidOperationException("Nothing moves when nothing started."),
        };

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new NewTicketCommand(Draft(), StartAgent: true, Repository: Repo), CancellationToken.None);

        result.Should().Be(new CommandResult(true, "Created SHOP-88. Work didn't start: The folder isn't a git repository.", "SHOP-88", "u"));
    }

    [Test]
    public async Task A_read_only_device_cant_file_or_start()
    {
        var filed = 0;
        var engine = new HostEngine(new ListSource(), new FakeStarter())
        {
            FileTicket = (_, _) =>
            {
                filed++;
                return ValueTask.FromResult(new IssueFiled(true, "Created SHOP-88.", "SHOP-88"));
            },
        };

        var result = await engine.ExecuteAsync(new DeviceRef("viewer", "Viewer") { Access = DeviceAccess.ReadOnly }, new NewTicketCommand(Draft(), StartAgent: true, Repository: Repo), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        filed.Should().Be(0);
    }

    // ── Settings and the trip to a companion ────────────────────────────────────

    [Test]
    public async Task The_auto_start_label_is_blank_by_default_and_saved_as_one_label()
    {
        new TriggerSettings().AutoStartLabel.Should().BeEmpty();
        var host = await HostAsync();

        await host.Autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(host.Autopilot.Triggers with { AutoStartLabel = "  agent-ok  " }), CancellationToken.None);

        host.Autopilot.Triggers.AutoStartLabel.Should().Be("agent-ok");
        host.Autopilot.AutoStartLabel.Should().Be("agent-ok");
        host.Autopilot.State().Triggers.AutoStartLabel.Should().Be("agent-ok", "companions see it, to say what the choice adds");
    }

    [Test]
    public void The_command_survives_the_trip_from_a_companion()
    {
        CompanionMessage sent = new CommandRequest(7, new NewTicketCommand(Draft("needs-review"), StartAgent: true, Repository: Repo));

        var back = (NewTicketCommand)((CommandRequest)ProtocolCodec.DecodeCompanion(ProtocolCodec.Encode(sent))).Command;

        back.StartAgent.Should().BeTrue();
        back.Repository.Should().Be(Repo);
        back.Draft.Title.Should().Be("Show delivery dates at checkout");
        back.Draft.Labels.Should().Equal("needs-review");
        System.Text.Encoding.UTF8.GetString(ProtocolCodec.Encode(sent)).Should().Contain("\"new-ticket\"");
    }

    [Test]
    public void A_blank_draft_starts_with_the_default_labels_and_the_new_ticket_is_a_feed_item()
    {
        var draft = TicketDraft.Blank("shop", ["needs-review", "triage"]);
        (draft.Title, draft.Description, draft.Project, draft.IssueType).Should().Be(("", "", "SHOP", TicketDraft.DefaultIssueType));
        draft.Labels.Should().Equal("needs-review", "triage");
        draft.AddingLabel("TRIAGE").Labels.Should().Equal(["needs-review", "triage"], "a label is added once");
        draft.AddingLabel(" ").Should().Be(draft);

        var item = Draft("x").AsFeedItem("jira", "SHOP-88", "u", Now);
        (item.Id, item.Key, item.Url, item.Body).Should().Be(("jira:SHOP-88", "SHOP-88", "u", "Show the delivery date next to each item."));
        item.Labels.Should().Equal("x");
    }

    private sealed class RefusingStarter : ISessionStarter
    {
        public bool IsSupported => true;

        public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct) =>
            ValueTask.FromResult(NewSessionResult.Failed("The folder isn't a git repository."));
    }
}
