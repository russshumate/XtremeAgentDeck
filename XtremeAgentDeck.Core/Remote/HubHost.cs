using System.Net.Sockets;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Connections;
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

    public HubHost(ISessionSource agents, HostSources sources, ISettingsStore settings, ISecretStore secrets, TimeProvider time, Action<string> log)
    {
        _log = log;
        _feed = sources.Feed;

        // Heavy builds and test runs take turns across every agent; the hooks hold one until there is a slot.
        var heavyJobs = new HeavyJobGate(time);
        IAgentControl control;
        ISessionStarter starter;
        if (agents is SampleSessionSource samples)
        {
            IsSample = true;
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
                isSupported: OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
        }

        IAuditLog audit = IsSample ? new InMemoryAuditLog() : new JsonLinesAuditLog(AppData.PathOf("audit.jsonl"));
        Engine = new HostEngine(agents, starter, control, audit)
        {
            // The host keeps the paused sessions, so a pause made on any device shows on every device.
            PauseStore = IsSample ? JsonFilePauseStore.ForCurrentUser("sample-paused.json") : JsonFilePauseStore.ForCurrentUser(),
        };
        Remote = new RemoteAccess(Engine, IsSample, settings, secrets, time);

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

    /// <summary>True when the sessions are the made-up samples.</summary>
    public bool IsSample { get; }

    /// <summary>
    /// This machine's Claude Code sessions, with the history the settings ask for.
    /// <paramref name="claudeHome"/> reads another Claude Code data folder.
    /// </summary>
    public static ClaudeCodeSessionSource ClaudeSessions(ISettingsStore settings, string? claudeHome, TimeProvider time)
    {
        // Read once at start: a new history window applies the next time the host starts.
        var board = settings.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None).AsTask().GetAwaiter().GetResult();
        var options = new ClaudeCodeOptions { RecentWindow = board.HistoryWindow };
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
                // The samples have six agents at work already; room for two more before work waits.
                await Autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxAgents = 8 }), _stop.Token);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log($"The autopilot's settings couldn't be read: {e.Message}");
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
        if (_door is not null)
        {
            await _door.DisposeAsync(); // Last: whoever asked the Hub to close waits for this one.
        }
    }
}
