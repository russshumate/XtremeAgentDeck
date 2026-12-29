using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions;

/// <summary>
/// Starts make-believe sessions on the sample host: a new card appears in Working, the way a real agent's would,
/// and nothing touches a repository. An unattended task (one asked to end with a report) plays out on its own:
/// after a moment it finishes ready to ship.
/// </summary>
public sealed class SampleSessionStarter(SampleSessionSource samples, TimeProvider time) : ISessionStarter
{
    private int _count;

    /// <summary>How long a sample unattended session works before it reports.</summary>
    public TimeSpan WorksFor { get; init; } = TimeSpan.FromSeconds(8);

    public bool IsSupported => true;

    /// <summary>Raised when a sample agent stops to ask for something, or finishes.</summary>
    public event EventHandler? Changed;

    public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Repository) || string.IsNullOrWhiteSpace(request.Task))
        {
            return ValueTask.FromResult(NewSessionResult.Failed(string.IsNullOrWhiteSpace(request.Task) ? "Describe the task." : "Pick a repository."));
        }

        var n = Interlocked.Increment(ref _count);
        var branch = string.IsNullOrWhiteSpace(request.Branch) ? Worktrees.BranchFor(request.Task) : request.Branch.Trim();
        var repository = request.Repository.Trim().TrimEnd('/', '\\');
        var project = repository.Split('/', '\\')[^1];
        var folder = $"{repository}/.claude/worktrees/{branch.Split('/')[^1]}";
        var id = $"started-{n}";
        var title = WorkLink.TitleOf(request.Task);
        samples.Add(new SessionCard(id, title, project, branch, "Claude Code", SessionStatus.Working, "Reading the task", time.GetUtcNow())
        {
            Folder = folder,
            FirstPrompt = request.Task,
        });

        if (request.ReadOnly)
        {
            _ = Task.Delay(WorksFor, time).ContinueWith(_ => Summarize(id), TaskScheduler.Default);
        }
        else if (request.Task.Contains(WorkReports.Instructions, StringComparison.Ordinal))
        {
            _ = Task.Delay(WorksFor, time).ContinueWith(_ => AskToPush(id, branch), TaskScheduler.Default);
        }

        return ValueTask.FromResult(new NewSessionResult(true, $"Started on {branch} in {folder}", folder, branch));
    }

    /// <summary>The sample agent made its change and wants to push it: a step it never takes without you.</summary>
    private void AskToPush(string id, string branch)
    {
        samples.Say(id, MessageRole.Agent, "The change is made and the tests pass. Pushing the branch next.");
        samples.Change(id, card => card with
        {
            Status = SessionStatus.NeedsYou,
            Wait = WaitKind.Permission,
            Detail = $"Permission: Bash · git push -u origin {branch}",
            LastActivity = time.GetUtcNow(),
        });
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>True for a session this starter made: a sample agent that finishes when its push is decided.</summary>
    public static bool IsStarted(string id) => id.StartsWith("started-", StringComparison.Ordinal);

    /// <summary>The sample agent ends its turn with a report, as an unattended session is asked to.</summary>
    public void Finish(string id, bool pushed = true)
    {
        if (!pushed)
        {
            samples.Say(id, MessageRole.Agent, "The change is committed on its branch, not pushed.\n\nReport: blocked: you said no to the push");
            samples.Change(id, card => card with
            {
                Status = SessionStatus.ReadyToReview,
                Wait = WaitKind.None,
                Detail = "The change is committed on its branch, not pushed.",
                Report = WorkReport.Blocked,
                ReportNote = "you said no to the push",
                LastActivity = time.GetUtcNow(),
            });
            return;
        }

        samples.Say(id, MessageRole.Agent, "Pushed. The change is ready for a review.\n\nReport: ready to ship");
        samples.Change(id, card => card with
        {
            Status = SessionStatus.ReadyToReview,
            Wait = WaitKind.None,
            Detail = "The change is made, the tests pass and the branch is pushed.",
            Report = WorkReport.ReadyToShip,
            LastActivity = time.GetUtcNow(),
        });
    }

    /// <summary>The sample agent writes its summary and next step, then waits for your go-ahead.</summary>
    private void Summarize(string id)
    {
        const string summary = "It asks for every permission prompt in one list on the phone. It lands in the approvals inbox and the "
            + "notification code; the risk is ranking two at once. Next step: reuse the inbox list at phone width.";
        samples.Say(id, MessageRole.Agent, summary + "\n\nReport: findings");
        samples.Change(id, card => card with
        {
            Status = SessionStatus.NeedsYou,
            Wait = WaitKind.TurnEnded,
            Detail = summary,
            Report = WorkReport.Findings,
            LastActivity = time.GetUtcNow(),
        });
    }
}
