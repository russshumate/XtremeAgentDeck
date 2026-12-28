using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>Opens a frame channel to an address: a WebSocket in the app, memory in tests.</summary>
public delegate Task<IFrameChannel> FrameConnector(Uri address, CancellationToken ct);

/// <summary>The host a companion is paired with: everything it needs to connect again.</summary>
/// <param name="Addresses">Where to reach the host.</param>
/// <param name="HostKey">The host's public key, as text.</param>
/// <param name="HostName">The host's name.</param>
/// <param name="DeviceId">The id the host knows this device by.</param>
public sealed record PairedHost(ImmutableList<string> Addresses, string HostKey, string HostName, string DeviceId)
{
    /// <summary>True when the host's owner shared a read-only view with this device.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The scope the owner shared with it; blank for every session.</summary>
    public string SharedScope { get; init; } = "";

    public byte[] HostKeyBytes => Convert.FromBase64String(HostKey);

    /// <summary>Four groups of characters to compare with the host's screen.</summary>
    public string Fingerprint => DeviceKeys.FingerprintOf(HostKeyBytes);
}

/// <summary>Where a companion's link stands.</summary>
public enum LinkState
{
    Connecting,
    Connected,
    Offline,
    Refused,
}

/// <summary>Where a companion's link stands, and a line to show for it.</summary>
public sealed record LinkStatus(LinkState State, string Text)
{
    public bool IsConnected => State == LinkState.Connected;
}

/// <summary>What the companion calls itself when it connects.</summary>
public sealed record CompanionIdentity(DeviceKeys Keys, string Name, string Platform);

/// <summary>Pairs a companion with a host, using an invite from the host's screen.</summary>
public static class CompanionPairing
{
    /// <summary>
    /// Pairs: tries each of the invite's addresses until one answers, proves the code, and introduces this device.
    /// Throws <see cref="HandshakeException"/> when the code is wrong or the host can't be reached.
    /// </summary>
    public static async Task<PairedHost> PairAsync(PairingInvite invite, CompanionIdentity me, FrameConnector connect, CancellationToken ct)
    {
        Exception? last = null;
        foreach (var address in invite.Addresses)
        {
            IFrameChannel frames;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                frames = await connect(PairingInvite.LinkAddress(address), timeout.Token);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                last = e;
                continue;
            }

            await using (frames)
            {
                var channel = await SecureChannel.ConnectForPairingAsync(frames, me.Keys, invite.HostKeyBytes, invite.Code, ct);
                await channel.SendAsync(ProtocolCodec.Encode(new Introduce(me.Name, me.Platform)), ct);
                var reply = await channel.ReceiveAsync(ct);
                if (reply is null || ProtocolCodec.DecodeHost(reply) is not Welcome welcome)
                {
                    throw new HandshakeException("The host closed the connection: the code was used already or has expired.");
                }

                // Keep the address that worked first, and the others after it.
                ImmutableList<string> addresses = [address, .. invite.Addresses.Where(a => a != address)];
                return new PairedHost(addresses, Convert.ToBase64String(channel.PeerPublicKey), welcome.HostName, welcome.DeviceId)
                {
                    ReadOnly = welcome.ReadOnly,
                    SharedScope = welcome.SharedScope,
                };
            }
        }

        throw new HandshakeException($"Couldn't reach the host ({last?.Message ?? "no address"}).");
    }
}

/// <summary>A paired companion's link to its host over the network, directly or through a relay.</summary>
public sealed class RemoteHostLink : ConnectedHostLink
{
    private readonly PairedHost _host;
    private readonly CompanionIdentity _me;
    private readonly FrameConnector _connect;

    public RemoteHostLink(PairedHost host, CompanionIdentity me, FrameConnector connect, TimeProvider? time = null)
        : base(time)
    {
        IsReadOnly = host.ReadOnly;
        SharedScope = host.SharedScope;
        _host = host;
        _me = me;
        _connect = connect;
    }

    public PairedHost Host => _host;

    protected override string HostName => _host.HostName;

    protected override Introduce Introduction => new(_me.Name, _me.Platform);

    protected override string ConnectedText(Welcome welcome) => welcome.ReadOnly
        ? $"Viewing {_host.HostName}, read-only" + (welcome.SharedScope.Length > 0 ? $" ({welcome.SharedScope})" : "")
        : base.ConnectedText(welcome);

    protected override async Task<SecureChannel?> OpenAsync(CancellationToken ct)
    {
        if (await ConnectAnyAsync(ct) is not { } frames)
        {
            return null;
        }

        try
        {
            return await SecureChannel.ConnectAsync(frames, _me.Keys, _host.HostKeyBytes, ct);
        }
        catch
        {
            await frames.DisposeAsync();
            throw;
        }
    }

    private async Task<IFrameChannel?> ConnectAnyAsync(CancellationToken ct)
    {
        foreach (var address in _host.Addresses)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                return await _connect(PairingInvite.LinkAddress(address), timeout.Token);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
            }
        }

        return null;
    }
}
