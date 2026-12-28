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

/// <summary>
/// A companion's link to its host over the network: encrypted, and kept open. After a dropout it connects again on its
/// own and asks only for what it missed. Requests made while offline fail at once with a message, rather than hang.
/// </summary>
public sealed class RemoteHostLink : IHostLink, IAsyncDisposable
{
    private readonly PairedHost _host;
    private readonly CompanionIdentity _me;
    private readonly FrameConnector _connect;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<HostMessage>> _pending = new();
    private readonly CancellationTokenSource _closed = new();
    private SecureChannel? _channel;
    private int _nextRequest;
    private long _lastVersion;

    /// <summary>True when the host lets this device only look, as it said when the link opened.</summary>
    public bool IsReadOnly { get; private set; }

    /// <summary>The part of the host's board shared with this device; blank for every session.</summary>
    public string SharedScope { get; private set; } = "";

    public RemoteHostLink(PairedHost host, CompanionIdentity me, FrameConnector connect, TimeProvider? time = null)
    {
        IsReadOnly = host.ReadOnly;
        SharedScope = host.SharedScope;
        _host = host;
        _me = me;
        _connect = connect;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The longest wait between tries to connect again.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The first wait before connecting again.</summary>
    public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a request waits for its answer.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

    public PairedHost Host => _host;

    public LinkStatus Status { get; private set; } = new(LinkState.Connecting, "Connecting…");

    /// <summary>Raised when <see cref="Status"/> changes.</summary>
    public event EventHandler<LinkStatus>? StatusChanged;

    /// <summary>How many times the link has connected; tests use it to see a reconnect.</summary>
    public int Connections { get; private set; }

    public async IAsyncEnumerable<HostMessage> WatchAsync(long sinceVersion, [EnumeratorCancellation] CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
        var token = both.Token;
        _lastVersion = sinceVersion;
        var delay = FirstRetryDelay;
        while (!token.IsCancellationRequested)
        {
            var messages = Channel.CreateUnbounded<HostMessage>();
            var run = Task.Run(() => RunOnceAsync(messages.Writer, token), token);
            await foreach (var message in messages.Reader.ReadAllAsync(token))
            {
                if (message is BoardUpdate update)
                {
                    _lastVersion = update.Version;
                    delay = FirstRetryDelay; // A working connection resets the wait.
                }

                yield return message;
            }

            var refused = await run;
            if (refused)
            {
                yield break;
            }

            // Wait a little longer each time, with some jitter so many companions don't knock at once.
            try
            {
                await Task.Delay(delay + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 250)), _time, token);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxRetryDelay.Ticks));
        }
    }

    /// <summary>One connection, from the handshake to its end. Returns true when the host refused this device for good.</summary>
    private async Task<bool> RunOnceAsync(ChannelWriter<HostMessage> output, CancellationToken ct)
    {
        SetStatus(LinkState.Connecting, "Connecting…");
        IFrameChannel? frames = null;
        try
        {
            frames = await ConnectAnyAsync(ct);
            if (frames is null)
            {
                SetStatus(LinkState.Offline, $"Can't reach {_host.HostName}: trying again");
                return false;
            }

            var channel = await SecureChannel.ConnectAsync(frames, _me.Keys, _host.HostKeyBytes, ct);
            await channel.SendAsync(ProtocolCodec.Encode(new Introduce(_me.Name, _me.Platform)), ct);
            var first = await channel.ReceiveAsync(ct);
            if (first is null || ProtocolCodec.DecodeHost(first) is not Welcome welcome)
            {
                SetStatus(LinkState.Refused, $"{_host.HostName} turned this device away. Pair it again.");
                return true;
            }

            _channel = channel;
            Connections++;
            IsReadOnly = welcome.ReadOnly;
            SharedScope = welcome.SharedScope;
            SetStatus(LinkState.Connected, welcome.ReadOnly
                ? $"Viewing {_host.HostName}, read-only" + (welcome.SharedScope.Length > 0 ? $" ({welcome.SharedScope})" : "")
                : $"Connected to {_host.HostName}");
            await channel.SendAsync(ProtocolCodec.Encode(new Subscribe(_lastVersion)), ct);
            while (await channel.ReceiveAsync(ct) is { } bytes)
            {
                var message = ProtocolCodec.DecodeHost(bytes);
                int? requestId = message switch
                {
                    DetailsReply reply => reply.RequestId,
                    CommandReply reply => reply.RequestId,
                    _ => null,
                };
                if (requestId is { } id)
                {
                    if (_pending.TryRemove(id, out var waiting))
                    {
                        waiting.TrySetResult(message);
                    }

                    continue;
                }

                await output.WriteAsync(message, ct);
                if (message is HostNotice { Kind: HostNotice.Revoked } notice)
                {
                    SetStatus(LinkState.Refused, notice.Text);
                    return true;
                }
            }

            SetStatus(LinkState.Offline, $"Lost the connection to {_host.HostName}: trying again");
            return false;
        }
        catch (HandshakeException e)
        {
            SetStatus(LinkState.Refused, e.Message);
            return true;
        }
        catch (Exception e) when (e is IOException or JsonException or CryptographicException or System.Net.WebSockets.WebSocketException)
        {
            SetStatus(LinkState.Offline, $"Lost the connection to {_host.HostName}: trying again");
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _channel = null;
            foreach (var id in _pending.Keys)
            {
                if (_pending.TryRemove(id, out var waiting))
                {
                    waiting.TrySetException(new IOException("The connection to the host dropped."));
                }
            }

            if (frames is not null)
            {
                await frames.DisposeAsync();
            }

            output.TryComplete();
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

    public async ValueTask<SessionDetails?> GetDetailsAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            return await RequestAsync(id => new DetailsRequest(id, sessionId), ct) is DetailsReply { Details: { } details }
                ? details.ToDetails()
                : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    public async ValueTask<CommandResult> SendAsync(HostCommand command, CancellationToken ct)
    {
        try
        {
            return await RequestAsync(id => new CommandRequest(id, command), ct) is CommandReply reply
                ? reply.Result
                : CommandResult.Failed("The host didn't answer.");
        }
        catch (IOException e)
        {
            return CommandResult.Failed(e.Message);
        }
    }

    private async Task<HostMessage> RequestAsync(Func<int, CompanionMessage> make, CancellationToken ct)
    {
        var channel = _channel ?? throw new IOException($"Not connected to {_host.HostName} right now.");
        var id = Interlocked.Increment(ref _nextRequest);
        var waiting = new TaskCompletionSource<HostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = waiting;
        try
        {
            await channel.SendAsync(ProtocolCodec.Encode(make(id)), ct);
            return await waiting.Task.WaitAsync(RequestTimeout, _time, ct);
        }
        catch (TimeoutException)
        {
            throw new IOException("The host didn't answer in time.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private void SetStatus(LinkState state, string text)
    {
        if (Status.State == state && Status.Text == text)
        {
            return;
        }

        Status = new LinkStatus(state, text);
        StatusChanged?.Invoke(this, Status);
    }

    public async ValueTask DisposeAsync() => await _closed.CancelAsync();
}
