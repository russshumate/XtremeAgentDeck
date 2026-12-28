using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>
/// Follows each finished session's work past the session: its pull request, the checks, the review, the merge, the
/// deployment and its ticket. It reads where the code lives every little while, for the cards that have work out.
/// </summary>
public sealed partial class WorkFollower(IPullRequests pulls, TimeProvider time)
{
    private readonly ConcurrentDictionary<string, WorkProgress> _progress = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string?> _repositories = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _askedAt = new(StringComparer.Ordinal);

    // When following began: what a card's work had reached before then isn't news, unless its session was active since.
    private readonly DateTimeOffset _since = time.GetUtcNow();

    /// <summary>Where pull requests are read, and merged on your yes.</summary>
    public IPullRequests Pulls => pulls;

    /// <summary>The repository ("owner/name") a folder's code lives in, as found; null when it isn't known.</summary>
    public string? RepositoryFor(string folder) => _repositories.GetOrAdd(folder, RepositoryOf);

    /// <summary>The repository ("owner/name") a folder's code lives in; by default from its git remote.</summary>
    public Func<string, string?> RepositoryOf { get; init; } = FromGitRemote;

    /// <summary>Whether a card's ticket is closed, and its key; null when it has none or it isn't known.</summary>
    public Func<SessionCard, (string Key, bool? Closed)?> TicketOf { get; init; } = _ => null;

    /// <summary>How long a card's pull request is kept before it is read again.</summary>
    public TimeSpan ReadEvery { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>The most cards read in one round, so a big board doesn't spend the rate limit at once.</summary>
    public int PerRound { get; init; } = 20;

    /// <summary>Raised when a card's progress changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Raised when work reaches a step the digest tells about: merged, deployed, checks failed, changes asked.</summary>
    public event EventHandler<(SessionCard Card, string Step)>? Reached;

    /// <summary>A card's progress, as last read.</summary>
    public WorkProgress? ProgressOf(string sessionId) => _progress.TryGetValue(sessionId, out var p) ? p : null;

    /// <summary>The cards whose work goes on past the session: ended, on a branch of their own, in a folder.</summary>
    public static bool IsFollowed(SessionCard card) =>
        card.Folder.Length > 0 && !card.IsQueued && card.Branch.Length > 0 && !IsMain(card.Branch)
        && card.Status is SessionStatus.ReadyToReview or SessionStatus.ReadyToArchive or SessionStatus.NeedsYou;

    private static bool IsMain(string branch) => branch is "main" or "master" or "trunk" or "develop" or "HEAD" || branch.StartsWith('(');

    /// <summary>Reads the cards due for a look. Returns true when any card's progress changed.</summary>
    public async ValueTask<bool> FollowAsync(IReadOnlyList<SessionCard> cards, CancellationToken ct, bool force = false)
    {
        var now = time.GetUtcNow();
        var changed = false;
        var due = cards.Where(IsFollowed)
            .Where(c => force || !_askedAt.TryGetValue(c.Id, out var at) || now - at >= ReadEvery)
            .OrderBy(c => _askedAt.TryGetValue(c.Id, out var at) ? at : DateTimeOffset.MinValue)
            .Take(PerRound)
            .ToList();
        foreach (var card in due)
        {
            ct.ThrowIfCancellationRequested();
            _askedAt[card.Id] = now;
            var repository = _repositories.GetOrAdd(card.Folder, RepositoryOf);
            PullRequestInfo? pr = null;
            if (repository is not null)
            {
                try
                {
                    pr = await pulls.FindAsync(repository, card.Branch, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Keep what was known; ask again next round.
                    continue;
                }
            }

            var ticket = TicketOf(card);
            var progress = new WorkProgress { PullRequest = pr, TicketKey = ticket?.Key ?? "", TicketClosed = ticket?.Closed };
            var before = ProgressOf(card.Id);
            if (before != progress && !(before is not null && Same(before, progress)))
            {
                _progress[card.Id] = progress;
                changed = true;
                // The first look at a card whose session was done before following began is where it stands, not news.
                if (before is not null || card.LastActivity >= _since)
                {
                    foreach (var step in NewSteps(before, progress, card.LastActivity >= _since))
                    {
                        Reached?.Invoke(this, (card, step));
                    }
                }
            }
        }

        // Tickets change in their tracker, not where the code lives: a card not due for a read still gets its ticket's state.
        foreach (var card in cards.Where(c => !due.Contains(c) && _progress.ContainsKey(c.Id)))
        {
            var before = _progress[card.Id];
            var ticket = TicketOf(card);
            var progress = before with { TicketKey = ticket?.Key ?? before.TicketKey, TicketClosed = ticket?.Closed ?? before.TicketClosed };
            if (progress.TicketClosed != before.TicketClosed || progress.TicketKey != before.TicketKey)
            {
                _progress[card.Id] = progress;
                changed = true;
                foreach (var step in NewSteps(before, progress, card.LastActivity >= _since))
                {
                    Reached?.Invoke(this, (card, step));
                }
            }
        }

        foreach (var gone in _progress.Keys.Where(id => cards.All(c => c.Id != id)).ToList())
        {
            _progress.TryRemove(gone, out _);
            changed = true;
        }

        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return changed;
    }

    private static bool Same(WorkProgress a, WorkProgress b) =>
        a.Text == b.Text && a.PullRequest?.Url == b.PullRequest?.Url && a.PullRequest?.Comments.Count == b.PullRequest?.Comments.Count;

    /// <summary>The steps worth telling about that the work reached since it was last read.</summary>
    private static IEnumerable<string> NewSteps(WorkProgress? before, WorkProgress now, bool fresh)
    {
        var pr = now.PullRequest;
        var was = before?.PullRequest;
        if (pr is null)
        {
            yield break;
        }

        if (was is null || was.Number != pr.Number)
        {
            yield return $"Opened PR #{pr.Number}.";
        }

        if (pr.Checks == ChecksState.Failed && was?.Checks != ChecksState.Failed)
        {
            yield return $"Checks failed on PR #{pr.Number}{(pr.FailedChecks.IsEmpty ? "" : $": {string.Join(", ", pr.FailedChecks)}")}.";
        }

        if (pr.Review == ReviewState.ChangesRequested && was?.Review != ReviewState.ChangesRequested)
        {
            yield return $"Changes were asked for on PR #{pr.Number}.";
        }

        if (pr.State == PullRequestState.Merged && was?.State != PullRequestState.Merged)
        {
            yield return $"Merged PR #{pr.Number}.";
        }

        if (pr.DeployedTo.Length > 0 && (was?.DeployedTo ?? "").Length == 0)
        {
            yield return $"Deployed to {pr.DeployedTo}.";
        }

        // Closed is news when it was known open, or when it is first known for work that was active lately.
        if (now.TicketClosed == true && now.TicketKey.Length > 0
            && (before?.TicketClosed == false || (before?.TicketClosed is null && fresh)))
        {
            yield return $"{now.TicketKey} was closed.";
        }
    }

    /// <summary>The GitHub repository a folder's origin points at ("owner/name"); null when it isn't one.</summary>
    public static string? FromGitRemote(string folder)
    {
        if (!Directory.Exists(folder) || GitRunner.Run(folder, ["remote", "get-url", "origin"]) is not { Succeeded: true } remote)
        {
            return null;
        }

        return ParseRemote(remote.Output.Trim());
    }

    /// <summary>"owner/name" from a GitHub remote address (https or ssh); null for anything else.</summary>
    public static string? ParseRemote(string url) =>
        GitHubRemote().Match(url) is { Success: true } m ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : null;

    [GeneratedRegex(@"github\.com[:/]+([A-Za-z0-9-]+)/([A-Za-z0-9._-]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubRemote();
}

/// <summary>Made-up pull requests for the sample sessions, for screenshots and demos.</summary>
public sealed class SamplePullRequests(TimeProvider time) : IPullRequests
{
    private readonly ConcurrentDictionary<int, bool> _merged = new();

    public ValueTask<PullRequestInfo?> FindAsync(string repository, string branch, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        PullRequestInfo? pr = branch switch
        {
            "agent/deck-26-ticket-to-work" => new(repository, 26, $"https://github.com/{repository}/pull/26", PullRequestState.Open)
            {
                Checks = ChecksState.Passed,
                Review = ReviewState.Approved,
                Comments = [new("kim-tan", "Looks good. The branch name from the ticket key is a nice touch.", now.AddMinutes(-40))],
            },
            "agent/deck-31-e2e" => new(repository, 31, $"https://github.com/{repository}/pull/31", PullRequestState.Open)
            {
                Checks = ChecksState.Running,
                Review = ReviewState.Requested,
            },
            "agent/deck-33-card-reuse" => new(repository, 33, $"https://github.com/{repository}/pull/33", PullRequestState.Merged)
            {
                Checks = ChecksState.Passed,
                Review = ReviewState.Approved,
                MergeCommit = "3f2a9c1",
                DeployedTo = "production",
                DeployedAt = now.AddHours(-4),
            },
            "agent/deck-35-scopes" => new(repository, 35, $"https://github.com/{repository}/pull/35", PullRequestState.Merged)
            {
                Checks = ChecksState.Passed,
                Review = ReviewState.Approved,
                MergeCommit = "9b81e07",
            },
            _ when branch.StartsWith("agent/deck-6", StringComparison.Ordinal) => new(repository, 60 + branch.Length % 9, $"https://github.com/{repository}/pull/{60 + branch.Length % 9}", PullRequestState.Open)
            {
                Checks = ChecksState.Passed,
                Review = ReviewState.Requested,
            },
            _ => null,
        };

        if (pr is not null && _merged.ContainsKey(pr.Number))
        {
            pr = pr with { State = PullRequestState.Merged, Review = ReviewState.Approved, MergeCommit = "sample" };
        }

        return ValueTask.FromResult(pr);
    }

    public ValueTask<(bool Merged, string Message)> MergeAsync(string repository, int number, CancellationToken ct)
    {
        _merged[number] = true;
        return ValueTask.FromResult((true, $"Merged {repository}#{number} (sample: nothing was merged)."));
    }
}
