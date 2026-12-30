using System.Diagnostics;

namespace XtremeAgentDeck.Tests;

/// <summary>
/// How the opener really starts <c>claude --desktop</c>: in a terminal of its own, since the command refuses to run
/// with its output in a pipe. These start real programs rather than the fake runner the opener tests use.
/// </summary>
public class TerminalProcessRunnerTests
{
    /// <summary>A program that says whether its input and output are a terminal, then ends with code 3.</summary>
    private static ProcessStartInfo TerminalProbe()
    {
        if (OperatingSystem.IsWindows())
        {
            var probe = new ProcessStartInfo("powershell.exe");
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                         "if ([Console]::IsOutputRedirected -or [Console]::IsInputRedirected) { 'in a pipe' } else { 'in a terminal' }; exit 3" })
            {
                probe.ArgumentList.Add(arg);
            }

            return probe;
        }

        var sh = new ProcessStartInfo("/bin/sh");
        sh.ArgumentList.Add("-c");
        sh.ArgumentList.Add("if [ -t 0 ] && [ -t 1 ]; then echo 'in a terminal'; else echo 'in a pipe'; fi; exit 3");
        return sh;
    }

    [Test]
    public async Task The_program_runs_in_a_terminal_and_its_words_and_exit_code_come_back()
    {
        var run = await new TerminalProcessRunner().RunAsync(TerminalProbe(), TimeSpan.FromSeconds(60), CancellationToken.None);

        run.Should().NotBeNull();
        run!.Value.Output.Should().Contain("in a terminal").And.NotContain("in a pipe");
        run.Value.ExitCode.Should().Be(3);
    }

    [Test]
    public async Task It_runs_in_the_folder_it_is_given()
    {
        var folder = Directory.CreateTempSubdirectory("agentdeck-folder-").FullName;
        try
        {
            ProcessStartInfo start;
            if (OperatingSystem.IsWindows())
            {
                start = new ProcessStartInfo("powershell.exe") { WorkingDirectory = folder };
                foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "(Get-Location).Path" })
                {
                    start.ArgumentList.Add(arg);
                }
            }
            else
            {
                start = new ProcessStartInfo("/bin/sh") { WorkingDirectory = folder };
                start.ArgumentList.Add("-c");
                start.ArgumentList.Add("pwd");
            }

            var run = await new TerminalProcessRunner().RunAsync(start, TimeSpan.FromSeconds(60), CancellationToken.None);

            run!.Value.ExitCode.Should().Be(0);
            run.Value.Output.Replace("\n", "").Should().Contain(Path.GetFileName(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    public async Task A_program_that_is_not_there_cant_be_started()
    {
        var missing = Path.Combine(Path.GetTempPath(), "agentdeck-missing-" + Guid.NewGuid().ToString("N") + (OperatingSystem.IsWindows() ? ".exe" : ""));

        var run = await new TerminalProcessRunner().RunAsync(new ProcessStartInfo(missing), TimeSpan.FromSeconds(30), CancellationToken.None);

        if (OperatingSystem.IsWindows())
        {
            run.Should().BeNull();
        }
        else
        {
            // Under script the shell says it couldn't find it, and ends with an error.
            run!.Value.ExitCode.Should().NotBe(0);
        }
    }

    [Test]
    public async Task A_program_still_running_after_the_time_allowed_is_reported_as_such()
    {
        ProcessStartInfo start;
        if (OperatingSystem.IsWindows())
        {
            start = new ProcessStartInfo("powershell.exe");
            foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" })
            {
                start.ArgumentList.Add(arg);
            }
        }
        else
        {
            start = new ProcessStartInfo("/bin/sh");
            start.ArgumentList.Add("-c");
            start.ArgumentList.Add("sleep 30");
        }

        var run = await new TerminalProcessRunner().RunAsync(start, TimeSpan.FromSeconds(2), CancellationToken.None);

        run!.Value.ExitCode.Should().Be(TerminalProcessRunner.StillRunning);
    }

    [Test]
    public void On_linux_script_gets_the_command_as_one_quoted_line()
    {
        var start = new ProcessStartInfo("/opt/claude code/claude") { WorkingDirectory = "/work" };
        start.ArgumentList.Add("--desktop");
        start.ArgumentList.Add("--resume");
        start.ArgumentList.Add("it's");

        var wrapped = TerminalProcessRunner.UnderScript(start, "/usr/bin/script");

        wrapped.FileName.Should().Be("/usr/bin/script");
        wrapped.WorkingDirectory.Should().Be("/work");
        if (OperatingSystem.IsMacOS())
        {
            wrapped.ArgumentList.Should().Equal("-q", "/dev/null", "/opt/claude code/claude", "--desktop", "--resume", "it's");
        }
        else
        {
            wrapped.ArgumentList.Should().Equal("-q", "-e", "-c", "'/opt/claude code/claude' '--desktop' '--resume' 'it'\\''s'", "/dev/null");
        }

        TerminalProcessRunner.UnderScript(start, null).Should().BeSameAs(start, "with no script it runs the program as it is");
    }

    [Test]
    public void What_a_terminal_shows_comes_back_as_plain_text()
    {
        TerminalProcessRunner.PlainText("\u001b[?25l\u001b]0;claude\u0007\u001b[31mNo conversation found\u001b[0m\r\n\u001b[2Kdone\r\n")
            .Should().Be("No conversation found\ndone");
    }

    [Test]
    public async Task The_opener_reports_a_run_that_did_not_finish_without_claiming_it_opened()
    {
        var runner = new StillRunningRunner();
        var card = new SessionCard("6f1c0d2e-0000-4000-8000-000000000001", "Delivery dates", "shop", "main", "Claude Code",
            SessionStatus.ReadyToReview, "", DateTimeOffset.Now) { Folder = Path.GetTempPath(), Origin = ClaudeDesktopOpener.DesktopOrigin };

        var result = await new ClaudeDesktopOpener(runner, new ClaudeCodeLauncher()).OpenAsync(card, CancellationToken.None);

        result.Succeeded.Should().BeFalse();
        result.OffersTerminal.Should().BeTrue();
        result.Message.Should().StartWith("Claude Code didn't finish opening it");
    }

    private sealed class StillRunningRunner : IProcessRunner
    {
        public Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct) =>
            Task.FromResult<(int, string)?>((TerminalProcessRunner.StillRunning, ""));
    }
}
