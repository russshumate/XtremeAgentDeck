using System.Text.Json.Nodes;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Settings;
using static XtremeAgentDeck.Tests.AutoStartTests;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Actions an agent never takes without you (XAD-60).</summary>
public class GuardrailsTests
{
    [TestCase("Bash", "git push origin agent/shop-41", "Push")]
    [TestCase("Bash", "git -C /code/shop push -u origin x", "Push")]
    [TestCase("Bash", "gh pr merge 12 --squash", "Push")]
    [TestCase("Bash", "kubectl apply -f deploy.yaml", "Deploy")]
    [TestCase("Bash", "./scripts/deploy.sh staging", "Deploy")]
    [TestCase("Bash", "az webapp deploy --name shop", "Deploy")]
    [TestCase("Bash", "npm publish", "Deploy")]
    [TestCase("PowerShell", "Send-MailMessage -To a@example.com", "Send email")]
    [TestCase("mcp__mail__send_message", "", "Send email")]
    [TestCase("Bash", "rm -rf build", "Delete data")]
    [TestCase("Bash", "git reset --hard HEAD~3", "Delete data")]
    [TestCase("Bash", "sqlcmd -Q \"DROP TABLE Orders\"", "Delete data")]
    [TestCase("mcp__drive__trash_file", "", "Delete data")]
    [TestCase("Bash", "git status", null)]
    [TestCase("Bash", "cat docs/deploy.md", null)]
    [TestCase("Bash", "rm notes.txt", null)]
    [TestCase("mcp__mail__create_draft", "", null)]
    [TestCase("Edit", "git push", null)]
    public void Push_deploy_send_email_and_delete_data_are_spotted(string tool, string command, string? action)
    {
        new GuardrailSettings().Check(tool, command)?.Name.Should().Be(action);
        if (action is null)
        {
            new GuardrailSettings().Check(tool, command).Should().BeNull();
        }
    }

    [Test]
    public void An_action_turned_off_doesnt_stop_and_a_pattern_can_be_added()
    {
        var settings = new GuardrailSettings().Toggle("Push").WithCommand("Deploy", @"\bshipit\b");

        settings.Check("Bash", "git push").Should().BeNull();
        settings.Check("Bash", "shipit now")!.Name.Should().Be("Deploy");
        settings.NamesText.Should().Be("Deploy, Send email, Delete data");
    }

    private static async Task<(HostEngine Engine, Autopilot Autopilot, FolderStarter Starter, FakeAgents Agents)> Unattended()
    {
        var starter = new FolderStarter();
        var agents = new FakeAgents();
        var engine = new HostEngine(new ListSource(), starter, agents, time: new FixedTime(Now));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore()) { RepositoryExists = _ => true };
        await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(new TriggerSettings { IsOn = true, Rules = [StartRule] }), CancellationToken.None);
        await autopilot.OnFeedAsync(Feed(New("SHOP-41", "agent-ok")), CancellationToken.None);
        return (engine, autopilot, starter, agents);
    }

    [Test]
    public async Task In_a_session_a_trigger_started_a_push_needs_you_and_is_logged_once()
    {
        var (_, autopilot, starter, _) = await Unattended();
        var folder = starter.Folders.Single();

        autopilot.GuardFor("Bash", "git push -u origin agent/shop-41", folder).Should().Be("Push");
        autopilot.GuardFor("Bash", "git push -u origin agent/shop-41", folder + "/src").Should().Be("Push", "a subfolder is the same session");
        await Task.Delay(20);

        autopilot.Memory.Journal.Where(e => e.Kind == AutopilotEvent.Guarded).Should().ContainSingle()
            .Which.Line.Should().Be("SHOP-41: Stopped for your approval: push (git push -u origin agent/shop-41).");
    }

    [Test]
    public async Task A_session_you_are_at_isnt_held_unless_you_ask()
    {
        var (engine, autopilot, _, _) = await Unattended();

        autopilot.GuardFor("Bash", "git push", "/code/other").Should().BeNull();

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveGuardrailsCommand(autopilot.Guardrails with { EverySession = true }), CancellationToken.None);
        autopilot.GuardFor("Bash", "git push", "/code/other").Should().Be("Push");
    }

    [Test]
    public void In_Away_mode_every_session_is_unattended()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var engine = new HostEngine(new ListSource(), new FakeStarter(), new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new AnswerFromCompanionTests.FakeProcesses()));
        var autopilot = new Autopilot(engine, new InMemorySettingsStore());

        autopilot.GuardFor("Bash", "git push", "/code/other").Should().Be("Push");
    }

    [Test]
    public async Task A_bad_pattern_is_refused()
    {
        var (engine, autopilot, _, _) = await Unattended();

        var result = await engine.ExecuteAsync(DeviceRef.ThisDesktop, new SaveGuardrailsCommand(autopilot.Guardrails.WithCommand("Deploy", "(unclosed")), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
    }

    [Test]
    public async Task The_hook_holds_the_step_in_the_inbox_and_your_yes_lets_it_run()
    {
        var broker = new HookBroker(TimeProvider.System) { Guard = call => call.Command.StartsWith("git push", StringComparison.Ordinal) ? "Push" : null };
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new AnswerFromCompanionTests.FakeProcesses());

        var answer = broker.HandleAsync(Call("git push origin x"), CancellationToken.None);
        await Eventually(() => control.Approvals.Count == 1);
        var approval = control.Approvals.Single();
        approval.Guard.Should().Be("Push");
        approval.Urgency.Should().Be(Urgency.High);
        approval.GuardText.Should().Be("Never without you: push");
        answer.IsCompleted.Should().BeFalse();

        await control.DecideAsync(approval.Id, allow: true, null, CancellationToken.None);

        var json = JsonNode.Parse(await answer)!["hookSpecificOutput"]!;
        json["permissionDecision"]!.GetValue<string>().Should().Be("allow");
    }

    [Test]
    public async Task Your_no_or_no_answer_in_time_keeps_it_from_running()
    {
        var broker = new HookBroker(TimeProvider.System) { Guard = _ => "Deploy", ApprovalWait = TimeSpan.FromMilliseconds(100) };

        var json = JsonNode.Parse(await broker.HandleAsync(Call("./deploy.sh"), CancellationToken.None))!["hookSpecificOutput"]!;

        json["permissionDecision"]!.GetValue<string>().Should().Be("deny");
        json["permissionDecisionReason"]!.GetValue<string>().Should().StartWith("No one approved this (deploy) in time");
        broker.Approvals.Should().BeEmpty();

        var broker2 = new HookBroker(TimeProvider.System) { Guard = _ => "Push" };
        var answer = broker2.HandleAsync(Call("git push"), CancellationToken.None);
        await Eventually(() => broker2.Approvals.Count == 1);
        broker2.Decide(broker2.Approvals[0].Id, allow: false, null);
        JsonNode.Parse(await answer)!["hookSpecificOutput"]!["permissionDecision"]!.GetValue<string>().Should().Be("deny");
    }

    [Test]
    public async Task Without_a_guard_a_tool_call_goes_ahead_as_before()
    {
        var broker = new HookBroker(TimeProvider.System) { Guard = _ => null };

        (await broker.HandleAsync(Call("git push"), CancellationToken.None)).Should().BeEmpty();
    }

    [Test]
    public void Guarded_steps_come_first_in_the_inbox()
    {
        var normal = new Approval("a", "s1", "shop", "x", "Bash", "dotnet test", "", Now.AddMinutes(-10), Urgency.Normal);
        var push = new Approval("b", "s2", "shop", "y", "Bash", "git push", "", Now, Urgency.High) { Guard = "Push" };

        ApprovalRanking.Rank([normal, push]).First().Id.Should().Be("b");
    }

    [Test]
    public void The_guard_travels_to_companions()
    {
        var push = new Approval("b", "s2", "shop", "y", "Bash", "git push", "", Now, Urgency.High) { Guard = "Push" };

        var back = (ApprovalsUpdate)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(new ApprovalsUpdate([push])));

        back.Approvals.Single().Guard.Should().Be("Push");
    }

    [Test]
    public async Task A_sample_session_a_trigger_started_stops_at_its_push_and_finishes_once_you_decide()
    {
        var samples = new SampleSessionSource(TimeProvider.System);
        var starter = new SampleSessionStarter(samples, TimeProvider.System) { WorksFor = TimeSpan.FromMilliseconds(10) };
        var control = new SampleAgentControl(samples, TimeProvider.System) { Starter = starter, Guard = (_, _, request) => request.StartsWith("git push", StringComparison.Ordinal) ? "Push" : null };
        await starter.StartAsync(Autopilot.RequestFor(New("DECK-61", "agent-ok"), NewWorkAction.Start, "~/code/agent-deck"), CancellationToken.None);

        await Eventually(() => control.Approvals.Any(a => a.SessionId == "started-1"));
        var approval = control.Approvals.Single(a => a.SessionId == "started-1");
        approval.Guard.Should().Be("Push");
        approval.Request.Should().Be("git push -u origin agent/deck-61-show-delivery-dates");

        await control.DecideAsync(approval.Id, allow: true, null, CancellationToken.None);

        var card = (await samples.GetSessionsAsync(CancellationToken.None)).Single(c => c.Id == "started-1");
        card.Report.Should().Be(WorkReport.ReadyToShip);
        card.Status.Should().Be(SessionStatus.ReadyToReview);
    }

    private static HookCall Call(string command) => new("PreToolUse", "s1", "/code/shop", "Bash", $"{{\"command\":\"{command}\"}}");

    private static async Task Eventually(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition() && DateTime.UtcNow < until)
        {
            await Task.Delay(10);
        }

        condition().Should().BeTrue();
    }
}
