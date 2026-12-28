namespace XtremeAgentDeck.Presentation;

/// <summary>What the Connect screen shows about the host this device is paired with.</summary>
public sealed record HostView(bool IsPaired, string Name, string Fingerprint, string Status)
{
    public bool IsNotPaired => !IsPaired;
}

/// <summary>
/// A companion's Connect screen: pair with a host by pasting the link from its screen (or typing its address and
/// code), see which host this device is paired with, or forget it.
/// </summary>
public partial record ConnectModel(CompanionConnection Companion, INavigator Navigator)
{
    /// <summary>The link pasted from the host's screen, or the host's address.</summary>
    public IState<string> Invite => State<string>.Value(this, () => "");

    /// <summary>The code typed from the host's screen, when pairing by address.</summary>
    public IState<string> Code => State<string>.Value(this, () => "");

    /// <summary>What this device calls itself on the host.</summary>
    public IState<string> DeviceName => State<string>.Value(this, () => Companion.DeviceName);

    /// <summary>How the last try went.</summary>
    public IState<string> Message => State<string>.Value(this, () => "");

    /// <summary>The host this device is paired with, renewed when the link changes.</summary>
    public IFeed<HostView> Host => Feed.AsyncEnumerable(WatchHost);

    /// <summary>Pairs, then opens the board.</summary>
    public async ValueTask Pair(CancellationToken ct)
    {
        await Message.UpdateAsync(_ => "Pairing…", ct);
        var result = await Companion.PairAsync(await Invite ?? "", await Code ?? "", await DeviceName ?? "", ct);
        await Message.UpdateAsync(_ => result.Message, ct);
        if (result.Succeeded)
        {
            await Invite.UpdateAsync(_ => "", ct);
            await Code.UpdateAsync(_ => "", ct);
            await Navigator.NavigateRouteAsync(this, "Board", qualifier: Qualifiers.ClearBackStack, cancellation: ct);
        }
    }

    /// <summary>Forgets the host.</summary>
    public async ValueTask Forget(CancellationToken ct)
    {
        await Companion.ForgetAsync(ct);
        await Message.UpdateAsync(_ => "This device forgot its host. Pair it again to see a board.", ct);
    }

    /// <summary>To the board.</summary>
    public async ValueTask OpenBoard(CancellationToken ct) =>
        await Navigator.NavigateRouteAsync(this, "Board", qualifier: Qualifiers.ClearBackStack, cancellation: ct);

    private async IAsyncEnumerable<HostView> WatchHost([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, EventArgs e) => changes.Writer.TryWrite(true);
        Companion.Changed += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var host = Companion.Host;
                yield return host is null
                    ? new HostView(false, "", "", "Not paired with a host")
                    : new HostView(true, host.HostName, host.Fingerprint, Companion.Status.Text);
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Companion.Changed -= OnChanged;
        }
    }
}
