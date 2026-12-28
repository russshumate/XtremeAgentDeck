using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Opens the host to its companions on other devices. Every connection is encrypted and authenticated
/// (<see cref="SecureChannel"/>); only paired devices get in, and a new device pairs only with the code on the desktop.
/// </summary>
public sealed class HostServer : IAsyncDisposable
{
    private readonly HostEngine _engine;
    private readonly DeviceKeys _keys;
    private readonly ConcurrentDictionary<Guid, Connection> _connections = new();
    private WebSocketListener? _listener;
    private CancellationTokenSource? _stop;

    public HostServer(HostEngine engine, DeviceKeys keys, DeviceRegistry devices, PairingWindow pairing, string hostName)
    {
        _engine = engine;
        _keys = keys;
        Devices = devices;
        Pairing = pairing;
        HostName = hostName;
    }

    public DeviceRegistry Devices { get; }

    public PairingWindow Pairing { get; }

    public string HostName { get; }

    /// <summary>The host's public key.</summary>
    public byte[] PublicKey => _keys.PublicKey;

    /// <summary>True while listening.</summary>
    public bool IsListening => _listener is not null;

    /// <summary>The port it listens on, while it does.</summary>
    public int? Port => _listener?.Port;

    /// <summary>Who it lets in.</summary>
    public ListenScope Scope { get; private set; }

    /// <summary>The devices connected now.</summary>
    public IReadOnlyCollection<string> ConnectedDeviceIds => _connections.Values.Select(c => c.Device?.Id).OfType<string>().Distinct().ToList();

    /// <summary>Raised when a device connects or disconnects.</summary>
    public event EventHandler? ConnectionsChanged;

    /// <summary>Starts listening for companions.</summary>
    public void Start(ListenScope scope, int port)
    {
        if (_listener is not null)
        {
            return;
        }

        var listener = new WebSocketListener(scope, port);
        listener.Start();
        _listener = listener;
        Scope = scope;
        _stop = new CancellationTokenSource();
        var stop = _stop.Token;
        _ = listener.RunAsync(
            (socket, path, _, ct) => path == "/link" ? ServeAsync(new WebSocketFrameChannel(socket), ct) : Task.CompletedTask,
            stop);
    }

    /// <summary>Stops listening and closes every connection.</summary>
    public async Task StopAsync()
    {
        if (_listener is null)
        {
            return;
        }

        await _stop!.CancelAsync();
        await _listener.DisposeAsync();
        _listener = null;
        foreach (var connection in _connections.Values)
        {
            await connection.CloseAsync();
        }
    }

    /// <summary>
    /// Revokes a device: forgets it, and cuts off every connection it has open right now, even mid-session. It must pair
    /// again to come back. Returns false when it wasn't paired.
    /// </summary>
    public async Task<bool> RevokeAsync(string deviceId, CancellationToken ct)
    {
        var device = Devices.FindById(deviceId);
        var removed = await Devices.RemoveAsync(deviceId, ct);
        if (device is not null)
        {
            await _engine.LogAsync(device.Ref, "Removed from the host");
        }

        foreach (var connection in _connections.Values.Where(c => c.Device?.Id == deviceId).ToList())
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await connection.Channel!.SendAsync(
                    ProtocolCodec.Encode(new HostNotice(HostNotice.Revoked, $"{HostName} removed this device. Pair it again to reconnect.")),
                    timeout.Token);
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or System.Net.WebSockets.WebSocketException or ObjectDisposedException)
            {
                // Cut off either way.
            }

            await connection.CloseAsync();
        }

        return removed;
    }

    /// <summary>The invite for the pairing window that is open, for each address the host can be reached at.</summary>
    public PairingInvite? Invite(IEnumerable<string> addresses) =>
        Pairing.Code is { } code ? new PairingInvite([.. addresses], Convert.ToBase64String(PublicKey), code, HostName) : null;

    /// <summary>The addresses a device can reach this host at, as "address:port".</summary>
    public IReadOnlyList<string> Addresses()
    {
        if (Port is not { } port)
        {
            return [];
        }

        return Scope == ListenScope.ThisComputer
            ? [$"127.0.0.1:{port}"]
            : [.. WebSocketListener.LocalAddresses().Select(a => $"{a}:{port}")];
    }

    /// <summary>Serves one companion connection until it closes: the handshake, then its requests.</summary>
    public async Task ServeAsync(IFrameChannel frames, CancellationToken ct)
    {
        var connection = new Connection(frames, ct);
        string? code = null;
        var channel = await SecureChannel.AcceptAsync(frames, _keys, hello =>
        {
            if (hello.IsPairing)
            {
                return code = Pairing.Code;
            }

            return Devices.Find(hello.DevicePublicKey) is not null ? "" : null;
        }, connection.Token);

        if (channel is null)
        {
            await frames.DisposeAsync();
            return;
        }

        connection.Channel = channel;
        _connections[connection.Key] = connection;
        try
        {
            if (await ReceiveAsync(connection) is not Introduce intro)
            {
                return;
            }

            PairedDevice device;
            if (code is not null)
            {
                var (access, shares) = (Pairing.Access, Pairing.Shares);
                if (!Pairing.TryUse(code))
                {
                    return; // Someone else paired with the code first, or it expired meanwhile.
                }

                device = await Devices.AddAsync(channel.PeerPublicKey, intro.Name, intro.Platform, connection.Token, access, shares);
                await _engine.LogAsync(device.Ref, "Paired", detail: $"{device.Platform}, key {device.Fingerprint}, {device.AccessText}");
            }
            else
            {
                device = Devices.Find(channel.PeerPublicKey)!;
                await Devices.TouchAsync(device.Id, connection.Token);
            }

            connection.Device = device.Ref;
            ConnectionsChanged?.Invoke(this, EventArgs.Empty);
            await connection.SendAsync(new Welcome(HostName, device.Id) { ReadOnly = device.Access == DeviceAccess.ReadOnly, SharedScope = device.ScopeName });
            await RunAsync(connection);
        }
        catch (CryptographicException)
        {
            if (code is not null)
            {
                Pairing.Fail(); // A wrong code: the first message doesn't open.
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or JsonException or System.Net.WebSockets.WebSocketException)
        {
        }
        finally
        {
            _connections.TryRemove(connection.Key, out _);
            await connection.CloseAsync();
            if (connection.Device is { } left)
            {
                // Last seen: when it left, too.
                await Devices.TouchAsync(left.Id, CancellationToken.None);
                ConnectionsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private async Task RunAsync(Connection connection)
    {
        var device = connection.Device!;
        Task? pump = null;
        while (await ReceiveAsync(connection) is { } message)
        {
            switch (message)
            {
                case Subscribe subscribe when pump is null:
                    pump = Task.Run(async () =>
                    {
                        await foreach (var update in _engine.WatchAsync(device, subscribe.SinceVersion, connection.Token))
                        {
                            await connection.SendAsync(update);
                        }
                    }, connection.Token);

                    // A pump that fails closes the connection, so the companion reconnects rather than wait forever.
                    _ = pump.ContinueWith(_ => connection.CloseAsync(), TaskContinuationOptions.OnlyOnFaulted);
                    break;

                case DetailsRequest request:
                    var details = await _engine.GetDetailsAsync(device, request.SessionId, connection.Token);
                    await connection.SendAsync(new DetailsReply(request.RequestId, details is null ? null : DetailsData.From(details)));
                    break;

                case CommandRequest request:
                    var result = await _engine.ExecuteAsync(device, request.Command, connection.Token);
                    await connection.SendAsync(_engine.For(device, new CommandReply(request.RequestId, result)));
                    break;
            }
        }
    }

    private static async Task<CompanionMessage?> ReceiveAsync(Connection connection) =>
        await connection.Channel!.ReceiveAsync(connection.Token) is { } bytes ? ProtocolCodec.DecodeCompanion(bytes) : null;

    public async ValueTask DisposeAsync() => await StopAsync();

    private sealed class Connection(IFrameChannel frames, CancellationToken ct)
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        public Guid Key { get; } = Guid.NewGuid();

        public SecureChannel? Channel { get; set; }

        public DeviceRef? Device { get; set; }

        public CancellationToken Token => _cts.Token;

        public ValueTask SendAsync(HostMessage message) => Channel!.SendAsync(ProtocolCodec.Encode(message), Token);

        public async Task CloseAsync()
        {
            await _cts.CancelAsync();
            await frames.DisposeAsync();
        }
    }
}
