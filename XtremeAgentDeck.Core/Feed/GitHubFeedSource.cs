using System.Globalization;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// GitHub as a feed, for projects that track their work there: in the repositories you choose, the open issues
/// assigned to you, the ones that mention you, the pull requests you are asked to review, and lately changed
/// issues you are part of. An issue's repository ties it to the scope with that repository.
/// </summary>
public sealed partial class GitHubFeedSource(GitHubConnection connection, GitHubClient client, TimeProvider? time = null) : IFeedSource, IFeedActions, ITicketHistory
{
    /// <summary>The repository and number of an item from this source ("github:owner/name#12").</summary>
    public static (string Repository, int Number)? IssueOf(FeedItem item)
    {
        var id = item.Id.StartsWith("github:", StringComparison.Ordinal) ? item.Id["github:".Length..] : "";
        var hash = id.LastIndexOf('#');
        return hash > 0 && int.TryParse(id[(hash + 1)..], out var number) && GitHubSettings.RepositoryName().IsMatch(id[..hash])
            ? (id[..hash], number)
            : null;
    }

    /// <summary>An issue can take a comment, be assigned to you, get a label, or be closed.</summary>
    public async ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct) =>
        IssueOf(item) is null || await connection.GetSignInAsync(ct) is null
            ? FeedItemActions.None
            : new FeedItemActions("Comment", CanAssign: !item.IsMine || item.Reason != AssignedToYou, CanClose: !item.IsDone, CanLabel: true, []);

    public async ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct)
    {
        if (await connection.GetSignInAsync(ct) is not { } signIn)
        {
            return new FeedActionResult(false, "GitHub isn't connected.");
        }

        if (IssueOf(item) is not { } issue)
        {
            return new FeedActionResult(false, "That isn't a GitHub issue.");
        }

        var name = item.KeyText.Length > 0 ? item.KeyText : $"#{issue.Number}";
        try
        {
            switch (request.Kind)
            {
                case FeedActionKind.Comment when !string.IsNullOrWhiteSpace(request.Text):
                    await client.CommentAsync(signIn.Token, issue.Repository, issue.Number, request.Text.Trim(), ct);
                    return new FeedActionResult(true, $"Commented on {name}.");
                case FeedActionKind.AssignToMe:
                    await client.AddAssigneesAsync(signIn.Token, issue.Repository, issue.Number, [signIn.Settings.Login], ct);
                    return new FeedActionResult(true, $"{name} is assigned to you.");
                case FeedActionKind.AddLabel when !string.IsNullOrWhiteSpace(request.Text):
                    await client.AddLabelsAsync(signIn.Token, issue.Repository, issue.Number, [request.Text.Trim()], ct);
                    return new FeedActionResult(true, $"Labelled {name} \u201C{request.Text.Trim()}\u201D.");
                case FeedActionKind.Close:
                    await client.UpdateAsync(signIn.Token, issue.Repository, issue.Number, "closed", null, null, ct);
                    return new FeedActionResult(true, $"Closed {name}.");
                default:
                    return new FeedActionResult(false, request.Kind switch
                    {
                        FeedActionKind.Comment => "Write the comment first.",
                        FeedActionKind.AddLabel => "Name the label first.",
                        _ => "GitHub issues can't do that from here.",
                    });
            }
        }
        catch (GitHubException e)
        {
            return new FeedActionResult(false, $"Couldn't change {name}: {e.Message}");
        }
    }

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public const string AssignedToYou = FeedReasons.AssignedToYou;
    public const string ReviewAsked = "Review asked";
    public const string MentionsYou = "Mentions you";

    public string Id => "github";

    public string Name => "GitHub";

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>How far back a change still shows.</summary>
    public int ChangedWithinDays { get; init; } = 7;

    /// <summary>The searches, each with why its issues are in the feed, most telling first.</summary>
    public static IReadOnlyList<(string Query, string Reason)> Searches(IReadOnlyCollection<string> repositories, DateTimeOffset since)
    {
        var repos = string.Concat(repositories.Where(r => GitHubSettings.RepositoryName().IsMatch(r)).Select(r => $" repo:{r}"));
        var day = since.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return
        [
            ($"is:open assignee:@me{repos}", AssignedToYou),
            ($"is:open is:pr review-requested:@me{repos}", ReviewAsked),
            ($"is:open mentions:@me{repos}", MentionsYou),
            ($"involves:@me updated:>={day}{repos}", FeedReasons.Changed),
        ];
    }

    public async ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        if (await connection.GetSignInAsync(ct) is not { } signIn)
        {
            return FeedFetch.NotConnected;
        }

        try
        {
            var found = new Dictionary<string, FeedItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var (search, reason) in Searches(signIn.Settings.Repositories, _time.GetUtcNow().AddDays(-ChangedWithinDays)))
            {
                foreach (var issue in await client.SearchAsync(signIn.Token, search, 100, ct))
                {
                    // The first search that found it says why it is there.
                    found.TryAdd(issue.Url, ToItem(issue, reason));
                }
            }

            return new FeedFetch([.. found.Values.Where(query.Includes)]);
        }
        catch (GitHubException e)
        {
            return FeedFetch.Failed(e.Message);
        }
    }

    /// <summary>The searches for the history: issues opened since a day, closed since it, and still open.</summary>
    public static IReadOnlyList<string> HistorySearches(IReadOnlyCollection<string> repositories, DateTimeOffset since)
    {
        var repos = string.Concat(repositories.Where(r => GitHubSettings.RepositoryName().IsMatch(r)).Select(r => $" repo:{r}"));
        var day = since.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return repos.Length == 0 ? [] : [$"is:issue created:>={day}{repos}", $"is:issue closed:>={day}{repos}", $"is:issue is:open{repos}"];
    }

    public async ValueTask<IReadOnlyList<Dashboard.TicketFact>?> HistoryAsync(IReadOnlyList<Board.BoardScope> scopes, DateTimeOffset since, CancellationToken ct)
    {
        if (await connection.GetSignInAsync(ct) is not { } signIn)
        {
            return null;
        }

        try
        {
            var found = new Dictionary<string, Dashboard.TicketFact>(StringComparer.OrdinalIgnoreCase);
            foreach (var search in HistorySearches(signIn.Settings.Repositories, since))
            {
                foreach (var issue in await client.SearchAsync(signIn.Token, search, 100, ct))
                {
                    if (!issue.IsPullRequest && HistoryOf(issue) is { } fact)
                    {
                        found[fact.Key] = fact;
                    }
                }
            }

            return [.. found.Values];
        }
        catch (GitHubException)
        {
            return null;
        }
    }

    /// <summary>An issue as the history keeps it; null when GitHub didn't say when it was opened.</summary>
    public static Dashboard.TicketFact? HistoryOf(GitHubIssue issue) => issue.Created is { } created
        ? new Dashboard.TicketFact(KeyOf(issue.Repository, issue.Number), issue.Title, "GitHub", issue.Repository.Split('/')[^1], created)
        {
            ClosedAt = issue.State == "closed" ? issue.Closed ?? issue.Updated : null,
            Url = issue.Url,
        }
        : null;

    /// <summary>
    /// The key an issue's branch is named after: its repository's name and number ("agent-deck-12"), shown as
    /// "agent-deck#12".
    /// </summary>
    public static string KeyOf(string repository, int number) =>
        $"{NotSlug().Replace(repository.Split('/')[^1].ToLowerInvariant(), "-").Trim('-')}-{number}";

    /// <summary>An issue as a feed item.</summary>
    public static FeedItem ToItem(GitHubIssue issue, string reason)
    {
        var name = issue.Repository.Split('/')[^1];
        return new FeedItem(
            $"github:{issue.Repository}#{issue.Number}",
            "GitHub",
            KeyOf(issue.Repository, issue.Number),
            issue.Title,
            issue.Assignees.FirstOrDefault() ?? issue.Author,
            issue.Updated,
            reason)
        {
            KeyText = $"{name}#{issue.Number}",
            Repository = issue.Repository,
            Url = issue.Url,
            Body = issue.Body.Length > 4000 ? issue.Body[..4000].TrimEnd() + "…" : issue.Body,
            Status = issue.State == "closed" ? "Closed" : issue.IsPullRequest ? "Pull request" : issue.Labels.FirstOrDefault() ?? "Open",
            IsDone = issue.State == "closed",
            IsMine = reason is AssignedToYou or ReviewAsked or MentionsYou,
            Labels = issue.Labels,
        };
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}

/// <summary>Made-up GitHub issues for screenshots and demos, in a made-up repository.</summary>
public sealed class SampleGitHubSource(TimeProvider time) : IFeedSource, IFeedActions
{
    // The made-up items are dated from when the source was made, so they keep their times, like real ones.
    private readonly DateTimeOffset _made = time.GetUtcNow();

    private readonly SampleActions _actions = new(time, new FeedItemActions("Comment", true, true, true, []));

    public ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct) => ValueTask.FromResult(_actions.For(item));

    public ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct) => ValueTask.FromResult(_actions.Act(item, request));

    public const string Repository = "example/agent-deck";

    /// <summary>The made-up GitHub site the sample issues link to.</summary>
    public const string Site = "https://github.example.com/";

    public string Id => "github";

    public string Name => "GitHub";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = _made;
        GitHubIssue Issue(int number, string title, string author, int minutesAgo, string body, params string[] labels) =>
            new(Repository, number, title, body, "open", author, [], [.. labels], now.AddMinutes(-minutesAgo),
                $"{Site}{Repository}/issues/{number}", false);

        return ValueTask.FromResult(new FeedFetch([.. _actions.Apply(
        [
            GitHubFeedSource.ToItem(Issue(57, "Dark theme: card borders are too faint", "mira-dev", 90,
                "In the dark theme the card borders almost disappear on some screens.", "bug"), GitHubFeedSource.AssignedToYou),
            GitHubFeedSource.ToItem(Issue(61, "Docs: how to run a second copy as a companion", "jo-writes", 60 * 26,
                "The README says how, but a short page with screenshots would help new users.", "documentation"), FeedReasons.Changed),
        ])]));
    }
}
