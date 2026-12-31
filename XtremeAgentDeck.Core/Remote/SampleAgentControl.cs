using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Make-believe agents for the sample sessions: a reply, a new direction or a stop changes the sample card and its
/// conversation the way a real agent's would, so the companion can be shown without running any agent.
/// </summary>
public sealed class SampleAgentControl(SampleSessionSource samples, TimeProvider time) : IAgentControl
{
    private bool _away;
    private bool _askedAgain;

    /// <summary>How long after its first approval a sample agent asks for the next step, to show a notification in demos.</summary>
    public TimeSpan NextAskAfter { get; init; } = TimeSpan.FromSeconds(4);

    public bool IsAway => _away;

    /// <summary>Says whether a step is one an agent never takes without you ("Push"), for a session; null when it isn't.</summary>
    public Func<SessionCard, string, string, string?>? Guard { get; set; }

    /// <summary>The starter whose sessions finish once their push is decided.</summary>
    public Sessions.SampleSessionStarter? Starter
    {
        get => _starter;
        set
        {
            if (_starter is not null)
            {
                _starter.Changed -= OnStarterChanged;
            }

            _starter = value;
            if (_starter is not null)
            {
                _starter.Changed += OnStarterChanged;
            }
        }
    }

    private Sessions.SampleSessionStarter? _starter;

    // A sample agent asked for something: the inbox has a new decision.
    private void OnStarterChanged(object? sender, EventArgs e) => StatusChanged?.Invoke(this, EventArgs.Empty);

    public bool CanAnswer => true;

    /// <summary>
    /// The sample agents act as if the deck's hooks held each one for an answer, except a session of Claude Desktop's that
    /// has ended: like a real one, it is answered in Claude Desktop.
    /// </summary>
    public ReplyReach ReachOf(SessionCard session) =>
        session.BelongsToDesktop && session.ProcessId <= 0 && session.DesktopSessionId.Length == 0 ? ReplyReach.None : ReplyReach.Delivers;

    public event EventHandler? StatusChanged;

    public ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct)
    {
        _away = on;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return Ok(on ? "Away mode is on: a session that stops waits for your answer from here." : "Away mode is off: sessions wait at the desktop again.");
    }

    /// <summary>A permission prompt for each sample card that waits at one.</summary>
    public IReadOnlyList<Approval> Approvals =>
        [.. samples.GetSessionsAsync(CancellationToken.None).Result
            .Where(c => c.Wait == WaitKind.Permission)
            .Select(c =>
            {
                var (tool, request) = Split(c.Detail);
                var guard = Guard?.Invoke(c, tool, request) ?? "";
                return new Approval($"sample-{c.Id}", c.Id, c.Project, c.Title, tool, request,
                    "The change is ready; the agent wants to run this next.", c.LastActivity, guard.Length > 0 ? Urgency.High : Urgency.Normal) { Guard = guard };
            })];

    public ValueTask<CommandResult> DecideAsync(string approvalId, bool allow, string? message, CancellationToken ct)
    {
        if (Approvals.FirstOrDefault(a => a.Id == approvalId) is not { } approval)
        {
            return Failed("That decision isn't waiting any more.");
        }

        samples.Say(approval.SessionId, MessageRole.You, allow ? $"Approved: {approval.Headline}" : $"Denied: {approval.Headline}{(string.IsNullOrWhiteSpace(message) ? "" : $" ({message})")}");
        if (Starter is { } starter && Sessions.SampleSessionStarter.IsStarted(approval.SessionId))
        {
            // A session a trigger started: it finishes once its push is decided.
            starter.Finish(approval.SessionId, pushed: allow);
            StatusChanged?.Invoke(this, EventArgs.Empty);
            return Ok(allow ? "Approved: the agent goes ahead." : "Denied: the agent was told no.");
        }

        samples.Change(approval.SessionId, card => allow
            ? card with { Status = SessionStatus.Working, Wait = WaitKind.None, Detail = $"Running {approval.Request}", Background = "", LastActivity = time.GetUtcNow() }
            : card with { Wait = WaitKind.TurnEnded, Detail = $"You said no to {approval.Headline}", LastActivity = time.GetUtcNow() });
        StatusChanged?.Invoke(this, EventArgs.Empty);
        if (allow && !_askedAgain)
        {
            // Once, a little later, the agent asks for its next step: a fresh approval, so a demo shows a notification.
            _askedAgain = true;
            _ = Task.Delay(NextAskAfter, time).ContinueWith(_ =>
            {
                samples.Change(approval.SessionId, card => card with
                {
                    Status = SessionStatus.NeedsYou,
                    Wait = WaitKind.Permission,
                    Detail = "Permission: Bash · git commit -am 'Show the feed beside the board'",
                    LastActivity = time.GetUtcNow(),
                });
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }, TaskScheduler.Default);
        }

        return Ok(allow ? "Approved: the agent goes ahead." : "Denied: the agent was told no.");
    }

    private static (string Tool, string Request) Split(string detail)
    {
        var text = detail.StartsWith("Permission: ", StringComparison.Ordinal) ? detail["Permission: ".Length..] : detail;
        var parts = text.Split(" · ", 2);
        return parts.Length == 2 ? (parts[0], parts[1]) : ("Tool", text);
    }

    public ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct)
    {
        if (ReachOf(session) == ReplyReach.None)
        {
            return Failed(Sessions.ClaudeCode.ClaudeCodeControl.AnswerInDesktop);
        }

        samples.Say(session.Id, MessageRole.You, text);
        samples.Say(session.Id, MessageRole.Agent, "Thanks, that settles it. Carrying on.");
        samples.Change(session.Id, card => card with
        {
            Status = SessionStatus.Working,
            Wait = WaitKind.None,
            Detail = "Working on your answer",
            Background = "",
            LastActivity = time.GetUtcNow(),
        });
        StatusChanged?.Invoke(this, EventArgs.Empty);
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
            Background = "",
            LastActivity = time.GetUtcNow(),
        });
        StatusChanged?.Invoke(this, EventArgs.Empty);
        return Ok("Sent: the agent carries on with your new direction.");
    }

    public ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct)
    {
        if (session.Status != SessionStatus.Working)
        {
            return Failed("That session isn't running.");
        }

        Stop(session.Id);
        StatusChanged?.Invoke(this, EventArgs.Empty);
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
            Background = "",
            LastActivity = time.GetUtcNow(),
        });
    }

    private static ValueTask<CommandResult> Ok(string message) => ValueTask.FromResult(CommandResult.Ok(message));

    private static ValueTask<CommandResult> Failed(string message) => ValueTask.FromResult(CommandResult.Failed(message));
}
