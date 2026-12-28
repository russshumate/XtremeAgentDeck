using System.Net.Sockets;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Sessions;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Everything a host runs, with no screen of its own: the sessions and what controls them, the door for Claude Code's
/// hooks, the paired devices, and the door for a Deck on the same machine. The Hub program is this and little else; the
/// app runs the same when it is the host itself.
/// </summary>
public sealed class HubHost : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Action<string> _log;
    private readonly HookEndpoint? _hooks;
    private LocalHubEndpoint? _door;
    private Task _running = Task.CompletedTask;

    public HubHost(ISessionSource agents, ISettingsStore settings, ISecretStore secrets, TimeProvider time, Action<string> log)
    {
        _log = log;
        IAgentControl control;
        if (agents is SampleSessionSource samples)
        {
            IsSample = true;
            control = new SampleAgentControl(samples, time);
        }
        else
        {
            // Claude Code's hooks call the host here; the hook command finds it through hooks.json.
            var broker = new HookBroker(time);
            _hooks = new HookEndpoint(broker);
            control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new SystemProcessControl());
        }

        var starter = new SessionStarter(
            new ClaudeCodeLauncher(),
            isSupported: OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
        IAuditLog audit = IsSample ? new InMemoryAuditLog() : new JsonLinesAuditLog(AppData.PathOf("audit.jsonl"));
        Engine = new HostEngine(agents, starter, control, audit)
        {
            // The host keeps the paused sessions, so a pause made on any device shows on every device.
            PauseStore = IsSample ? JsonFilePauseStore.ForCurrentUser("sample-paused.json") : JsonFilePauseStore.ForCurrentUser(),
        };
        Remote = new RemoteAccess(Engine, IsSample, settings, secrets, time);
    }

    /// <summary>The engine: the one place that knows the sessions.</summary>
    public HostEngine Engine { get; }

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
        _hooks?.Start(HookEndpointInfo.DefaultPath);
        _running = Task.Run(() => WatchSessionsAsync(_stop.Token));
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
        if (_door is not null)
        {
            await _door.DisposeAsync(); // Last: whoever asked the Hub to close waits for this one.
        }
    }
}
