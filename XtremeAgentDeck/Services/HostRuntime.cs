using XtremeAgentDeck.Core.Remote;

namespace XtremeAgentDeck.Services;

/// <summary>
/// What this copy of the app is: the host (the desktop that runs the agents, with its own companion on screen),
/// or a companion of a host elsewhere. Either way the board reads the host through one <see cref="IHostLink"/>.
/// </summary>
public sealed class HostRuntime
{
    private HostRuntime(IHostLink link, HubHost? hub, bool isSample, bool isOnThisMachine)
    {
        Link = link;
        Deferred = link as DeferredHostLink;
        Hub = hub;
        IsSample = isSample;
        IsOnThisMachine = isOnThisMachine;
        Board = new LinkedSessionSource(link);
        Starter = new LinkedSessionStarter(link);
    }

    /// <summary>What runs the sessions, when this app is the host.</summary>
    public HubHost? Hub { get; }

    /// <summary>The engine, when this app is the host.</summary>
    public HostEngine? Engine => Hub?.Engine;

    /// <summary>
    /// True when the sessions are this machine's own, run by this app or by the Hub beside it: the feed's connections
    /// and tokens are here too, so this app shows the feed.
    /// </summary>
    public bool IsOnThisMachine { get; }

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

    /// <summary>The host: this app runs the sessions, and its own board reads them through the local link.</summary>
    public static HostRuntime ForHost(HubHost hub) => new(new LocalHostLink(hub.Engine), hub, hub.IsSample, isOnThisMachine: true);

    /// <summary>
    /// A companion: its board reads a host elsewhere, once the device is paired with one, or the Hub on this machine.
    /// </summary>
    public static HostRuntime ForCompanion(bool isOnThisMachine, bool isSample) =>
        new(new DeferredHostLink(), hub: null, isSample, isOnThisMachine);
}
