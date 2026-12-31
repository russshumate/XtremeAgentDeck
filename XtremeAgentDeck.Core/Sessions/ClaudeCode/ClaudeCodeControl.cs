using System.Diagnostics;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>Stops an agent's process.</summary>
public interface IProcessControl
{
    bool IsRunning(int pid);

    /// <summary>Stops the process and the processes it started. False when it couldn't (or it isn't an agent).</summary>
    bool Stop(int pid);
}

/// <summary>Stops real processes, and only ones that look like an agent's.</summary>
public sealed class SystemProcessControl : IProcessControl
{
    public bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    public bool Stop(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            // Only an agent's own process: a pid reused by something else is left alone.
            var name = process.ProcessName.ToLowerInvariant();
            if (!(name.Contains("claude") || name is "node" or "bun"))
            {
                return false;
            }

            process.Kill(entireProcessTree: true);
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>
/// Drives Claude Code sessions for the host: replies, steering and approvals go through the deck's hooks
/// (<see cref="HookBroker"/>); a session started in a terminal whose process has ended is resumed with the reply (one
/// that belongs to Claude Desktop never is: it is answered there); interrupting stops the session's process.
/// </summary>
public sealed class ClaudeCodeControl(HookBroker broker, ClaudeCodeLauncher launcher, IProcessControl processes) : IAgentControl
{
    public HookBroker Broker => broker;

    public bool IsAway => broker.Away;

    public bool CanAnswer => broker.HasHeardFromHooks;

    public event EventHandler? StatusChanged
    {
        add => broker.Changed += value;
        remove => broker.Changed -= value;
    }

    public ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct)
    {
        broker.Away = on;
        return ValueTask.FromResult(CommandResult.Ok(on
            ? "Away mode is on: a session that stops waits for your answer from here."
            : "Away mode is off: sessions wait at the desktop again."));
    }

    public IReadOnlyList<Approval> Approvals =>
        [.. broker.Approvals.Select(p => new Approval(p.Id, p.Call.SessionId, "", "", p.Call.ToolName ?? "Tool", p.Call.Request, "", p.AskedAt,
            p.Guard.Length > 0 ? Urgency.High : Urgency.Normal) { Guard = p.Guard })];

    public ValueTask<CommandResult> DecideAsync(string approvalId, bool allow, string? message, CancellationToken ct) =>
        broker.Decide(approvalId, allow, message)
            ? Ok(allow ? "Approved: the agent goes ahead." : "Denied: the agent was told no.")
            : Failed("That decision isn't waiting any more: it was answered at the desktop, or the agent moved on.");

    /// <summary>
    /// Whether a reply reaches the session now: when the hooks hold it for an answer, or it is at work and the hooks give
    /// it the reply at its next stop; or, for a session started in a terminal that has ended, by picking it up again.
    /// One waiting in its own window, or belonging to Claude Desktop and not held by the hooks, can't be reached.
    /// </summary>
    public ReplyReach ReachOf(SessionCard session)
    {
        if (broker.IsWaiting(session.Id))
        {
            return ReplyReach.Delivers;
        }

        // The board shows a process only while it runs.
        if (session.ProcessId > 0)
        {
            return session.Status == SessionStatus.Working && broker.HasHeardFromHooks ? ReplyReach.Delivers : ReplyReach.None;
        }

        return session.BelongsToDesktop || session.Folder.Length == 0 ? ReplyReach.None : ReplyReach.Resumes;
    }

    /// <summary>What a reply that can't reach a Claude Desktop session says.</summary>
    public const string AnswerInDesktop =
        "This session belongs to Claude Desktop, and a reply from here can't reach it now. Open it in Claude Desktop and answer it there.";

    public ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct)
    {
        // Kept for later only when the answer says so: a reply that failed, or that a resumed session already has,
        // must not turn up again at the session's next stop.
        const string Sent = "Sent: the agent carries on with your answer.";
        if (broker.TryReplyNow(session.Id, text))
        {
            return Ok(Sent);
        }

        var running = session.ProcessId > 0 && processes.IsRunning(session.ProcessId);
        if (running && session.Status == SessionStatus.Working)
        {
            return Ok(broker.Reply(session.Id, text) ? Sent : "Queued: the agent gets it when it finishes what it is doing.");
        }

        if (!running)
        {
            // Never picked up in a terminal: the same conversation would be open there and in Claude Desktop.
            if (session.BelongsToDesktop)
            {
                return Failed(AnswerInDesktop);
            }

            if (session.Folder.Length == 0 || !Directory.Exists(session.Folder))
            {
                return Failed("The session's folder isn't on the desktop any more, so it can't be resumed.");
            }

            return launcher.Launch(session.Folder, text, resume: session.Id) is { } error
                ? Failed($"Couldn't resume the session: {error}")
                : Ok("The session was resumed on the desktop with your answer.");
        }

        // Running and waiting at its own window, where the deck can't type for you.
        return Failed(session.BelongsToDesktop ? AnswerInDesktop : broker.HasHeardFromHooks
            ? "This session is waiting in its window on the desktop. Turn on Away mode before you leave, and sessions that stop will wait for your answer here."
            : "This session is waiting in its window on the desktop. Install the deck's hooks (Settings on the desktop) to answer sessions from here.");
    }

    public ValueTask<CommandResult> SteerAsync(SessionCard session, string text, CancellationToken ct) =>
        !broker.HasHeardFromHooks ? Failed("Install the deck's hooks (Settings on the desktop) to steer sessions from here.")
        : broker.Steer(session.Id, text) ? Ok("Sent: the agent carries on with your new direction.")
        : Ok("Queued: the agent gets it at its next step.");

    public ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct)
    {
        if (session.ProcessId <= 0 || !processes.IsRunning(session.ProcessId))
        {
            return Failed("That session isn't running.");
        }

        return processes.Stop(session.ProcessId) ? Ok("Stopped the session.") : Failed("Couldn't stop that session's process.");
    }

    public ValueTask<CommandResult> StopAllAsync(IReadOnlyList<SessionCard> running, CancellationToken ct)
    {
        var live = running.Where(s => s.ProcessId > 0 && processes.IsRunning(s.ProcessId)).ToList();
        var stopped = live.Count(s => processes.Stop(s.ProcessId));
        broker.Away = false;
        return live.Count == 0
            ? Ok("No agent was running.")
            : stopped == live.Count
                ? Ok(stopped == 1 ? "Stopped the one running agent." : $"Stopped all {stopped} running agents.")
                : Failed($"Stopped {stopped} of {live.Count} agents; the others couldn't be stopped.");
    }

    private static ValueTask<CommandResult> Ok(string message) => ValueTask.FromResult(CommandResult.Ok(message));

    private static ValueTask<CommandResult> Failed(string message) => ValueTask.FromResult(CommandResult.Failed(message));
}
