using System.Globalization;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>
/// GitHub as a feed, for projects that track their work there: in the repositories you choose, the open issues
/// assigned to you, the ones that mention you, the pull requests you are asked to review, and lately changed
/// issues you are part of. An issue's repository ties it to the scope with that repository.
/// </summary>
public sealed partial class GitHubFeedSource(GitHubConnection connection, GitHubClient client, TimeProvider? time = null) : IFeedSource
{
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
        };
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();
}

/// <summary>Made-up GitHub issues for screenshots and demos, in a made-up repository.</summary>
public sealed class SampleGitHubSource(TimeProvider time) : IFeedSource
{
    public const string Repository = "example/agent-deck";

    /// <summary>The made-up GitHub site the sample issues link to.</summary>
    public const string Site = "https://github.example.com/";

    public string Id => "github";

    public string Name => "GitHub";

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        GitHubIssue Issue(int number, string title, string author, int minutesAgo, string body, params string[] labels) =>
            new(Repository, number, title, body, "open", author, [], [.. labels], now.AddMinutes(-minutesAgo),
                $"{Site}{Repository}/issues/{number}", false);

        return ValueTask.FromResult(new FeedFetch(
        [
            GitHubFeedSource.ToItem(Issue(57, "Dark theme: card borders are too faint", "mira-dev", 90,
                "In the dark theme the card borders almost disappear on some screens.", "bug"), GitHubFeedSource.AssignedToYou),
            GitHubFeedSource.ToItem(Issue(61, "Docs: how to run a second copy as a companion", "jo-writes", 60 * 26,
                "The README says how, but a short page with screenshots would help new users.", "documentation"), FeedReasons.Changed),
        ]));
    }
}
