using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.HostEngineTests;
using static XtremeAgentDeck.Tests.TriggerRulesTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Starting an agent when a matching ticket arrives, and the report it ends with (XAD-56).</summary>
public class AutoStartTests
{
    internal static readonly TriggerRule StartRule = new() { Id = "start", Source = "Jira", Action = NewWorkAction.Start, Repository = "/code/shop" };

    /// <summary>A host with the autopilot, triggers on since <see cref="HostEngineTests.Now"/>, and a starter that records.</summary>
    internal static async Task<(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter)> Host(params TriggerRule[] rules)
    {
        var starter = new FolderStarter();
        var engine = new HostEngine(new ListSource(), starter, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [.. rules] }), CancellationToken.None);
        return (engine, autopilot, starter);
    }

    internal static FeedSnapshot Feed(params FeedItem[] items) => new([.. items], []);

    internal static FeedItem New(string key, params string[] labels) => Ticket(key, labels: labels) with { When = Now.AddMinutes(5) };

    [Test]
    public async Task A_new_ticket_with_the_label_starts_on_its_own_and_one_without_never_does()
    {
        var (_, autopilot, starter) = await Host(StartRule);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok"), New("SHOP-42")), CancellationToken.None);

        starter.Requests.Should().ContainSingle();
        var request = starter.Requests[0];
        request.Repository.Should().Be("/code/shop");
        request.Branch.Should().Be("agent/shop-41-show-delivery-dates");
        request.Use.Should().Be(BranchUse.NewName, "no one is there to choose, so a branch that exists gets a new name");
        request.Task.Should().StartWith("Work on SHOP-41: Show delivery dates");
        request.Task.Should().Contain("Source: https://tickets.example.com/browse/SHOP-41", "the card links back to the ticket");
        request.Task.Should().Contain("Report: ready to ship").And.Contain("Report: blocked");
        request.Task.Should().Contain("Don't push, deploy, send email or delete data");
        autopilot.Memory.Journal.Single().Line.Should().Be("SHOP-41: Started on its own on agent/shop-41-show-delivery-dates.");
    }

    [Test]
    public async Task Each_item_starts_once()
    {
        var (_, autopilot, starter) = await Host(StartRule);
        var feed = Feed(New("SHOP-41", "agent-ok"));

        await autopilot.OnFeedAsync(feed, CancellationToken.None);
        await autopilot.OnFeedAsync(feed, CancellationToken.None);

        starter.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task What_was_in_the_feed_before_triggers_were_turned_on_isnt_new_work()
    {
        var (_, autopilot, starter) = await Host(StartRule);

        await autopilot.OnFeedAsync(Feed(Ticket("SHOP-41", labels: "agent-ok") with { When = Now.AddDays(-1) }), CancellationToken.None);

        starter.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task A_label_added_later_makes_it_new_work()
    {
        var (_, autopilot, starter) = await Host(StartRule);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41")), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok") with { When = Now.AddMinutes(9) }), CancellationToken.None);

        starter.Requests.Should().ContainSingle();
    }

    [Test]
    public async Task Nothing_starts_while_triggers_are_off()
    {
        var (engine, autopilot, starter) = await Host(StartRule);
        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(autopilot.Triggers with { IsOn = false }), CancellationToken.None);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().BeEmpty();
    }

    [Test]
    public async Task A_ticket_that_already_has_a_session_isnt_started_again()
    {
        var (engine, autopilot, starter) = await Host(StartRule);
        engine.Publish([Card("x") with { Branch = "agent/shop-41-earlier-try" }]);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Journal.Single().Kind.Should().Be(AutopilotEvent.Skipped);
    }

    [Test]
    public async Task Without_a_repository_it_says_so_and_starts_nothing()
    {
        var (_, autopilot, starter) = await Host(StartRule with { Repository = "" });

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().BeEmpty();
        autopilot.Memory.Journal.Single().Text.Should().Contain("no repository to start in");
    }

    [Test]
    public async Task The_card_says_it_started_on_its_own_and_its_report_is_logged_once()
    {
        var (engine, autopilot, starter) = await Host(StartRule);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        var folder = starter.Folders.Single();

        engine.Publish([Card("s1") with { Folder = folder }]);
        engine.Cards.Single().Trigger.Should().Be("Started on its own from SHOP-41");

        var finished = Card("s1", SessionStatus.ReadyToReview) with { Folder = folder, Report = WorkReport.ReadyToShip };
        engine.Publish([finished]);
        engine.Publish([finished with { Detail = "again" }]);
        await Task.Delay(50);

        engine.Cards.Single().ReportText.Should().Be("Ready to ship");
        autopilot.Memory.Journal.Where(e => e.Kind == AutopilotEvent.Finished).Should().ContainSingle()
            .Which.Line.Should().Be("SHOP-41: Finished: Ready to ship.");
    }

    [Test]
    public async Task The_autopilot_remembers_what_it_started_after_a_restart()
    {
        var memory = new InMemorySettingsStore();
        var settings = new InMemorySettingsStore();
        var starter = new FolderStarter();
        var engine = new HostEngine(new ListSource(), starter, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, settings, memory: memory) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [StartRule] }), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        var engine2 = new HostEngine(new ListSource(), starter, time: new FixedTime(Now));
        var again = new Autopilot(engine2, settings, memory: memory) { RepositoryExists = _ => true };
        await again.LoadAsync(CancellationToken.None);
        await again.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        starter.Requests.Should().ContainSingle("it was started before the restart");
        engine2.Publish([Card("s1") with { Folder = starter.Folders.Single() }]);
        engine2.Cards.Single().HasTrigger.Should().BeTrue();
    }

    [Test]
    public async Task Starting_is_in_the_audit_log()
    {
        var (engine, autopilot, _) = await Host(StartRule);

        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);

        ((InMemoryAuditLog)engine.Audit).Entries.Last().Line.Should().StartWith("Autopilot: Started a session · \u201CSHOP-41 Show delivery dates in /code/shop");
    }

    [TestCase("All done.\n\nReport: ready to ship", WorkReport.ReadyToShip, "")]
    [TestCase("**Report:** findings — three places read the old setting", WorkReport.Findings, "three places read the old setting")]
    [TestCase("I stopped.\nReport: blocked: the test database is down", WorkReport.Blocked, "the test database is down")]
    [TestCase("report: Blocked", WorkReport.Blocked, "")]
    [TestCase("The report: is it ready to ship? I think so.", WorkReport.None, "")]
    [TestCase("", WorkReport.None, "")]
    public void Only_an_explicit_report_line_counts(string text, WorkReport report, string note)
    {
        WorkReports.Parse(text).Should().Be((report, note));
    }

    [Test]
    public void The_report_reads_well_on_the_card()
    {
        WorkReports.TextOf(WorkReport.ReadyToShip, "").Should().Be("Ready to ship");
        WorkReports.TextOf(WorkReport.Findings, "x").Should().Be("Findings to read");
        WorkReports.TextOf(WorkReport.Blocked, "no access").Should().Be("Blocked: no access");
    }

    [Test]
    public void A_report_travels_with_the_card()
    {
        var card = Card("a") with { Report = WorkReport.Blocked, ReportNote = "no access", Trigger = "Started on its own from SHOP-1" };

        var back = CardData.From(card).ToCard();

        back.Report.Should().Be(WorkReport.Blocked);
        back.ReportNote.Should().Be("no access");
        back.Trigger.Should().Be("Started on its own from SHOP-1");
    }

    [Test]
    public async Task A_sample_unattended_session_starts_stops_at_its_push_and_finishes_ready_to_ship()
    {
        var samples = new SampleSessionSource(TimeProvider.System);
        var starter = new SampleSessionStarter(samples, TimeProvider.System) { WorksFor = TimeSpan.FromMilliseconds(20) };

        var result = await starter.StartAsync(Autopilot.RequestFor(New("DECK-61", "agent-ok"), NewWorkAction.Start, "~/code/agent-deck"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        var card = (await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1");
        card.Status.Should().Be(SessionStatus.Working);
        card.Title.Should().Be("Show delivery dates");
        card.SourceText.Should().Be("DECK-61");
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1").Wait == WaitKind.None && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        // It made its change and stops at its push, a step it never takes without you; deciding it ends with a report.
        var waiting = (await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1");
        waiting.Wait.Should().Be(WaitKind.Permission);
        waiting.Detail.Should().StartWith("Permission: Bash · git push");
        starter.Finish("started-1");
        (await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1").Report.Should().Be(WorkReport.ReadyToShip);
    }

    [Test]
    public void A_sample_ticket_arrives_with_the_start_label()
    {
        var source = new SampleFeedSource(TimeProvider.System);

        var item = source.Arrive();

        item.Labels.Should().Contain(TriggerRule.DefaultStartLabel);
        item.IsMine.Should().BeTrue();
    }
}

/// <summary>A clock that stays at one time.</summary>
internal sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Records what it was asked to start, and answers with a worktree folder per branch.</summary>
internal sealed class FolderStarter : ISessionStarter
{
    public List<NewSessionRequest> Requests { get; } = [];

    public List<string> Folders { get; } = [];

    public bool IsSupported => true;

    public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct)
    {
        Requests.Add(request);
        var folder = $"{request.Repository}/.claude/worktrees/{request.Branch!.Split('/')[^1]}";
        Folders.Add(folder);
        return ValueTask.FromResult(new NewSessionResult(true, $"Started on {request.Branch}", folder, request.Branch));
    }
}
