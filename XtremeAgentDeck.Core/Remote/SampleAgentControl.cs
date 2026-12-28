using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Make-believe agents for the sample sessions: a reply, a new direction or a stop changes the sample card and its
/// conversation the way a real agent's would, so the companion can be shown without running any agent.
/// </summary>
public sealed class SampleAgentControl(SampleSessionSource samples, TimeProvider time) : IAgentControl
{
    private bool _away;

    public bool IsAway => _away;

    public bool CanAnswer => true;

    public event EventHandler? StatusChanged;

    public ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct)
    {
        _away = on;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return Ok(on ? "Away mode is on: a session that stops waits for your answer from here." : "Away mode is off: sessions wait at the desktop again.");
    }

    public ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct)
    {
        samples.Say(session.Id, MessageRole.You, text);
        samples.Say(session.Id, MessageRole.Agent, "Thanks, that settles it. Carrying on.");
        samples.Change(session.Id, card => card with
        {
            Status = SessionStatus.Working,
            Wait = WaitKind.None,
            Detail = "Working on your answer",
            LastActivity = time.GetUtcNow(),
        });
        return Ok("Sent: the agent carries on with your answer.");
    }

    public ValueTask<CommandResult> SteerAsync(SessionCard session, string text, CancellationToken ct)
    {
        samples.Say(session.Id, MessageRole.You, text);
        samples.Say(session.Id, MessageRole.Agent, "Understood, changing course.");
        samples.Change(session.Id, card => card with
        {
            Status = SessionStatus.Working,
            Wait = WaitKind.None,
            Detail = $"Changing course: {text}",
            LastActivity = time.GetUtcNow(),
        });
        return Ok("Sent: the agent carries on with your new direction.");
    }

    public ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct)
    {
        if (session.Status != SessionStatus.Working)
        {
            return Failed("That session isn't running.");
        }

        Stop(session.Id);
        return Ok("Stopped the session.");
    }

    public ValueTask<CommandResult> StopAllAsync(IReadOnlyList<SessionCard> running, CancellationToken ct)
    {
        var working = running.Where(s => s.Status == SessionStatus.Working || s.Wait is WaitKind.Permission or WaitKind.Question).ToList();
        foreach (var session in working)
        {
            Stop(session.Id);
        }

        _away = false;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return Ok(working.Count == 0 ? "No agent was running." : $"Stopped all {working.Count} running agents.");
    }

    private void Stop(string id)
    {
        samples.Say(id, MessageRole.Agent, "Stopped.");
        samples.Change(id, card => card with
        {
            Status = SessionStatus.NeedsYou,
            Wait = WaitKind.TurnEnded,
            Detail = "Stopped by you",
            LastActivity = time.GetUtcNow(),
        });
    }

    private static ValueTask<CommandResult> Ok(string message) => ValueTask.FromResult(CommandResult.Ok(message));

    private static ValueTask<CommandResult> Failed(string message) => ValueTask.FromResult(CommandResult.Failed(message));
}
