using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Remote;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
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

    /// <summary>How many agents and heavy jobs may run at once.</summary>
    public LimitSettings Limits { get; init; } = new();

    /// <summary>The agents running now, in every pool.</summary>
    public int Running { get; init; }

    /// <summary>The agents running now in the Start pool: sessions you started.</summary>
    public int RunningStart { get; init; }

    /// <summary>The agents at work now in the Long pool: sessions on the Shelf.</summary>
    public int RunningLong { get; init; }

    /// <summary>The agents running now in the Auto pool: sessions the Autopilot started.</summary>
    public int RunningAuto { get; init; }

    /// <summary>How many run in one pool.</summary>
    public int RunningIn(SlotPool pool) => pool switch
    {
        SlotPool.Long => RunningLong,
        SlotPool.Auto => RunningAuto,
        _ => RunningStart,
    };

    /// <summary>Work waiting for a free slot, oldest first.</summary>
    public ImmutableList<QueuedWork> Queue { get; init; } = [];

    /// <summary>Heavy builds and test runs: running, and waiting their turn.</summary>
    public int HeavyRunning { get; init; }

    public int HeavyWaiting { get; init; }

    /// <summary>The actions an agent never takes without you.</summary>
    public GuardrailSettings Guardrails { get; init; } = new();

    /// <summary>The worktrees, the free disk space and any warning, as last looked.</summary>
    public HousekeepingReport Housekeeping { get; init; } = HousekeepingReport.Empty;

    public HousekeepingSettings HousekeepingSettings { get; init; } = new();

    /// <summary>The helper in Claude Desktop: whether one listens, how many requests wait, and how to start one.</summary>
    public DesktopHelperState DesktopHelper { get; init; } = new();

    /// <summary>What the agents cost today, estimated at API prices.</summary>
    public decimal SpentToday { get; init; }

    /// <summary>True when today's spend reached the limit.</summary>
    public bool SpendLimitReached { get; init; }

    /// <summary>Today's spend against the limit: "Today: $6.40 of $25.00".</summary>
    public string SpendText => Limits.DailySpendLimit > 0
        ? $"Today: {SessionCard.Money(SpentToday)} of {SessionCard.Money(Limits.DailySpendLimit)}{(SpendLimitReached ? ". The limit is reached: triggers wait until tomorrow, and running agents finish their turn." : "")}"
        : $"Today: {SessionCard.Money(SpentToday)}, with no limit";

    /// <summary>
    /// One line on the slots: "Start 2 of 3 · Long 1 of 5 · Auto 0 of 3 · 1 waiting for a free slot · 1 of 2 builds and
    /// test runs".
    /// </summary>
    public string SlotsText
    {
        get
        {
            var parts = new List<string>(SlotPools.Order.Select(p => $"{p} {RunningIn(p)} of {Limits.SizeOf(p)}"));
            if (!Queue.IsEmpty)
            {
                parts.Add($"{Queue.Count} waiting for a free slot");
            }

            parts.Add($"{HeavyRunning} of {Limits.MaxHeavyJobs} builds and test runs");
            if (HeavyWaiting > 0)
            {
                parts.Add($"{HeavyWaiting} waiting their turn");
            }

            return string.Join(" · ", parts);
        }
    }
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
    public const string Queued = "queued";
    public const string Paused = "paused";
    public const string Guarded = "guarded";
    public const string Shipped = "shipped";
    public const string Stuck = "stuck";
    public const string Progressed = "progressed";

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

    /// <summary>Work waiting for a free slot, oldest first.</summary>
    public ImmutableList<QueuedWork> Queue { get; init; } = [];

    /// <summary>What went wrong setting up a new worktree, by its folder, so its card can say so.</summary>
    public ImmutableDictionary<string, string> SetupNotes { get; init; } = ImmutableDictionary.Create<string, string>(StringComparer.Ordinal);

    /// <summary>The most setup notes kept.</summary>
    public const int SetupNotesKept = 100;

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
    private LimitSettings _limits = new();
    private GuardrailSettings _guardrails = new();
    private HousekeepingSettings _housekeepingSettings = new();
    private HousekeepingReport _housekeeping = HousekeepingReport.Empty;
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
        _heavy = new HeavyJobGate(Time);
        _heavy.Changed += OnHeavyJobsChanged;
        engine.BoardChanged += (_, _) =>
        {
            FollowReports();
            // A session that just finished may have a pull request to follow.
            _ = FollowAsync(force: false, CancellationToken.None).AsTask();
            // An agent that finished frees a slot for the work waiting.
            if (!Memory.Queue.IsEmpty)
            {
                _ = PumpAsync(CancellationToken.None).AsTask();
            }

            // The count of agents running, and the warning when more run than you allow, follow the board at once.
            if (RunningKey() != Volatile.Read(ref _announcedRunning))
            {
                Announce();
            }
        };
    }

    /// <summary>Follows finished work past its session: pull request, checks, review, merge, deployment, ticket.</summary>
    public WorkFollower? Follower
    {
        get => _follower;
        init
        {
            _follower = value;
            if (value is not null)
            {
                value.Changed += (_, _) => _engine.Republish();
                value.Reached += (_, reached) =>
                {
                    var work = WorkOf(reached.Card);
                    var kind = reached.Step.StartsWith("Merged", StringComparison.Ordinal) || reached.Step.StartsWith("Deployed", StringComparison.Ordinal)
                        || reached.Step.EndsWith(" was closed.", StringComparison.Ordinal)
                        ? AutopilotEvent.Shipped
                        : reached.Step.StartsWith("Checks failed", StringComparison.Ordinal) || reached.Step.StartsWith("Changes were asked", StringComparison.Ordinal)
                            ? AutopilotEvent.Stuck
                            : AutopilotEvent.Progressed;
                    _ = RememberAsync(new AutopilotEvent(Time.GetUtcNow(), kind, work?.Key ?? TicketKeys.In(reached.Card).FirstOrDefault() ?? "", reached.Card.Title, reached.Step), CancellationToken.None).AsTask();
                };
            }
        }
    }

    private readonly WorkFollower? _follower;

    /// <summary>Reads how far finished work came, for the cards due a look; with <paramref name="force"/>, every one now.</summary>
    public async ValueTask FollowAsync(bool force, CancellationToken ct)
    {
        if (_follower is not { } follower || Interlocked.Exchange(ref _following, 1) == 1)
        {
            return;
        }

        try
        {
            await follower.FollowAsync(_engine.Cards, ct, force);
        }
        finally
        {
            Volatile.Write(ref _following, 0);
        }
    }

    private int _following;

    /// <summary>The slots for heavy builds and test runs, shared by every agent; the hooks hold a heavy command here.</summary>
    public HeavyJobGate HeavyJobs
    {
        get => _heavy;
        init
        {
            _heavy.Changed -= OnHeavyJobsChanged;
            _heavy = value;
            _heavy.Changed += OnHeavyJobsChanged;
        }
    }

    private readonly HeavyJobGate _heavy;

    private void OnHeavyJobsChanged(object? sender, EventArgs e)
    {
        _engine.Republish();
        Announce();
    }

    /// <summary>The actions an agent never takes without you, now.</summary>
    public GuardrailSettings Guardrails
    {
        get
        {
            lock (_gate)
            {
                return _guardrails;
            }
        }
    }

    /// <summary>
    /// The action a tool call is, when it is one the agent never takes without you and the session is unattended (a
    /// trigger started it, or Away mode is on, or the guardrails cover every session); null otherwise. Each stop is
    /// logged, for the digest.
    /// </summary>
    public string? GuardFor(string tool, string command, string folder, string sessionTitle = "")
    {
        var guardrails = Guardrails;
        if (guardrails.Check(tool, command) is not { } action)
        {
            return null;
        }

        var work = WorkIn(folder);
        if (!(guardrails.EverySession || _engine.Agents.IsAway || work is not null))
        {
            return null;
        }

        var line = command.ReplaceLineEndings(" ").Trim();
        line = line.Length > 120 ? line[..117] + "…" : line.Length > 0 ? line : tool;
        lock (_gate)
        {
            // Asked about again (the same step, read again): logged once.
            if (!_guardLogged.Add($"{SameFolder(work?.Folder ?? folder)}|{line}"))
            {
                return action.Name;
            }
        }

        _ = RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Guarded, work?.Key ?? "", work?.Title ?? sessionTitle,
            $"Stopped for your approval: {action.Name.ToLowerInvariant()} ({line})."), CancellationToken.None).AsTask();
        return action.Name;
    }

    private readonly HashSet<string> _guardLogged = new(StringComparer.Ordinal);

    /// <summary>For the deck's hooks: the action a Claude Code tool call is, when it needs you.</summary>
    public string? GuardFor(HookCall call) =>
        GuardFor(call.ToolName ?? "", call.Command.Length > 0 ? call.Command : call.Request, call.Cwd,
            _engine.Cards.FirstOrDefault(c => c.Id == call.SessionId)?.Title ?? "");

    /// <summary>The work the autopilot started in a folder, or in one of its subfolders.</summary>
    private StartedWork? WorkIn(string folder)
    {
        if (folder.Length == 0)
        {
            return null;
        }

        var f = SameFolder(folder);
        return Memory.Started.LastOrDefault(w => w.Folder.Length > 0 && (f == SameFolder(w.Folder) || f.StartsWith(SameFolder(w.Folder) + "/", StringComparison.Ordinal)));
    }

    /// <summary>The limits now.</summary>
    public LimitSettings Limits
    {
        get
        {
            lock (_gate)
            {
                return _limits;
            }
        }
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
        var limits = (await _settings.LoadAsync(LimitSettings.Section, new LimitSettings(), ct)).Checked();
        var guardrails = await _settings.LoadAsync(GuardrailSettings.Section, new GuardrailSettings(), ct);
        var housekeeping = await _settings.LoadAsync(HousekeepingSettings.Section, new HousekeepingSettings(), ct);
        var memory = await _memoryStore.LoadAsync(AutopilotMemory.Section, new AutopilotMemory(), ct);
        await ReadArchivedAsync(ct);
        lock (_gate)
        {
            _triggers = triggers;
            _limits = limits;
            _guardrails = guardrails;
            _housekeepingSettings = housekeeping;
            _memory = memory;
        }

        _heavy.SetMax(limits.MaxHeavyJobs);
        _engine.Republish();
        Announce();
    }

    /// <summary>Follows the feed until cancelled, acting on new work as the rules say.</summary>
    public async Task RunAsync(IAsyncEnumerable<FeedSnapshot> feed, CancellationToken ct)
    {
        _ = TickAsync(ct);
        // The board as it is now: finished work already on it is followed at once, not at the first tick.
        _ = FollowAsync(force: true, ct).AsTask();
        if (WorktreeKeeper is not null)
        {
            _ = Task.Run(() => ScanAtStartAsync(ct), ct);
        }
        try
        {
            await foreach (var snapshot in feed.WithCancellation(ct))
            {
                try
                {
                    await OnFeedAsync(snapshot, ct);
                    // The feed knows tickets' states: a ticket closed shows on its card's progress.
                    await FollowAsync(force: false, ct);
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
    /// The first look at the worktrees. The sessions say which repositories to look in, and may not be read yet: then it
    /// looks once more when they are, rather than leave the list half empty until the next look.
    /// </summary>
    private async Task ScanAtStartAsync(CancellationToken ct)
    {
        var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool HasSessions() => _engine.Cards.Any(c => c.Folder.Length > 0);
        void OnBoard(object? sender, BoardDelta e)
        {
            if (HasSessions())
            {
                read.TrySetResult();
            }
        }

        _engine.BoardChanged += OnBoard;
        try
        {
            var early = !HasSessions();
            await ScanAsync(ct);
            if (early)
            {
                await read.Task.WaitAsync(ct);
                await ScanAsync(ct);
            }
        }
        finally
        {
            _engine.BoardChanged -= OnBoard;
        }
    }

    /// <summary>How often the autopilot looks again on its own: today's spend, and waiting work after a new day.</summary>
    public TimeSpan TickEvery { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>How often the worktrees and disk space are looked at on their own.</summary>
    public TimeSpan ScanEvery { get; init; } = TimeSpan.FromMinutes(30);

    private async Task TickAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TickEvery, Time, ct);
                await ReadArchivedAsync(ct);
                await PumpAsync(ct);
                await FollowAsync(force: false, ct);
                if (WorktreeKeeper is not null && Time.GetUtcNow() - Housekeeping.At >= ScanEvery)
                {
                    await ScanAsync(ct);
                }

                Announce();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Failed, "", "", $"The autopilot ran into a problem: {e.Message}"), CancellationToken.None);
            }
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

            if (SpendLimitReached())
            {
                // New work stays in the feed: it is still new tomorrow, when the day's spend starts again.
                var today = DateOnly.FromDateTime(Time.GetLocalNow().DateTime);
                if (_limitLogged != today)
                {
                    _limitLogged = today;
                    await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Paused, "", "",
                        $"Today's spend limit is reached ({SessionCard.Money(SpentToday())} of {SessionCard.Money(Limits.DailySpendLimit)}): triggers wait until tomorrow; running agents finish their turn."), ct);
                }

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

        await PumpIfAskedAsync(ct);
    }

    /// <summary>Starts work on an item, or queues it for a free slot: a branch and worktree of its own, and an agent with no one at the desk.</summary>
    private async ValueTask StartAsync(FeedItem item, TriggerRule rule, string repository, CancellationToken ct)
    {
        var request = RequestFor(item, rule.Action, repository, await RepositoryAsync(repository, ct));
        // Marked first, so a slow start can't start it twice.
        await HandledAsync(item, null, ct);
        var work = new QueuedWork(Guid.NewGuid().ToString("N")[..8], repository, request.Task, request.Branch ?? "", item.Title, Time.GetUtcNow())
        {
            ItemId = item.Id,
            Key = item.Key,
            Url = item.Url,
            Mode = rule.Action,
            ReadOnly = request.ReadOnly,
            Use = BranchUse.NewName,
        };
        await StartOrQueueAsync(work, ct);
    }

    /// <summary>
    /// Starts the work now when an agent slot is free; otherwise it waits in Working as "waiting for a free slot" and
    /// starts on its own when one frees up.
    /// </summary>
    private async ValueTask<CommandResult> StartOrQueueAsync(QueuedWork work, CancellationToken ct)
    {
        var pool = PoolOf(work);
        if ((work.Mode != NewWorkAction.WaitForYou && StartsHeld() is not null) || RunningCount(pool) >= Limits.SizeOf(pool))
        {
            lock (_gate)
            {
                _memory = _memory with { Queue = _memory.Queue.Add(work) };
            }

            var why = (work.Mode != NewWorkAction.WaitForYou ? StartsHeld() : null) ?? $"waiting for a free {pool} slot ({RunningCount(pool)} of {Limits.SizeOf(pool)} {pool} slots taken)";
            await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Queued, work.Key, work.Title, $"Queued: {why}."), ct);
            _engine.Republish();
            return CommandResult.Ok($"Queued: {why}. It starts on its own when there is room.");
        }

        return await LaunchAsync(work, ct);
    }

    /// <summary>The pool work goes in once it starts: Auto for what a trigger started, Start for what you started.</summary>
    public static SlotPool PoolOf(QueuedWork work) => work.Mode == NewWorkAction.WaitForYou ? SlotPool.Start : SlotPool.Auto;

    /// <summary>Why queued work may not start now even with a free slot; null when it may.</summary>
    private string? StartsHeld() =>
        Triggers.IsPaused ? $"triggers are paused by {Triggers.PausedBy}"
        : SpendLimitReached() ? $"the day's spend limit is reached ({SessionCard.Money(SpentToday())} of {SessionCard.Money(Limits.DailySpendLimit)})" : null;

    /// <summary>What the agents cost today, as the meter reads it; nothing without a meter.</summary>
    public ISpendMeter? Spend { get; init; }

    /// <summary>What the agents cost today, estimated at API prices.</summary>
    public decimal SpentToday() => Spend?.SpentOn(Time.GetUtcNow()) ?? 0m;

    /// <summary>True when today's spend reached the limit: triggers pause until tomorrow, running agents finish their turn.</summary>
    public bool SpendLimitReached() => Limits.DailySpendLimit > 0 && SpentToday() >= Limits.DailySpendLimit;

    // The day the limit was last logged as reached, so it is logged once a day.
    private DateOnly? _limitLogged;

    /// <summary>Starts queued or new work now.</summary>
    private async ValueTask<CommandResult> LaunchAsync(QueuedWork queued, CancellationToken ct)
    {
        // While its worktree is made and set up, the work shows on the board with how far it is.
        var request = queued.Request with
        {
            OnProgress = text =>
            {
                lock (_gate)
                {
                    _preparing[queued.Id] = (queued, text);
                }

                _engine.Republish();
            },
        };
        if (queued.Mode != NewWorkAction.WaitForYou && await RepositoryAsync(queued.Repository, ct) is { HasInstructions: true } setup)
        {
            // Unattended work never starts without its repository's rules: when the file isn't there, nothing starts.
            request = request with { RequiredFile = setup.InstructionsFile.Trim() };
        }

        lock (_gate)
        {
            _launching.Add((queued.Id, Time.GetUtcNow(), PoolOf(queued)));
        }

        NewSessionResult result;
        try
        {
            result = await _engine.Starter.StartAsync(request, ct);
        }
        finally
        {
            lock (_gate)
            {
                _preparing.Remove(queued.Id);
            }
        }

        var now = Time.GetUtcNow();
        if (!result.Warnings.IsEmpty && result.Folder is { Length: > 0 } setUp)
        {
            // The work started (or its worktree is kept) all the same: its card says what went wrong.
            await SetupWentWrongAsync(queued, result, setUp, ct);
        }

        if (!result.Succeeded)
        {
            lock (_gate)
            {
                _launching.RemoveAll(l => l.Id == queued.Id);
            }

            if (queued.Mode != NewWorkAction.WaitForYou)
            {
                await RememberAsync(new AutopilotEvent(now, AutopilotEvent.Failed, queued.Key, queued.Title, $"Couldn't start: {result.Message}"), ct);
                await _engine.LogAsync(Device, "Couldn't start a session", detail: $"{queued.Key} {result.Message}", succeeded: false);
            }

            return new CommandResult(false, result.Message);
        }

        lock (_gate)
        {
            // Counted as running until its agent shows on the board.
            var at = _launching.FindIndex(l => l.Id == queued.Id);
            if (at >= 0)
            {
                _launching[at] = (result.Folder ?? queued.Id, now, _launching[at].Pool);
            }
        }

        if (queued.Mode == NewWorkAction.WaitForYou)
        {
            // Started by hand (and maybe queued first): the audit log has the command already.
            await RememberAsync(new AutopilotEvent(now, AutopilotEvent.Started, queued.Key, queued.Title, $"Started what you asked for, on {result.Branch}."), ct);

            _engine.Republish();
            return new CommandResult(true, result.Message);
        }

        var work = new StartedWork(queued.ItemId, queued.Key, queued.Title, queued.Url, queued.Mode, queued.Repository, result.Folder ?? "", result.Branch ?? queued.Branch, now);
        lock (_gate)
        {
            _memory = _memory with { Started = _memory.Started.Add(work) };
        }

        var text = queued.Mode == NewWorkAction.Summarize
            ? $"Reading it to summarize, on {work.Branch}."
            : $"Started on its own on {work.Branch}.";
        await RememberAsync(new AutopilotEvent(now, queued.Mode == NewWorkAction.Summarize ? AutopilotEvent.Summarizing : AutopilotEvent.Started, queued.Key, queued.Title, text), ct);
        await _engine.LogAsync(Device, queued.Mode == NewWorkAction.Summarize ? "Started a summary" : "Started a session", detail: $"{queued.Key} {queued.Title} in {queued.Repository}");
        _engine.Republish();
        return new CommandResult(true, result.Message);
    }

    /// <summary>
    /// Keeps what went wrong setting up a worktree, so its card says so, and logs it. The work started all the same,
    /// and the worktree stays as it is.
    /// </summary>
    private async ValueTask SetupWentWrongAsync(QueuedWork queued, NewSessionResult result, string folder, CancellationToken ct)
    {
        var note = $"Setup didn't fully work: {result.Warnings[0]}";
        lock (_gate)
        {
            var notes = _memory.SetupNotes.SetItem(SameFolder(folder), note);
            if (notes.Count > AutopilotMemory.SetupNotesKept)
            {
                notes = notes.Remove(notes.Keys.First(k => k != SameFolder(folder)));
            }

            _memory = _memory with { SetupNotes = notes };
        }

        await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Stuck, queued.Key, queued.Title,
            $"Setting up {result.Branch} didn't fully work: {string.Join(" ", result.Warnings)}"), ct);
        await _engine.LogAsync(Device, "A worktree's setup didn't fully work", detail: $"{result.Branch} {result.Warnings[0]}", succeeded: false);
    }

    /// <summary>The cards for work whose worktree is being made and set up now, before its agent starts.</summary>
    public const string PreparingPrefix = "preparing:";

    // Work whose worktree is being made and set up now, by its id, with how far it is.
    private readonly Dictionary<string, (QueuedWork Work, string Step)> _preparing = new(StringComparer.Ordinal);

    // Starts made lately whose agent may not show on the board yet: by folder, with when and the pool they go in.
    private readonly List<(string Id, DateTimeOffset At, SlotPool Pool)> _launching = [];

    /// <summary>How long a just-started agent counts as running before it shows on the board.</summary>
    public TimeSpan LaunchGrace { get; init; } = TimeSpan.FromMinutes(3);

    // The sessions archived on this desktop, as last read: an archived session holds no slot.
    private IReadOnlySet<string> _archivedIds = new HashSet<string>();
    private DesktopHelperState _desktopHelper = new();
    private ImmutableDictionary<string, string> _desktopAsks = ImmutableDictionary<string, string>.Empty;

    /// <summary>
    /// Takes what the host knows of the helper in Claude Desktop, and what each card waiting on it should say. Companions
    /// hear of it, and the cards are published again, only when something changed.
    /// </summary>
    public void SetDesktopHelper(DesktopHelperState state, ImmutableDictionary<string, string> asks)
    {
        bool stateChanged, asksChanged;
        lock (_gate)
        {
            stateChanged = state != _desktopHelper;
            asksChanged = asks.Count != _desktopAsks.Count || asks.Any(a => !_desktopAsks.TryGetValue(a.Key, out var v) || v != a.Value);
            _desktopHelper = state;
            _desktopAsks = asks;
        }

        if (asksChanged)
        {
            _engine.Republish();
        }

        if (stateChanged)
        {
            Announce();
        }
    }

    // The sessions on the Shelf, as last read: a shelved session holds a Long slot.
    private IReadOnlySet<string> _shelvedIds = new HashSet<string>();

    /// <summary>
    /// The slots held now in every pool, by the one rule of <see cref="AgentSlots.HoldsSlot"/> (a numbered folder's
    /// session until it is archived; any other only while at work), plus the ones just started that don't show on the
    /// board yet.
    /// </summary>
    public int RunningCount() => Enum.GetValues<SlotPool>().Sum(RunningCount);

    /// <summary>The agents running now in one pool (<see cref="AgentSlots.PoolOf"/>), the ones just started included.</summary>
    public int RunningCount(SlotPool pool)
    {
        // The engine's lock is never taken while this one is held: the engine calls in here under its own.
        var archived = Volatile.Read(ref _archivedIds);
        var shelved = Volatile.Read(ref _shelvedIds);
        var limits = Volatile.Read(ref _limits);
        var running = AgentSlots.Count(FolderPools.Mark(_engine.Cards
            .Select(c => c with { IsArchived = SessionArchive.IsArchived(c, archived), IsShelved = c.IsShelved || shelved.Contains(c.Id) }), limits)
            .Where(c => !c.Id.StartsWith(PreparingPrefix, StringComparison.Ordinal)), pool);
        var onBoard = _engine.Cards.Where(c => c.Folder.Length > 0).Select(c => SameFolder(c.Folder)).ToHashSet();
        var cutoff = Time.GetUtcNow() - LaunchGrace;
        lock (_gate)
        {
            _launching.RemoveAll(l => l.At < cutoff || onBoard.Contains(SameFolder(l.Id)));
            return running + _launching.Count(l => l.Pool == pool);
        }
    }

    /// <summary>How full each pool is, for the "more than you allow" warning.</summary>
    private IEnumerable<PoolUse> PoolUses(LimitSettings limits) =>
        [.. SlotPools.Order.Select(p => new PoolUse(p, RunningCount(p), limits.SizeOf(p)))];

    /// <summary>True when the pool the work goes in has a free slot.</summary>
    private bool HasRoomFor(QueuedWork work) => RunningCount(PoolOf(work)) < Limits.SizeOf(PoolOf(work));

    /// <summary>
    /// Starts queued work, oldest first, while there are free slots. When something else is acting, it leaves a note
    /// instead of waiting; whoever holds the lock looks for that note after letting go (<see cref="PumpIfAskedAsync"/>),
    /// so a free slot is never left unused until the next tick. The note is written before the lock is tried, and read
    /// after it is let go, so one of the two always sees the other.
    /// </summary>
    public async ValueTask PumpAsync(CancellationToken ct)
    {
        _pumpAgain = true;
        while (_pumpAgain && await _acting.WaitAsync(0, ct))
        {
            try
            {
                while (_pumpAgain)
                {
                    _pumpAgain = false;
                    // Work you started by hand starts whatever the day cost; triggered work waits for tomorrow past the limit.
                    // Each pool has its own room: Autopilot work waiting never holds up work you started, nor the other way.
                    while (!IsPaused
                        && Memory.Queue.FirstOrDefault(q => HasRoomFor(q) && (q.Mode == NewWorkAction.WaitForYou || StartsHeld() is null)) is { } next)
                    {
                        lock (_gate)
                        {
                            _memory = _memory with { Queue = _memory.Queue.Remove(next) };
                        }

                        await SaveMemoryAsync(ct);
                        await LaunchAsync(next, ct);
                    }
                }
            }
            finally
            {
                _acting.Release();
            }
        }
    }

    /// <summary>After letting go of the lock: pumps if a pump was asked for while it was held.</summary>
    private async ValueTask PumpIfAskedAsync(CancellationToken ct)
    {
        if (_pumpAgain)
        {
            await PumpAsync(ct);
        }
    }

    private volatile bool _pumpAgain;

    /// <summary>
    /// The task an unattended session gets: the item, with its link back, what it may not do on its own, and the report
    /// it ends with.
    /// </summary>
    /// <param name="setup">The repository's settings: its instructions come first, as its owner's rules.</param>
    public static NewSessionRequest RequestFor(FeedItem item, NewWorkAction action, string repository, RepositorySetup? setup = null)
    {
        var work = WorkLink.TaskFor(item.KeyText.Length > 0 ? item.KeyText : item.Key, item.Title, item.Body, item.Url);
        var branch = WorkLink.BranchFor(item.Key, item.Title);
        var first = OwnerRulesFor(setup) is { Length: > 0 } rules ? rules + "\n\n" : "";
        var required = setup is { HasInstructions: true } ? setup.InstructionsFile.Trim() : null;
        if (action == NewWorkAction.Summarize)
        {
            // Read only, in Claude Code's plan mode: nothing changes until you say go ahead.
            var summarize = "Summarize" + work["Work on".Length..];
            return new NewSessionRequest(repository, $"{first}{summarize}\n\n{SummaryInstructions}", branch)
            {
                Use = BranchUse.NewName,
                ReadOnly = true,
                RequiredFile = required,
            };
        }

        var task = $"{first}{work}\n\n{UnattendedRules}\n\n{WorkReports.Instructions}";
        return new NewSessionRequest(repository, task, branch) { Use = BranchUse.NewName, RequiredFile = required };
    }

    /// <summary>The heading of the repository owner's rules, as an unattended session's prompt starts with it.</summary>
    public const string OwnerRulesHeading = "The repository owner's rules come first.";

    /// <summary>
    /// What an unattended session is told about its repository's own instructions, before anything else; blank when the
    /// repository has none. They can add limits to the built-in rules, never lift them.
    /// </summary>
    public static string OwnerRulesFor(RepositorySetup? setup) =>
        setup is { HasInstructions: true }
            ? $"{OwnerRulesHeading} Before you look at anything else, read {setup.InstructionsFile.Trim()} in this repository and follow it: "
              + "it says how unattended work goes here, such as which kinds of work to investigate and report on but not build. "
              + "It can add limits to the rules below, never lift them: where the two differ, the stricter one wins."
            : "";

    /// <summary>What a summary session is told when you say go ahead, with its repository's rules first when it has any.</summary>
    public static string GoAheadFor(RepositorySetup? setup) =>
        OwnerRulesFor(setup) is { Length: > 0 } rules ? $"{rules}\n\n{GoAheadText}" : GoAheadText;

    /// <summary>The settings of the repository a folder is in, as saved now; null when it has none.</summary>
    private async ValueTask<RepositorySetup?> RepositoryAsync(string folder, CancellationToken ct) =>
        (await _settings.LoadAsync(RepositorySettings.Section, new RepositorySettings(), ct)).For(folder);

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
        var memory = Memory;
        var heavy = _heavy.State();
        List<(QueuedWork Work, string Step)> preparing;
        lock (_gate)
        {
            preparing = [.. _preparing.Values];
        }

        ImmutableDictionary<string, string> asks;
        lock (_gate)
        {
            asks = _desktopAsks;
        }

        if (memory.Started.IsEmpty && memory.Queue.IsEmpty && heavy.Waiting.IsEmpty && _follower is null && preparing.Count == 0 && memory.SetupNotes.IsEmpty
            && asks.IsEmpty)
        {
            return cards;
        }

        var waitingForBuild = heavy.Waiting.Select(w => w.SessionId).ToHashSet(StringComparer.Ordinal);
        var decorated = cards.Select(c =>
        {
            if (WorkOf(c) is { } work)
            {
                c = c with { Trigger = work.TriggerText, AwaitsGoAhead = work.AwaitsGoAhead && c.Status != SessionStatus.Working };
            }

            if (c.Folder.Length > 0 && memory.SetupNotes.TryGetValue(SameFolder(c.Folder), out var setup))
            {
                c = c with { Setup = setup };
            }

            if (_follower?.ProgressOf(c.Id) is { } progress)
            {
                c = Settle(c with { Progress = progress }, progress);
            }

            // What its request to Claude Desktop is waiting on, for the card to say.
            c = c with { DesktopAsk = asks.TryGetValue(c.Id, out var ask) ? ask : "" };

            return waitingForBuild.Contains(c.Id)
                ? c with { Detail = $"Waiting for a build slot ({heavy.Running.Count} of {heavy.Max} builds and test runs running)", Waiting = WaitingFor.BuildSlot }
                : c;
        });

        // Work waiting for a free slot shows in Working, oldest first, until it starts.
        var queued = memory.Queue.Select(q => new SessionCard(
            QueuedWork.CardPrefix + q.Id, q.Title, ProjectOf(q.Repository), q.Branch, "Claude Code", SessionStatus.Working,
            "Waiting for a free slot", q.QueuedAt)
        {
            FirstPrompt = q.Task,
            Folder = q.Repository,
            Waiting = WaitingFor.FreeSlot,
            Trigger = q.Mode == NewWorkAction.WaitForYou ? "" : q.Mode == NewWorkAction.Summarize ? $"Summarizing {q.Key} for you" : $"Started on its own from {q.Key}",
        });
        // Work whose worktree is being set up shows in Working too, with the step it is on.
        var settingUp = preparing.Select(p => new SessionCard(
            PreparingPrefix + p.Work.Id, p.Work.Title, ProjectOf(p.Work.Repository), p.Work.Branch, "Claude Code", SessionStatus.Working,
            p.Step, p.Work.QueuedAt)
        {
            FirstPrompt = p.Work.Task,
            Folder = p.Work.Repository,
            Trigger = p.Work.Mode == NewWorkAction.WaitForYou ? "" : p.Work.Mode == NewWorkAction.Summarize ? $"Summarizing {p.Work.Key} for you" : $"Started on its own from {p.Work.Key}",
        });
        return [.. decorated, .. queued, .. settingUp];
    }

    /// <summary>
    /// A card is done when its work is, not when its session ends: work whose pull request isn't merged (or whose ticket
    /// is open) stays in Ready to review, and work that is merged with its ticket closed is ready to archive, unless the
    /// session left uncommitted changes behind. A session that asks to be archived waits in Needs you until its work is done.
    /// </summary>
    public static SessionCard Settle(SessionCard card, WorkProgress progress)
    {
        if (progress.PullRequest is not { } pr)
        {
            return card;
        }

        if (card.Status == SessionStatus.ReadyToArchive && !progress.IsDone)
        {
            var why = pr.State != PullRequestState.Merged
                ? $"PR #{pr.Number} isn't merged yet"
                : $"{progress.TicketKey} is still open";
            return card.NotShipped(why);
        }

        var waits = card.Status == SessionStatus.ReadyToReview || (card.Status == SessionStatus.NeedsYou && card.AsksToArchive);
        if (waits && progress.IsDone && !card.Detail.Contains("Uncommitted changes", StringComparison.Ordinal))
        {
            return card with { Status = SessionStatus.ReadyToArchive, Wait = WaitKind.None, Detail = $"Done: {progress.Text}" };
        }

        return card;
    }

    private static string ProjectOf(string repository) => repository.Replace('\\', '/').TrimEnd('/').Split('/')[^1];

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
        var start = RunningCount(SlotPool.Start);
        var @long = RunningCount(SlotPool.Long);
        var auto = RunningCount(SlotPool.Auto);
        var heavy = _heavy.State();
        var spent = SpentToday();
        var reached = SpendLimitReached();
        lock (_gate)
        {
            return new AutopilotState
            {
                Triggers = _triggers,
                Sources = SourceNames,
                // Enough for a "while you were away" digest on any device: the last three days, at most 120 lines.
                Recent = [.. _memory.Journal.Where(e => e.At >= Time.GetUtcNow().AddDays(-3)).TakeLast(120).Reverse()],
                Limits = _limits,
                Guardrails = _guardrails,
                // The warnings are made again from the count now, not kept from the last look at the disk.
                Housekeeping = _housekeeping with
                {
                    Warnings = Automation.Housekeeping.Warnings(_housekeeping.FreeBytes, _housekeepingSettings,
                        [new(SlotPool.Start, start, _limits.MaxStart), new(SlotPool.Long, @long, _limits.MaxLong), new(SlotPool.Auto, auto, _limits.MaxAuto)]),
                },
                HousekeepingSettings = _housekeepingSettings,
                DesktopHelper = _desktopHelper,
                Running = start + @long + auto,
                RunningStart = start,
                RunningLong = @long,
                RunningAuto = auto,
                Queue = _memory.Queue,
                HeavyRunning = heavy.Running.Count,
                HeavyWaiting = heavy.Waiting.Count,
                SpentToday = Math.Round(spent, 2),
                SpendLimitReached = reached,
            };
        }
    }

    public AutopilotUpdate Update() => new(State());

    /// <summary>Does what a companion asks of the autopilot.</summary>
    public async ValueTask<CommandResult> ExecuteAsync(DeviceRef device, AutomationCommand command, CancellationToken ct) => command switch
    {
        SaveTriggersCommand save => await SaveTriggersAsync(save.Triggers, ct),
        GoAheadCommand go => await GoAheadAsync(go.Session, ct),
        SaveLimitsCommand limits => await SaveLimitsAsync(limits.Limits, ct),
        ResumeTriggersCommand => await ResumeAsync(ct),
        ReviewCommand review => await ReviewAsync(review, ct),
        ScanWorktreesCommand => await ScanAsync(ct),
        CleanWorktreesCommand clean => await CleanAsync(clean.Paths, ct),
        TidyUpCommand tidy => await TidyUpAsync(tidy.Session, ct),
        SaveHousekeepingCommand save => await SaveHousekeepingAsync(save.Settings, ct),
        SaveGuardrailsCommand guardrails => await SaveGuardrailsAsync(guardrails.Guardrails, ct),
        _ => CommandResult.Failed("The host doesn't know that command."),
    };

    /// <summary>
    /// Pauses triggers, and the work waiting for a slot, until you resume them: what the kill switch does. Returns a line
    /// for the kill switch's answer.
    /// </summary>
    public async ValueTask<string> PauseAsync(string by, CancellationToken ct)
    {
        TriggerSettings saved;
        lock (_gate)
        {
            _triggers = _triggers with { PausedBy = by, PausedAt = Time.GetUtcNow() };
            saved = _triggers;
        }

        await _settings.SaveAsync(TriggerSettings.Section, saved, ct);
        var waiting = Memory.Queue.Count;
        await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Paused, "", "",
            $"Paused by {by}: no trigger starts new work{(waiting > 0 ? $", and {waiting} waiting stay waiting," : "")} until you resume."), ct);
        return waiting > 0
            ? $"Triggers are paused, and {waiting} waiting {(waiting == 1 ? "piece of work stays" : "pieces of work stay")} waiting, until you resume them."
            : "Triggers are paused until you resume them.";
    }

    /// <summary>Resumes triggers after the kill switch: new work is acted on again, and waiting work starts as slots free up.</summary>
    private async ValueTask<CommandResult> ResumeAsync(CancellationToken ct)
    {
        TriggerSettings saved;
        lock (_gate)
        {
            if (!_triggers.IsPaused)
            {
                return CommandResult.Ok("Triggers aren't paused.");
            }

            // What arrived while paused isn't new work: it waits for you, like anything already in the feed.
            saved = _triggers with { PausedBy = "", PausedAt = null, OnSince = _triggers.IsOn ? Time.GetUtcNow() : null };
            _triggers = saved;
        }

        await _settings.SaveAsync(TriggerSettings.Section, saved, ct);
        await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Started, "", "", "You resumed triggers."), ct);
        await PumpAsync(ct);
        return CommandResult.Ok(saved.StateText);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, DateTimeOffset Activity, ReviewData? Data)> _changes = new(StringComparer.Ordinal);

    /// <summary>What a session's work changed, from its folder; the sample host makes it up.</summary>
    public Func<SessionCard, ReviewData?> ChangesOf { get; init; } = card => GitDiff.Read(card.Folder);

    /// <summary>
    /// What a finished session changed, with its pull request beside it: for review in the app. Only sessions whose work
    /// goes on past them (ended, on a branch of their own) have a review.
    /// </summary>
    public ValueTask<ReviewData?> ReviewAsync(SessionCard card, CancellationToken ct)
    {
        if (!WorkFollower.IsFollowed(card) || card.Status == SessionStatus.NeedsYou && !card.HasReport)
        {
            return ValueTask.FromResult<ReviewData?>(null);
        }

        return new(Task.Run(() =>
        {
            // The details refresh with every board change; git is asked again only now and then.
            var now = Time.GetUtcNow();
            ReviewData? changes;
            if (_changes.TryGetValue(card.Id, out var cached) && now - cached.At < TimeSpan.FromSeconds(20) && cached.Activity == card.LastActivity)
            {
                changes = cached.Data;
            }
            else
            {
                changes = ChangesOf(card);
                _changes[card.Id] = (now, card.LastActivity, changes);
            }

            if (changes is null)
            {
                return null;
            }

            var pr = _follower?.ProgressOf(card.Id)?.PullRequest;
            return changes with { PullRequest = pr, MergeBlocked = ReviewData.WhyNotMerge(pr) };
        }, ct));
    }

    /// <summary>Your review: approve and merge the pull request, or send the work back to its agent with your comment.</summary>
    private async ValueTask<CommandResult> ReviewAsync(ReviewCommand review, CancellationToken ct)
    {
        if (_engine.Cards.FirstOrDefault(c => c.Id == review.Session) is not { } card)
        {
            return CommandResult.Failed("That session isn't on the host any more.");
        }

        var key = WorkOf(card)?.Key ?? TicketKeys.In(card).FirstOrDefault() ?? "";
        if (!review.Approve)
        {
            if (string.IsNullOrWhiteSpace(review.Comment))
            {
                return CommandResult.Failed("Say what to change before you send it back.");
            }

            var sent = await _engine.Agents.ReplyAsync(card, SendBackText(review.Comment.Trim()), ct);
            if (sent.Succeeded)
            {
                await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Progressed, key, card.Title, $"You sent it back: {review.Comment.Trim()}"), ct);
            }

            return sent;
        }

        // Approving merges: only what the guardrails allow, and only what is ready.
        var pr = _follower?.ProgressOf(card.Id)?.PullRequest;
        if (ReviewData.WhyNotMerge(pr) is { Length: > 0 } why)
        {
            return CommandResult.Failed(why);
        }

        var (merged, message) = await _follower!.Pulls.MergeAsync(pr!.Repository, pr.Number, ct);
        if (merged)
        {
            await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Shipped, key, card.Title, $"You approved and merged PR #{pr.Number}."), ct);
            await FollowAsync(force: true, ct);
        }

        return new CommandResult(merged, message);
    }

    // ── Housekeeping ────────────────────────────────────────────────────────────

    /// <summary>Finds, measures and removes the worktrees made for sessions; none on a host that doesn't keep house.</summary>
    public IWorktreeKeeper? WorktreeKeeper { get; init; }

    /// <summary>Repositories to look in besides the sessions' own (the scopes').</summary>
    public Func<CancellationToken, ValueTask<IReadOnlyList<string>>> MoreRepositories { get; init; } = _ => ValueTask.FromResult<IReadOnlyList<string>>([]);

    /// <summary>The sessions archived on this desktop, by id.</summary>
    public Func<CancellationToken, ValueTask<IReadOnlySet<string>>> ArchivedSessions { get; init; } = _ => ValueTask.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    /// <summary>Reads which sessions are archived or shelved again, so an archived session gives its slot back and a shelved one moves to Long.</summary>
    public async ValueTask ReadArchivedAsync(CancellationToken ct)
    {
        Volatile.Write(ref _archivedIds, await ArchivedSessions(ct));
        Volatile.Write(ref _shelvedIds, await ShelvedSessions(ct));
    }

    /// <summary>The sessions on the Shelf on this desktop, by id: they hold Long slots, not the ones they started in.</summary>
    public Func<CancellationToken, ValueTask<IReadOnlySet<string>>> ShelvedSessions { get; init; } = _ => ValueTask.FromResult<IReadOnlySet<string>>(new HashSet<string>());

    /// <summary>What the last look found.</summary>
    public HousekeepingReport Housekeeping
    {
        get
        {
            lock (_gate)
            {
                return _housekeeping;
            }
        }
    }

    /// <summary>
    /// Looks at the worktrees made for sessions, the free disk space and the agents running; warns when they pass a
    /// limit; and, when you asked for it, cleans up merged worktrees older than you set.
    /// </summary>
    public async ValueTask<CommandResult> ScanAsync(CancellationToken ct)
    {
        if (WorktreeKeeper is not { } keeper)
        {
            return CommandResult.Failed("This host doesn't keep house.");
        }

        var cards = _engine.Cards;
        var repositories = cards.Where(c => c.Folder.Length > 0 && !c.IsQueued).Select(c => SessionRules.RepositoryOf(c.Folder))
            .Concat(await MoreRepositories(ct)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var archived = await ArchivedSessions(ct);
        Volatile.Write(ref _archivedIds, archived);
        var found = await Task.Run(() => keeper.Scan(repositories), ct);
        var trees = found.Select(w =>
        {
            var sessions = cards.Where(c => c.Folder.Length > 0 && SameFolder(c.Folder) == SameFolder(w.Path)).ToList();
            return w with
            {
                Session = sessions.FirstOrDefault()?.Title ?? "",
                IsArchived = sessions.Count > 0 && sessions.All(c => SessionArchive.IsArchived(c, archived)),
                IsRunning = IsRunningIn(cards, w.Path),
            };
        }).OrderByDescending(w => w.CanClean).ThenBy(w => w.Created).ToImmutableList();
        var settings = HousekeepingSettings;
        var free = repositories.Count > 0 ? keeper.FreeBytes(repositories[0]) : -1;
        var report = new HousekeepingReport(trees, free, Time.GetUtcNow())
        {
            Warnings = Housekeeping_Warnings(free, settings),
        };
        lock (_gate)
        {
            _housekeeping = report;
        }

        if (settings.AutoCleanMergedAfterDays > 0)
        {
            var old = trees.Where(w => w.IsMerged && w.CanClean && Time.GetUtcNow() - w.Created > TimeSpan.FromDays(settings.AutoCleanMergedAfterDays)).Select(w => w.Path).ToList();
            if (old.Count > 0)
            {
                return await CleanAsync([.. old], ct, onItsOwn: true);
            }
        }

        Announce();
        return CommandResult.Ok(report.SummaryText);
    }

    private ImmutableList<string> Housekeeping_Warnings(long free, HousekeepingSettings settings) =>
        Automation.Housekeeping.Warnings(free, settings, PoolUses(Limits));

    /// <summary>The housekeeping settings now.</summary>
    public HousekeepingSettings HousekeepingSettings
    {
        get
        {
            lock (_gate)
            {
                return _housekeepingSettings;
            }
        }
    }

    /// <summary>True when a session with a running process works in the folder, or in one inside it, whatever its column.</summary>
    private static bool IsRunningIn(IEnumerable<SessionCard> cards, string folder) =>
        cards.Any(c => c.ProcessId > 0 && c.Folder.Length > 0 && (SameFolder(c.Folder) + "/").StartsWith(SameFolder(folder) + "/", StringComparison.Ordinal));

    /// <summary>Removes the worktrees asked for that may go (merged or archived, nothing uncommitted, no session running in them); never another.</summary>
    private async ValueTask<CommandResult> CleanAsync(ImmutableList<string> paths, CancellationToken ct, bool onItsOwn = false)
    {
        if (WorktreeKeeper is not { } keeper)
        {
            return CommandResult.Failed("This host doesn't keep house.");
        }

        var listed = Housekeeping.Worktrees;
        var removed = 0;
        var kept = new List<string>();
        foreach (var path in paths)
        {
            if (listed.FirstOrDefault(w => SameFolder(w.Path) == SameFolder(path)) is not { } tree)
            {
                continue;
            }

            // Asked again now: a session may have started in it, or ended, since it was listed.
            tree = tree with { IsRunning = IsRunningIn(_engine.Cards, tree.Path) };
            if (!tree.CanClean)
            {
                kept.Add($"{tree.Name} ({tree.StateText.ToLowerInvariant()})");
                continue;
            }

            if (await Task.Run(() => keeper.Remove(tree), ct) is { } why)
            {
                kept.Add($"{tree.Name} ({why.TrimEnd('.')})");
                continue;
            }

            removed++;
            await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Progressed, "", tree.Session,
                $"{(onItsOwn ? "Cleaned up on its own" : "Cleaned up")}: the worktree {tree.Name} ({tree.SizeText}), {(tree.IsMerged ? "merged" : "its session archived")}."), ct);
        }

        await ScanAfterCleanAsync(ct);
        var message = removed == 0 ? "Nothing was removed." : $"Removed {removed} worktree{(removed == 1 ? "" : "s")}.";
        return kept.Count == 0 ? CommandResult.Ok(message) : CommandResult.Ok($"{message} Kept: {string.Join(", ", kept)}.");
    }

    private async ValueTask ScanAfterCleanAsync(CancellationToken ct)
    {
        var settings = HousekeepingSettings;
        try
        {
            // Look again, without cleaning on its own a second time.
            lock (_gate)
            {
                _housekeepingSettings = settings with { AutoCleanMergedAfterDays = 0 };
            }

            await ScanAsync(ct);
        }
        finally
        {
            lock (_gate)
            {
                _housekeepingSettings = settings;
            }
        }
    }

    /// <summary>
    /// One click on a finished card: removes its worktree, so the card can be archived. When the worktree has unfinished
    /// work (uncommitted changes, or commits that are neither merged nor pushed), nothing is done and it says why.
    /// </summary>
    private async ValueTask<CommandResult> TidyUpAsync(string sessionId, CancellationToken ct)
    {
        if (_engine.Cards.FirstOrDefault(c => c.Id == sessionId) is not { } card)
        {
            return CommandResult.Failed("That session isn't on the host any more.");
        }

        // By its process, not its column: a session whose work is merged is ready to archive while its process is still open.
        if (card.ProcessId > 0)
        {
            return CommandResult.Failed("That session is still running. Tidy it up once it has finished.");
        }

        if (WorktreeKeeper is not { } keeper || card.Folder.Length == 0 || !GitWorktreeKeeper.IsSessionWorktree(card.Folder.StartsWith('~') ? "/" + card.Folder.TrimStart('~', '/') : card.Folder))
        {
            return CommandResult.Ok("It has no worktree of its own to remove.");
        }

        var tree = (await Task.Run(() => keeper.Scan([SessionRules.RepositoryOf(card.Folder)]), ct))
            .FirstOrDefault(w => SameFolder(w.Path) == SameFolder(card.Folder));
        if (tree is null)
        {
            return CommandResult.Ok("Its worktree is gone already.");
        }

        if (IsRunningIn(_engine.Cards, tree.Path))
        {
            return CommandResult.Failed("Kept its worktree and didn't archive it: another session is still running in it.");
        }

        if (tree.UnfinishedText is { Length: > 0 } unfinished)
        {
            return CommandResult.Failed($"Kept its worktree and didn't archive it: {unfinished}.");
        }

        if (await Task.Run(() => keeper.Remove(tree), ct) is { } why)
        {
            return CommandResult.Failed($"Couldn't remove its worktree: {why}");
        }

        await RememberAsync(new AutopilotEvent(Time.GetUtcNow(), AutopilotEvent.Progressed, WorkOf(card)?.Key ?? "", card.Title, $"Tidied up: removed the worktree {tree.Name} ({tree.SizeText})."), ct);
        await ScanAfterCleanAsync(ct);
        return CommandResult.Ok($"Removed its worktree ({tree.SizeText}).");
    }

    private async ValueTask<CommandResult> SaveHousekeepingAsync(HousekeepingSettings wanted, CancellationToken ct)
    {
        var settings = wanted with { MinFreeGb = Math.Clamp(wanted.MinFreeGb, 0, 10_000), AutoCleanMergedAfterDays = Math.Clamp(wanted.AutoCleanMergedAfterDays, 0, 365) };
        lock (_gate)
        {
            _housekeepingSettings = settings;
        }

        await _settings.SaveAsync(HousekeepingSettings.Section, settings, ct);
        Announce();
        var desktop = settings.ArchiveInDesktop
            ? " Archiving a card archives its session in Claude Desktop too, through the helper."
            : " Archiving stays on the board: Claude Desktop keeps its sessions.";
        return CommandResult.Ok((settings.AutoCleanMergedAfterDays > 0
            ? $"Saved: merged worktrees are cleaned up on their own after {settings.AutoCleanMergedAfterDays} days; a warning under {settings.MinFreeGb} GB free."
            : $"Saved: worktrees are cleaned up only when you say; a warning under {settings.MinFreeGb} GB free.") + desktop);
    }

    /// <summary>What the agent is told when you send its work back.</summary>
    public static string SendBackText(string comment) =>
        $"Your work was reviewed and sent back with this comment:\n\n{comment}\n\nMake the change in this branch, then end with a report line as before.";

    /// <summary>True while the kill switch holds new work.</summary>
    public bool IsPaused => Triggers.IsPaused;

    private async ValueTask<CommandResult> SaveGuardrailsAsync(GuardrailSettings wanted, CancellationToken ct)
    {
        if (wanted.Actions.SelectMany(a => a.Commands.Concat(a.Tools)).FirstOrDefault(p => !GuardrailSettings.IsValidPattern(p)) is { } bad)
        {
            return CommandResult.Failed($"\u201C{bad}\u201D isn't a pattern the deck can use.");
        }

        lock (_gate)
        {
            _guardrails = wanted;
        }

        await _settings.SaveAsync(GuardrailSettings.Section, wanted, ct);
        Announce();
        return CommandResult.Ok(wanted.NamesText is { Length: > 0 } names
            ? $"Saved: {names} always stop for your approval{(wanted.EverySession ? " in every session" : " in unattended sessions")}."
            : "Saved: nothing stops for your approval. Unattended agents may push, deploy, send email and delete data.");
    }

    private async ValueTask<CommandResult> SaveLimitsAsync(LimitSettings wanted, CancellationToken ct)
    {
        var limits = wanted.Checked();
        lock (_gate)
        {
            _limits = limits;
        }

        await _settings.SaveAsync(LimitSettings.Section, limits, ct);
        _heavy.SetMax(limits.MaxHeavyJobs);
        Announce();
        await PumpAsync(ct);
        return CommandResult.Ok($"Saved: {limits.MaxStart} Start, {limits.MaxLong} Long and {limits.MaxAuto} Auto agent slots, {limits.MaxHeavyJobs} builds or test runs at once, "
            + (limits.DailySpendLimit > 0 ? $"and {SessionCard.Money(limits.DailySpendLimit)} a day." : "and no daily spend limit.")
            + FolderPools.SavedText(limits));
    }

    /// <summary>Work you started by hand: now when an agent slot is free, else it waits for one.</summary>
    public async ValueTask<CommandResult> StartAsync(NewSessionRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Repository) || string.IsNullOrWhiteSpace(request.Task))
        {
            var refused = await _engine.Starter.StartAsync(request, ct);
            return new CommandResult(refused.Succeeded, refused.Message);
        }

        var work = new QueuedWork(Guid.NewGuid().ToString("N")[..8], request.Repository.Trim(), request.Task.Trim(),
            string.IsNullOrWhiteSpace(request.Branch) ? Worktrees.BranchFor(request.Task) : request.Branch.Trim(),
            WorkLink.TitleOf(request.Task), Time.GetUtcNow())
        {
            Use = request.Use,
            ReadOnly = request.ReadOnly,
        };
        CommandResult result;
        await _acting.WaitAsync(ct);
        try
        {
            result = await StartOrQueueAsync(work, ct);
        }
        finally
        {
            _acting.Release();
        }

        await PumpIfAskedAsync(ct);
        return result;
    }

    /// <summary>
    /// Starts work you asked for on a ticket, the way Start work on a feed item does, now or when a Start slot frees up:
    /// the ticket is the task (after its repository's instructions, when it has any), in a branch named after its key.
    /// The item is marked dealt with first, so a trigger rule that matches it (its auto-start label) doesn't start it twice.
    /// </summary>
    public async ValueTask<CommandResult> StartOnAsync(FeedItem item, string repository, CancellationToken ct)
    {
        var folder = (repository ?? "").Trim();
        var request = HandRequestFor(item, folder, folder.Length > 0 ? await RepositoryAsync(folder, ct) : null);
        if (folder.Length == 0)
        {
            var refused = await _engine.Starter.StartAsync(request, ct);
            return new CommandResult(refused.Succeeded, refused.Message);
        }

        var work = new QueuedWork(Guid.NewGuid().ToString("N")[..8], folder, request.Task, request.Branch ?? "", item.Title, Time.GetUtcNow())
        {
            ItemId = item.Id,
            Key = item.Key,
            Url = item.Url,
            Mode = NewWorkAction.WaitForYou,
            Use = request.Use,
        };
        CommandResult result;
        await _acting.WaitAsync(ct);
        try
        {
            await HandledAsync(item, null, ct);
            result = await StartOrQueueAsync(work, ct);
        }
        finally
        {
            _acting.Release();
        }

        await PumpIfAskedAsync(ct);
        return result;
    }

    /// <summary>
    /// The task for work you start on a ticket: the ticket, with its link back, in a branch named after its key; the
    /// repository owner's rules come first when the repository has instructions. Someone asked for it, so it carries
    /// none of the unattended rules.
    /// </summary>
    public static NewSessionRequest HandRequestFor(FeedItem item, string repository, RepositorySetup? setup = null)
    {
        var work = WorkLink.TaskFor(item.KeyText.Length > 0 ? item.KeyText : item.Key, item.Title, item.Body, item.Url);
        var first = OwnerRulesFor(setup) is { Length: > 0 } rules ? rules + "\n\n" : "";
        return new NewSessionRequest(repository, first + work, WorkLink.BranchFor(item.Key, item.Title)) { Use = BranchUse.NewName };
    }

    /// <summary>The label a ticket filed with "Start an agent on it" also gets; blank for none.</summary>
    public string AutoStartLabel => Triggers.AutoStartLabelText;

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

        var result = await _engine.Agents.ReplyAsync(card, GoAheadFor(await RepositoryAsync(work.Repository, ct)), ct);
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
                AutoStartLabel = wanted.AutoStartLabelText,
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
    // The running counts last sent to companions, one per pool.
    private string _announcedRunning = "";

    // The running counts now, one per pool, to compare with the ones last sent.
    private string RunningKey() => string.Join("/", Enum.GetValues<SlotPool>().Select(RunningCount));

    private void Announce()
    {
        var update = Update();
        Volatile.Write(ref _announcedRunning, $"{update.State.RunningStart}/{update.State.RunningLong}/{update.State.RunningAuto}");
        _engine.Broadcast(update);
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
