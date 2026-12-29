using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>
/// Pull requests read from GitHub with the GitHub connection's token: the pull request from a branch, its checks, its
/// reviews and comments, and where its merge was deployed. Reads only, except <see cref="MergeAsync"/>, which runs only
/// on your yes in the app.
/// </summary>
public sealed class GitHubPullRequests(GitHubConnection connection, GitHubClient client) : IPullRequests
{
    public async ValueTask<PullRequestInfo?> FindAsync(string repository, string branch, CancellationToken ct)
    {
        if (await connection.GetSignInAsync(ct) is not { } signIn || !GitHubSettings.RepositoryName().IsMatch(repository))
        {
            return null;
        }

        var owner = repository.Split('/')[0];
        using var pulls = await client.GetAsync(signIn.Token, $"/repos/{repository}/pulls?head={Uri.EscapeDataString($"{owner}:{branch}")}&state=all&per_page=5", ct);
        if (ReadPull(pulls.RootElement, repository) is not { } pr)
        {
            return null;
        }

        var head = HeadOf(pulls.RootElement);
        if (head.Length > 0)
        {
            using var checks = await client.GetAsync(signIn.Token, $"/repos/{repository}/commits/{head}/check-runs?per_page=100", ct);
            var (state, failed) = ReadChecks(checks.RootElement);
            pr = pr with { Checks = state, FailedChecks = failed };
        }

        using (var reviews = await client.GetAsync(signIn.Token, $"/repos/{repository}/pulls/{pr.Number}/reviews?per_page=100", ct))
        {
            pr = pr with { Review = ReadReview(reviews.RootElement, RequestedOf(pulls.RootElement)) };
        }

        using (var comments = await client.GetAsync(signIn.Token, $"/repos/{repository}/issues/{pr.Number}/comments?per_page=50", ct))
        {
            pr = pr with { Comments = ReadComments(comments.RootElement) };
        }

        if (pr.State == PullRequestState.Merged && pr.MergeCommit.Length > 0)
        {
            using var deployments = await client.GetAsync(signIn.Token, $"/repos/{repository}/deployments?sha={pr.MergeCommit}&per_page=5", ct);
            foreach (var (id, environment) in ReadDeployments(deployments.RootElement))
            {
                using var statuses = await client.GetAsync(signIn.Token, $"/repos/{repository}/deployments/{id}/statuses?per_page=10", ct);
                if (ReadDeployedAt(statuses.RootElement) is { } at)
                {
                    pr = pr with { DeployedTo = environment, DeployedAt = at };
                    break;
                }
            }
        }

        return pr;
    }

    public async ValueTask<(bool Merged, string Message)> MergeAsync(string repository, int number, CancellationToken ct)
    {
        if (await connection.GetSignInAsync(ct) is not { } signIn)
        {
            return (false, "Connect GitHub in Settings to merge from here.");
        }

        try
        {
            await client.MergeAsync(signIn.Token, repository, number, ct);
            return (true, $"Merged {repository}#{number}.");
        }
        catch (GitHubException e)
        {
            return (false, $"GitHub didn't merge it: {e.Message}");
        }
    }

    /// <summary>The newest pull request in a list answer, or null.</summary>
    public static PullRequestInfo? ReadPull(JsonElement root, string repository)
    {
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
        {
            return null;
        }

        var p = root[0];
        if (!p.TryGetProperty("number", out var n) || !n.TryGetInt32(out var number))
        {
            return null;
        }

        var merged = p.TryGetProperty("merged_at", out var m) && m.ValueKind == JsonValueKind.String;
        var draft = p.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True;
        var state = merged ? PullRequestState.Merged
            : Text(p, "state") == "closed" ? PullRequestState.Closed
            : draft ? PullRequestState.Draft
            : PullRequestState.Open;
        return new PullRequestInfo(repository, number, Text(p, "html_url"), state)
        {
            MergeCommit = merged ? Text(p, "merge_commit_sha") : "",
            OpenedAt = TimeOf(p, "created_at"),
            MergedAt = merged ? TimeOf(p, "merged_at") : null,
        };
    }

    private static string HeadOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0 && root[0].TryGetProperty("head", out var head) ? Text(head, "sha") : "";

    private static bool RequestedOf(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array && root.GetArrayLength() > 0
        && ((root[0].TryGetProperty("requested_reviewers", out var r) && r.ValueKind == JsonValueKind.Array && r.GetArrayLength() > 0)
            || (root[0].TryGetProperty("requested_teams", out var t) && t.ValueKind == JsonValueKind.Array && t.GetArrayLength() > 0));

    /// <summary>The checks on a commit, as one state: any failed, else any still running, else passed.</summary>
    public static (ChecksState State, ImmutableList<string> Failed) ReadChecks(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("check_runs", out var runs) || runs.ValueKind != JsonValueKind.Array || runs.GetArrayLength() == 0)
        {
            return (ChecksState.None, []);
        }

        var failed = new List<string>();
        var running = false;
        foreach (var run in runs.EnumerateArray())
        {
            if (Text(run, "status") != "completed")
            {
                running = true;
                continue;
            }

            if (Text(run, "conclusion") is "failure" or "timed_out" or "cancelled" or "action_required" or "startup_failure")
            {
                failed.Add(Text(run, "name"));
            }
        }

        return failed.Count > 0 ? (ChecksState.Failed, [.. failed.Distinct()]) : running ? (ChecksState.Running, []) : (ChecksState.Passed, []);
    }

    /// <summary>Where the review stands: each reviewer's latest say counts; any changes asked wins.</summary>
    public static ReviewState ReadReview(JsonElement root, bool requested)
    {
        var latest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var review in root.EnumerateArray())
            {
                var state = Text(review, "state");
                if (state is "APPROVED" or "CHANGES_REQUESTED" or "DISMISSED")
                {
                    latest[review.TryGetProperty("user", out var u) ? Text(u, "login") : ""] = state;
                }
            }
        }

        return latest.ContainsValue("CHANGES_REQUESTED") ? ReviewState.ChangesRequested
            : latest.ContainsValue("APPROVED") ? ReviewState.Approved
            : requested ? ReviewState.Requested
            : ReviewState.None;
    }

    public static ImmutableList<PullRequestComment> ReadComments(JsonElement root) =>
        root.ValueKind != JsonValueKind.Array ? [] :
        [.. root.EnumerateArray().Select(c => new PullRequestComment(
            c.TryGetProperty("user", out var u) ? Text(u, "login") : "",
            Text(c, "body"),
            DateTimeOffset.TryParse(Text(c, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue))];

    public static IEnumerable<(long Id, string Environment)> ReadDeployments(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var d in root.EnumerateArray())
        {
            if (d.TryGetProperty("id", out var id) && id.TryGetInt64(out var value))
            {
                yield return (value, Text(d, "environment"));
            }
        }
    }

    /// <summary>When the deployment succeeded, from its statuses (newest first); null while it hasn't.</summary>
    public static DateTimeOffset? ReadDeployedAt(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().Where(s => Text(s, "state") == "success")
                .Select(s => DateTimeOffset.TryParse(Text(s, "created_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null)
                .FirstOrDefault(a => a is not null)
            : null;

    private static string Text(JsonElement o, string name) => GitHubClient.Text(o, name);

    private static DateTimeOffset? TimeOf(JsonElement o, string name) =>
        DateTimeOffset.TryParse(Text(o, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null;
}
