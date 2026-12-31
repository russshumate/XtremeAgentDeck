using System.Net.Sockets;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Dashboard;
using XtremeAgentDeck.Core.Feed;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Everything a host runs, with no screen of its own: the sessions and what controls them, the autopilot (triggers,
/// limits, and the actions an agent never takes without you), the door for Claude Code's hooks, the paired devices, and
/// the door for a Deck on the same machine. The Hub program is this and little else; the app runs the same when it is
/// the host itself.
/// </summary>
public sealed class HubHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Action<string> _log;
    private readonly HookEndpoint? _hooks;
    private LocalHubEndpoint? _door;
    private readonly FeedHub _feed;
    private Task _running = Task.CompletedTask;
    private Task _automating = Task.CompletedTask;
    private Task _recording = Task.CompletedTask;
    private Task _selecting = Task.CompletedTask;
    private Task _asking = Task.CompletedTask;
    private readonly HostSources _sources;
    private readonly TimeProvider _time;

    public HubHost(ISessionSource agents, HostSources sources, ISettingsStore settings, ISecretStore secrets, TimeProvider time, Action<string> log)
    {
        _log = log;
        _feed = sources.Feed;
        _sources = sources;
        _time = time;

        // Heavy builds and test runs take turns across every agent; the hooks hold one until there is a slot.
        var heavyJobs = new HeavyJobGate(time);
        IAgentControl control;
        ISessionStarter starter;
        if (agents is SampleSessionSource samples)
        {
            IsSample = true;
            Samples = samples;
            control = new SampleAgentControl(samples, time);
            // Make-believe sessions: nothing touches a repository in a demo.
            starter = new SampleSessionStarter(samples, time);
        }
        else
        {
            // Claude Code's hooks call the host here; the hook command finds it through hooks.json.
            var broker = new HookBroker(time) { HeavyJobs = heavyJobs };
            _hooks = new HookEndpoint(broker);
            control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new SystemProcessControl());
            starter = new SessionStarter(
                new ClaudeCodeLauncher(),
                isSupported: OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS(),
                // Each repository's own setup for a new worktree, from the Repositories section of the settings.
                settings: settings);
        }

        IAuditLog audit = IsSample ? new InMemoryAuditLog() : new JsonLinesAuditLog(AppData.PathOf("audit.jsonl"));
        Engine = new HostEngine(agents, starter, control, audit)
        {
            // The host keeps the paused sessions, so a pause made on any device shows on every device.
            PauseStore = IsSample ? JsonFilePauseStore.ForCurrentUser("sample-paused.json") : JsonFilePauseStore.ForCurrentUser(),
            // The tickets made from sessions, kept like the pauses (in memory for the samples, whose ticket keys start
            // over each run).
            TicketLinkStore = IsSample ? null : JsonFileTicketLinkStore.ForCurrentUser(),
            // Tickets made from a session are filed here, with the host's own connection: the token never leaves it.
            FileTicket = _feed.FileIssueAsync,
            // A ticket filed with "Start an agent on it" moves to In Progress once work starts, as with Start work.
            MarkTicketStarted = _feed.MarkStartedAsync,
        };
        Remote = new RemoteAccess(Engine, IsSample, settings, secrets, time);

        // The session you have open in Claude Desktop gets its card marked (set by hand for the samples).
        Selection = IsSample ? new ManualSelectedSession() : new ClaudeDesktopSelection(time: time);

        // The daily history for the dashboard, kept on the host like the pauses (made up for the samples).
        History = new HistoryRecorder(IsSample ? new InMemoryHistoryStore(SampleHistory.Make(time.GetUtcNow())) : JsonFileHistoryStore.ForCurrentUser(), time)
        {
            SpendOf = agents is ISessionSpend spend ? spend.SpendByDay : null,
            StartOf = async (card, ct) => (await agents.GetDetailsAsync(card, ct)).StartedAt,
        };
        Engine.History = History;
        Engine.BoardChanged += (_, _) => History.ObserveBoard(Engine.Cards);

        // The autopilot works next to the engine: trigger rules, limits and guardrails, kept on the host.
        Autopilot = new Autopilot(Engine, settings, time, IsSample ? new InMemorySettingsStore() : new JsonFileSettingsStore(AppData.PathOf("autopilot.json")))
        {
            RepositoryExists = IsSample ? _ => true : Directory.Exists,
            HeavyJobs = heavyJobs,
            // Today's spend, from the usage the agent tool records (made up for the samples).
            Spend = agents as ISpendMeter,
            // Housekeeping: the worktrees made for sessions, disk space, and running agents (made up for the samples).
            WorktreeKeeper = IsSample ? new SampleWorktreeKeeper(time) : new GitWorktreeKeeper(),
            MoreRepositories = async ct => [.. (await sources.Scopes.LoadAsync(ct)).Scopes.SelectMany(scope => scope.Repositories)],
            ArchivedSessions = async ct => (await sources.Archive.LoadAsync(ct)).Keys.ToHashSet(),
            ShelvedSessions = async ct => sources.Shelf is { } shelf ? (await shelf.LoadAsync(ct)).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase) : new HashSet<string>(),
            // What a finished session changed, for review in the app (made up for the samples).
            ChangesOf = IsSample ? card => SampleDiffs.For(card.Branch) : card => GitDiff.Read(card.Folder),
            // Finished work is followed to its pull request, merge, deployment and ticket.
            Follower = new WorkFollower(sources.PullRequests, time)
            {
                RepositoryOf = IsSample ? _ => "example/agent-deck" : WorkFollower.FromGitRemote,
                TicketOf = card => TicketKeys.In(card)
                    .Select(key => _feed.Snapshot().Tickets.TryGetValue(key, out var ticket) ? ((string Key, bool? Closed)?)(key, ticket.IsDone) : null)
                    .FirstOrDefault(t => t is not null),
            },
            SourceNames = [.. _feed.Sources.Select(s => s.Name)],
            // A rule with no repository starts in the scope's, when the item's scope has exactly one.
            RepositoryFor = async (item, ct) => (await sources.Scopes.LoadAsync(ct)).Scopes
                .FirstOrDefault(scope => scope.Repositories.Count == 1 && new FeedQuery(scope).Includes(item))?.Repositories[0],
        };

        // Actions an agent never takes without you stop for approval in unattended sessions.
        switch (control)
        {
            case ClaudeCodeControl claude:
                claude.Broker.Guard = Autopilot.GuardFor;
                break;
            case SampleAgentControl sample:
                sample.Guard = (card, tool, request) => Autopilot.GuardFor(tool, request, card.Folder, card.Title);
                sample.Starter = starter as SampleSessionStarter;
                break;
        }

        if (sources.HasNoBoard)
        {
            Engine.BoardChanged += (_, _) => _feed.WantTickets(Engine.Cards.SelectMany(TicketKeys.In));
        }
    }

    /// <summary>The engine: the one place that knows the sessions.</summary>
    public HostEngine Engine { get; }

    /// <summary>The host working on its own: triggers, limits and guardrails.</summary>
    public Autopilot Autopilot { get; }

    /// <summary>The paired devices, and the door they come in by.</summary>
    public RemoteAccess Remote { get; }

    /// <summary>Where the host learns which session you have open in the agent tool's app.</summary>
    public ISelectedSessionSource Selection { get; }

    /// <summary>The daily history the dashboard draws from.</summary>
    public HistoryRecorder History { get; }

    /// <summary>How often the history is saved and looks at the clock.</summary>
    public static TimeSpan RecordEvery { get; } = TimeSpan.FromMinutes(1);

    /// <summary>How often the ticket sources are asked what was opened and closed.</summary>
    public static TimeSpan TicketsEvery { get; } = TimeSpan.FromMinutes(15);

    /// <summary>How far back the first look at the ticket sources goes: the backfill.</summary>
    public static TimeSpan BackfillFor { get; } = TimeSpan.FromDays(120);

    /// <summary>True when the sessions are the made-up samples.</summary>
    public bool IsSample { get; }

    /// <summary>The sample sessions, when the host runs them (demos and the UI checks); null otherwise.</summary>
    public SampleSessionSource? Samples { get; }

    /// <summary>
    /// This machine's Claude Code sessions, with the history the settings ask for.
    /// <paramref name="claudeHome"/> reads another Claude Code data folder.
    /// </summary>
    public static ClaudeCodeSessionSource ClaudeSessions(ISettingsStore settings, string? claudeHome, TimeProvider time)
    {
        // Read once at start: a new history window applies the next time the host starts.
        var board = settings.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        // Claude Desktop's own record of each session (archived there, its name) is read only beside the real Claude
        // Code folder: another folder is a copy or a test, and Claude Desktop's records wouldn't be about it.
        var options = new ClaudeCodeOptions { RecentWindow = board.HistoryWindow, DesktopSessions = claudeHome is null ? ClaudeDesktopSessions.DefaultFolder() : "" };
        return new ClaudeCodeSessionSource(claudeHome is null ? options : options with { Home = Path.GetFullPath(claudeHome) }, time);
    }

    /// <summary>
    /// Starts everything but the paired devices' door, which <see cref="RemoteAccess.InitializeAsync"/> opens.
    /// </summary>
    /// <param name="localDoor">Where to write how a Deck on this machine connects; null for no such door.</param>
    /// <param name="quit">Closes the program when a Deck on this machine asks; null when it isn't closed that way.</param>
    public void Start(string? localDoor, Action? quit = null)
    {
        // First of all: an agent already at work can ask for a step the moment the hooks open, and what you never allow
        // without you, and which sessions run unattended, must be known by then.
        Task.Run(LoadAutopilotAsync).GetAwaiter().GetResult();
        _hooks?.Start(HookEndpointInfo.DefaultPath);
        _running = Task.Run(() => WatchSessionsAsync(_stop.Token));
        _automating = Task.Run(() => AutomateAsync(_stop.Token));
        _recording = Task.Run(() => RecordAsync(_stop.Token));
        _selecting = Task.Run(() => FollowSelectionAsync(_stop.Token));
        if (!IsSample)
        {
            _asking = Task.Run(() => AskDesktopAsync(DesktopHelperFiles.ForCurrentUser(_time), _stop.Token));
        }
        else
        {
            // The samples have no Claude Desktop: the helper is shown as not running, with how to start one, naming the
            // program plainly rather than where this copy happens to be.
            Autopilot.SetDesktopHelper(new DesktopHelperState(Prompt: DesktopHelperFiles.PromptFor("\"XtremeAgentDeck\"", null)),
                System.Collections.Immutable.ImmutableDictionary<string, string>.Empty);
        }
        if (localDoor is null)
        {
            return;
        }

        try
        {
            _door = new LocalHubEndpoint(Engine, Environment.MachineName) { Quit = quit };
            _door.Start(localDoor);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException)
        {
            _log($"The local connection for a separate Deck couldn't open: {e.Message}");
        }
    }

    /// <summary>
    /// Reads the autopilot's saved settings. The samples start with two example rules, off, so the screen has something
    /// to show; nothing runs until you turn triggers on.
    /// </summary>
    private async Task LoadAutopilotAsync()
    {
        try
        {
            await Autopilot.LoadAsync(_stop.Token);
            if (IsSample && Autopilot.Triggers.Rules.IsEmpty)
            {
                await Autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(SampleRules.Triggers), _stop.Token);
                // The samples have sessions at work in every pool, with room in each before work waits.
                await Autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(SampleSessionSource.Limits), _stop.Token);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"The autopilot's settings couldn't be read: {e.Message}");
        }
    }

    /// <summary>How often the board's wishes for Claude Desktop, and its helper's heartbeat, are looked at again.</summary>
    public static TimeSpan AskDesktopEvery { get; } = TimeSpan.FromSeconds(10);

    /// <summary>What to ask a Claude Code session in Claude Desktop, to make it this computer's helper.</summary>
    public static string DesktopHelperPrompt() =>
        DesktopHelperFiles.PromptFor(DesktopHelperFiles.CommandForThisProgram(), AppData.IsCustom ? AppData.Folder : null);

    /// <summary>
    /// Keeps the list of what the board wants Claude Desktop to do (archive, put back, rename) up to date for the helper
    /// session, which does it with Claude's own actions (<see cref="DesktopRequests"/>), and tells the cards and the
    /// Autopilot whether a helper listens and how it went. The board never edits Claude Desktop's files, and its own
    /// archive works without the helper. Archiving in Claude Desktop happens only when the setting for it is on.
    /// </summary>
    private async Task AskDesktopAsync(DesktopHelperFiles files, CancellationToken ct)
    {
        var file = new DesktopRequestFile(files.RequestsPath, _time);
        var prompt = DesktopHelperPrompt();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var archive = await _sources.Archive.LoadAsync(ct);
                var tickets = _feed.Snapshot().Tickets;
                var planned = DesktopRequests.Plan(Engine.Cards, archive, key => tickets.TryGetValue(key, out var t) ? t.Title : null,
                    archiveInDesktop: Autopilot.HousekeepingSettings.ArchiveInDesktop);
                var results = files.Results();
                var requests = DesktopRequests.WithoutDone(planned, results, _time.GetUtcNow());
                if (file.Write(requests) && requests.Count > 0)
                {
                    _log($"{requests.Count} request(s) for Claude Desktop are waiting in {file.Path}.");
                }

                var state = files.State(requests.Count, prompt);
                Autopilot.SetDesktopHelper(state, DesktopRequests.Asks(planned, results, state.Listening));
                await Task.Delay(AskDesktopEvery, _time, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                _log($"The requests for Claude Desktop couldn't be written: {e.Message}");
                await Task.Delay(AskDesktopEvery, _time, ct).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>Marks the card of the session you have open in the agent tool's app, as it changes.</summary>
    private async Task FollowSelectionAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var selected in Selection.WatchAsync(ct))
            {
                Engine.Select(selected);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"Following the session open in the agent's app stopped: {e.Message}");
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task AutomateAsync(CancellationToken ct)
    {
        try
        {
            await Autopilot.RunAsync(_feed.WatchAsync(ct), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"The autopilot stopped: {e.Message}");
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Follows the sessions; when that fails, says why and starts over, rather than show a board that stands still.</summary>
    /// <summary>
    /// Keeps the daily history: reads it at start, backfills tickets from the ticket sources and session starts from the
    /// agent tool, then every minute takes another look and saves what changed.
    /// </summary>
    private async Task RecordAsync(CancellationToken ct)
    {
        try
        {
            await History.LoadAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"The dashboard's history couldn't be read: {e.Message}");
        }

        var tickets = _feed.Sources.OfType<ITicketHistory>().ToList();
        var nextTickets = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = _time.GetUtcNow();
                History.Scopes = (await _sources.Scopes.LoadAsync(ct)).Scopes;
                History.ObserveBoard(Engine.Cards);
                await History.FillStartsAsync(Engine.Cards, ct);
                if (now >= nextTickets)
                {
                    nextTickets = now + TicketsEvery;
                    var since = now - (History.History.Tickets.IsEmpty ? BackfillFor : TimeSpan.FromDays(3));
                    foreach (var source in tickets)
                    {
                        if (await source.HistoryAsync(History.Scopes, since, ct) is { } found)
                        {
                            History.ObserveTickets(found);
                        }
                    }
                }

                await History.SaveIfChangedAsync(ct);
                await Task.Delay(RecordEvery, _time, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception e)
            {
                _log($"Keeping the dashboard's history failed, trying again: {e.GetType().Name}: {e.Message}");
                try
                {
                    await Task.Delay(RecordEvery, _time, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        try
        {
            await History.SaveIfChangedAsync(CancellationToken.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log($"The dashboard's history couldn't be saved: {e.Message}");
        }
    }

    private async Task WatchSessionsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Engine.RunAsync(ct);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _log($"Reading the sessions failed, trying again: {e.GetType().Name}: {e.Message}");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    /// <summary>Closes every door and stops following the sessions. The agents themselves keep running.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        if (_hooks is not null)
        {
            await _hooks.DisposeAsync();
        }

        await Remote.DisposeAsync();
        await _running;
        await _automating;
        await _recording;
        await _selecting;
        await _asking;
        if (_door is not null)
        {
            await _door.DisposeAsync(); // Last: whoever asked the Hub to close waits for this one.
        }
    }
}
