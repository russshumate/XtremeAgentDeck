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

    /// <summary>
    /// Why the session can't be opened in the agent tool's app, known before trying; null when it may be tried. A
    /// menu shows the choice greyed out with this reason instead of letting it fail.
    /// </summary>
    string? CannotOpen(SessionCard session) => IsSupported ? null : NoSessionOpener.Reason;
}

/// <summary>Runs a program to its end, for the opener; a fake stands in for it in tests.</summary>
public interface IProcessRunner
{
    /// <summary>
    /// Runs it and returns its exit code and what it wrote; null when it couldn't be started. The exit code is
    /// <see cref="TerminalProcessRunner.StillRunning"/> when it hadn't ended in the time allowed.
    /// </summary>
    Task<(int ExitCode, string Output)?> RunAsync(ProcessStartInfo start, TimeSpan timeout, CancellationToken ct);
}

/// <summary>
/// Opens Claude Code sessions in Claude Desktop, ready to type. A session Claude Desktop has open now is shown with
/// Claude Desktop's own link for it (<c>claude://code/continue?session=local_…</c>). Any other is handed to Claude
/// Desktop with <c>claude --desktop --resume &lt;id&gt;</c>, from its folder; the command only does this from a
/// terminal, so the real runner (<see cref="TerminalProcessRunner"/>) gives it a hidden one. A session that still runs
/// in a terminal stays there; and an ended one Claude Desktop can't take is offered a terminal instead.
/// </summary>
/// <param name="openLink">Opens a link with the app registered for it; false when it couldn't. The system's by default.</param>
public sealed partial class ClaudeDesktopOpener(IProcessRunner runner, ClaudeCodeLauncher launcher, string command = "claude", Func<string, bool>? openLink = null) : ISessionOpener
{
    private readonly Func<string, bool> _openLink = openLink ?? OpenWithSystem;

    /// <summary>What Claude Code records for a session started in Claude Desktop.</summary>
    public const string DesktopOrigin = SessionCard.DesktopOrigin;

    public bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>Claude Desktop's id for a session it has open now, from the session's live entry; blank otherwise.</summary>
    public static string DesktopSessionIdOf(LiveSession? live) =>
        live is { Entrypoint: DesktopOrigin, HostSessionId: { } id } && DesktopSessionIdPattern().IsMatch(id) ? id : "";

    /// <summary>Claude Desktop's link that brings up a session it has open, ready to type.</summary>
    public static string DesktopLink(string desktopSessionId) => "claude://code/continue?session=" + Uri.EscapeDataString(desktopSessionId);

    [System.Text.RegularExpressions.GeneratedRegex("^local_[A-Za-z0-9-]{1,100}$")]
    private static partial System.Text.RegularExpressions.Regex DesktopSessionIdPattern();

    /// <summary>
    /// Why the session can't be opened in Claude Desktop, or null when it can: it needs a folder, and a session
    /// still running in a terminal can't be moved while it runs.
    /// </summary>
    public static string? Refusal(SessionCard session) =>
        session.Agent != SessionRules.AgentName ? $"{session.Agent} sessions can't be opened in Claude Desktop."
        : session.Folder.Length == 0 && session.DesktopSessionId.Length == 0 ? "This session has no folder to open it from."
        : session.DesktopSessionId.Length > 0 ? null
        : session.ProcessId > 0 && session.Origin != DesktopOrigin ? "It is running in a terminal now. Switch to that window, or open it here once it ends."
        : null;

    public string? CannotOpen(SessionCard session) => Refusal(session);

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

        if (session.DesktopSessionId.Length > 0)
        {
            // Claude Desktop has it open: its own link shows it. Whether the window came up can't be seen from here.
            return _openLink(DesktopLink(session.DesktopSessionId))
                ? new OpenResult(true, $"Asked Claude Desktop to show \u201C{session.Title}\u201D.")
                : new OpenResult(false, "Couldn't open Claude Desktop's link for this session. Is Claude Desktop installed?");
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

        if (run.Value.ExitCode == TerminalProcessRunner.StillRunning)
        {
            return new OpenResult(false,
                "Claude Code didn't finish opening it in Claude Desktop in time." + (session.ProcessId <= 0 ? " If it isn't there, it can be picked up in a terminal instead." : ""),
                OffersTerminal: session.ProcessId <= 0);
        }

        // A session still running somewhere stays there: a terminal would open the same conversation twice.
        var said = run.Value.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        var ended = session.ProcessId <= 0;
        return new OpenResult(false,
            "Claude Desktop couldn't open it" + (said.Length > 0 ? $": {said}" : ".") + (ended ? " It can be picked up in a terminal instead." : ""),
            OffersTerminal: ended);
    }

    private static bool OpenWithSystem(string link)
    {
        try
        {
            using var _ = Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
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
    public const string Reason = "Sessions open on the desktop that runs them.";

    public bool IsSupported => false;

    public string? CannotOpen(SessionCard session) => Reason;

    public ValueTask<OpenResult> OpenAsync(SessionCard session, CancellationToken ct) =>
        ValueTask.FromResult(new OpenResult(false, Reason));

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
