using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Core.Dashboard;

/// <summary>
/// Writes the daily history on the host as the board changes: sessions starting, waiting on you, working and ending, the
/// pull requests they open, and the tickets the ticket sources report. Saved now and then, so it survives restarts.
/// </summary>
public sealed class HistoryRecorder
{
    private readonly IHistoryStore _store;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private DailyHistory _history = DailyHistory.Empty;
    private bool _dirty;

    // What the last look at the board saw of each session: to measure time in a column, and to end a session that left.
    private readonly Dictionary<string, (SessionCard Card, DateTimeOffset At)> _last = new(StringComparer.Ordinal);

    // Sessions first seen this run, whose start the agent tool's own record can tell better than the first sight.
    private readonly HashSet<string> _startUnknown = new(StringComparer.Ordinal);

    public HistoryRecorder(IHistoryStore store, TimeProvider? time = null, TimeZoneInfo? zone = null)
    {
        _store = store;
        _time = time ?? TimeProvider.System;
        _zone = zone ?? TimeZoneInfo.Local;
    }

    /// <summary>What a session cost on each day, from what the agent tool records; null when it can't say.</summary>
    public Func<SessionCard, IReadOnlyDictionary<DateOnly, decimal>?>? SpendOf { get; init; }

    /// <summary>When a session started, from the agent tool's own record; null when it can't say.</summary>
    public Func<SessionCard, CancellationToken, ValueTask<DateTimeOffset?>>? StartOf { get; init; }

    /// <summary>The board's scopes: work counts towards the first scope it falls in.</summary>
    public ImmutableList<BoardScope> Scopes { get; set; } = [];

    /// <summary>Raised after the history changed.</summary>
    public event EventHandler? Changed;

    /// <summary>The history as it is now.</summary>
    public DailyHistory History
    {
        get
        {
            lock (_gate)
            {
                return _history;
            }
        }
    }

    /// <summary>Reads the history kept from earlier runs.</summary>
    public async ValueTask LoadAsync(CancellationToken ct)
    {
        var loaded = await _store.LoadAsync(ct);
        lock (_gate)
        {
            // Anything seen before the load stays: it is newer.
            var merged = loaded;
            foreach (var session in _history.Sessions)
            {
                merged = merged.WithSession(session);
            }

            foreach (var pr in _history.PullRequests)
            {
                merged = merged.WithPullRequest(pr);
            }

            _history = merged.WithTickets(_history.Tickets);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Saves the history when it changed since the last save.</summary>
    public async ValueTask SaveIfChangedAsync(CancellationToken ct)
    {
        DailyHistory history;
        lock (_gate)
        {
            if (!_dirty)
            {
                return;
            }

            _dirty = false;
            _history = _history.Pruned(_time.GetUtcNow());
            history = _history;
        }

        await _store.SaveAsync(history, ct);
    }

    /// <summary>The project a session counts towards: its scope's name, else its own project.</summary>
    public string ProjectOf(SessionCard card) => Scopes.FirstOrDefault(s => s.Includes(card))?.Name ?? card.Project;

    /// <summary>The project a ticket counts towards: its scope's name, else the project it names.</summary>
    public string ProjectOf(string key, string fallback) =>
        Scopes.FirstOrDefault(s => !s.KeyPrefixes.IsEmpty && s.IncludesTicket(key))?.Name ?? fallback;

    /// <summary>Takes in a look at the board.</summary>
    public void ObserveBoard(IReadOnlyList<SessionCard> cards)
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var history = _history;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var card in cards)
            {
                if (card.Id.StartsWith(QueuedWork.CardPrefix, StringComparison.Ordinal) || !seen.Add(card.Id))
                {
                    continue; // Work still queued isn't a session yet.
                }

                history = Observe(history, card, now);
            }

            // A session that left the board ended when it was last seen, however it stood then.
            foreach (var gone in _last.Keys.Where(id => !seen.Contains(id)).ToList())
            {
                var (card, _) = _last[gone];
                _last.Remove(gone);
                if (history.Session(gone) is { EndedAt: null } fact)
                {
                    history = history.WithSession(fact with { EndedAt = Min(card.LastActivity, now), Ending = EndingOf(card, fact, left: true) });
                }
            }

            Commit(history);
        }
    }

    private DailyHistory Observe(DailyHistory history, SessionCard card, DateTimeOffset now)
    {
        var had = history.Session(card.Id);
        var fact = had ?? new SessionFact(card.Id, card.Title, card.Project, Min(card.LastPromptAt ?? card.LastActivity, now));
        if (had is null)
        {
            _startUnknown.Add(card.Id);
        }

        fact = fact with
        {
            Title = card.Title,
            Project = ProjectOf(card),
            Folder = card.Folder,
            Branch = card.Branch,
            Tickets = [.. fact.Tickets.Union(TicketKeys.In(card), StringComparer.OrdinalIgnoreCase)],
        };

        // Time in the column it was in since the last look.
        if (_last.TryGetValue(card.Id, out var last) && now > last.At)
        {
            var minutes = Math.Min((now - last.At).TotalMinutes, TimeSpan.FromDays(1).TotalMinutes);
            fact = fact.WithColumnTime(last.Card.Status, minutes);
            if (last.Card.Status == SessionStatus.Working)
            {
                foreach (var (day, part) in HistoryDays.Split(now.AddMinutes(-minutes), now, _zone))
                {
                    fact = fact.WithDay(day, d => d with { WorkingMinutes = d.WorkingMinutes + part });
                }
            }
        }

        // Waiting on you: from when it stopped until it leaves Needs you.
        var open = fact.Waits.FindLastIndex(w => w.To is null);
        if (card.Status == SessionStatus.NeedsYou && open < 0)
        {
            fact = fact with { Waits = fact.Waits.Add(new WaitSpan(Min(card.LastActivity, now), null)) };
        }
        else if (card.Status != SessionStatus.NeedsYou && open >= 0)
        {
            fact = fact with { Waits = fact.Waits.SetItem(open, fact.Waits[open] with { To = now }) };
        }

        // What it cost each day.
        if (SpendOf?.Invoke(card) is { Count: > 0 } spend)
        {
            foreach (var (day, cost) in spend)
            {
                fact = fact.WithDay(day, d => d with { Cost = Math.Round(cost, 2) });
            }
        }
        else if (card.Cost > 0)
        {
            var before = last.Card?.Cost ?? fact.Cost;
            if (card.Cost > before)
            {
                fact = fact.WithDay(HistoryDays.DayOf(now, _zone), d => d with { Cost = d.Cost + (card.Cost - before) });
            }
        }

        // Ended: ready to archive, or archived.
        var ended = card.Status == SessionStatus.ReadyToArchive || card.IsArchived;
        if (ended && fact.EndedAt is null)
        {
            fact = fact with { EndedAt = Min(card.LastActivity, now), Ending = EndingOf(card, fact, left: false) };
        }
        else if (!ended && fact.EndedAt is not null)
        {
            fact = fact with { EndedAt = null, Ending = SessionEnding.Running }; // Back at work.
        }
        else if (ended && fact.Ending != SessionEnding.Merged && EndingOf(card, fact, left: false) == SessionEnding.Merged)
        {
            fact = fact with { Ending = SessionEnding.Merged }; // Its pull request merged after it finished.
        }

        history = history.WithSession(fact);
        if (card.Progress?.PullRequest is { } pr)
        {
            history = history.WithPullRequest(PullRequestOf(history, card, fact, pr, now));
        }

        _last[card.Id] = (card, now);
        return history;
    }

    private static PullRequestFact PullRequestOf(DailyHistory history, SessionCard card, SessionFact session, PullRequestInfo pr, DateTimeOffset now)
    {
        var had = history.PullRequests.FirstOrDefault(p => p.Repository == pr.Repository && p.Number == pr.Number);
        var merged = pr.State == PullRequestState.Merged;
        var closed = pr.State == PullRequestState.Closed;
        return new PullRequestFact(pr.Repository, pr.Number, card.Title, session.Project, pr.OpenedAt ?? had?.OpenedAt ?? now)
        {
            MergedAt = merged ? pr.MergedAt ?? had?.MergedAt ?? now : null,
            ClosedAt = closed ? had?.ClosedAt ?? now : null,
            // The first result the checks came to; a later run doesn't change it.
            FirstChecks = had is { FirstChecks: not ChecksState.None } ? had.FirstChecks
                : pr.Checks is ChecksState.Passed or ChecksState.Failed ? pr.Checks : ChecksState.None,
            SessionId = card.Id,
            Folder = card.Folder,
            Branch = card.Branch,
            Url = pr.Url,
        };
    }

    /// <summary>How a session that is done ended: merged, reviewed, or put away without landing.</summary>
    public static SessionEnding EndingOf(SessionCard card, SessionFact? fact = null, bool left = false)
    {
        if (card.Progress?.PullRequest is { State: PullRequestState.Merged }
            || card.Detail.Contains("merged", StringComparison.OrdinalIgnoreCase)
            || fact?.Ending == SessionEnding.Merged)
        {
            return SessionEnding.Merged;
        }

        var finished = card.Status is SessionStatus.ReadyToArchive or SessionStatus.ReadyToReview
            || (fact?.Columns.Any(c => c.Column is SessionStatus.ReadyToReview or SessionStatus.ReadyToArchive) ?? false);
        if (card.Progress?.PullRequest is { State: PullRequestState.Closed } || (!finished && (card.IsArchived || left)))
        {
            return SessionEnding.Abandoned;
        }

        return SessionEnding.Reviewed;
    }

    /// <summary>Takes in tickets from the ticket sources, each counted towards its scope.</summary>
    public void ObserveTickets(IEnumerable<TicketFact> tickets)
    {
        lock (_gate)
        {
            Commit(_history.WithTickets(tickets.Select(t => t with { Project = ProjectOf(t.Key, t.Project) })));
        }
    }

    /// <summary>Asks the agent tool when the sessions first seen this run really started, so a backfill dates them right.</summary>
    public async ValueTask FillStartsAsync(IReadOnlyList<SessionCard> cards, CancellationToken ct)
    {
        if (StartOf is null)
        {
            return;
        }

        List<SessionCard> unknown;
        lock (_gate)
        {
            unknown = [.. cards.Where(c => _startUnknown.Contains(c.Id))];
        }

        foreach (var card in unknown)
        {
            DateTimeOffset? start;
            try
            {
                start = await StartOf(card, ct);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                start = null;
            }

            lock (_gate)
            {
                _startUnknown.Remove(card.Id);
                if (start is { } at && _history.Session(card.Id) is { } fact && at < fact.StartedAt)
                {
                    Commit(_history.WithSession(fact with { StartedAt = at }));
                }
            }
        }
    }

    private void Commit(DailyHistory history)
    {
        if (ReferenceEquals(history, _history) || history == _history)
        {
            return;
        }

        _history = history;
        _dirty = true;
        ThreadPool.QueueUserWorkItem(_ => Changed?.Invoke(this, EventArgs.Empty));
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

/// <summary>Days as the dashboard counts them: calendar days where the host is.</summary>
public static class HistoryDays
{
    /// <summary>The day a moment falls on, in a time zone.</summary>
    public static DateOnly DayOf(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    /// <summary>The moment a day starts, in a time zone.</summary>
    public static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    /// <summary>A stretch of time cut at midnight: the minutes that fall on each day.</summary>
    public static IEnumerable<(DateOnly Day, double Minutes)> Split(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        while (from < to)
        {
            var day = DayOf(from, zone);
            var next = StartOf(day.AddDays(1), zone);
            var end = next < to ? next : to;
            if (end <= from)
            {
                yield break;
            }

            yield return (day, (end - from).TotalMinutes);
            from = end;
        }
    }
}
