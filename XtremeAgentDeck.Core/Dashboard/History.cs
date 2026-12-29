using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Dashboard;

// The host's daily history: what happened to tickets, sessions and pull requests, with the moments it happened, so the
// dashboard can count any day in any range and scope. Kept small: one entry per ticket, session and pull request, each
// with a few dates and, for sessions, one line per day it ran. Kept on the host, like the paused sessions, and sent to
// companions through the host protocol.

/// <summary>A ticket from a ticket source: when it was opened and, once done, when it was closed.</summary>
/// <param name="Key">"DECK-26", or "storefront#12" for a GitHub issue.</param>
/// <param name="Source">The source it came from: "Jira", "GitHub".</param>
/// <param name="Project">The project it counts towards: the board scope it falls in, else its own project.</param>
public sealed record TicketFact(string Key, string Title, string Source, string Project, DateTimeOffset OpenedAt)
{
    /// <summary>When it was done; null while it is open.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    public string Url { get; init; } = "";

    [JsonIgnore]
    public bool IsOpen => ClosedAt is null;

    /// <summary>True when it was open at the end of the moment given.</summary>
    public bool OpenAt(DateTimeOffset at) => OpenedAt <= at && (ClosedAt is not { } closed || closed > at);
}

/// <summary>How a session ended.</summary>
public enum SessionEnding
{
    /// <summary>Still running, or waiting on you.</summary>
    Running,

    /// <summary>Its work was merged.</summary>
    Merged,

    /// <summary>You reviewed it and finished it without a merge.</summary>
    Reviewed,

    /// <summary>Put away without its work landing.</summary>
    Abandoned,
}

/// <summary>One day of a session: what it cost, and how long it worked. Waits on you are in its <see cref="SessionFact.Waits"/>.</summary>
public sealed record SessionDay(DateOnly Day, decimal Cost, double WorkingMinutes);

/// <summary>A stretch a session sat in Needs you: from when it stopped to when you answered (open while it still waits).</summary>
public sealed record WaitSpan(DateTimeOffset From, DateTimeOffset? To)
{
    /// <summary>How long it waited, up to <paramref name="now"/> while it still does.</summary>
    public TimeSpan Length(DateTimeOffset now) => ((To ?? now) - From) is { Ticks: > 0 } length ? length : TimeSpan.Zero;
}

/// <summary>How long a session spent in one column of the board.</summary>
public sealed record ColumnTime(SessionStatus Column, double Minutes);

/// <summary>An agent session: when it started and ended, how it ended, and its days.</summary>
public sealed record SessionFact(string Id, string Title, string Project, DateTimeOffset StartedAt)
{
    public DateTimeOffset? EndedAt { get; init; }

    public SessionEnding Ending { get; init; }

    public string Folder { get; init; } = "";

    public string Branch { get; init; } = "";

    /// <summary>The ticket keys it worked on.</summary>
    public ImmutableList<string> Tickets { get; init; } = [];

    public ImmutableList<WaitSpan> Waits { get; init; } = [];

    public ImmutableList<SessionDay> Days { get; init; } = [];

    /// <summary>Time in each column of the board.</summary>
    public ImmutableList<ColumnTime> Columns { get; init; } = [];

    [JsonIgnore]
    public decimal Cost => Days.Sum(d => d.Cost);

    /// <summary>How long it ran: to its end, or to <paramref name="now"/> while it runs.</summary>
    public TimeSpan Length(DateTimeOffset now) => ((EndedAt ?? now) - StartedAt) is { Ticks: > 0 } length ? length : TimeSpan.Zero;

    /// <summary>True when it was running at some moment of the stretch given.</summary>
    public bool RanDuring(DateTimeOffset from, DateTimeOffset to) => StartedAt < to && (EndedAt is not { } end || end > from);

    /// <summary>The day's line, blank when it has none.</summary>
    public SessionDay DayOf(DateOnly day) => Days.FirstOrDefault(d => d.Day == day) ?? new SessionDay(day, 0m, 0);

    /// <summary>The session with a day's line changed.</summary>
    public SessionFact WithDay(DateOnly day, Func<SessionDay, SessionDay> change)
    {
        var next = change(DayOf(day));
        return this with { Days = Days.RemoveAll(d => d.Day == day).Add(next).Sort((a, b) => a.Day.CompareTo(b.Day)) };
    }

    /// <summary>The session with more time in a column.</summary>
    public SessionFact WithColumnTime(SessionStatus column, double minutes)
    {
        var had = Columns.FirstOrDefault(c => c.Column == column)?.Minutes ?? 0;
        return this with { Columns = Columns.RemoveAll(c => c.Column == column).Add(new ColumnTime(column, had + minutes)) };
    }
}

/// <summary>A pull request: when it was opened and merged, and whether its checks passed the first time they ran.</summary>
public sealed record PullRequestFact(string Repository, int Number, string Title, string Project, DateTimeOffset OpenedAt)
{
    public DateTimeOffset? MergedAt { get; init; }

    /// <summary>When it was closed without merging.</summary>
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>How its checks first finished: Passed or Failed; None until they have.</summary>
    public ChecksState FirstChecks { get; init; }

    public string SessionId { get; init; } = "";

    public string Folder { get; init; } = "";

    public string Branch { get; init; } = "";

    public string Url { get; init; } = "";

    [JsonIgnore]
    public string Id => $"{Repository}#{Number}";
}

/// <summary>Everything the host remembers, back as far as <see cref="DailyHistory.KeepFor"/>.</summary>
public sealed record DailyHistory
{
    /// <summary>How long finished work is remembered.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(400);

    public static DailyHistory Empty { get; } = new();

    public ImmutableList<TicketFact> Tickets { get; init; } = [];

    public ImmutableList<SessionFact> Sessions { get; init; } = [];

    public ImmutableList<PullRequestFact> PullRequests { get; init; } = [];

    [JsonIgnore]
    public bool IsEmpty => Tickets.IsEmpty && Sessions.IsEmpty && PullRequests.IsEmpty;

    public SessionFact? Session(string id) => Sessions.FirstOrDefault(s => s.Id == id);

    public DailyHistory WithSession(SessionFact session) =>
        this with { Sessions = Sessions.RemoveAll(s => s.Id == session.Id).Add(session) };

    public DailyHistory WithPullRequest(PullRequestFact pr) =>
        this with { PullRequests = PullRequests.RemoveAll(p => p.Id == pr.Id).Add(pr) };

    /// <summary>
    /// Takes in tickets from a source. A ticket keeps the earliest opening it was seen with, and its closing as the
    /// source last says (a reopened ticket is open again).
    /// </summary>
    public DailyHistory WithTickets(IEnumerable<TicketFact> tickets)
    {
        var byKey = Tickets.ToDictionary(t => t.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var ticket in tickets)
        {
            byKey[ticket.Key] = byKey.TryGetValue(ticket.Key, out var had)
                ? ticket with { OpenedAt = had.OpenedAt < ticket.OpenedAt ? had.OpenedAt : ticket.OpenedAt }
                : ticket;
        }

        return this with { Tickets = [.. byKey.Values.OrderBy(t => t.OpenedAt)] };
    }

    /// <summary>Forgets work finished longer ago than <see cref="KeepFor"/>; anything still open stays.</summary>
    public DailyHistory Pruned(DateTimeOffset now)
    {
        var before = now - KeepFor;
        return this with
        {
            Tickets = Tickets.RemoveAll(t => t.ClosedAt is { } closed && closed < before),
            Sessions = Sessions.RemoveAll(s => s.EndedAt is { } ended && ended < before),
            PullRequests = PullRequests.RemoveAll(p => (p.MergedAt ?? p.ClosedAt) is { } done && done < before),
        };
    }

    /// <summary>
    /// What a look from <paramref name="from"/> on needs: what was still open then, or happened since. Older work is left
    /// out, so a companion asking for a week isn't sent a year.
    /// </summary>
    public DailyHistory Since(DateTimeOffset from) => this with
    {
        Tickets = Tickets.RemoveAll(t => t.ClosedAt is { } closed && closed < from),
        Sessions = Sessions.RemoveAll(s => s.EndedAt is { } ended && ended < from),
        PullRequests = PullRequests.RemoveAll(p => (p.MergedAt ?? p.ClosedAt) is { } done && done < from),
    };

    /// <summary>Only the work in a scope.</summary>
    public DailyHistory In(BoardScope scope) => scope.IsAll ? this : this with
    {
        Tickets = Tickets.RemoveAll(t => !HistoryScope.Includes(scope, t)),
        Sessions = Sessions.RemoveAll(s => !HistoryScope.Includes(scope, s)),
        PullRequests = PullRequests.RemoveAll(p => !HistoryScope.Includes(scope, p)),
    };
}

/// <summary>Which history falls in a board scope: the same rule the board uses for cards.</summary>
public static class HistoryScope
{
    public static bool Includes(BoardScope scope, TicketFact ticket) =>
        scope.IsAll || scope.IncludesTicket(ticket.Key) || string.Equals(ticket.Project, scope.Name, StringComparison.OrdinalIgnoreCase);

    public static bool Includes(BoardScope scope, SessionFact session) =>
        scope.IsAll
        || scope.IncludesFolder(session.Folder)
        || scope.MentionsKey(session.Title)
        || scope.MentionsKey(session.Branch)
        || session.Tickets.Any(scope.IncludesTicket)
        || string.Equals(session.Project, scope.Name, StringComparison.OrdinalIgnoreCase);

    public static bool Includes(BoardScope scope, PullRequestFact pr) =>
        scope.IsAll
        || scope.IncludesFolder(pr.Folder)
        || scope.MentionsKey(pr.Title)
        || scope.MentionsKey(pr.Branch)
        || string.Equals(pr.Project, scope.Name, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Keeps the daily history between runs.</summary>
public interface IHistoryStore
{
    ValueTask<DailyHistory> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(DailyHistory history, CancellationToken ct);
}

/// <summary>Keeps the history in memory only: for the sample sessions and for tests.</summary>
public sealed class InMemoryHistoryStore(DailyHistory? seed = null) : IHistoryStore
{
    public DailyHistory Saved { get; private set; } = seed ?? DailyHistory.Empty;

    public ValueTask<DailyHistory> LoadAsync(CancellationToken ct) => ValueTask.FromResult(Saved);

    public ValueTask SaveAsync(DailyHistory history, CancellationToken ct)
    {
        Saved = history;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Keeps the history in a JSON file in the app's own data folder on the host.</summary>
public sealed class JsonFileHistoryStore(string path) : IHistoryStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public static JsonFileHistoryStore ForCurrentUser(string fileName = "history.json") => new(Settings.AppData.PathOf(fileName));

    public string Path { get; } = path;

    public async ValueTask<DailyHistory> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return DailyHistory.Empty;
            }

            await using var stream = File.OpenRead(Path);
            return await JsonSerializer.DeserializeAsync(stream, Remote.ProtocolJson.Default.DailyHistory, ct) ?? DailyHistory.Empty;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException)
        {
            return DailyHistory.Empty; // A damaged file only means the charts start again from now.
        }
    }

    public async ValueTask SaveAsync(DailyHistory history, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, history, Remote.ProtocolJson.Default.DailyHistory, ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
