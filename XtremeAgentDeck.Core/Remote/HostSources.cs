using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>What a host's autopilot reads besides the sessions.</summary>
/// <param name="Feed">New work, for the trigger rules, and the state of tickets.</param>
/// <param name="PullRequests">Where the pull requests of finished work stand.</param>
/// <param name="Scopes">Which repositories belong to which work.</param>
/// <param name="Archive">The sessions put away: their worktrees may be cleaned up.</param>
public sealed record HostSources(FeedHub Feed, IPullRequests PullRequests, IScopeStore Scopes, IArchiveStore Archive)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// True when no board reads this feed. A board asks the feed for the tickets on its cards; without one the host asks
    /// itself, or it would never hear that a ticket was closed.
    /// </summary>
    public bool HasNoBoard { get; init; }

    /// <summary>
    /// The sessions on the Shelf, kept by whoever shows the board: they hold slots in the Long pool. None when the host
    /// can't read it.
    /// </summary>
    public IShelfStore? Shelf { get; init; }

    /// <summary>For a host with no screen: this user's own connections, as the app saved them.</summary>
    public static HostSources ForThisMachine(ISettingsStore settings, ISecretStore secrets, TimeProvider time)
    {
        var jira = new JiraClient(new HttpClient { Timeout = Timeout });
        var gitHubClient = new GitHubClient(new HttpClient { Timeout = Timeout });
        var gitHub = new GitHubConnection(settings, secrets, gitHubClient);
        var mail = new GraphMailClient(new HttpClient { Timeout = Timeout });
        var outlook = new OutlookConnection(settings, secrets, new MicrosoftSignIn(new HttpClient { Timeout = Timeout }), mail, time);
        IFeedSource[] sources =
        [
            new JiraFeedSource(new ConnectionService(settings, secrets, jira), jira),
            new OutlookFeedSource(outlook, mail, time),
            new TeamFeedSource(settings),
            new GitHubFeedSource(gitHub, gitHubClient, time),
        ];
        return new HostSources(
            new FeedHub(sources, time),
            new GitHubPullRequests(gitHub, gitHubClient),
            new JsonFileScopeStore(JsonFileScopeStore.DefaultPath),
            JsonFileArchiveStore.ForCurrentUser())
        {
            HasNoBoard = true,
            Shelf = JsonFileShelfStore.ForCurrentUser(),
        };
    }

    /// <summary>For a host with no screen that shows the made-up samples: nothing of yours is read.</summary>
    public static HostSources ForSamples(TimeProvider time) => new(
        new FeedHub([new SampleFeedSource(time), new SampleMailSource(time), new SampleTeamSource(time), new SampleGitHubSource(time)], time),
        new SamplePullRequests(time),
        new NoScopeStore(),
        JsonFileArchiveStore.ForCurrentUser("sample-archive.json"))
    {
        HasNoBoard = true,
        Shelf = JsonFileShelfStore.ForSamples(),
    };
}
