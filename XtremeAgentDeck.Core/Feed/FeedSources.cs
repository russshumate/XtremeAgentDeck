using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>One thing that feeds your work: a ticket, an email, a teammate's message.</summary>
/// <param name="Id">Unique across every source, such as "jira:SHOP-12".</param>
/// <param name="Source">The name of the source it came from, shown on the item ("Jira").</param>
/// <param name="Key">The item's own key in its source, such as a ticket key; blank when it has none.</param>
/// <param name="Title">One line on what it is.</param>
/// <param name="Who">The person it is about or from.</param>
/// <param name="When">When it last changed.</param>
/// <param name="Reason">Why it is in the feed: "Assigned to you", "Changed".</param>
public sealed record FeedItem(string Id, string Source, string Key, string Title, string Who, DateTimeOffset When, string Reason)
{
    /// <summary>A link to the item in its source.</summary>
    public string Url { get; init; } = "";

    /// <summary>The item's text, for the task when it is turned into work.</summary>
    public string Body { get; init; } = "";

    /// <summary>The item's state in its source, such as "In Progress".</summary>
    public string Status { get; init; } = "";

    /// <summary>True when the item is finished in its source (a closed ticket); work tied to an open one isn't ready to archive.</summary>
    public bool IsDone { get; init; }

    /// <summary>The key as it is shown, when it differs from the one branches are named after ("shop#12" for "shop-12").</summary>
    public string KeyText { get; init; } = "";

    /// <summary>The code repository it belongs to, as "owner/name", for items that live with the code (GitHub issues).</summary>
    public string Repository { get; init; } = "";

    /// <summary>True when it changed since you last saw it (worked out on the board, per device).</summary>
    public bool IsUnread { get; init; }

    /// <summary>True when it is yours to act on: a ticket assigned to you, mail addressed to you.</summary>
    public bool IsMine { get; init; }

    /// <summary>The item's labels in its source (a ticket's or an issue's); trigger rules can ask for one.</summary>
    public ImmutableList<string> Labels { get; init; } = [];

    /// <summary>How long ago it changed, as short text ("4m", "2h").</summary>
    public string AgeText { get; init; } = "";

    /// <summary>The key as it shows, such as "SHOP-12"; blank when the item has none.</summary>
    public string KeyLabel => KeyText.Length > 0 ? KeyText : Key;

    /// <summary>True when the key shows as a link to the item in its source.</summary>
    public bool HasKeyLink => KeyLabel.Length > 0 && HasUrl;

    /// <summary>True when the key shows as plain text: it has one, but no link to its source.</summary>
    public bool HasPlainKey => KeyLabel.Length > 0 && !HasUrl;

    /// <summary>The key and title together, as the item's heading.</summary>
    public string Heading => (KeyText.Length > 0 ? KeyText : Key) is { Length: > 0 } key ? $"{key}  {Title}" : Title;

    /// <summary>The line under the heading: source, reason, who and when.</summary>
    public string Byline => string.Join("  ·  ", new[] { Source, Reason, Who, AgeText }.Where(s => s.Length > 0));

    /// <summary>True when the item links back to its source.</summary>
    public bool HasUrl => Link is not null;

    /// <summary>The link back to its source, when it has a web address.</summary>
    public Uri? Link => Uri.TryCreate(Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

    /// <summary>The item with its age worked out for a moment.</summary>
    public FeedItem At(DateTimeOffset now) => this with { AgeText = BoardBuilder.FormatAge(now - When) };
}

/// <summary>The words the feed uses for why an item is there.</summary>
public static class FeedReasons
{
    public const string AssignedToYou = "Assigned to you";
    public const string Changed = "Changed";
    public const string Open = "Open";
}

/// <summary>What the board asks its sources for: the items in one scope of your work.</summary>
public sealed record FeedQuery(BoardScope Scope)
{
    /// <summary>Everything, with no scope.</summary>
    public static FeedQuery All { get; } = new(BoardScope.All);

    /// <summary>
    /// True when the item belongs to the scope: its key, or a key its title mentions. An item with no key (an
    /// email, a message) also belongs when its title names the scope.
    /// </summary>
    public bool Includes(FeedItem item) =>
        Scope.IsAll
        || (item.Key.Length > 0 && Scope.IncludesTicket(item.Key))
        || Scope.MentionsKey(item.Title)
        || (item.Key.Length == 0 && Scope.Name.Length > 2 && item.Title.Contains(Scope.Name, StringComparison.OrdinalIgnoreCase))
        || (item.Repository.Length > 0 && Scope.Repositories.Any(r => RepositoryName(r).Equals(item.Repository.Split('/')[^1], StringComparison.OrdinalIgnoreCase)));

    // A scope's repository folder ("~/code/shop") goes by its last part ("shop").
    private static string RepositoryName(string folder) => folder.TrimEnd('/', '\\').Split('/', '\\')[^1];
}

/// <summary>What one fetch from a source brought back.</summary>
/// <param name="Items">The items, in any order.</param>
/// <param name="IsConnected">False when the source is not set up yet, so it has nothing to fetch.</param>
/// <param name="Problem">What went wrong, when something did.</param>
public sealed record FeedFetch(ImmutableList<FeedItem> Items, bool IsConnected = true, string? Problem = null)
{
    /// <summary>A source that is not set up.</summary>
    public static FeedFetch NotConnected { get; } = new([], IsConnected: false);

    /// <summary>A fetch that failed.</summary>
    public static FeedFetch Failed(string problem) => new([], Problem: problem);
}

/// <summary>
/// One feed: an issue tracker, an inbox, teammates' agents. Every source plugs in the same way: it says
/// how often to ask it, and answers with the items for a scope. Its settings are its own.
/// </summary>
public interface IFeedSource
{
    /// <summary>A stable name for the source, such as "jira".</summary>
    string Id { get; }

    /// <summary>The name shown on its items, such as "Jira".</summary>
    string Name { get; }

    /// <summary>How long to wait between fetches.</summary>
    TimeSpan PollInterval { get; }

    /// <summary>Fetches the source's items for a scope. Should not throw: a failure is a <see cref="FeedFetch.Failed"/>.</summary>
    ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct);
}

/// <summary>
/// A ticket source that can say when tickets were opened and closed, for the dashboard's history. Optional: a source
/// that can't, simply doesn't implement it.
/// </summary>
public interface ITicketHistory
{
    /// <summary>
    /// The tickets in the scopes' projects (the connection's own when the scopes name none) opened or closed since
    /// <paramref name="since"/>, and every one still open. Null when the source isn't connected or the fetch failed.
    /// </summary>
    ValueTask<IReadOnlyList<Dashboard.TicketFact>?> HistoryAsync(IReadOnlyList<Board.BoardScope> scopes, DateTimeOffset since, CancellationToken ct);
}

/// <summary>
/// A source whose items can be marked as being worked on, such as a ticket moved to In Progress. Optional:
/// a source that can't, simply doesn't implement it.
/// </summary>
public interface IWorkTracker
{
    /// <summary>Marks the item as being worked on. Should not throw: the result says how it went.</summary>
    ValueTask<WorkStarted> StartedAsync(FeedItem item, CancellationToken ct);
}

/// <summary>How marking an item as being worked on went, in words fit to show.</summary>
public sealed record WorkStarted(bool Succeeded, string Message);

/// <summary>How one source is doing.</summary>
public sealed record FeedSourceState(string Id, string Name, bool IsConnected, DateTimeOffset? LastFetched, string? Problem)
{
    /// <summary>One line about the source, for the feed's footer.</summary>
    public string Text => !IsConnected
        ? $"{Name}: not connected. Connect it in Settings."
        : Problem is { Length: > 0 }
            ? $"{Name}: {Problem}"
            : LastFetched is { } at ? $"{Name}: up to date ({at.ToLocalTime():HH:mm})" : $"{Name}: fetching…";

    /// <summary>True when something went wrong.</summary>
    public bool HasProblem => Problem is { Length: > 0 };
}

/// <summary>Everything in the feed at one moment.</summary>
/// <param name="Items">Every source's items in the scope, newest first.</param>
/// <param name="Sources">How each source is doing.</param>
public sealed record FeedSnapshot(ImmutableList<FeedItem> Items, ImmutableList<FeedSourceState> Sources)
{
    public static FeedSnapshot Empty { get; } = new([], []);

    /// <summary>The tickets the board's sessions work on, by key, as the sources looked them up.</summary>
    public ImmutableDictionary<string, TicketRef> Tickets { get; init; } =
        ImmutableDictionary.Create<string, TicketRef>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The items in a scope, newest first, with their ages worked out.</summary>
    public ImmutableList<FeedItem> ItemsIn(FeedQuery query, DateTimeOffset now) =>
        [.. Items.Where(query.Includes).Select(i => i.At(now))];

    /// <summary>One line on how the sources are doing, or what to do when there are none.</summary>
    public string StatusText => Sources.IsEmpty
        ? "No feed sources yet."
        : string.Join("\n", Sources.Select(s => s.Text));

    /// <summary>What the feed says when it is empty.</summary>
    public string EmptyText => Sources.Any(s => s.IsConnected)
        ? "Nothing new in this scope."
        : "Nothing feeds the board yet. Connect Jira in Settings to see your tickets here.";
}

/// <summary>
/// Polls every source on its own schedule and merges what they bring back into one feed, newest first.
/// A source that fails keeps its last items, so one bad connection does not empty the feed.
/// </summary>
public sealed class FeedHub
{
    private readonly ImmutableList<IFeedSource> _sources;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, Entry> _entries = [];
    private readonly SemaphoreSlim _refreshing = new(1, 1);
    private FeedQuery _query = FeedQuery.All;
    private TaskCompletionSource _wake = NewWake();

    // Tickets looked up for the cards: what is known, when it was asked, and the keys the board wants.
    private ImmutableDictionary<string, TicketRef> _tickets = ImmutableDictionary.Create<string, TicketRef>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _askedAt = new(StringComparer.OrdinalIgnoreCase);
    private ImmutableHashSet<string> _wanted = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the hub notes what its sources did (a source that started failing, or recovered), for reports of problems.</summary>
    public RecentLog? Log { get; init; }

    /// <summary>How long a ticket looked up for a card is kept before it is asked again.</summary>
    public TimeSpan TicketsKeptFor { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// The ticket keys the board's cards show: those not looked up lately are looked up at the next refresh, by
    /// every source that can look tickets up.
    /// </summary>
    public void WantTickets(IEnumerable<string> keys)
    {
        var wanted = keys.ToImmutableHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_entries)
        {
            if (wanted.SetEquals(_wanted))
            {
                return;
            }

            var added = wanted.Except(_wanted);
            _wanted = wanted;
            if (!added.IsEmpty)
            {
                _wake.TrySetResult();
            }
        }
    }

    private async Task LookUpTickets(DateTimeOffset now, CancellationToken ct)
    {
        List<string> due;
        lock (_entries)
        {
            due = [.. _wanted.Where(k => !_askedAt.TryGetValue(k, out var at) || now - at >= TicketsKeptFor)];
            foreach (var key in due)
            {
                _askedAt[key] = now;
            }
        }

        var directories = _sources.OfType<ITicketDirectory>().ToList();
        if (due.Count == 0 || directories.Count == 0)
        {
            return;
        }

        foreach (var directory in directories)
        {
            IReadOnlyList<TicketRef> found;
            try
            {
                found = await directory.LookupAsync(due, ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                continue;
            }

            lock (_entries)
            {
                _tickets = _tickets.SetItems(found.Select(t => KeyValuePair.Create(t.Key, t)));
            }
        }
    }

    public FeedHub(IEnumerable<IFeedSource> sources, TimeProvider time)
    {
        _sources = [.. sources];
        _time = time;
        foreach (var source in _sources)
        {
            _entries[source.Id] = new Entry();
        }
    }

    /// <summary>The sources, in the order they were given.</summary>
    public ImmutableList<IFeedSource> Sources => _sources;

    /// <summary>The source an item came from: the part of its id before the first colon names it.</summary>
    public IFeedSource? SourceOf(FeedItem item)
    {
        var cut = item.Id.IndexOf(':');
        var id = cut > 0 ? item.Id[..cut] : item.Id;
        return _sources.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Tells the item's source that work on it started, when the source can track that; null when it can't.
    /// The source is asked again soon, so the feed shows the new state.
    /// </summary>
    public async ValueTask<WorkStarted?> MarkStartedAsync(FeedItem item, CancellationToken ct)
    {
        if (SourceOf(item) is not IWorkTracker tracker)
        {
            return null;
        }

        WorkStarted result;
        try
        {
            result = await tracker.StartedAsync(item, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = new WorkStarted(false, e.Message);
        }

        RefreshSoon();
        return result;
    }

    /// <summary>What can be done to the item in its source; nothing when the source can't act.</summary>
    public async ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct)
    {
        if (SourceOf(item) is not IFeedActions actions)
        {
            return FeedItemActions.None;
        }

        try
        {
            return await actions.ActionsForAsync(item, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return FeedItemActions.None;
        }
    }

    /// <summary>Does something to the item in its source, then asks the sources again soon so the feed shows it.</summary>
    public async ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct)
    {
        if (SourceOf(item) is not IFeedActions actions)
        {
            return new FeedActionResult(false, $"{item.Source} items can't be changed from here.");
        }

        FeedActionResult result;
        try
        {
            result = await actions.ActAsync(item, request, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = new FeedActionResult(false, e.Message);
        }

        Log?.Add($"{_time.GetUtcNow().ToLocalTime():HH:mm:ss} Feed {item.Source}: {request.Kind} on {(item.Key.Length > 0 ? item.Key : item.Id)}: {(result.Succeeded ? "done" : result.Message)}");
        RefreshSoon();
        return result;
    }

    /// <summary>
    /// Files a problem reported from the app with the first source that can, then asks the sources again soon, so
    /// the new ticket shows in the feed.
    /// </summary>
    public async ValueTask<IssueFiled> FileIssueAsync(IssueReport report, CancellationToken ct)
    {
        if (_sources.OfType<IIssueFiler>().FirstOrDefault() is not { } filer)
        {
            return new IssueFiled(false, "No connected source can file tickets. Connect Jira in Settings.");
        }

        IssueFiled result;
        try
        {
            result = await filer.FileAsync(report, ct);
            if (filer is IFeedSource source)
            {
                result = result with { Source = source.Id };
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = new IssueFiled(false, e.Message);
        }

        RefreshSoon();
        return result;
    }

    /// <summary>How often <see cref="WatchAsync"/> checks whether a source is due.</summary>
    public TimeSpan Tick { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>The scope the feed follows.</summary>
    public FeedQuery Query => _query;

    /// <summary>Follows another scope: every source is asked again at once.</summary>
    public void SetQuery(FeedQuery query)
    {
        if (query == _query)
        {
            return;
        }

        _query = query;
        RefreshSoon();
    }

    /// <summary>Asks every source again at once, for example after a connection changed.</summary>
    public void RefreshSoon()
    {
        lock (_entries)
        {
            foreach (var entry in _entries.Values)
            {
                entry.Due = true;
            }

            _wake.TrySetResult();
        }
    }

    /// <summary>Fetches from every source that is due, then returns the merged feed.</summary>
    /// <param name="force">True to fetch from every source, due or not.</param>
    public async Task<FeedSnapshot> RefreshAsync(bool force, CancellationToken ct)
    {
        await _refreshing.WaitAsync(ct);
        try
        {
            var now = _time.GetUtcNow();
            var query = _query;
            var due = new List<(IFeedSource Source, Entry Entry)>();
            lock (_entries)
            {
                foreach (var source in _sources)
                {
                    var entry = _entries[source.Id];
                    if (force || entry.Due || entry.LastFetched is not { } last || now - last >= source.PollInterval || entry.Query != query)
                    {
                        entry.Due = false;
                        due.Add((source, entry));
                    }
                }
            }

            await Task.WhenAll(due.Select(d => FetchOne(d.Source, d.Entry, query, now, ct)));
            await LookUpTickets(now, ct);
            return Snapshot();
        }
        finally
        {
            _refreshing.Release();
        }
    }

    /// <summary>The merged feed as it stands, without fetching.</summary>
    public FeedSnapshot Snapshot()
    {
        lock (_entries)
        {
            var query = _query;
            var items = _sources
                .SelectMany(s => _entries[s.Id].Items)
                .Where(query.Includes)
                .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.MaxBy(i => i.When)!)
                .OrderByDescending(i => i.When)
                .ThenBy(i => i.Id, StringComparer.Ordinal)
                .ToImmutableList();
            var states = _sources
                .Select(s =>
                {
                    var e = _entries[s.Id];
                    return new FeedSourceState(s.Id, s.Name, e.IsConnected, e.LastFetched, e.Problem);
                })
                .ToImmutableList();
            return new FeedSnapshot(items, states) { Tickets = _tickets };
        }
    }

    /// <summary>Yields the feed now, then each time it changes, until cancelled.</summary>
    public async IAsyncEnumerable<FeedSnapshot> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        // What is known now comes first, so nothing waits for a slow source's first answer.
        FeedSnapshot? last = Snapshot();
        yield return last;
        while (!ct.IsCancellationRequested)
        {
            Task wake;
            lock (_entries)
            {
                if (_wake.Task.IsCompleted)
                {
                    _wake = NewWake();
                }

                wake = _wake.Task;
            }

            var snapshot = await RefreshAsync(force: false, ct);
            if (last is null || !SameAs(last, snapshot))
            {
                last = snapshot;
                yield return snapshot;
            }

            try
            {
                await Task.WhenAny(wake, Task.Delay(Tick, _time, ct)).WaitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    private async Task FetchOne(IFeedSource source, Entry entry, FeedQuery query, DateTimeOffset now, CancellationToken ct)
    {
        FeedFetch fetch;
        try
        {
            fetch = await source.FetchAsync(query, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            fetch = FeedFetch.Failed(e.Message);
        }

        if (Log is { } log && (fetch.Problem != entry.Problem || fetch.IsConnected != entry.IsConnected || (fetch.Problem is null && fetch.Items.Count != entry.Items.Count)))
        {
            log.Add($"{now.ToLocalTime():HH:mm:ss} Feed {source.Name}: "
                + (!fetch.IsConnected ? "not connected" : fetch.Problem is { } problem ? problem : $"{fetch.Items.Count} items"));
        }

        lock (_entries)
        {
            entry.LastFetched = now;
            entry.Query = query;
            entry.IsConnected = fetch.IsConnected;
            entry.Problem = fetch.Problem;
            if (!fetch.IsConnected)
            {
                entry.Items = [];
            }
            else if (fetch.Problem is null)
            {
                entry.Items = fetch.Items;
            }
        }
    }

    private static bool SameAs(FeedSnapshot a, FeedSnapshot b) =>
        a.Items.SequenceEqual(b.Items) && a.Sources.SequenceEqual(b.Sources) && a.Tickets == b.Tickets;

    private static TaskCompletionSource NewWake() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Entry
    {
        public ImmutableList<FeedItem> Items { get; set; } = [];
        public DateTimeOffset? LastFetched { get; set; }
        public FeedQuery? Query { get; set; }
        public bool IsConnected { get; set; } = true;
        public string? Problem { get; set; }
        public bool Due { get; set; }
    }
}

/// <summary>A source with a fixed list of made-up items, for screenshots and demos.</summary>
public sealed class StaticFeedSource(string id, string name, IEnumerable<FeedItem> items) : IFeedSource
{
    private readonly ImmutableList<FeedItem> _items = [.. items];

    public string Id => id;

    public string Name => name;

    public TimeSpan PollInterval => TimeSpan.FromMinutes(5);

    public ValueTask<FeedFetch> FetchAsync(FeedQuery query, CancellationToken ct) =>
        ValueTask.FromResult(new FeedFetch(_items));
}
