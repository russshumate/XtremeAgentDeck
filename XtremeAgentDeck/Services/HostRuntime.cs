using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Services;

/// <summary>
/// What this copy of the app is: the host (the desktop that runs the agents, with its own companion on screen),
/// or a companion of a host elsewhere. Either way the board reads the host through one <see cref="IHostLink"/>.
/// </summary>
public sealed class HostRuntime
{
    private readonly CancellationTokenSource _stop = new();

    private HostRuntime(IHostLink link, HostEngine? engine, bool isSample)
    {
        Link = link;
        Deferred = link as DeferredHostLink;
        Engine = engine;
        IsSample = isSample;
        Board = new LinkedSessionSource(link);
        Starter = new LinkedSessionStarter(link);
    }

    /// <summary>The engine, when this app is the host.</summary>
    public HostEngine? Engine { get; }

    /// <summary>The host's autopilot (triggers, limits, guardrails), when this app is the host.</summary>
    public Autopilot? Autopilot { get; set; }

    /// <summary>True when this app is the host.</summary>
    public bool IsHost => Engine is not null;

    /// <summary>True when the sessions are the made-up samples.</summary>
    public bool IsSample { get; }

    /// <summary>True when this app is a companion of a host elsewhere.</summary>
    public bool IsCompanion => !IsHost;

    /// <summary>On a companion, the link that is set once the device is paired.</summary>
    public DeferredHostLink? Deferred { get; }

    /// <summary>The link the board reads the host through.</summary>
    public IHostLink Link { get; }

    /// <summary>The host's sessions, for the board.</summary>
    public LinkedSessionSource Board { get; }

    /// <summary>Starts sessions on the host.</summary>
    public LinkedSessionStarter Starter { get; }

    /// <summary>Stops when the app closes.</summary>
    public CancellationToken Stopping => _stop.Token;

    /// <summary>The host: an engine over this desktop's agents, and the local link for its own companion.</summary>
    public static HostRuntime ForHost(ISessionSource agents, ISessionStarter starter, IAgentControl? control, bool isSample, IPauseStore? pauses = null)
    {
        IAuditLog audit = isSample ? new InMemoryAuditLog() : new JsonLinesAuditLog(AppData.PathOf("audit.jsonl"));
        var engine = new HostEngine(agents, starter, control, audit) { PauseStore = pauses };
        var runtime = new HostRuntime(new LocalHostLink(engine), engine, isSample);
        _ = Task.Run(() => engine.RunAsync(runtime.Stopping));
        return runtime;
    }

    /// <summary>A companion: its board reads a host elsewhere, once the device is paired with one.</summary>
    public static HostRuntime ForCompanion() => new(new DeferredHostLink(), engine: null, isSample: false);

    /// <summary>Stops the engine and every link.</summary>
    public void Stop() => _stop.Cancel();
}
