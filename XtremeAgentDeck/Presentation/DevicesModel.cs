namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The host's Devices screen: whether paired devices may connect and from where, the pairing code, and every paired
/// device with when it was last seen.
/// </summary>
public partial record DevicesModel(RemoteAccess Remote, INavigator Navigator, ScopeSelection Scopes)
{
    /// <summary>What a teammate's read-only view would share: the scope the board shows now.</summary>
    public IFeed<string> SharedScopeText => Feed.AsyncEnumerable(Scopes.WatchAsync).Select(name =>
        string.IsNullOrEmpty(name) || name == BoardScope.AllName
            ? "Shares every session. To share only one project, pick its scope on the board first."
            : $"Shares only {name}, the scope the board shows now.");

    /// <summary>Shows a pairing code for a teammate: read-only, seeing only the scope the board shows now.</summary>
    public async ValueTask StartViewerPairing(CancellationToken ct)
    {
        var settings = await Scopes.LoadAsync(ct);
        await Remote.OpenPairingAsync(DeviceAccess.ReadOnly, settings.Current, ct);
    }

    /// <summary>Everything on the screen, renewed on every change.</summary>
    public IFeed<RemoteView> View => Feed.AsyncEnumerable(Remote.WatchAsync);

    /// <summary>Lets paired devices on this computer connect.</summary>
    public async ValueTask UseThisComputer(CancellationToken ct) => await Remote.SetAsync(true, localNetwork: false, ct);

    /// <summary>Lets paired devices on the local network connect too.</summary>
    public async ValueTask UseLocalNetwork(CancellationToken ct) => await Remote.SetAsync(true, localNetwork: true, ct);

    /// <summary>Closes the door: no device can connect.</summary>
    public async ValueTask TurnOff(CancellationToken ct) => await Remote.SetAsync(false, localNetwork: false, ct);

    /// <summary>The relay address typed in the box.</summary>
    public IState<string> RelayAddress => State.Async(this, async ct =>
    {
        await Remote.InitializeAsync(ct);
        return Remote.View().RelayAddress;
    });

    /// <summary>How saving the relay went.</summary>
    public IState<string> RelayMessage => State<string>.Value(this, () => "");

    /// <summary>Saves the relay address; blank for none.</summary>
    public async ValueTask SaveRelay(CancellationToken ct)
    {
        var message = await Remote.SetRelayAsync(await RelayAddress ?? "", ct);
        await RelayMessage.UpdateAsync(_ => message, ct);
    }

    /// <summary>Shows a new pairing code.</summary>
    public async ValueTask StartPairing(CancellationToken ct) => await Remote.OpenPairingAsync(ct);

    /// <summary>Takes the pairing code off the screen.</summary>
    public ValueTask StopPairing()
    {
        Remote.ClosePairing();
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes a paired device: it is cut off at once, even mid-session, and must pair again.</summary>
    public async ValueTask Revoke(string deviceId, CancellationToken ct) => await Remote.RevokeAsync(deviceId, ct);

    /// <summary>Back to where you came from.</summary>
    public async ValueTask GoBack(CancellationToken ct) => await Navigator.NavigateBackAsync(this, cancellation: ct);
}
