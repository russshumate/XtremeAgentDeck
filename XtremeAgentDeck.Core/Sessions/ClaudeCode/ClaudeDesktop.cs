using System.Diagnostics;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>How opening a session went, and whether a terminal is the way left.</summary>
/// <param name="OffersTerminal">True when the session can be picked up in a terminal instead.</param>
public sealed record OpenResult(bool Succeeded, string Message, bool OffersTerminal = false);

/// <summary>Opens a session in the agent tool's own app, ready to type, or picks it up again in a terminal.</summary>
public interface ISessionOpener
{
    /// <summary>True where sessions can be opened from the board (the desktop that runs them).</summary>
    bool IsSupported { get; }

    /// <summary>Brings the session up in the agent tool's app. Should not throw: the result says how it went.</summary>
    ValueTask<OpenResult> OpenAsync(SessionCard session, CancellationToken ct);

    /// <summary>Picks the session up again in a terminal window.</summary>
    ValueTask<OpenResult> ResumeInTerminalAsync(SessionCard session, CancellationToken ct);
}

/// <summary>Runs a program to its end, for the opener; a fake stands in for it in tests.</summary>
public interface IProcessRunner
{
    /// <summary>Runs it and returns its exit code and what it wrote; null when it couldn't be started.</summary>
    Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct);
}

/// <summary>Runs programs for real, with no window of their own.</summary>
public sealed class SystemProcessRunner : IProcessRunner
{
    public async Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Still running after the time allowed: it opened what it was asked to, and stays.
                return (0, "");
            }

            // A program it started (Claude Desktop) can keep the output pipes open after it ends: read what is
            // there for a moment, then go on without the rest.
            var said = "";
            try
            {
                await Task.WhenAll(output, error).WaitAsync(TimeSpan.FromSeconds(2), ct);
                said = (output.Result + "\n" + error.Result).Trim();
            }
            catch (Exception e) when (e is TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                limit.Cancel();
            }

            return (process.ExitCode, said);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// Opens Claude Code sessions in Claude Desktop with <c>claude --desktop --resume &lt;id&gt;</c>, from the session's
/// folder: Claude Desktop comes up with the session, ready to type, whether it ended or not. A session that still
/// runs in a terminal stays there; and one Claude Desktop can't take is offered a terminal instead.
/// </summary>
public sealed class ClaudeDesktopOpener(IProcessRunner runner, ClaudeCodeLauncher launcher, string command = "claude") : ISessionOpener
{
    /// <summary>What Claude Code records for a session started in Claude Desktop.</summary>
    public const string DesktopOrigin = "claude-desktop";

    public bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>
    /// Why the session can't be opened in Claude Desktop, or null when it can: it needs a folder, and a session
    /// still running in a terminal can't be moved while it runs.
    /// </summary>
    public static string? Refusal(SessionCard session) =>
        session.Agent != SessionRules.AgentName ? $"{session.Agent} sessions can't be opened in Claude Desktop."
        : session.Folder.Length == 0 ? "This session has no folder to open it from."
        : session.ProcessId > 0 && session.Origin != DesktopOrigin ? "It is running in a terminal now. Switch to that window, or open it here once it ends."
        : null;

    /// <summary>The command that opens the session in Claude Desktop.</summary>
    public ProcessStartInfo DesktopStartInfo(SessionCard session)
    {
        var start = new ProcessStartInfo(ClaudeCodeLauncher.FindOnPath(command) ?? command) { WorkingDirectory = session.Folder };
        start.ArgumentList.Add("--desktop");
        start.ArgumentList.Add("--resume");
        start.ArgumentList.Add(session.Id);
        return start;
    }

    public async ValueTask<OpenResult> OpenAsync(SessionCard session, CancellationToken ct)
    {
        if (Refusal(session) is { } why)
        {
            return new OpenResult(false, why);
        }

        if (!Directory.Exists(session.Folder))
        {
            return new OpenResult(false, "Its folder is gone, so it can't be opened again.");
        }

        var run = await runner.RunAsync(DesktopStartInfo(session), TimeSpan.FromSeconds(30), ct);
        if (run is null)
        {
            return new OpenResult(false, $"Couldn't run {command}. Is Claude Code installed and on the PATH?");
        }

        if (run.Value.ExitCode == 0)
        {
            return new OpenResult(true, $"Opened \u201C{session.Title}\u201D in Claude Desktop.");
        }

        var said = run.Value.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return new OpenResult(false,
            "Claude Desktop couldn't open it" + (said.Length > 0 ? $": {said}" : ".") + " It can be picked up in a terminal instead.",
            OffersTerminal: true);
    }

    public ValueTask<OpenResult> ResumeInTerminalAsync(SessionCard session, CancellationToken ct)
    {
        if (session.Folder.Length == 0 || !Directory.Exists(session.Folder))
        {
            return ValueTask.FromResult(new OpenResult(false, "Its folder is gone, so it can't be picked up again."));
        }

        return ValueTask.FromResult(launcher.Resume(session.Folder, session.Id) is { } problem
            ? new OpenResult(false, $"Couldn't open a terminal: {problem}.")
            : new OpenResult(true, $"Picked \u201C{session.Title}\u201D up again in a terminal."));
    }
}

/// <summary>Where sessions can't be opened from the board: a companion, away from the desktop that runs them.</summary>
public sealed class NoSessionOpener : ISessionOpener
{
    public bool IsSupported => false;

    public ValueTask<OpenResult> OpenAsync(SessionCard session, CancellationToken ct) =>
        ValueTask.FromResult(new OpenResult(false, "Sessions open on the desktop that runs them."));

    public ValueTask<OpenResult> ResumeInTerminalAsync(SessionCard session, CancellationToken ct) => OpenAsync(session, ct);
}

/// <summary>For the sample sessions: says what would happen, and runs nothing.</summary>
public sealed class SampleSessionOpener : ISessionOpener
{
    public bool IsSupported => true;

    public ValueTask<OpenResult> OpenAsync(SessionCard session, CancellationToken ct) =>
        ValueTask.FromResult(session.Status == SessionStatus.ReadyToArchive
            ? new OpenResult(false, "Claude Desktop doesn't have this sample session. It can be picked up in a terminal instead.", OffersTerminal: true)
            : new OpenResult(true, $"Opened \u201C{session.Title}\u201D in Claude Desktop (sample: nothing was started)."));

    public ValueTask<OpenResult> ResumeInTerminalAsync(SessionCard session, CancellationToken ct) =>
        ValueTask.FromResult(new OpenResult(true, $"Picked \u201C{session.Title}\u201D up again in a terminal (sample: nothing was started)."));
}
