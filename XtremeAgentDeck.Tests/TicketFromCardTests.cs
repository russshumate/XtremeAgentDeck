using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// Making a ticket from a session's card: the form's draft, the request Jira gets (labels and issue type included),
/// the ticket tied to the card on every device, and what the form says when it can't be made.
/// </summary>
public class TicketFromCardTests
{
    private static readonly DeviceRef Phone = new("phone-1", "Phone");

    private static SessionCard Session() =>
        Card("s1") with
        {
            Title = "Show delivery dates at checkout",
            FirstPrompt = "Show the delivery date next to each item in the cart.",
            Branch = "agent/delivery-dates",
            Folder = "/code/shop/.worktrees/delivery-dates",
        };

    private static TicketDraft Draft(params string[] labels) =>
        new("Show delivery dates at checkout", "Show the delivery date.\n\nBranch: agent/delivery-dates", "SHOP", "Story", [.. labels]);

    // ── The draft ───────────────────────────────────────────────────────────────

    [Test]
    public void The_draft_comes_from_the_session()
    {
        var draft = TicketDraft.For(Session(), "  Added the dates; tests pass.  ", " shop ", ["triage", "from-agent", "triage"]);

        draft.Title.Should().Be("Show delivery dates at checkout");
        draft.Description.Should().Be(
            "Show the delivery date next to each item in the cart.\n\n"
            + "Latest summary:\nAdded the dates; tests pass.\n\n"
            + "Branch: agent/delivery-dates\nFolder: /code/shop/.worktrees/delivery-dates");
        draft.Project.Should().Be("SHOP");
        draft.IssueType.Should().Be("Task");
        draft.Labels.Should().Equal("triage", "from-agent");
    }

    [Test]
    public void A_session_with_no_task_or_summary_describes_itself_by_its_title()
    {
        var draft = TicketDraft.For(Card("s2") with { Title = "Tidy the logs", FirstPrompt = "", Branch = "", Folder = "" }, "", "", []);

        draft.Description.Should().Be("Tidy the logs");
        draft.Project.Should().BeEmpty("the host files it in the project reports go to");
        draft.Labels.Should().BeEmpty();
    }

    [Test]
    public void Labels_are_typed_freely_and_suggested_from_those_used_lately()
    {
        TicketDraft.ParseLabels(" needs-review, triage  triage;Backend ").Should().Equal("needs-review", "triage", "Backend");

        string[] known = ["needs-review", "triage", "backend", "release-notes"];
        TicketDraft.Suggest("", known).Should().Equal(known);
        TicketDraft.Suggest("triage, re", known).Should().Equal("needs-review", "release-notes");
        TicketDraft.Suggest("triage, ", known).Should().Equal("needs-review", "backend", "release-notes");

        TicketDraft.WithLabel("triage, re", "release-notes").Should().Be("triage, release-notes");
        TicketDraft.WithLabel("triage", "backend").Should().Be("triage, backend", "a whole label stays when another is added");
        TicketDraft.WithLabel("triage, ", "triage").Should().Be("triage");
    }

    [Test]
    public void Labels_used_go_to_the_front_of_the_recent_ones()
    {
        var settings = new TicketSettings { DefaultLabels = ["triage"], RecentLabels = ["a", "b"] };

        var next = settings.Used(["b", "c"]);

        next.RecentLabels.Should().Equal("b", "c", "a");
        next.DefaultLabels.Should().Equal("triage");
    }

    [Test]
    public void What_leaves_for_jira_is_masked()
    {
        var token = SampleSecrets.GitHubToken;
        var draft = Draft("triage") with { Description = $"Signed in with {token}." };

        var report = draft.ToReport(SecretMasker.Default);

        report.WhatHappened.Should().NotContain(token).And.Contain("[hidden:");
        report.FromSession.Should().BeTrue();
        report.Labels.Should().Equal("triage");
        report.IssueType.Should().Be("Story");
    }

    // ── The request Jira gets ───────────────────────────────────────────────────

    [Test]
    public async Task Jira_gets_the_labels_issue_type_and_project_chosen()
    {
        var (source, handler) = await Jira(_ => (HttpStatusCode.Created, """{ "id": "101", "key": "SHOP-88" }"""));

        var filed = await source.FileAsync(Draft("needs-review", "triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Should().Be(new IssueFiled(true, "Created SHOP-88.", "SHOP-88", "https://example.atlassian.net/browse/SHOP-88"));
        var post = handler.Requests.Last();
        post.Method.Should().Be(HttpMethod.Post);
        post.RequestUri!.AbsolutePath.Should().Be("/rest/api/3/issue");
        var fields = JsonDocument.Parse(handler.Bodies.Last()).RootElement.GetProperty("fields");
        fields.GetProperty("project").GetProperty("key").GetString().Should().Be("SHOP");
        fields.GetProperty("summary").GetString().Should().Be("Show delivery dates at checkout");
        fields.GetProperty("issuetype").GetProperty("name").GetString().Should().Be("Story");
        fields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal("needs-review", "triage");
        var description = fields.GetProperty("description").GetRawText();
        description.Should().Contain("Show the delivery date.").And.Contain("Branch: agent/delivery-dates")
            .And.Contain("Created from an agent session").And.NotContain("Version", "a session's ticket isn't a problem report");
    }

    [Test]
    public async Task With_no_project_chosen_it_goes_to_the_project_for_reports_and_the_chosen_type_has_no_fallback()
    {
        var types = new List<string>();
        var (source, handler) = await Jira(request =>
        {
            types.Add(JsonDocument.Parse(request.Content!.ReadAsStringAsync().Result).RootElement.GetProperty("fields").GetProperty("issuetype").GetProperty("name").GetString()!);
            return (HttpStatusCode.Created, """{ "key": "DECK-9" }""");
        }, reportProject: "deck");

        var filed = await source.FileAsync((Draft("triage") with { Project = "", IssueType = "Task" }).ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Key.Should().Be("DECK-9");
        JsonDocument.Parse(handler.Bodies.Last()).RootElement.GetProperty("fields").GetProperty("project").GetProperty("key").GetString().Should().Be("DECK");
        types.Should().Equal("Task");
    }

    [Test]
    public async Task A_problem_report_still_carries_its_own_label()
    {
        var (source, handler) = await Jira(_ => (HttpStatusCode.Created, """{ "key": "SHOP-90" }"""));

        await source.FileAsync(new IssueReport("The feed flickers", "When I scroll.", "1.2.3", "Board", []), CancellationToken.None);

        var fields = JsonDocument.Parse(handler.Bodies.Last()).RootElement.GetProperty("fields");
        fields.GetProperty("labels").EnumerateArray().Select(l => l.GetString()).Should().Equal(JiraIssues.ReportLabel);
        fields.GetProperty("issuetype").GetProperty("name").GetString().Should().Be("Bug");
        fields.GetProperty("description").GetRawText().Should().Contain("Version 1.2.3");
    }

    // ── What the form says when it can't be made ────────────────────────────────

    [Test]
    public async Task With_no_jira_connection_the_form_says_to_connect_it()
    {
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(new FakeHandler("{}"))));
        var source = new JiraFeedSource(service, new JiraClient(new HttpClient(new FakeHandler("{}"))));

        var filed = await source.FileAsync(Draft("triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Succeeded.Should().BeFalse();
        filed.Message.Should().Be("Jira isn't connected. Connect it in Settings > Connections to create tickets.");
    }

    [Test]
    public async Task Without_permission_the_form_says_so()
    {
        var (source, _) = await Jira(_ => (HttpStatusCode.Forbidden, """{ "errorMessages": ["You do not have permission to create issues in this project."] }"""));

        var filed = await source.FileAsync(Draft("triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Succeeded.Should().BeFalse();
        filed.Message.Should().Be("This Jira account may not create tickets in SHOP.");
    }

    [Test]
    public async Task When_jira_answers_no_permission_as_a_bad_request_the_form_still_says_so()
    {
        var (source, _) = await Jira(_ => (HttpStatusCode.BadRequest, """{ "errorMessages": ["You do not have permission to create issues in this project."], "errors": {} }"""));

        var filed = await source.FileAsync(Draft("triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Message.Should().Be("This Jira account may not create tickets in SHOP: You do not have permission to create issues in this project.");
    }

    [Test]
    public async Task A_rejected_label_is_named_in_the_form()
    {
        var (source, _) = await Jira(_ => (HttpStatusCode.BadRequest,
            """{ "errorMessages": [], "errors": { "labels": "Field 'labels' cannot be set. It is not on the appropriate screen, or unknown." } }"""));

        var filed = await source.FileAsync(Draft("triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Succeeded.Should().BeFalse();
        filed.Message.Should().Be("Jira refused the labels: Field 'labels' cannot be set. It is not on the appropriate screen, or unknown.");
    }

    [Test]
    public async Task An_issue_type_the_project_lacks_is_named_in_the_form()
    {
        var (source, _) = await Jira(_ => (HttpStatusCode.BadRequest, """{ "errors": { "issuetype": "Specify a valid issue type" } }"""));

        var filed = await source.FileAsync(Draft("triage").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Message.Should().Be("Jira won't take the issue type \u201CStory\u201D in SHOP: Specify a valid issue type");
    }

    [Test]
    public async Task A_project_that_isnt_a_key_is_caught_before_jira_is_asked()
    {
        var (source, handler) = await Jira(_ => (HttpStatusCode.Created, """{ "key": "X-1" }"""));
        var asked = handler.Requests.Count;

        var filed = await source.FileAsync((Draft("triage") with { Project = "my shop" }).ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Message.Should().Be("\u201CMY SHOP\u201D isn't a Jira project key, such as SHOP.");
        handler.Requests.Should().HaveCount(asked);
    }

    // ── Tied to the card, on every device ───────────────────────────────────────

    [Test]
    public async Task The_new_ticket_shows_on_the_card_and_is_kept()
    {
        var store = new MemoryLinkStore();
        IssueReport? sent = null;
        var engine = new HostEngine(new ListSource(), new FakeStarter())
        {
            TicketLinkStore = store,
            FileTicket = (report, _) =>
            {
                sent = report;
                return ValueTask.FromResult(new IssueFiled(true, "Created SHOP-88.", "SHOP-88", "https://example.atlassian.net/browse/SHOP-88"));
            },
        };
        engine.Publish([Session(), Card("other")]);

        var result = await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft("triage")), CancellationToken.None);

        result.Should().Be(new CommandResult(true, "Created SHOP-88.", "SHOP-88", "https://example.atlassian.net/browse/SHOP-88"));
        sent!.Labels.Should().Equal("triage");
        var card = engine.Cards.Single(c => c.Id == "s1");
        card.LinkedTickets.Select(t => (t.Key, t.Title, t.Url)).Should().Equal(("SHOP-88", "Show delivery dates at checkout", "https://example.atlassian.net/browse/SHOP-88"));
        engine.Cards.Single(c => c.Id == "other").LinkedTickets.Should().BeEmpty();
        store.Saved["s1"].Select(t => t.Key).Should().Equal("SHOP-88");
        ((InMemoryAuditLog)engine.Audit).Entries.Single().Line.Should().Contain("Phone: Created a ticket").And.Contain("SHOP-88");

        // The board shows it like any other ticket, before the feed has heard of it, and finds it by its key.
        var shown = TicketBook.Attach(engine.Cards, new FeedSnapshot([], [])).Single(c => c.Id == "s1");
        shown.Tickets.Select(t => t.Key).Should().Equal("SHOP-88");
        shown.Tickets.Single().Link.Should().Be(new Uri("https://example.atlassian.net/browse/SHOP-88"));
        TicketKeys.In(shown).Should().Contain("SHOP-88");

        // Once the feed has it, the card shows where it stands.
        var feed = new FeedSnapshot([new FeedItem("jira:SHOP-88", "jira", "SHOP-88", "Show delivery dates at checkout", "You", Now, FeedReasons.Open) { Status = "To Do" }], []);
        TicketBook.Attach(engine.Cards, feed).Single(c => c.Id == "s1").Tickets.Single().Text.Should().Be("SHOP-88 · To Do");
    }

    [Test]
    public async Task The_tickets_come_back_when_the_host_starts_again()
    {
        var store = new MemoryLinkStore();
        store.Saved = SessionTickets.Link(SessionTickets.Empty, "s1", new TicketRef("SHOP-88") { Title = "Dates", Url = "https://example.atlassian.net/browse/SHOP-88" });
        var engine = new HostEngine(new ListSource(), new FakeStarter()) { TicketLinkStore = store };
        engine.Publish([Session()]);

        await engine.LoadTicketLinksAsync(CancellationToken.None);

        engine.Cards.Single().LinkedTickets.Select(t => t.Key).Should().Equal("SHOP-88");
    }

    [Test]
    public async Task Making_the_same_ticket_twice_ties_it_once_and_an_unchanged_board_stays_unchanged()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter())
        {
            FileTicket = (_, _) => ValueTask.FromResult(new IssueFiled(true, "Created SHOP-88.", "SHOP-88", "u")),
        };
        engine.Publish([Session()]);
        await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft()), CancellationToken.None);
        await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft()), CancellationToken.None);

        engine.Cards.Single().LinkedTickets.Should().ContainSingle();
        engine.Publish([Session()]).Should().BeNull("the same tickets on the same card are no change");
    }

    [Test]
    public async Task When_jira_refuses_nothing_is_tied_and_the_reason_comes_back()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter())
        {
            FileTicket = (_, _) => ValueTask.FromResult(new IssueFiled(false, "Jira refused the labels: no.")),
        };
        engine.Publish([Session()]);

        var result = await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft("bad")), CancellationToken.None);

        result.Should().Be(CommandResult.Failed("Jira refused the labels: no."));
        engine.Cards.Single().LinkedTickets.Should().BeEmpty();
    }

    [Test]
    public async Task A_host_with_no_ticket_source_says_so_and_a_blank_summary_is_refused()
    {
        var engine = new HostEngine(new ListSource(), new FakeStarter());
        engine.Publish([Session()]);

        (await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft()), CancellationToken.None)).Message
            .Should().Be("This host has no ticket source to create tickets with. Connect Jira in Settings > Connections.");
        (await engine.ExecuteAsync(Phone, new CreateTicketCommand("s1", Draft() with { Title = " " }), CancellationToken.None)).Message
            .Should().Be("Give the ticket a summary.");
        (await engine.ExecuteAsync(Phone, new CreateTicketCommand("gone", Draft()), CancellationToken.None)).Message
            .Should().Be("That session isn't on the host any more.");
    }

    [Test]
    public async Task A_read_only_device_cant_make_tickets()
    {
        var filed = 0;
        var engine = new HostEngine(new ListSource(), new FakeStarter())
        {
            FileTicket = (_, _) =>
            {
                filed++;
                return ValueTask.FromResult(new IssueFiled(true, "", "SHOP-1", ""));
            },
        };
        engine.Publish([Session()]);

        var result = await engine.ExecuteAsync(Phone with { Access = DeviceAccess.ReadOnly }, new CreateTicketCommand("s1", Draft()), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        filed.Should().Be(0);
    }

    [Test]
    public void The_command_its_answer_and_the_card_survive_the_trip_to_a_companion()
    {
        CompanionMessage sent = new CommandRequest(4, new CreateTicketCommand("s1", Draft("needs-review", "triage")));
        var back = (CommandRequest)ProtocolCodec.DecodeCompanion(ProtocolCodec.Encode(sent));
        var command = (CreateTicketCommand)back.Command;
        command.Session.Should().Be("s1");
        command.Draft.Title.Should().Be("Show delivery dates at checkout");
        command.Draft.IssueType.Should().Be("Story");
        command.Draft.Labels.Should().Equal("needs-review", "triage");

        HostMessage reply = new CommandReply(4, new CommandResult(true, "Created SHOP-88.", "SHOP-88", "https://example.atlassian.net/browse/SHOP-88"));
        ((CommandReply)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(reply))).Result.Should().Be(((CommandReply)reply).Result);

        var card = Session() with { LinkedTickets = new TicketList([new TicketRef("SHOP-88") { Title = "Dates", Url = "https://example.atlassian.net/browse/SHOP-88" }]) };
        var json = ProtocolCodec.Encode(new BoardSnapshot(1, [CardData.From(card)]));
        System.Text.Encoding.UTF8.GetString(json).Should().Contain("SHOP-88").And.NotContain("searchText", "a ticket travels as what it is");
        ((BoardSnapshot)ProtocolCodec.DecodeHost(json)).Cards.Single().ToCard().Should().Be(card);
    }

    [Test]
    public async Task The_sample_source_files_in_the_chosen_project_with_its_labels()
    {
        var source = new SampleFeedSource(new FeedHubTests.SettableTime(Now));

        var filed = await source.FileAsync(Draft("needs-review").ToReport(SecretMasker.Default), CancellationToken.None);

        filed.Should().Be(new IssueFiled(true, "Created SHOP-50.", "SHOP-50", SampleSessionSource.TicketSite + "SHOP-50"));
        var item = (await source.FetchAsync(FeedQuery.All, CancellationToken.None)).Items.Single(i => i.Key == "SHOP-50");
        item.Labels.Should().Equal("needs-review");
    }

    [Test]
    public async Task The_store_keeps_the_tickets_in_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"tickets-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonFileTicketLinkStore(path);
            var links = SessionTickets.Link(SessionTickets.Empty, "s1", new TicketRef("SHOP-88") { Title = "Dates", Url = "u" });

            await store.SaveAsync(links, CancellationToken.None);
            var back = await store.LoadAsync(CancellationToken.None);

            back["s1"].Single().Should().Be(new TicketRef("SHOP-88") { Title = "Dates", Url = "u" });
            await File.WriteAllTextAsync(path, "not json");
            (await store.LoadAsync(CancellationToken.None)).Should().BeEmpty();
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<(JiraFeedSource Source, FakeHandler Handler)> Jira(Func<HttpRequestMessage, (HttpStatusCode, string)> create, string reportProject = "")
    {
        var handler = new FakeHandler(request => request.RequestUri!.AbsolutePath.EndsWith("/myself", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, """{ "accountId": "acc-ana", "displayName": "Ana Ruiz" }""")
            : create(request));
        var service = new ConnectionService(new InMemorySettingsStore(), new InMemorySecretStore(), new JiraClient(new HttpClient(handler)));
        await service.ConnectJiraAsync("example", "ana@example.com", "not-a-real-token", "SHOP, DECK", CancellationToken.None);
        if (reportProject.Length > 0)
        {
            await service.SaveJiraReportProjectAsync(reportProject, CancellationToken.None);
        }

        return (new JiraFeedSource(service, new JiraClient(new HttpClient(handler))), handler);
    }

    private sealed class MemoryLinkStore : ITicketLinkStore
    {
        public IImmutableDictionary<string, ImmutableList<TicketRef>> Saved { get; set; } = SessionTickets.Empty;

        public ValueTask<IImmutableDictionary<string, ImmutableList<TicketRef>>> LoadAsync(CancellationToken ct) => ValueTask.FromResult(Saved);

        public ValueTask SaveAsync(IImmutableDictionary<string, ImmutableList<TicketRef>> links, CancellationToken ct)
        {
            Saved = links;
            return ValueTask.CompletedTask;
        }
    }
}
