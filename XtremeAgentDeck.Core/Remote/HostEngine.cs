using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>Who is asking the host for something: this desktop, or a paired device.</summary>
/// <param name="Id">The device's id; "local" for the companion on the host itself.</param>
/// <param name="Name">The name the device was paired under.</param>
/// <param name="IsLocal">True for the companion running on the host desktop.</param>
public sealed record DeviceRef(string Id, string Name, bool IsLocal = false)
{
    /// <summary>What the device may do: everything (your own devices), or only look (a teammate's).</summary>
    public DeviceAccess Access { get; init; } = DeviceAccess.FullControl;

    /// <summary>For a read-only device, the part of the board its owner shared; every session when null.</summary>
    public Board.BoardScope? Shares { get; init; }

    /// <summary>True when the device may only look.</summary>
    public bool IsReadOnly => Access == DeviceAccess.ReadOnly;

    /// <summary>True when the device may see the session.</summary>
    public bool MaySee(SessionCard card) => !IsReadOnly || Shares is null || Shares.IsAll || Shares.Includes(card);

    /// <summary>The companion on the host desktop itself.</summary>
    public static DeviceRef ThisDesktop { get; } = new("local", "This desktop", IsLocal: true);
}

/// <summary>What a paired device may do on the host.</summary>
public enum DeviceAccess
{
    /// <summary>Everything: your own devices.</summary>
    FullControl,

    /// <summary>Only look, at the part of the board its owner shared: a teammate's device. The host refuses its commands.</summary>
    ReadOnly,
}

/// <summary>
/// The way a companion reaches the host: the same on the host desktop (in the same process) and on any other
/// device (over the network). A companion holds no sessions of its own; everything it shows comes through here.
/// </summary>
public interface IHostLink
{
    /// <summary>
    /// The board, then everything that changes: board updates (the whole board first, unless the host still has the
    /// changes since <paramref name="sinceVersion"/>), the approvals waiting, and notices. Ends when the link closes.
    /// </summary>
    IAsyncEnumerable<HostMessage> WatchAsync(long sinceVersion, CancellationToken ct);

    /// <summary>One session in depth; null when the host no longer has it.</summary>
    ValueTask<SessionDetails?> GetDetailsAsync(string sessionId, CancellationToken ct);

    /// <summary>Asks the host to do something.</summary>
    ValueTask<CommandResult> SendAsync(HostCommand command, CancellationToken ct);

    /// <summary>
    /// The host's daily history: what was still open at <paramref name="from"/>, and everything since. Null when the host
    /// keeps none (or can't be reached).
    /// </summary>
    ValueTask<Dashboard.DailyHistory?> GetHistoryAsync(DateTimeOffset from, CancellationToken ct) => ValueTask.FromResult<Dashboard.DailyHistory?>(null);
}

/// <summary>What the host does for the commands that act on agents. Each agent tool brings its own.</summary>
public interface IAgentControl
{
    ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct);

    ValueTask<CommandResult> SteerAsync(SessionCard session, string text, CancellationToken ct);

    ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct);

    ValueTask<CommandResult> StopAllAsync(IReadOnlyList<SessionCard> running, CancellationToken ct);

    /// <summary>True while sessions that stop wait for an answer from a companion.</summary>
    bool IsAway { get; }

    /// <summary>True when replies and approvals can reach the agents.</summary>
    bool CanAnswer { get; }

    /// <summary>
    /// Whether a reply can reach the session now. A quick reply is offered only when it can; the host checks again
    /// before it sends one that answers a notification.
    /// </summary>
    ReplyReach ReachOf(SessionCard session) => CanAnswer ? ReplyReach.Delivers : ReplyReach.None;

    ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct);

    /// <summary>The decisions waiting: permission prompts and other stops only you can decide.</summary>
    IReadOnlyList<Approval> Approvals { get; }

    /// <summary>Approves or denies a waiting decision.</summary>
    ValueTask<CommandResult> DecideAsync(string approvalId, bool allow, string? message, CancellationToken ct);

    /// <summary>Raised when <see cref="IsAway"/> or <see cref="CanAnswer"/> changes.</summary>
    event EventHandler? StatusChanged;
}

/// <summary>The host working on its own (triggers, limits, guardrails): what the engine hands its commands to.</summary>
public interface IHostAutomation
{
    /// <summary>Where it stands, for a companion that just connected.</summary>
    AutopilotUpdate Update();

    /// <summary>Does what a companion asks of it.</summary>
    ValueTask<CommandResult> ExecuteAsync(DeviceRef device, AutomationCommand command, CancellationToken ct);

    /// <summary>The cards as the board shows them, with what the automation adds (how a session started, and more).</summary>
    IReadOnlyList<SessionCard> Decorate(IReadOnlyList<SessionCard> cards);

    /// <summary>Starts a session you asked for, now or when an agent slot frees up.</summary>
    ValueTask<CommandResult> StartAsync(NewSessionRequest request, CancellationToken ct);

    /// <summary>
    /// Starts work you asked for on a ticket, as Start work on a feed item does, now or when a Start slot frees up.
    /// </summary>
    ValueTask<CommandResult> StartOnAsync(Feed.FeedItem item, string repository, CancellationToken ct) =>
        StartAsync(Automation.Autopilot.HandRequestFor(item, repository), ct);

    /// <summary>The label a ticket filed with "Start an agent on it" also gets, from the trigger settings; blank for none.</summary>
    string AutoStartLabel => "";

    /// <summary>What a finished session changed and where its pull request stands, for review; null when there is nothing to review.</summary>
    ValueTask<Automation.ReviewData?> ReviewAsync(SessionCard card, CancellationToken ct);

    /// <summary>The kill switch was pressed: nothing new starts on its own until you resume it.</summary>
    ValueTask<string> PauseAsync(string by, CancellationToken ct);
}

/// <summary>An agent tool the host can't drive: every command says so.</summary>
public sealed class NoAgentControl : IAgentControl
{
    private static ValueTask<CommandResult> No() => ValueTask.FromResult(CommandResult.Failed("This agent can't be driven from the deck."));

    public ValueTask<CommandResult> ReplyAsync(SessionCard session, string text, CancellationToken ct) => No();

    public ValueTask<CommandResult> SteerAsync(SessionCard session, string text, CancellationToken ct) => No();

    public ValueTask<CommandResult> InterruptAsync(SessionCard session, CancellationToken ct) => No();

    public ValueTask<CommandResult> StopAllAsync(IReadOnlyList<SessionCard> running, CancellationToken ct) => No();

    public bool IsAway => false;

    public bool CanAnswer => false;

    public ValueTask<CommandResult> SetAwayAsync(bool on, CancellationToken ct) => No();

    public IReadOnlyList<Approval> Approvals => [];

    public ValueTask<CommandResult> DecideAsync(string approvalId, bool allow, string? message, CancellationToken ct) => No();

    public event EventHandler? StatusChanged { add { } remove { } }
}

/// <summary>
/// The host: the engine on the desktop that runs the agents, and the single source of truth for every session.
/// It watches the agent tools, numbers each new state of the board, and hands every companion the board and its
/// changes. Commands from companions come back through here.
/// </summary>
public sealed class HostEngine
{
    private readonly ISessionSource _source;
    private readonly ISessionStarter _starter;
    private readonly IAgentControl _agents;
    private readonly object _gate = new();
    private readonly List<Subscriber> _subscribers = [];
    private ImmutableDictionary<string, CardData> _cards = ImmutableDictionary.Create<string, CardData>(StringComparer.Ordinal);
    private ImmutableList<string> _order = [];
    private long _version;

    // The agent tools' own view of the board, before pauses: what the kill switch and new pauses are judged by.
    private IReadOnlyList<SessionCard> _raw = [];
    private IImmutableDictionary<string, PauseEntry> _pauses = SessionPauses.Empty;
    private IImmutableDictionary<string, ImmutableList<Feed.TicketRef>> _tickets = SessionTickets.Empty;

    // The session you have open in an agent tool's app, as that app last said; its card is marked.
    private SelectedSession? _selected;

    // For catching a companion up: the version each card last changed at, and the cards removed lately.
    private readonly Dictionary<string, long> _changedAt = new(StringComparer.Ordinal);
    private readonly List<(string Id, long Version)> _removed = [];
    private long _forgottenBefore = 1;

    /// <summary>How many removed cards the host remembers, to send a reconnecting companion only what it missed.</summary>
    public int RemovedKept { get; init; } = 2000;

    /// <summary>
    /// Where the host keeps the sessions you paused. The host owns the list, so a session paused from any device
    /// is paused on every device. None keeps the list in memory only.
    /// </summary>
    public IPauseStore? PauseStore { get; init; }

    /// <summary>The sessions on hold now.</summary>
    public IImmutableDictionary<string, PauseEntry> Pauses
    {
        get
        {
            lock (_gate)
            {
                return _pauses;
            }
        }
    }

    /// <summary>
    /// Files a ticket made from a session with the host's own ticket source, where its token stays. None when the
    /// host has no source that files tickets.
    /// </summary>
    public Func<Feed.IssueReport, CancellationToken, ValueTask<Feed.IssueFiled>>? FileTicket { get; set; }

    /// <summary>
    /// Tells a ticket's source that work on it started (Jira moves it to In Progress); null when the source can't track
    /// that. None when the host has no ticket source.
    /// </summary>
    public Func<Feed.FeedItem, CancellationToken, ValueTask<Feed.WorkStarted?>>? MarkTicketStarted { get; set; }

    /// <summary>
    /// Where the host keeps the tickets made from sessions, so every device's card shows them. None keeps them in
    /// memory only.
    /// </summary>
    public ITicketLinkStore? TicketLinkStore { get; init; }

    /// <summary>The tickets made from sessions, by session.</summary>
    public IImmutableDictionary<string, ImmutableList<Feed.TicketRef>> SessionTicketLinks
    {
        get
        {
            lock (_gate)
            {
                return _tickets;
            }
        }
    }

    /// <summary>The session you have open in an agent tool's app now, as its app last said; null for none.</summary>
    public SelectedSession? Selected
    {
        get
        {
            lock (_gate)
            {
                return _selected;
            }
        }
    }

    /// <summary>Reads the tickets made from sessions from the store, and shows them on the cards.</summary>
    public async ValueTask LoadTicketLinksAsync(CancellationToken ct)
    {
        if (TicketLinkStore is null)
        {
            return;
        }

        var links = await TicketLinkStore.LoadAsync(ct);
        IReadOnlyList<SessionCard> raw;
        lock (_gate)
        {
            _tickets = links;
            raw = _raw;
        }

        Publish(raw);
    }

    /// <summary>
    /// Takes in which session an agent tool's app has selected now (null for none), and marks its card on every device.
    /// Returns the change, or null when no card changed.
    /// </summary>
    public BoardDelta? Select(SelectedSession? selected)
    {
        IReadOnlyList<SessionCard> raw;
        lock (_gate)
        {
            if (_selected == selected)
            {
                return null;
            }

            _selected = selected;
            raw = _raw;
        }

        return Publish(raw);
    }

    /// <summary>Reads the paused sessions from the store, and applies them to the board.</summary>
    public async ValueTask LoadPausesAsync(CancellationToken ct)
    {
        if (PauseStore is null)
        {
            return;
        }

        var pauses = await PauseStore.LoadAsync(ct);
        IReadOnlyList<SessionCard> raw;
        lock (_gate)
        {
            _pauses = pauses;
            raw = _raw;
        }

        Publish(raw);
    }

    public HostEngine(ISessionSource source, ISessionStarter starter, IAgentControl? agents = null, IAuditLog? audit = null, TimeProvider? time = null)
    {
        _source = source;
        _starter = starter;
        _agents = agents ?? new NoAgentControl();
        Audit = audit ?? new InMemoryAuditLog();
        Time = time ?? TimeProvider.System;
        _agents.StatusChanged += (_, _) =>
        {
            Broadcast(Status());
            Broadcast(ApprovalsNow());
            // Whether a reply reaches a session can change with it (a session the hooks hold for an answer).
            Republish();
        };
    }

    /// <summary>
    /// Every decision waiting, most urgent first, each with the session's title and project and the agent's last
    /// words for context.
    /// </summary>
    public ApprovalsUpdate ApprovalsNow()
    {
        ImmutableDictionary<string, CardData> cards;
        lock (_gate)
        {
            cards = _cards;
        }

        var enriched = _agents.Approvals.Select(a => cards.TryGetValue(a.SessionId, out var card)
            ? a with
            {
                Title = a.Title.Length > 0 ? a.Title : card.Title,
                Project = a.Project.Length > 0 ? a.Project : card.Project,
                Context = a.Context.Length > 0 ? a.Context : card.Detail,
            }
            : a);
        return new ApprovalsUpdate(ApprovalRanking.Rank(enriched));
    }

    /// <summary>The host working on its own, when it does: triggers, limits, guardrails.</summary>
    public IHostAutomation? Automation { get; set; }

    /// <summary>The daily history the host keeps, for the dashboard; none when it keeps none.</summary>
    public Dashboard.HistoryRecorder? History { get; set; }

    /// <summary>
    /// The daily history from <paramref name="from"/> on, for a companion: masked for any device but this desktop, and
    /// for a read-only device only the part of the board its owner shared. Null when the host keeps none.
    /// </summary>
    public async ValueTask<Dashboard.DailyHistory?> GetHistoryAsync(DeviceRef device, DateTimeOffset from, CancellationToken ct)
    {
        if (History is not { } recorder)
        {
            return null;
        }

        var history = recorder.History.Since(from);
        if (device.IsReadOnly)
        {
            await LogAsync(device, "Viewed the dashboard", detail: device.Shares is { IsAll: false } shared ? $"shared: {shared.Name}" : "every session");
            history = device.Shares is { } shares ? history.In(shares) : history;
        }

        return device.IsLocal ? history : Masker.Mask(history);
    }

    /// <summary>Starts new sessions on this host.</summary>
    public ISessionStarter Starter => _starter;

    /// <summary>Takes the agent tools' last board in again, for a change the host made on its own (a decoration).</summary>
    public BoardDelta? Republish() => Publish(RawCards());

    /// <summary>The agents' control: replies, steering, approvals, the kill switch.</summary>
    public IAgentControl Agents => _agents;

    /// <summary>
    /// The sessions whose agent runs now: any with a live process, and any at work or blocked on you. What the kill
    /// switch stops. Wider than what the agent limit counts (<see cref="Board.AgentSlots.HoldsSlot"/>): one blocked on
    /// you, or an idle session whose process stays open, is stopped too, but takes no slot.
    /// </summary>
    public IReadOnlyList<SessionCard> Running() =>
        [.. RawCards().Where(c => c.ProcessId > 0 || c.Status == SessionStatus.Working || c.Wait is WaitKind.Permission or WaitKind.Question)];

    /// <summary>How the host stands now.</summary>
    public HostStatus Status() => new(_agents.IsAway, _agents.CanAnswer);

    /// <summary>The log of every command a companion sent, and of pairing and revoking devices.</summary>
    public IAuditLog Audit { get; }

    public TimeProvider Time { get; }

    /// <summary>Adds a line to the audit log, masked like anything shown remotely.</summary>
    public ValueTask LogAsync(DeviceRef device, string action, SessionCard? session = null, string detail = "", bool succeeded = true) =>
        Audit.AppendAsync(new AuditEntry(
            Time.GetUtcNow(),
            device.Id,
            device.Name,
            action,
            session?.Id ?? "",
            Masker.Mask(session?.Title ?? ""),
            Shorten(Masker.Mask(detail)),
            succeeded), CancellationToken.None);

    private static string Shorten(string text)
    {
        var line = string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return line.Length > 160 ? line[..157] + "…" : line;
    }

    /// <summary>
    /// This run of the host. Board versions count from the start of a run, so a companion that comes back to another
    /// run starts over with the whole board.
    /// </summary>
    public string RunId { get; } = Guid.NewGuid().ToString("N");

    /// <summary>The board's current version: it goes up by one with every change.</summary>
    public long Version
    {
        get
        {
            lock (_gate)
            {
                return _version;
            }
        }
    }

    private IReadOnlyList<SessionCard> RawCards()
    {
        lock (_gate)
        {
            return _raw;
        }
    }

    /// <summary>The sessions the host has now, in the order the agent tools gave them, with your pauses applied.</summary>
    public ImmutableList<SessionCard> Cards
    {
        get
        {
            lock (_gate)
            {
                return _order.Select(id => _cards[id].ToCard()).ToImmutableList();
            }
        }
    }

    /// <summary>
    /// Hides secrets in everything sent to a device other than this desktop: cards, details, approvals, notices and
    /// command results. Masking happens here, on the host, so the relay and companions never receive the original.
    /// </summary>
    public SecretMasker Masker { get; set; } = SecretMasker.Default;

    /// <summary>A message as one device may see it: masked for any device but this desktop.</summary>
    public HostMessage For(DeviceRef device, HostMessage message) => device.IsLocal ? message : Masker.Mask(message);

    /// <summary>
    /// A message as a read-only device may see it, or null when it may not: only the shared part of the board (sent
    /// whole, so a card that leaves the shared part leaves its board), no pause notes, no decisions waiting, no notices
    /// but a revoke.
    /// </summary>
    public HostMessage? ForViewer(DeviceRef device, HostMessage message)
    {
        if (!device.IsReadOnly)
        {
            return For(device, message);
        }

        return message switch
        {
            BoardUpdate update => For(device, new BoardSnapshot(update.Version, [.. Snapshot().Cards.Where(c => device.MaySee(c.ToCard())).Select(WithoutNote)])),
            ApprovalsUpdate => new ApprovalsUpdate([]),
            AutopilotUpdate => null,
            HostNotice { Kind: HostNotice.Revoked } notice => notice,
            HostNotice => null,
            _ => For(device, message),
        };
    }

    /// <summary>A card without the note on what it waits for: that is the owner's own, never shown to a teammate.</summary>
    private static CardData WithoutNote(CardData card) => card with { PauseNote = "" };

    /// <summary>Raised after every change to the board, with the change.</summary>
    public event EventHandler<BoardDelta>? BoardChanged;

    /// <summary>Watches the agent tools until cancelled, taking in each new state of the board.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            await LoadPausesAsync(ct);
            await LoadTicketLinksAsync(ct);
            await foreach (var cards in _source.WatchAsync(ct))
            {
                Publish(cards);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Takes in a new state of the board, as the agent tools see it; the host adds your pauses. Returns the change,
    /// or null when nothing changed.
    /// </summary>
    public BoardDelta? Publish(IReadOnlyList<SessionCard> cards)
    {
        BoardDelta delta;
        Subscriber[] subscribers;
        lock (_gate)
        {
            _raw = cards;
            cards = Automation?.Decorate(cards) ?? cards;
            cards = _pauses.Count == 0 ? cards : SessionPauses.Apply(cards, _pauses);
            cards = _tickets.Count == 0 ? cards : SessionTickets.Apply(cards, _tickets);
            cards = OpenInApp.Apply(cards, _selected);
            cards = [.. cards.Select(c => c with { Reach = _agents.ReachOf(c) })];
            var next = ImmutableDictionary.CreateBuilder<string, CardData>(StringComparer.Ordinal);
            var order = ImmutableList.CreateBuilder<string>();
            var changed = ImmutableList.CreateBuilder<CardData>();
            foreach (var card in cards)
            {
                if (next.ContainsKey(card.Id))
                {
                    continue;
                }

                var data = CardData.From(card);
                next[card.Id] = data;
                order.Add(card.Id);
                if (!_cards.TryGetValue(card.Id, out var old) || old != data)
                {
                    changed.Add(data);
                }
            }

            var removed = _order.Where(id => !next.ContainsKey(id)).ToImmutableList();
            var newOrder = order.ToImmutable();
            if (changed.Count == 0 && removed.IsEmpty && newOrder.SequenceEqual(_order))
            {
                return null;
            }

            delta = new BoardDelta(_version, _version + 1, changed.ToImmutable(), removed);
            _version++;
            _cards = next.ToImmutable();
            _order = newOrder;
            foreach (var card in delta.Changed)
            {
                _changedAt[card.Id] = _version;
            }

            foreach (var id in removed)
            {
                _changedAt.Remove(id);
                _removed.Add((id, _version));
            }

            if (_removed.Count > RemovedKept)
            {
                // Forget the oldest removals; a companion older than that gets the whole board.
                var drop = _removed.Count - RemovedKept;
                _forgottenBefore = _removed[drop - 1].Version + 1;
                _removed.RemoveRange(0, drop);
            }

            subscribers = [.. _subscribers];
        }

        foreach (var subscriber in subscribers)
        {
            subscriber.BoardChanged();
        }

        BoardChanged?.Invoke(this, delta);
        return delta;
    }

    /// <summary>The whole board as it is now.</summary>
    public BoardSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new BoardSnapshot(_version, _order.Select(id => _cards[id]).ToImmutableList());
        }
    }

    /// <summary>
    /// What a companion holding <paramref name="sinceVersion"/> needs to be up to date: nothing when it is; the
    /// changes since then in one delta when the host still knows them; else the whole board.
    /// </summary>
    public BoardUpdate? ChangesSince(long sinceVersion)
    {
        lock (_gate)
        {
            if (sinceVersion == _version && sinceVersion > 0)
            {
                return null;
            }

            if (sinceVersion <= 0 || sinceVersion > _version || sinceVersion < _forgottenBefore - 1)
            {
                return Snapshot();
            }

            var changed = _order.Where(id => _changedAt.TryGetValue(id, out var at) && at > sinceVersion).Select(id => _cards[id]).ToImmutableList();
            var removed = _removed.Where(r => r.Version > sinceVersion && !_cards.ContainsKey(r.Id)).Select(r => r.Id).Distinct().ToImmutableList();
            return new BoardDelta(sinceVersion, _version, changed, removed);
        }
    }

    /// <summary>
    /// The board for one companion, until cancelled: first what it is missing since <paramref name="sinceVersion"/>
    /// (the whole board when it has none), then each change. A companion that falls behind on a slow link gets the
    /// changes it missed folded into one delta when it is ready, never a queue of stale ones.
    /// </summary>
    public async IAsyncEnumerable<HostMessage> WatchAsync(DeviceRef device, long sinceVersion, [EnumeratorCancellation] CancellationToken ct)
    {
        var subscriber = new Subscriber(device);
        lock (_gate)
        {
            _subscribers.Add(subscriber);
        }

        try
        {
            if (device.IsReadOnly)
            {
                // Every look a teammate takes is in the log, before anything is sent.
                await LogAsync(device, "Viewed the board", detail: device.Shares is { IsAll: false } shared ? $"shared: {shared.Name}" : "every session");
            }

            var sent = sinceVersion;
            var first = true;
            while (!ct.IsCancellationRequested)
            {
                if (first || subscriber.TakeBoardChange())
                {
                    if ((first && sent == 0 ? Snapshot() : ChangesSince(sent)) is { } update)
                    {
                        sent = update.Version;
                        if (ForViewer(device, update) is { } shaped)
                        {
                            yield return shaped;
                        }
                    }

                    if (first)
                    {
                        yield return Status();
                        if (ForViewer(device, ApprovalsNow()) is { } approvals)
                        {
                            yield return approvals;
                        }

                        if (Automation is { } automation && ForViewer(device, automation.Update()) is { } autopilot)
                        {
                            yield return autopilot;
                        }

                    }

                    first = false;
                }

                while (subscriber.TryTakeMessage(out var message))
                {
                    if (ForViewer(device, message) is { } shaped)
                    {
                        yield return shaped;
                    }
                }

                if (!subscriber.HasWork)
                {
                    await subscriber.WaitAsync(ct);
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _subscribers.Remove(subscriber);
            }
        }
    }

    /// <summary>One session in depth, for a companion; null when the host doesn't have it.</summary>
    public async ValueTask<SessionDetails?> GetDetailsAsync(DeviceRef device, string sessionId, CancellationToken ct)
    {
        CardData? data;
        lock (_gate)
        {
            _cards.TryGetValue(sessionId, out data);
        }

        if (data is null || !device.MaySee(data.ToCard()))
        {
            return null;
        }

        if (device.IsReadOnly)
        {
            // Every look a teammate takes is in the log.
            await LogAsync(device, "Viewed a session", data.ToCard());
            data = WithoutNote(data);
        }

        var details = await _source.GetDetailsAsync(data.ToCard(), ct);
        if (Automation is { } automation && await automation.ReviewAsync(data.ToCard(), ct) is { } review)
        {
            details = details with { Review = review };
        }

        return device.IsLocal ? details : Masker.Mask(DetailsData.From(details)).ToDetails();
    }

    /// <summary>Does what a companion asks, and logs it.</summary>
    public async ValueTask<CommandResult> ExecuteAsync(DeviceRef device, HostCommand command, CancellationToken ct)
    {
        SessionCard? logged = null;
        var sid = command.SessionId ?? (command is DecideCommand d0 ? _agents.Approvals.FirstOrDefault(a => a.Id == d0.ApprovalId)?.SessionId : null);
        if (sid is not null)
        {
            lock (_gate)
            {
                logged = _cards.TryGetValue(sid, out var data) ? data.ToCard() : null;
            }
        }

        CommandResult result;
        try
        {
            // The host enforces the role: a read-only device can never answer, approve, steer, start or stop anything.
            result = device.IsReadOnly
                ? CommandResult.Failed("This device can only look at the board. Ask its owner to act on it.")
                : await RunAsync(device, command, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            result = CommandResult.Failed($"The host couldn't do that: {e.Message}");
        }

        var detail = command switch
        {
            ReplyCommand r => r.Text,
            SteerCommand s => s.Text,
            StartCommand s => $"{s.Task} in {s.Repository}",
            DecideCommand d => d.Message ?? "",
            PauseCommand p => p.Note ?? "",
            CreateTicketCommand t => result.Key.Length > 0 ? $"{result.Key}: {t.Draft.Title}" : t.Draft.Title,
            NewTicketCommand t => result.Key.Length > 0 ? $"{result.Key}: {t.Draft?.Title}" : t.Draft?.Title ?? "",
            _ => "",
        };
        await LogAsync(device, command.Summary, logged, detail, result.Succeeded);
        return result;
    }

    private async ValueTask<CommandResult> RunAsync(DeviceRef device, HostCommand command, CancellationToken ct)
    {
        SessionCard? session = null;
        if (command.SessionId is { } id)
        {
            lock (_gate)
            {
                // The agent's own state, not Paused: a paused session can still be at work, and a reply to it queues.
                session = _cards.ContainsKey(id) ? _raw.FirstOrDefault(c => c.Id == id) : null;
            }

            if (session is null)
            {
                return CommandResult.Failed("That session isn't on the host any more.");
            }
        }

        return command switch
        {
            ReplyCommand reply when string.IsNullOrWhiteSpace(reply.Text) => CommandResult.Failed("Write a reply first."),
            ReplyCommand { ForProcess: { } process } when OutOfDate(session!, process) is { } why => CommandResult.Failed(why),
            ReplyCommand reply => await _agents.ReplyAsync(session!, reply.Text.Trim(), ct),
            SteerCommand steer when string.IsNullOrWhiteSpace(steer.Text) => CommandResult.Failed("Say what the agent should do instead."),
            SteerCommand steer => await _agents.SteerAsync(session!, steer.Text.Trim(), ct),
            InterruptCommand => await _agents.InterruptAsync(session!, ct),
            StartCommand start => await Start(start, ct),
            AwayCommand away => await _agents.SetAwayAsync(away.On, ct),
            DecideCommand decide => await _agents.DecideAsync(decide.ApprovalId, decide.Allow, decide.Message, ct),
            StopAllCommand => await StopAllAsync(ct),
            PauseCommand pause => await SetPauseAsync(pause.Session, pause.Note, true, ct),
            ResumeCommand resume => await SetPauseAsync(resume.Session, null, false, ct),
            CreateTicketCommand create => await CreateTicketAsync(create.Session, create.Draft, ct),
            NewTicketCommand created => await NewTicketAsync(created, ct),
            AutomationCommand automation when Automation is { } autopilot => await autopilot.ExecuteAsync(device, automation, ct),
            AutomationCommand => CommandResult.Failed("This host doesn't run triggers."),
            _ => CommandResult.Failed("The host doesn't know that command."),
        };
    }

    /// <summary>
    /// Why a reply from a notification, seen while the session ran as <paramref name="process"/> (0 for none), would no
    /// longer answer it; null while it would. Nothing is sent then.
    /// </summary>
    private string? OutOfDate(SessionCard session, int process) =>
        session.Status != SessionStatus.NeedsYou || session.Wait is not (WaitKind.Question or WaitKind.TurnEnded)
            ? "It doesn't wait for an answer any more, so nothing was sent."
        : session.ProcessId != process
            ? "Its session ended or started again since that notification, so nothing was sent."
        : _agents.ReachOf(session) == ReplyReach.None
            ? session.BelongsToDesktop
                ? "A reply from here can't reach it now: answer it in Claude Desktop. Nothing was sent."
                : "A reply from here can't reach it now: answer it where it runs. Nothing was sent."
            : null;

    /// <summary>The kill switch: every running agent stops, and triggers pause until you resume them.</summary>
    private async ValueTask<CommandResult> StopAllAsync(CancellationToken ct)
    {
        // Paused first, so nothing starts in the moment the agents stop.
        var paused = Automation is { } automation ? await automation.PauseAsync("the kill switch", ct) : "";
        var result = await _agents.StopAllAsync(Running(), ct);
        return paused.Length > 0 ? result with { Message = $"{result.Message} {paused}" } : result;
    }

    /// <summary>Puts a session on hold or takes it off, keeps the list, and shows the change on every device.</summary>
    private async ValueTask<CommandResult> SetPauseAsync(string id, string? note, bool pause, CancellationToken ct)
    {
        IImmutableDictionary<string, PauseEntry> pauses;
        IReadOnlyList<SessionCard> raw;
        lock (_gate)
        {
            if (!pause && !_pauses.ContainsKey(id))
            {
                return CommandResult.Ok("That session isn't paused.");
            }

            var next = pause ? SessionPauses.Pause(_pauses, id, note, Time.GetUtcNow()) : SessionPauses.Resume(_pauses, id);
            _pauses = SessionPauses.Prune(next, _raw, Time.GetUtcNow());
            pauses = _pauses;
            raw = _raw;
        }

        Publish(raw);
        if (PauseStore is not null)
        {
            await PauseStore.SaveAsync(pauses, ct);
        }

        return CommandResult.Ok(pause ? "Paused. It stays in Paused until you resume it or send it new work." : "Resumed.");
    }

    /// <summary>
    /// Files a ticket made from a session, masked like anything that leaves the desktop, then ties it to the session's
    /// card on every device and keeps the list.
    /// </summary>
    private async ValueTask<CommandResult> CreateTicketAsync(string id, TicketDraft? draft, CancellationToken ct)
    {
        if (draft is null || string.IsNullOrWhiteSpace(draft.Title))
        {
            return CommandResult.Failed("Give the ticket a summary.");
        }

        if (FileTicket is not { } file)
        {
            return CommandResult.Failed("This host has no ticket source to create tickets with. Connect Jira in Settings > Connections.");
        }

        var report = draft.ToReport(Masker);
        var filed = await file(report, ct);
        if (!filed.Succeeded || filed.Key.Length == 0)
        {
            return CommandResult.Failed(filed.Message.Length > 0 ? filed.Message : "The ticket wasn't created.");
        }

        IImmutableDictionary<string, ImmutableList<Feed.TicketRef>> links;
        IReadOnlyList<SessionCard> raw;
        lock (_gate)
        {
            _tickets = SessionTickets.Link(_tickets, id, new Feed.TicketRef(filed.Key) { Title = report.Title, Url = filed.Url });
            links = _tickets;
            raw = _raw;
        }

        Publish(raw);
        if (TicketLinkStore is not null)
        {
            await TicketLinkStore.SaveAsync(links, ct);
        }

        return new CommandResult(true, filed.Message, filed.Key, filed.Url);
    }

    /// <summary>
    /// Files a new ticket from the Feed, masked like anything that leaves the desktop. With "Start an agent on it", it
    /// gets the auto-start label when one is set, then work starts on it the way Start work on a feed item does: its own
    /// branch and worktree, a Start slot or a wait for one, and the ticket moved to In Progress.
    /// </summary>
    private async ValueTask<CommandResult> NewTicketAsync(NewTicketCommand command, CancellationToken ct)
    {
        var draft = command.Draft;
        if (draft is null || string.IsNullOrWhiteSpace(draft.Title))
        {
            return CommandResult.Failed("Give the ticket a summary.");
        }

        var repository = (command.Repository ?? "").Trim();
        if (command.StartAgent && repository.Length == 0)
        {
            // Asked before anything is filed, so a missing folder never leaves a ticket nobody works on.
            return CommandResult.Failed("Pick the repository the agent works in.");
        }

        if (FileTicket is not { } file)
        {
            return CommandResult.Failed("This host has no ticket source to create tickets with. Connect Jira in Settings > Connections.");
        }

        if (command.StartAgent && Automation?.AutoStartLabel is { Length: > 0 } label)
        {
            draft = draft.AddingLabel(label);
        }

        var report = draft.ToReport(Masker);
        var filed = await file(report, ct);
        if (!filed.Succeeded || filed.Key.Length == 0)
        {
            return CommandResult.Failed(filed.Message.Length > 0 ? filed.Message : "The ticket wasn't created.");
        }

        if (!command.StartAgent)
        {
            return new CommandResult(true, $"{filed.Message} It shows in the Feed.", filed.Key, filed.Url);
        }

        // The ticket as the feed will list it: the masked text is what the agent gets.
        var item = new TicketDraft(report.Title, report.WhatHappened, report.Project, report.IssueType, report.Labels ?? [])
            .AsFeedItem(filed.Source, filed.Key, filed.Url, Time.GetUtcNow());
        CommandResult started;
        if (Automation is { } automation)
        {
            started = await automation.StartOnAsync(item, repository, ct);
        }
        else
        {
            var result = await _starter.StartAsync(XtremeAgentDeck.Core.Automation.Autopilot.HandRequestFor(item, repository), ct);
            started = new CommandResult(result.Succeeded, result.Message);
        }

        if (!started.Succeeded)
        {
            // The ticket is there all the same: it waits in the Feed, where Start work can try again.
            return new CommandResult(true, $"{filed.Message} Work didn't start: {started.Message}", filed.Key, filed.Url);
        }

        var message = $"{filed.Message} {started.Message}";
        if (MarkTicketStarted is { } mark && await mark(item, ct) is { } moved)
        {
            message = $"{message} {moved.Message}";
        }

        return new CommandResult(true, message, filed.Key, filed.Url);
    }

    private async ValueTask<CommandResult> Start(StartCommand start, CancellationToken ct)
    {
        if (Automation is { } automation)
        {
            return await automation.StartAsync(new NewSessionRequest(start.Repository, start.Task, start.Branch), ct);
        }

        var result = await _starter.StartAsync(new NewSessionRequest(start.Repository, start.Task, start.Branch), ct);
        return new CommandResult(result.Succeeded, result.Message);
    }

    /// <summary>Sends a message to every companion watching, such as the approvals or a notice.</summary>
    public void Broadcast(HostMessage message, Func<DeviceRef, bool>? to = null)
    {
        Subscriber[] subscribers;
        lock (_gate)
        {
            subscribers = [.. _subscribers];
        }

        foreach (var subscriber in subscribers.Where(s => to?.Invoke(s.Device) ?? true))
        {
            subscriber.Send(message);
        }
    }

    private sealed class Subscriber(DeviceRef device)
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<HostMessage> _messages = new();
        private readonly SemaphoreSlim _wake = new(0);
        private int _boardChanged;

        public DeviceRef Device { get; } = device;

        public bool HasWork => Volatile.Read(ref _boardChanged) == 1 || !_messages.IsEmpty;

        /// <summary>Notes that the board changed. However many changes come before the companion is ready, it is one note.</summary>
        public void BoardChanged()
        {
            Interlocked.Exchange(ref _boardChanged, 1);
            _wake.Release();
        }

        public bool TakeBoardChange() => Interlocked.Exchange(ref _boardChanged, 0) == 1;

        public void Send(HostMessage message)
        {
            _messages.Enqueue(message);
            _wake.Release();
        }

        public bool TryTakeMessage(out HostMessage message) => _messages.TryDequeue(out message!);

        public Task WaitAsync(CancellationToken ct) => _wake.WaitAsync(ct);
    }
}
