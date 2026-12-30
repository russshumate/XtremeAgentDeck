using System.Diagnostics;

namespace XtremeAgentDeck.Tests;

/// <summary>Opening a session in Claude Desktop from its card, with a terminal for the ones it can't take.</summary>
public class OpenInDesktopTests
{
    private static readonly DateTimeOffset Now = new(2026, 5, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class FakeRunner((int, string)? answer) : IProcessRunner
    {
        public List<ProcessStartInfo> Ran { get; } = [];

        public Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct)
        {
            Ran.Add(start);
            return Task.FromResult<(int, string)?>(answer);
        }
    }

    private static SessionCard Card(string folder, string origin = ClaudeDesktopOpener.DesktopOrigin, int pid = 0) =>
        new("6f1c0d2e-0000-4000-8000-000000000001", "Delivery dates", "shop", "main", "Claude Code", SessionStatus.ReadyToReview, "", Now)
        {
            Folder = folder,
            Origin = origin,
            ProcessId = pid,
        };

    [Test]
    public async Task Opens_an_ended_session_in_claude_desktop_from_its_folder()
    {
        var runner = new FakeRunner((0, ""));
        var folder = Path.GetTempPath();

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(Card(folder, origin: "cli"), CancellationToken.None);

        result.Should().Be(new OpenResult(true, "Opened \u201CDelivery dates\u201D in Claude Desktop."));
        var ran = runner.Ran.Single();
        ran.ArgumentList.Should().Equal("--desktop", "--resume", "6f1c0d2e-0000-4000-8000-000000000001");
        ran.WorkingDirectory.Should().Be(folder);
    }

    [Test]
    public async Task A_session_still_running_in_a_terminal_stays_there()
    {
        var runner = new FakeRunner((0, ""));

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(Card(Path.GetTempPath(), origin: "cli", pid: 4242), CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().StartWith("It is running in a terminal now.");
        result.OffersTerminal.Should().BeFalse();
        runner.Ran.Should().BeEmpty();
    }

    [Test]
    public async Task A_running_claude_desktop_session_opens_there()
    {
        var runner = new FakeRunner((0, ""));

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(Card(Path.GetTempPath(), pid: 4242), CancellationToken.None);

        result.Succeeded.Should().BeTrue();
    }

    [Test]
    public async Task A_session_claude_desktop_has_open_is_shown_with_its_own_link()
    {
        var runner = new FakeRunner((0, ""));
        var opened = new List<string>();
        var card = Card(Path.GetTempPath(), pid: 4242) with { DesktopSessionId = "local_0b1c2d3e-0000-4000-8000-000000000002" };

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher(), openLink: link => { opened.Add(link); return true; })
            .OpenAsync(card, CancellationToken.None);

        result.Should().Be(new OpenResult(true, "Asked Claude Desktop to show \u201CDelivery dates\u201D."));
        opened.Should().Equal("claude://code/continue?session=local_0b1c2d3e-0000-4000-8000-000000000002");
        runner.Ran.Should().BeEmpty("the command refuses a session that is open somewhere");
    }

    [Test]
    public async Task Claude_desktops_id_for_a_session_reaches_the_board_from_the_host()
    {
        // The board gets its cards from the host as they travel, even on the host desktop: without Claude Desktop's
        // id on the way, the opener fell back to the command, which refuses a session that is open somewhere.
        var card = Card(Path.GetTempPath(), pid: 4242) with { DesktopSessionId = "local_0b1c2d3e-0000-4000-8000-000000000002" };
        var sent = new BoardSnapshot(1, [CardData.From(card)]);

        var received = ((BoardSnapshot)ProtocolCodec.DecodeHost(ProtocolCodec.Encode(sent))).Cards.Single().ToCard();

        received.DesktopSessionId.Should().Be("local_0b1c2d3e-0000-4000-8000-000000000002");
        var runner = new FakeRunner((1, "Session is open in another terminal."));
        var opened = new List<string>();
        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher(), openLink: link => { opened.Add(link); return true; })
            .OpenAsync(received, CancellationToken.None);
        result.Succeeded.Should().BeTrue();
        opened.Should().ContainSingle();
        runner.Ran.Should().BeEmpty();
    }

    [Test]
    public async Task A_session_started_in_a_terminal_and_now_open_in_claude_desktop_is_shown_there()
    {
        var card = Card(Path.GetTempPath(), origin: "cli", pid: 4242) with { DesktopSessionId = "local_6f1c0d2e-0000-4000-8000-000000000001" };

        var result = await new ClaudeDesktopOpener(new FakeRunner((0, "")), new ClaudeCodeLauncher(), openLink: _ => true).OpenAsync(card, CancellationToken.None);

        result.Succeeded.Should().BeTrue();
    }

    [Test]
    public async Task With_no_app_for_the_link_it_says_so_and_offers_no_terminal()
    {
        var card = Card(Path.GetTempPath(), pid: 4242) with { DesktopSessionId = "local_x" };

        var result = await new ClaudeDesktopOpener(new FakeRunner((0, "")), new ClaudeCodeLauncher(), openLink: _ => false).OpenAsync(card, CancellationToken.None);

        result.Should().Be(new OpenResult(false, "Couldn't open Claude Desktop's link for this session. Is Claude Desktop installed?"));
    }

    [Test]
    public async Task A_running_session_the_command_refuses_is_not_offered_a_terminal()
    {
        var runner = new FakeRunner((1, "Session 6f1c0d2e is open in another terminal. Run /desktop there instead."));

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(Card(Path.GetTempPath(), pid: 4242), CancellationToken.None);

        result.Should().Be(new OpenResult(false, "Claude Desktop couldn't open it: Session 6f1c0d2e is open in another terminal. Run /desktop there instead."));
    }

    [Test]
    public void Claude_desktops_id_for_a_session_comes_from_its_live_entry()
    {
        ClaudeDesktopOpener.DesktopSessionIdOf(new LiveSession(1, "s", null, null, "idle", "claude-desktop", "local_ab-12")).Should().Be("local_ab-12");
        ClaudeDesktopOpener.DesktopSessionIdOf(new LiveSession(1, "s", null, null, "idle", "cli", "local_ab-12")).Should().BeEmpty();
        ClaudeDesktopOpener.DesktopSessionIdOf(new LiveSession(1, "s", null, null, "idle", "claude-desktop", "local_a&b=c")).Should().BeEmpty();
        ClaudeDesktopOpener.DesktopSessionIdOf(new LiveSession(1, "s", null, null, "idle", "claude-desktop")).Should().BeEmpty();
        ClaudeDesktopOpener.DesktopSessionIdOf(null).Should().BeEmpty();
    }

    [Test]
    public void A_live_entry_says_what_runs_it_and_the_apps_id_for_it()
    {
        var file = Path.Combine(Path.GetTempPath(), $"agentdeck-live-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{"pid":4242,"sessionId":"6f1c","cwd":"/work","status":"idle","entrypoint":"claude-desktop","hostSessionId":"local_6f1c"}""");
        try
        {
            ClaudeCodeSessionSource.ParseLiveSession(file).Should().Be(new LiveSession(4242, "6f1c", "/work", null, "idle", "claude-desktop", "local_6f1c"));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public async Task One_claude_desktop_cant_take_says_why_and_offers_a_terminal()
    {
        var runner = new FakeRunner((1, "Opening an existing session in Desktop needs a Claude subscription.\nMore help: …"));

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(Card(Path.GetTempPath()), CancellationToken.None);

        result.Should().Be(new OpenResult(false,
            "Claude Desktop couldn't open it: Opening an existing session in Desktop needs a Claude subscription. It can be picked up in a terminal instead.",
            OffersTerminal: true));
    }

    [Test]
    public async Task With_no_claude_command_it_says_so()
    {
        var result = await new ClaudeDesktopOpener(new FakeRunner(null), new ClaudeCodeLauncher()).OpenAsync(Card(Path.GetTempPath()), CancellationToken.None);

        result.Message.Should().Be("Couldn't run claude. Is Claude Code installed and on the PATH?");
    }

    [Test]
    public async Task A_session_whose_folder_is_gone_cant_be_opened()
    {
        var runner = new FakeRunner((0, ""));
        var gone = Path.Combine(Path.GetTempPath(), "agentdeck-gone-" + Guid.NewGuid().ToString("N"));

        var opener = new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher());

        (await opener.OpenAsync(Card(gone), CancellationToken.None)).Message.Should().Be("Its folder is gone, so it can't be opened again.");
        (await opener.ResumeInTerminalAsync(Card(gone), CancellationToken.None)).Succeeded.Should().BeFalse();
        runner.Ran.Should().BeEmpty();
    }

    [Test]
    public void A_resume_in_a_terminal_has_no_prompt()
    {
        var start = new ClaudeCodeLauncher("claude-not-on-path").StartInfo(Path.GetTempPath(), null, "abc");

        if (OperatingSystem.IsWindows())
        {
            start.Arguments.Should().Be("\"--resume\" \"abc\"");
        }
        else if (OperatingSystem.IsLinux())
        {
            start.ArgumentList.Should().Equal("-e", "claude-not-on-path", "--resume", "abc");
        }
    }

    [Test]
    public void Reads_where_a_session_was_started()
    {
        var summary = TranscriptReader.Scan(
            ["""{"type":"user","entrypoint":"claude-desktop","message":{"content":"Hi"},"timestamp":"2026-05-01T10:00:00Z"}""",
             """{"type":"user","entrypoint":"cli","message":{"content":"Later"},"timestamp":"2026-05-01T10:01:00Z"}"""],
            new TranscriptSummary { SessionId = "x" }, fromHead: true);

        summary.Entrypoint.Should().Be("claude-desktop", "the first one says where it started");
    }

    [Test]
    public async Task The_sample_opener_runs_nothing_and_offers_a_terminal_for_finished_work()
    {
        var opener = new SampleSessionOpener();

        (await opener.OpenAsync(Card("~") with { Status = SessionStatus.Working }, CancellationToken.None)).Succeeded.Should().BeTrue();
        (await opener.OpenAsync(Card("~") with { Status = SessionStatus.ReadyToArchive }, CancellationToken.None)).OffersTerminal.Should().BeTrue();
    }
}
