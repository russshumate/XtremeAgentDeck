using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>Where a pull request stands.</summary>
public enum PullRequestState
{
    Open,
    Draft,
    Merged,
    Closed,
}

/// <summary>How a pull request's checks stand.</summary>
public enum ChecksState
{
    /// <summary>No checks ran, or none are known.</summary>
    None,

    Running,
    Passed,
    Failed,
}

/// <summary>Where a pull request's review stands.</summary>
public enum ReviewState
{
    None,
    Requested,
    Approved,
    ChangesRequested,
}

/// <summary>A comment on a pull request, for review in the app.</summary>
public sealed record PullRequestComment(string Author, string Body, DateTimeOffset At)
{
    [JsonIgnore]
    public string AtText => At.ToLocalTime().ToString("MMM d, HH:mm");
}

/// <summary>A pull request as the card follows it.</summary>
public sealed record PullRequestInfo(string Repository, int Number, string Url, PullRequestState State)
{
    public ChecksState Checks { get; init; }

    /// <summary>The checks that failed, by name, when some did.</summary>
    public ImmutableList<string> FailedChecks { get; init; } = [];

    public ReviewState Review { get; init; }

    public ImmutableList<PullRequestComment> Comments { get; init; } = [];

    /// <summary>The commit the merge made, when merged: what a deployment ships.</summary>
    public string MergeCommit { get; init; } = "";

    /// <summary>Where the merged change was deployed, when it was ("production"); blank while it isn't.</summary>
    public string DeployedTo { get; init; } = "";

    public DateTimeOffset? DeployedAt { get; init; }

    /// <summary>When it was opened, when the host says.</summary>
    public DateTimeOffset? OpenedAt { get; init; }

    /// <summary>When it was merged, when the host says.</summary>
    public DateTimeOffset? MergedAt { get; init; }
}

/// <summary>
/// How far a session's work has come after the session: its pull request, the checks, the review, the merge, the
/// deployment and its ticket. A card is done when the work is, not when the session ends.
/// </summary>
public sealed record WorkProgress
{
    public PullRequestInfo? PullRequest { get; init; }

    /// <summary>True when the session's ticket is closed in its tracker; null when it has none, or it isn't known.</summary>
    public bool? TicketClosed { get; init; }

    /// <summary>The ticket the card follows, by key.</summary>
    public string TicketKey { get; init; } = "";

    /// <summary>The steps reached, in order, as short words: "PR #12", "checks passed", "approved", "merged".</summary>
    [JsonIgnore]
    public ImmutableList<string> Steps
    {
        get
        {
            var steps = ImmutableList.CreateBuilder<string>();
            if (PullRequest is { } pr)
            {
                steps.Add(pr.State == PullRequestState.Draft ? $"Draft PR #{pr.Number}" : $"PR #{pr.Number}");
                switch (pr.Checks)
                {
                    case ChecksState.Running:
                        steps.Add("checks running");
                        break;
                    case ChecksState.Passed:
                        steps.Add("checks passed");
                        break;
                    case ChecksState.Failed:
                        steps.Add(pr.FailedChecks.IsEmpty ? "checks failed" : $"failed: {string.Join(", ", pr.FailedChecks.Take(2))}");
                        break;
                }

                switch (pr.Review)
                {
                    case ReviewState.Requested:
                        steps.Add("review asked");
                        break;
                    case ReviewState.Approved:
                        steps.Add("approved");
                        break;
                    case ReviewState.ChangesRequested:
                        steps.Add("changes asked");
                        break;
                }

                if (pr.State == PullRequestState.Merged)
                {
                    steps.Add("merged");
                }
                else if (pr.State == PullRequestState.Closed)
                {
                    steps.Add("closed without merging");
                }

                if (pr.DeployedTo.Length > 0)
                {
                    steps.Add($"deployed to {pr.DeployedTo}");
                }
            }

            if (TicketClosed == true)
            {
                steps.Add($"{(TicketKey.Length > 0 ? TicketKey : "ticket")} closed");
            }

            return steps.ToImmutable();
        }
    }

    /// <summary>The steps in one line: "PR #12 · checks passed · approved · merged".</summary>
    [JsonIgnore]
    public string Text => string.Join(" · ", Steps);

    /// <summary>True when the work is done: merged, deployed when the repository deploys, and its ticket closed when it has one.</summary>
    [JsonIgnore]
    public bool IsDone =>
        PullRequest is { State: PullRequestState.Merged } && TicketClosed != false;

    /// <summary>True when something went wrong on the way: checks failed, changes asked, closed without merging.</summary>
    [JsonIgnore]
    public bool NeedsAttention =>
        PullRequest is { } pr && (pr.Checks == ChecksState.Failed || pr.Review == ReviewState.ChangesRequested || pr.State == PullRequestState.Closed);
}

/// <summary>Reads pull requests from where the code lives.</summary>
public interface IPullRequests
{
    /// <summary>The latest pull request from a branch, with its checks, review, comments and deployment; null when there is none.</summary>
    ValueTask<PullRequestInfo?> FindAsync(string repository, string branch, CancellationToken ct);

    /// <summary>Merges a pull request. Never called without your yes in the app.</summary>
    ValueTask<(bool Merged, string Message)> MergeAsync(string repository, int number, CancellationToken ct);
}
