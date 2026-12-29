using System.Text.Json.Nodes;
using static XtremeAgentDeck.Tests.HostEngineTests;

namespace XtremeAgentDeck.Tests;

/// <summary>Following a session from a companion and answering it: the hook bridge to Claude Code, and the samples.</summary>
public class AnswerFromCompanionTests
{
    private static HookCall Stop(string session = "s1") => new("Stop", session, "/code/shop");

    [Test]
    public void A_hook_call_is_read_from_what_claude_code_writes()
    {
        var call = HookCall.Parse("""
            {"session_id":"s1","transcript_path":"/x.jsonl","cwd":"/code/shop","hook_event_name":"PermissionRequest",
             "tool_name":"Bash","tool_input":{"command":"dotnet test","description":"Run the tests"}}
            """)!;

        call.Event.Should().Be("PermissionRequest");
        call.SessionId.Should().Be("s1");
        call.ToolName.Should().Be("Bash");
        call.Request.Should().Be("dotnet test");
    }

    [Test]
    public async Task A_reply_waiting_for_a_session_is_given_at_its_stop()
    {
        var broker = new HookBroker(TimeProvider.System);

        broker.Reply("s1", "Use Postgres").Should().BeFalse("the session wasn't waiting yet");
        var answer = await broker.HandleAsync(Stop(), CancellationToken.None);

        var json = JsonNode.Parse(answer)!;
        json["decision"]!.GetValue<string>().Should().Be("block");
        json["reason"]!.GetValue<string>().Should().EndWith("Use Postgres");
        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty("a reply is given once");
    }

    [Test]
    public async Task Without_away_mode_a_stop_goes_on_at_once()
    {
        var broker = new HookBroker(TimeProvider.System);

        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty();
        broker.HasHeardFromHooks.Should().BeTrue();
    }

    [Test]
    public async Task In_away_mode_a_stopped_session_waits_for_the_reply_from_a_companion()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };

        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1"));
        stop.IsCompleted.Should().BeFalse();

        broker.Reply("s1", "Ship it").Should().BeTrue();

        JsonNode.Parse(await stop)!["reason"]!.GetValue<string>().Should().EndWith("Ship it");
        broker.IsWaiting("s1").Should().BeFalse();
    }

    [Test]
    public async Task Turning_away_mode_off_lets_waiting_sessions_go()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1"));

        broker.Away = false;

        (await stop).Should().BeEmpty();
    }

    [Test]
    public async Task A_waiting_session_gives_up_after_the_longest_wait()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true, MaxWait = TimeSpan.FromMilliseconds(100) };

        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty();
    }

    [Test]
    public async Task The_hook_command_reaches_the_host_and_prints_its_answer()
    {
        var info = Path.Combine(Path.GetTempPath(), $"hooks-{Guid.NewGuid():N}.json");
        var broker = new HookBroker(TimeProvider.System);
        broker.Reply("s1", "Yes, rename it");
        await using (var endpoint = new HookEndpoint(broker))
        {
            endpoint.Start(info);
            var output = new StringWriter();

            var code = await HookClient.RunAsync(new StringReader("""{"hook_event_name":"Stop","session_id":"s1","cwd":"/code/shop"}"""), output, info);

            code.Should().Be(0);
            output.ToString().Should().Contain("Yes, rename it");
        }

        File.Exists(info).Should().BeFalse("the host removes its address when it stops");
    }

    [Test]
    public async Task With_no_host_running_the_hook_command_says_nothing()
    {
        var output = new StringWriter();

        var code = await HookClient.RunAsync(new StringReader("""{"hook_event_name":"Stop","session_id":"s1"}"""), output, Path.Combine(Path.GetTempPath(), "no-such-hooks.json"));

        code.Should().Be(0);
        output.ToString().Should().BeEmpty();
    }

    [Test]
    public void The_hooks_go_in_beside_the_ones_already_there_and_come_out_cleanly()
    {
        var path = Path.Combine(Path.GetTempPath(), $"settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, """
            { "model": "opus", "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "notify-send done" } ] } ] } }
            """);
        try
        {
            var command = HookInstaller.CommandFor(@"C:\Apps\Deck\XtremeAgentDeck.exe");
            HookInstaller.Install(path, command);
            HookInstaller.Install(path, command); // Twice is the same as once.

            HookInstaller.IsInstalled(path).Should().BeTrue();
            var root = JsonNode.Parse(File.ReadAllText(path))!;
            root["model"]!.GetValue<string>().Should().Be("opus");
            root["hooks"]!["Stop"]!.AsArray().Should().HaveCount(2);
            root["hooks"]!["PermissionRequest"]![0]!["matcher"]!.GetValue<string>().Should().Be("*");
            File.Exists(path + ".before-agent-deck").Should().BeTrue();

            HookInstaller.Uninstall(path);

            HookInstaller.IsInstalled(path).Should().BeFalse();
            var after = JsonNode.Parse(File.ReadAllText(path))!;
            after["hooks"]!["Stop"]!.AsArray().Should().ContainSingle();
            after["hooks"]!["PreToolUse"].Should().BeNull();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".before-agent-deck");
        }
    }

    [Test]
    public void Resuming_a_session_passes_its_id_and_the_reply()
    {
        var info = new ClaudeCodeLauncher("claude").StartInfo("/code/shop", "Use \"Postgres\"", resume: "s1");

        var all = info.ArgumentList.Count > 0 ? string.Join(" ", info.ArgumentList) : info.Arguments;
        all.Should().Contain("--resume").And.Contain("s1").And.Contain("Postgres");
    }

    [Test]
    public async Task A_reply_reaches_a_session_waiting_in_away_mode()
    {
        var broker = new HookBroker(TimeProvider.System) { Away = true };
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1"));

        var result = await control.ReplyAsync(Card("s1", SessionStatus.NeedsYou) with { ProcessId = 42 }, "Go ahead", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        (await stop).Should().Contain("Go ahead");
    }

    [Test]
    public async Task A_reply_to_a_session_idle_in_its_window_explains_what_to_do()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));

        var result = await control.ReplyAsync(Card("s1", SessionStatus.NeedsYou) with { ProcessId = 42 }, "Go ahead", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("hooks");
    }

    [Test]
    public async Task A_reply_to_an_ended_session_whose_folder_is_gone_fails_plainly()
    {
        var control = new ClaudeCodeControl(new HookBroker(TimeProvider.System), new ClaudeCodeLauncher(), new FakeProcesses());

        var result = await control.ReplyAsync(Card("s1", SessionStatus.ReadyToReview) with { Folder = "/no/such/folder" }, "More tests", CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Contain("isn't on the desktop");
    }

    [TestCase(SessionStatus.NeedsYou, 42, TestName = "A_reply_that_failed_is_not_given_to_the_session_later(idle in its window)")]
    [TestCase(SessionStatus.ReadyToReview, 0, TestName = "A_reply_that_failed_is_not_given_to_the_session_later(ended, its folder gone)")]
    public async Task A_reply_that_failed_is_not_given_to_the_session_later(SessionStatus status, int pid)
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));
        var card = Card("s1", status) with { ProcessId = pid, Folder = "/no/such/folder" };
        (await control.ReplyAsync(card, "Go ahead", CancellationToken.None)).Succeeded.Should().BeFalse();

        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty("you were told it wasn't sent");
    }

    [Test]
    public async Task A_reply_tried_again_once_the_session_waits_arrives_once()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));
        var card = Card("s1", SessionStatus.NeedsYou) with { ProcessId = 42 };
        (await control.ReplyAsync(card, "Go ahead", CancellationToken.None)).Succeeded.Should().BeFalse();
        broker.Away = true;
        var stop = broker.HandleAsync(Stop(), CancellationToken.None);
        await WaitUntil(() => broker.IsWaiting("s1") || stop.IsCompleted);

        (await control.ReplyAsync(card, "Go ahead", CancellationToken.None)).Succeeded.Should().BeTrue();

        (await stop).Should().Contain("Go ahead");
        broker.Away = false;
        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty("it has the answer already");
    }

    [Test]
    public async Task A_reply_to_a_working_session_is_queued_and_given_at_its_stop()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));

        var result = await control.ReplyAsync(Card("s1", SessionStatus.Working) with { ProcessId = 42 }, "Then the docs", CancellationToken.None);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().StartWith("Queued");
        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().Contain("Then the docs");
    }

    [Test]
    public async Task A_new_direction_that_failed_is_not_given_to_the_session_later()
    {
        var broker = new HookBroker(TimeProvider.System);
        var control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new FakeProcesses(running: [42]));
        var card = Card("s1", SessionStatus.Working) with { ProcessId = 42 };
        (await control.SteerAsync(card, "Do the docs instead", CancellationToken.None)).Succeeded.Should().BeFalse("no hook has called yet");

        (await broker.HandleAsync(Stop(), CancellationToken.None)).Should().BeEmpty();
    }

    [Test]
    public async Task A_companion_answers_a_sample_session_and_reads_the_reply_in_its_details()
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var engine = new HostEngine(samples, new FakeStarter(), new SampleAgentControl(samples, time));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        _ = engine.RunAsync(cts.Token);
        await WaitUntil(() => engine.Cards.Count > 0);
        var phone = new DeviceRef("p", "Phone");

        var result = await engine.ExecuteAsync(phone, new ReplyCommand("s2", "Use the security tool"), cts.Token);
        await WaitUntil(() => engine.Cards.Single(c => c.Id == "s2").Status == SessionStatus.Working);
        var details = await engine.GetDetailsAsync(phone, "s2", cts.Token);

        result.Succeeded.Should().BeTrue();
        details!.Messages.First().Text.Should().Contain("Carrying on");
        details.Messages[1].Text.Should().Be("Use the security tool");
        details.Messages[1].Role.Should().Be(MessageRole.You);
        await cts.CancelAsync();
    }

    [Test]
    public async Task Away_mode_is_shown_to_every_companion()
    {
        var time = new ManualTime();
        var samples = new SampleSessionSource(time);
        var engine = new HostEngine(samples, new FakeStarter(), new SampleAgentControl(samples, time));
        engine.Publish(await samples.GetSessionsAsync(CancellationToken.None));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var board = new LinkedSessionSource(new LocalHostLink(engine));
        var statuses = new List<HostStatus>();
        board.StatusChanged += (_, s) => statuses.Add(s);
        var watching = Task.Run(async () =>
        {
            await foreach (var _ in board.WatchAsync(cts.Token))
            {
            }
        });
        await WaitUntil(() => statuses.Count > 0);

        await engine.ExecuteAsync(DeviceRef.ThisDesktop, new AwayCommand(true), cts.Token);
        await WaitUntil(() => statuses.Any(s => s.Away));

        board.Status.Away.Should().BeTrue();
        await cts.CancelAsync();
        await FluentActions.Awaiting(() => watching).Should().ThrowAsync<OperationCanceledException>();
    }

    internal static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(25);
        }

        condition().Should().BeTrue();
    }

    internal sealed class FakeProcesses(params int[] running) : IProcessControl
    {
        private readonly HashSet<int> _running = [.. running];

        public List<int> Stopped { get; } = [];

        public bool IsRunning(int pid) => _running.Contains(pid);

        public bool Stop(int pid)
        {
            Stopped.Add(pid);
            return _running.Remove(pid);
        }
    }
}
