using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Read and summarize first, then wait for your go-ahead (XAD-57).</summary>
public class SummarizeFirstTests
{
    private static readonly TriggerRule SummarizeRule = new() { Id = "sum", Source = "Jira", Action = NewWorkAction.Summarize, Repository = "/code/shop" };

    private static async Task<(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter, FakeAgents Agents)> Host()
    {
        var starter = new FolderStarter();
        var agents = new FakeAgents();
        var engine = new HostEngine(new ListSource(), starter, agents, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [SummarizeRule] }), CancellationToken.None);
        return (engine, autopilot, starter, agents);
    }

    [Test]
    public async Task A_summarize_rule_starts_an_agent_that_may_only_read()
    {
        var (_, autopilot, starter, _) = await Host();

        await autopilot.OnFeedAsync(Feed(New("SHOP-41")), CancellationToken.None);

        var request = starter.Requests.Single();
        request.ReadOnly.Should().BeTrue();
        request.Task.Should().StartWith("Summarize SHOP-41: Show delivery dates");
        request.Task.Should().Contain("Source: https://tickets.example.com/browse/SHOP-41");
        request.Task.Should().Contain("without changing anything").And.Contain("the next step you suggest").And.Contain("wait for the go-ahead");
        request.Task.Should().EndWith("Report: findings");
        autopilot.Memory.Journal.Single().Line.Should().StartWith("SHOP-41: Reading it to summarize");
    }

    [Test]
    public async Task Its_card_waits_for_your_go_ahead_once_it_has_summarized()
    {
        var (engine, autopilot, starter, _) = await Host();
        await autopilot.OnFeedAsync(Feed(New("SHOP-41")), CancellationToken.None);
        var folder = starter.Folders.Single();

        engine.Publish([Card("s1") with { Folder = folder }]);
        engine.Cards.Single().AwaitsGoAhead.Should().BeFalse("it is still reading");

        engine.Publish([Card("s1", SessionStatus.NeedsYou) with { Folder = folder, Wait = WaitKind.TurnEnded, Report = WorkReport.Findings }]);
        var card = engine.Cards.Single();
        card.AwaitsGoAhead.Should().BeTrue();
        card.Trigger.Should().Be("Summarizing SHOP-41 for you");
        card.ReportText.Should().Be("Findings to read");
    }

    [Test]
    public async Task The_go_ahead_tells_the_agent_to_carry_on_and_is_logged()
    {
        var (engine, autopilot, starter, agents) = await Host();
        await autopilot.OnFeedAsync(Feed(New("SHOP-41")), CancellationToken.None);
        engine.Publish([Card("s1", SessionStatus.NeedsYou) with { Folder = starter.Folders.Single(), Wait = WaitKind.TurnEnded }]);

        var result = await engine.ExecuteAsync(new DeviceRef("p", "Phone"), new GoAheadCommand("s1"), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        agents.Replies.Single().Should().Be(("s1", Autopilot.GoAheadText));
        Autopilot.GoAheadText.Should().Contain("Report: ready to ship").And.Contain("Don't push");
        var card = engine.Cards.Single();
        card.AwaitsGoAhead.Should().BeFalse();
        card.Trigger.Should().Be("Working on SHOP-41 after your go-ahead");
        autopilot.Memory.Journal.Last().Line.Should().Be("SHOP-41: You said go ahead after its summary.");
        ((InMemoryAuditLog)engine.Audit).Entries.Last().Line.Should().StartWith("Phone: Gave the go-ahead");
    }

    [Test]
    public async Task Only_a_summary_takes_a_go_ahead()
    {
        var (engine, _, _, agents) = await Host();
        engine.Publish([Card("x", SessionStatus.NeedsYou) with { Wait = WaitKind.TurnEnded }]);

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new GoAheadCommand("x"), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        agents.Replies.Should().BeEmpty();
    }

    [Test]
    public void Read_only_starts_Claude_Code_in_plan_mode()
    {
        var info = new ClaudeCodeLauncher("claude").StartInfo("/code/shop", "Summarize SHOP-41", options: ClaudeCodeLauncher.ReadOnlyOptions);

        var line = string.Join(" ", info.ArgumentList.Count > 0 ? info.ArgumentList : [info.Arguments]);
        line.Should().Contain("--permission-mode").And.Contain("plan");
    }

    [Test]
    public void The_starter_passes_read_only_to_the_launcher()
    {
        var launcher = new RecordingLauncher();
        var repo = GitScratch.NewRepository();
        var result = new SessionStarter(launcher).StartAsync(new NewSessionRequest(repo, "Summarize SHOP-41: x", "agent/shop-41-x") { ReadOnly = true }, CancellationToken.None).AsTask().Result;

        result.Succeeded.Should().BeTrue(result.Message);
        launcher.ReadOnly.Should().BeTrue();
    }

    [Test]
    public async Task A_sample_summary_waits_for_your_go_ahead()
    {
        var samples = new SampleSessionSource(TimeProvider.System);
        var starter = new SampleSessionStarter(samples, TimeProvider.System) { WorksFor = TimeSpan.FromMilliseconds(20) };

        await starter.StartAsync(Autopilot.RequestFor(New("DECK-62"), NewWorkAction.Summarize, "~/code/agent-deck"), CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(5);
        SessionCard card;
        do
        {
            await Task.Delay(20);
            card = (await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1");
        }
        while (card.Report == WorkReport.None && DateTime.UtcNow < deadline);

        card.Status.Should().Be(SessionStatus.NeedsYou);
        card.Report.Should().Be(WorkReport.Findings);
    }

    private sealed class RecordingLauncher : IAgentLauncher
    {
        public bool ReadOnly { get; private set; }

        public string? Launch(string folder, string prompt) => null;

        public string? Launch(string folder, string prompt, bool readOnly)
        {
            ReadOnly = readOnly;
            return null;
        }
    }
}

/// <summary>Agents that record what they were told, and answer yes.</summary>
internal sealed class FakeAgents : IAgentControl
{
    public List<(string Session, string Text)> Replies { get; } = [];

    public List<Approval> Waiting { get; } = [];

    public List<(string Id, bool Allow)> Decisions { get; } = [];

    public int StopAllCalls { get; private set; }

    public ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct)
    {
        Replies.Add((session.Id, text));
        return ValueTask.FromResult(CommandResult.Ok("Sent."));
    }

    public ValueTask<CommandResult> SteerAsync(SessionCard session, string text, CancellationToken ct) => ValueTask.FromResult(CommandResult.Ok("Sent."));

    public ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct) => ValueTask.FromResult(CommandResult.Ok("Stopped."));

    public ValueTask<CommandResult> StopAllAsync(IReadOnlyList<SessionCard> running, CancellationToken ct)
    {
        StopAllCalls++;
        return ValueTask.FromResult(CommandResult.Ok($"Stopped {running.Count}."));
    }

    public bool IsAway => false;

    public bool CanAnswer => true;

    public ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct) => ValueTask.FromResult(CommandResult.Ok("ok"));

    public IReadOnlyList<Approval> Approvals => Waiting;

    public ValueTask<CommandResult> DecideAsync(string approvalId, bool allow, string? message, CancellationToken ct)
    {
        Decisions.Add((approvalId, allow));
        Waiting.RemoveAll(a => a.Id == approvalId);
        return ValueTask.FromResult(CommandResult.Ok(allow ? "Approved." : "Denied."));
    }

    public event EventHandler? StatusChanged;

    public void Raise() => StatusChanged?.Invoke(this, EventArgs.Empty);
}
