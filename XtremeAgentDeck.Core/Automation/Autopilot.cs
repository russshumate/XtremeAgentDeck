using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Remote;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>
/// Everything a companion shows about the host working on its own: the trigger rules and whether they run, and what
/// the autopilot did lately. Sent whole: it is small.
/// </summary>
public sealed record AutopilotState
{
    /// <summary>Whether triggers run, their rules, and what paused them.</summary>
    public TriggerSettings Triggers { get; init; } = new();

    /// <summary>The names of the host's feed sources, for a rule's source ("Jira", "GitHub").</summary>
    public ImmutableList<string> Sources { get; init; } = [];

    /// <summary>What the autopilot did lately, newest first.</summary>
    public ImmutableList<AutopilotEvent> Recent { get; init; } = [];
}

/// <summary>Something the autopilot did or saw, for its log and the "while you were away" digest.</summary>
/// <param name="At">When.</param>
/// <param name="Kind">What kind of thing: one of <see cref="AutopilotEvent"/>'s constants.</param>
/// <param name="Key">The item's key, such as a ticket key; blank when it has none.</param>
/// <param name="Title">The item's or session's title.</param>
/// <param name="Text">One line on what happened.</param>
public sealed record AutopilotEvent(DateTimeOffset At, string Kind, string Key, string Title, string Text)
{
    public const string Started = "started";
    public const string Summarizing = "summarizing";
    public const string Failed = "failed";
    public const string Skipped = "skipped";
    public const string Finished = "finished";

    /// <summary>The time, for the log: "14:05".</summary>
    public string AtText => At.ToLocalTime().ToString("HH:mm");

    /// <summary>The line the log shows.</summary>
    public string Line => Key.Length > 0 ? $"{Key}: {Text}" : Text;
}

/// <summary>Work the autopilot started, so its card can say so and its report can be followed.</summary>
public sealed record StartedWork(
    string ItemId, string Key, string Title, string Url, NewWorkAction Mode, string Repository, string Folder, string Branch, DateTimeOffset At)
{
    /// <summary>When you said go ahead, for work that was summarized first.</summary>
    public DateTimeOffset? GoAheadAt { get; init; }

    /// <summary>True for a summary that waits for your go-ahead.</summary>
    public bool AwaitsGoAhead => Mode == NewWorkAction.Summarize && GoAheadAt is null;

    /// <summary>What the card says about how it started.</summary>
    public string TriggerText => Mode != NewWorkAction.Summarize
        ? $"Started on its own from {Name}"
        : GoAheadAt is null ? $"Summarizing {Name} for you" : $"Working on {Name} after your go-ahead";

    private string Name => Key.Length > 0 ? Key : "a new item";
}

/// <summary>What the autopilot remembers between runs: the items it has dealt with, the work it started, its log.</summary>
public sealed record AutopilotMemory
{
    public const string Section = "memory";

    /// <summary>The most log lines kept.</summary>
    public const int JournalKept = 500;

    /// <summary>Items already dealt with, by id, with when: they are never started twice.</summary>
    public ImmutableDictionary<string, DateTimeOffset> Handled { get; init; } = ImmutableDictionary.Create<string, DateTimeOffset>(StringComparer.Ordinal);

    /// <summary>The work the autopilot started.</summary>
    public ImmutableList<StartedWork> Started { get; init; } = [];

    /// <summary>What it did, oldest first.</summary>
    public ImmutableList<AutopilotEvent> Journal { get; init; } = [];

    public AutopilotMemory Log(AutopilotEvent entry) =>
        this with { Journal = Journal.Count >= JournalKept ? Journal.RemoveRange(0, Journal.Count - JournalKept + 1).Add(entry) : Journal.Add(entry) };
}

/// <summary>
/// The host working on its own: trigger rules decide what happens to new work, and work that starts gets a branch,
/// a worktree and an agent with no one at the desk. It lives on the host, next to the agents; its settings are kept in
/// the host's settings, and every companion edits them through commands.
/// </summary>
public sealed class Autopilot : IHostAutomation
{
    /// <summary>Who the audit log names for what the autopilot does.</summary>
    public static DeviceRef Device { get; } = new("autopilot", "Autopilot", IsLocal: true);

    private readonly HostEngine _engine;
    private readonly ISettingsStore _settings;
    private readonly ISettingsStore _memoryStore;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _acting = new(1, 1);
    private TriggerSettings _triggers = new();
    private AutopilotMemory _memory = new();

    // Reports already logged, by session, so each is logged once.
    private readonly Dictionary<string, WorkReport> _reported = new(StringComparer.Ordinal);

    public Autopilot(HostEngine engine, ISettingsStore settings, TimeProvider? time = null, ISettingsStore? memory = null)
    {
        _engine = engine;
        _settings = settings;
        _memoryStore = memory ?? settings;
        Time = time ?? engine.Time;
        engine.Automation = this;
        engine.BoardChanged += (_, _) => FollowReports();
    }

    public TimeProvider Time { get; }

    /// <summary>True when a repository folder is there to start work in; the sample host's made-up folders always are.</summary>
    public Func<string, bool> RepositoryExists { get; init; } = Directory.Exists;

    /// <summary>The names of the host's feed sources, for the rules' source choices.</summary>
    public ImmutableList<string> SourceNames { get; init; } = [];

    /// <summary>The repository for an item when its rule names none: the scope's, when the scope has exactly one.</summary>
    public Func<FeedItem, CancellationToken, ValueTask<string?>> RepositoryFor { get; init; } = (_, _) => ValueTask.FromResult<string?>(null);

    /// <summary>The trigger settings now.</summary>
    public TriggerSettings Triggers
    {
        get
        {
            lock (_gate)
            {
                return _triggers;
            }
        }
    }

    /// <summary>What the autopilot remembers now.</summary>
    public AutopilotMemory Memory
    {
        get
        {
            lock (_gate)
            {
                return _memory;
            }
        }
    }

    /// <summary>Raised after anything a companion shows changed.</summary>
    public event EventHandler? Changed;

    /// <summary>Reads the host's saved settings and what the autopilot remembers.</summary>
    public async ValueTask LoadAsync(CancellationToken ct)
    {
        var triggers = await _settings.LoadAsync(TriggerSettings.Section, new TriggerSettings(), ct);
        var memory = await _memoryStore.LoadAsync(AutopilotMemory.Section, new AutopilotMemory(), ct);
        lock (_gate)
        {
            _triggers = triggers;
            _memory = memory;
        }

        _engine.Republish();
        Announce();
    }

    /// <summary>Follows the feed until cancelled, acting on new work as the rules say.</summary>
    public async Task RunAsync(IAsyncEnumerable<FeedSnapshot> feed, CancellationToken ct)
    {
        try
        {
            await foreach (var snapshot in feed.WithCancellation(ct))
            {
                try
                {
                    await OnFeedAsync(snapshot, ct);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Failed, "", "", $"The autopilot ran into a problem: {e.Message}"), ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Looks at the feed for new work: an item that changed since triggers were turned on, that the autopilot hasn't
    /// dealt with, and that has no session on the board yet. The first matching rule decides what happens to it.
    /// </summary>
    public async ValueTask OnFeedAsync(FeedSnapshot snapshot, CancellationToken ct)
    {
        await _acting.WaitAsync(ct);
        try
        {
            var triggers = Triggers;
            if (!triggers.IsOn || triggers.IsPaused)
            {
                return;
            }

            var since = triggers.OnSince ?? DateTimeOffset.MaxValue;
            var handled = Memory.Handled;
            var cards = _engine.Cards;
            foreach (var item in snapshot.Items.Where(i => i.When > since && !handled.ContainsKey(i.Id)).OrderBy(i => i.When))
            {
                ct.ThrowIfCancellationRequested();
                var decision = triggers.Decide(item);
                if (decision.Action == NewWorkAction.WaitForYou || decision.Rule is not { } rule)
                {
                    // Nothing to do yet: a label added later can still make it match.
                    continue;
                }

                if (HasSession(item, cards))
                {
                    await HandledAsync(item, new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Skipped, item.Key, item.Title, "Already has a session on the board, so nothing new started."), ct);
                    continue;
                }

                var repository = rule.Repository.Trim() is { Length: > 0 } named ? named : await RepositoryFor(item, ct) ?? "";
                if (repository.Length == 0)
                {
                    await HandledAsync(item, new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Failed, item.Key, item.Title,
                        "Matched a rule, but there is no repository to start in: name one in the rule, or give its scope one repository."), ct);
                    continue;
                }

                await StartAsync(item, rule, repository, ct);
            }
        }
        finally
        {
            _acting.Release();
        }
    }

    /// <summary>Starts work on an item: a branch and worktree of its own, and an agent with no one at the desk.</summary>
    private async ValueTask StartAsync(FeedItem item, TriggerRule rule, string repository, CancellationToken ct)
    {
        var request = RequestFor(item, rule.Action, repository);
        // Marked first, so a slow start can't start it twice.
        await HandledAsync(item, null, ct);
        var result = await _engine.Starter.StartAsync(request, ct);
        var now = Time.GetUtcNow();
        if (!result.Succeeded)
        {
            await RememberAsync(new AutopilotEvent(now, AutopilotEvent.Failed, item.Key, item.Title, $"Couldn't start: {result.Message}"), ct);
            await _engine.LogAsync(Device, "Couldn't start a session", detail: $"{item.Key} {result.Message}", succeeded: false);
            return;
        }

        var work = new StartedWork(item.Id, item.Key, item.Title, item.Url, rule.Action, repository, result.Folder ?? "", result.Branch ?? request.Branch ?? "", now);
        lock (_gate)
        {
            _memory = _memory with { Started = _memory.Started.Add(work) };
        }

        var text = rule.Action == NewWorkAction.Summarize
            ? $"Reading it to summarize, on {work.Branch}."
            : $"Started on its own on {work.Branch}.";
        await RememberAsync(new AutopilotEvent(now, rule.Action == NewWorkAction.Summarize ? AutopilotEvent.Summarizing : AutopilotEvent.Started, item.Key, item.Title, text), ct);
        await _engine.LogAsync(Device, rule.Action == NewWorkAction.Summarize ? "Started a summary" : "Started a session", detail: $"{item.Key} {item.Title} in {repository}");
        _engine.Republish();
    }

    /// <summary>
    /// The task an unattended session gets: the item, with its link back, what it may not do on its own, and the report
    /// it ends with.
    /// </summary>
    public static NewSessionRequest RequestFor(FeedItem item, NewWorkAction action, string repository)
    {
        var work = WorkLink.TaskFor(item.KeyText.Length > 0 ? item.KeyText : item.Key, item.Title, item.Body, item.Url);
        var branch = WorkLink.BranchFor(item.Key, item.Title);
        if (action == NewWorkAction.Summarize)
        {
            // Read only, in Claude Code's plan mode: nothing changes until you say go ahead.
            var summarize = "Summarize" + work["Work on".Length..];
            return new NewSessionRequest(repository, $"{summarize}\n\n{SummaryInstructions}", branch) { Use = BranchUse.NewName, ReadOnly = true };
        }

        var task = $"{work}\n\n{UnattendedRules}\n\n{WorkReports.Instructions}";
        return new NewSessionRequest(repository, task, branch) { Use = BranchUse.NewName };
    }

    /// <summary>What an unattended session may not do on its own.</summary>
    public const string UnattendedRules =
        "No one is at the desk: you are working on this on your own. Work only in this branch. "
        + "Don't push, deploy, send email or delete data; those always stop for approval.";

    /// <summary>What a summary session is asked to do: read, summarize, suggest, and wait.</summary>
    public const string SummaryInstructions =
        "No one is at the desk. Read this and the code it touches, without changing anything: no edits, no commits. "
        + "Then write a short summary: what it asks, where it lands in the code, what could go wrong, and the next step you suggest. "
        + "Then stop and wait for the go-ahead. End your summary with the line:\nReport: findings";

    /// <summary>What a summary session is told when you say go ahead.</summary>
    public const string GoAheadText =
        "Go ahead with the next step you suggested; you may leave plan mode for it. " + UnattendedRules + "\n\n" + WorkReports.Instructions;

    /// <summary>True when a session on the board already works on the item: by its key, or by its link.</summary>
    private static bool HasSession(FeedItem item, IEnumerable<SessionCard> cards) =>
        cards.Any(c => (item.Key.Length > 0 && TicketKeys.In(c).Contains(item.Key, StringComparer.OrdinalIgnoreCase))
            || (item.Url.Length > 0 && c.SourceLink?.ToString() == item.Url));

    /// <summary>Marks an item dealt with, and logs why when there is something to say.</summary>
    private async ValueTask HandledAsync(FeedItem item, AutopilotEvent? why, CancellationToken ct)
    {
        lock (_gate)
        {
            _memory = _memory with { Handled = _memory.Handled.SetItem(item.Id, Time.GetUtcNow()) };
            if (why is not null)
            {
                _memory = _memory.Log(why);
            }
        }

        await SaveMemoryAsync(ct);
        if (why is not null)
        {
            Announce();
        }
    }

    private async ValueTask RememberAsync(AutopilotEvent entry, CancellationToken ct)
    {
        lock (_gate)
        {
            _memory = _memory.Log(entry);
        }

        await SaveMemoryAsync(ct);
        Announce();
    }

    private ValueTask SaveMemoryAsync(CancellationToken ct) => _memoryStore.SaveAsync(AutopilotMemory.Section, Memory, ct);

    /// <summary>The work the autopilot started that a card belongs to, by the card's folder.</summary>
    public StartedWork? WorkOf(SessionCard card)
    {
        if (card.Folder.Length == 0)
        {
            return null;
        }

        var folder = SameFolder(card.Folder);
        return Memory.Started.LastOrDefault(w => w.Folder.Length > 0 && SameFolder(w.Folder) == folder);
    }

    private static string SameFolder(string folder)
    {
        var plain = folder.Replace('\\', '/').TrimEnd('/');
        return OperatingSystem.IsWindows() ? plain.ToLowerInvariant() : plain;
    }

    /// <summary>The cards as the board shows them: a card the autopilot started says how it started.</summary>
    public IReadOnlyList<SessionCard> Decorate(IReadOnlyList<SessionCard> cards)
    {
        if (Memory.Started.IsEmpty)
        {
            return cards;
        }

        return [.. cards.Select(c => WorkOf(c) is { } work
            ? c with { Trigger = work.TriggerText, AwaitsGoAhead = work.AwaitsGoAhead && c.Status != SessionStatus.Working }
            : c)];
    }

    /// <summary>Logs the report each session the autopilot started ends with, once.</summary>
    private void FollowReports()
    {
        var entries = new List<AutopilotEvent>();
        foreach (var card in _engine.Cards.Where(c => c.HasTrigger && c.HasReport))
        {
            lock (_gate)
            {
                if (_reported.TryGetValue(card.Id, out var earlier) && earlier == card.Report)
                {
                    continue;
                }

                _reported[card.Id] = card.Report;
            }

            var work = WorkOf(card);
            var text = $"Finished: {card.ReportText}.";
            if (work is null || Memory.Journal.Any(e => e.Kind == AutopilotEvent.Finished && e.Key == work.Key && e.At >= work.At && e.Text == text))
            {
                continue;
            }

            entries.Add(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Finished, work.Key, work.Title, text));
        }

        foreach (var entry in entries)
        {
            _ = RememberAsync(entry, CancellationToken.None).AsTask();
        }
    }

    /// <summary>Where things stand, for every companion.</summary>
    public AutopilotState State()
    {
        lock (_gate)
        {
            return new AutopilotState
            {
                Triggers = _triggers,
                Sources = SourceNames,
                Recent = [.. _memory.Journal.TakeLast(30).Reverse()],
            };
        }
    }

    public AutopilotUpdate Update() => new(State());

    /// <summary>Does what a companion asks of the autopilot.</summary>
    public async ValueTask<CommandResult> ExecuteAsync(DeviceRef device, AutomationCommand command, CancellationToken ct) => command switch
    {
        SaveTriggersCommand save => await SaveTriggersAsync(save.Triggers, ct),
        GoAheadCommand go => await GoAheadAsync(go.Session, ct),
        _ => CommandResult.Failed("The host doesn't know that command."),
    };

    /// <summary>Your go-ahead for a summary: the agent carries on with the next step it suggested.</summary>
    private async ValueTask<CommandResult> GoAheadAsync(string sessionId, CancellationToken ct)
    {
        if (_engine.Cards.FirstOrDefault(c => c.Id == sessionId) is not { } card)
        {
            return CommandResult.Failed("That session isn't on the host any more.");
        }

        if (WorkOf(card) is not { AwaitsGoAhead: true } work)
        {
            return CommandResult.Failed("That session isn't waiting for a go-ahead.");
        }

        var result = await _engine.Agents.ReplyAsync(card, GoAheadText, ct);
        if (!result.Succeeded)
        {
            return result;
        }

        lock (_gate)
        {
            _memory = _memory with { Started = _memory.Started.Replace(work, work with { GoAheadAt = Time.GetUtcNow() }) };
        }

        await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Started, work.Key, work.Title, "You said go ahead after its summary."), ct);
        _engine.Republish();
        return CommandResult.Ok($"Go ahead: {result.Message}");
    }

    private async ValueTask<CommandResult> SaveTriggersAsync(TriggerSettings wanted, CancellationToken ct)
    {
        if (wanted.Rules.FirstOrDefault(r => r.Action != NewWorkAction.WaitForYou && r.Enabled && !IsUsableRepository(r.Repository)) is { } bad)
        {
            return CommandResult.Failed($"The rule \u201C{bad.Summary}\u201D needs a repository folder on the host to start work in.");
        }

        TriggerSettings saved;
        lock (_gate)
        {
            var now = Time.GetUtcNow();
            saved = wanted with
            {
                // Turning triggers on starts a new "since": what is in the feed already isn't new work.
                OnSince = wanted.IsOn ? (_triggers.IsOn ? _triggers.OnSince ?? now : now) : null,
                // Pauses are the host's to keep; only resuming clears them.
                PausedBy = _triggers.PausedBy,
                PausedAt = _triggers.PausedAt,
            };
            _triggers = saved;
        }

        await _settings.SaveAsync(TriggerSettings.Section, saved, ct);
        Announce();
        return CommandResult.Ok(saved.StateText);
    }

    /// <summary>A rule that starts work needs a folder: one given, or blank for the scope's own repository.</summary>
    private bool IsUsableRepository(string repository) =>
        repository.Trim().Length == 0 || RepositoryExists(repository.Trim());

    /// <summary>Tells every companion where things stand.</summary>
    private void Announce()
    {
        _engine.Broadcast(Update());
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
