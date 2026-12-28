using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// A relay that the host and its companions both connect out to, so nothing on the desktop is opened to the
/// internet. It joins a companion's connection to its host's and passes frames between them. Every frame is already
/// sealed end to end (<see cref="SecureChannel"/>), so the relay sees only ciphertext; it stores nothing and logs no
/// content.
/// </summary>
/// <remarks>
/// <para>Paths: a host keeps <c>/host/{hostId}</c> open as its control line, after proving it holds the key the id is
/// made from. A companion connects to <c>/to/{hostId}</c>; the relay tells the host on its control line, the host
/// opens <c>/accept/{connectionId}</c>, and the relay joins the two.</para>
/// </remarks>
public sealed class RelayServer : IAsyncDisposable
{
    private readonly WebSocketListener _listener;
    private readonly ConcurrentDictionary<string, HostLine> _hosts = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<IFrameChannel>> _waiting = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();

    public RelayServer(ListenScope scope, int port)
    {
        _listener = new WebSocketListener(scope, port);
    }

    /// <summary>How long a companion waits for its host to answer.</summary>
    public TimeSpan AcceptTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>The most companions joined to one host at once.</summary>
    public int MaxPerHost { get; init; } = 16;

    public int Port => _listener.Port;

    /// <summary>The hosts connected now, by id.</summary>
    public IReadOnlyCollection<string> Hosts => [.. _hosts.Keys];

    /// <summary>Raised for each frame passed along, with its size: tests use it to see that only ciphertext passes.</summary>
    public event Action<byte[]>? Forwarded;

    public void Start()
    {
        _listener.Start();
        _ = _listener.RunAsync((socket, path, _, ct) => ServeAsync(new WebSocketFrameChannel(socket), path, ct), _stop.Token);
    }

    /// <summary>Serves one connection by its path.</summary>
    public async Task ServeAsync(IFrameChannel frames, string path, CancellationToken ct)
    {
        var parts = path.Trim('/').Split('/');
        switch (parts)
        {
            case ["host", var hostId]:
                await ServeHostAsync(frames, hostId, ct);
                break;
            case ["to", var hostId]:
                await ServeCompanionAsync(frames, hostId, ct);
                break;
            case ["accept", var connectionId]:
                if (_waiting.TryRemove(connectionId, out var waiting))
                {
                    var done = new TaskCompletionSource();
                    waiting.TrySetResult(new Joined(frames, done));
                    await done.Task.WaitAsync(ct);
                }

                break;
        }

        await frames.DisposeAsync();
    }

    private async Task ServeHostAsync(IFrameChannel frames, string hostId, CancellationToken ct)
    {
        // The host proves it holds the private key behind its id: an agreement with a fresh relay key, over a nonce.
        var fresh = DeviceKeys.Create();
        var nonce = RandomNumberGenerator.GetBytes(32);
        await frames.SendAsync(Json(new JsonObject { ["challenge"] = Convert.ToBase64String(nonce), ["relayKey"] = fresh.PublicText }), ct);
        if (await ReadJsonAsync(frames, ct) is not { } answer
            || answer["key"]?.GetValue<string>() is not { } keyText
            || answer["proof"]?.GetValue<string>() is not { } proofText)
        {
            return;
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyText);
            if (key.Length != 32 || DeviceKeys.IdOf(key) != hostId
                || !CryptographicOperations.FixedTimeEquals(RelayProof.Compute(fresh.Agree(key), nonce), Convert.FromBase64String(proofText)))
            {
                await frames.SendAsync(Json(new JsonObject { ["ok"] = false }), ct);
                return;
            }
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return;
        }

        var line = new HostLine(frames);
        if (_hosts.TryGetValue(hostId, out var old))
        {
            await old.Frames.DisposeAsync(); // The newest connection of a host wins.
        }

        _hosts[hostId] = line;
        await frames.SendAsync(Json(new JsonObject { ["ok"] = true }), ct);
        try
        {
            // The host only answers pings on its control line; keep reading until it goes.
            while (await frames.ReceiveAsync(ct) is not null)
            {
            }
        }
        finally
        {
            _hosts.TryRemove(new KeyValuePair<string, HostLine>(hostId, line));
        }
    }

    private async Task ServeCompanionAsync(IFrameChannel companion, string hostId, CancellationToken ct)
    {
        if (!_hosts.TryGetValue(hostId, out var host) || host.Count >= MaxPerHost)
        {
            return; // Not there: the companion sees the connection close and tries again later.
        }

        var connectionId = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var waiting = new TaskCompletionSource<IFrameChannel>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[connectionId] = waiting;
        Interlocked.Increment(ref host.Count);
        try
        {
            await host.SendAsync(Json(new JsonObject { ["connect"] = connectionId }), ct);
            IFrameChannel accepted;
            try
            {
                accepted = await waiting.Task.WaitAsync(AcceptTimeout, ct);
            }
            catch (TimeoutException)
            {
                return;
            }

            var joined = (Joined)accepted;
            try
            {
                await PipeAsync(companion, joined.Frames, ct);
            }
            finally
            {
                joined.Done.TrySetResult();
            }
        }
        finally
        {
            _waiting.TryRemove(connectionId, out _);
            Interlocked.Decrement(ref host.Count);
        }
    }

    private async Task PipeAsync(IFrameChannel a, IFrameChannel b, CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct);
        async Task Copy(IFrameChannel from, IFrameChannel to)
        {
            try
            {
                while (await from.ReceiveAsync(both.Token) is { } frame)
                {
                    Forwarded?.Invoke(frame);
                    await to.SendAsync(frame, both.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or WebSocketException or ObjectDisposedException)
            {
            }
            finally
            {
                await both.CancelAsync();
            }
        }

        await Task.WhenAll(Copy(a, b), Copy(b, a));
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    private static byte[] Json(JsonObject json) => Encoding.UTF8.GetBytes(json.ToJsonString());

    internal static async Task<JsonObject?> ReadJsonAsync(IFrameChannel frames, CancellationToken ct)
    {
        try
        {
            return await frames.ReceiveAsync(ct) is { } bytes ? JsonNode.Parse(bytes) as JsonObject : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _listener.DisposeAsync();
        foreach (var host in _hosts.Values)
        {
            await host.Frames.DisposeAsync();
        }
    }

    private sealed class HostLine(IFrameChannel frames)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        public int Count;

        public IFrameChannel Frames { get; } = frames;

        public async Task SendAsync(byte[] frame, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                await Frames.SendAsync(frame, ct);
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>A host's accepted connection, and a signal for when the relay is done with it.</summary>
    private sealed class Joined(IFrameChannel frames, TaskCompletionSource done) : IFrameChannel
    {
        public IFrameChannel Frames { get; } = frames;

        public TaskCompletionSource Done { get; } = done;

        public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct) => Frames.SendAsync(frame, ct);

        public ValueTask<byte[]?> ReceiveAsync(CancellationToken ct) => Frames.ReceiveAsync(ct);

        public ValueTask DisposeAsync() => Frames.DisposeAsync();
    }
}

/// <summary>The host's proof to the relay that it holds its key.</summary>
internal static class RelayProof
{
    public static byte[] Compute(byte[] sharedSecret, byte[] nonce) =>
        HMACSHA256.HashData(sharedSecret, (byte[])[.. Encoding.ASCII.GetBytes("agent-deck relay v1"), .. nonce]);
}

/// <summary>
/// The host's side of a relay: it connects out to the relay, proves who it is, and for each companion the relay
/// announces opens a connection back and serves it like any other. Reconnects on its own.
/// </summary>
public sealed class RelayConnector(Uri relayAddress, DeviceKeys hostKeys, Func<IFrameChannel, CancellationToken, Task> serve, FrameConnector connect)
{
    private readonly Uri relay = relayAddress.AbsoluteUri.EndsWith('/') ? relayAddress : new Uri(relayAddress.AbsoluteUri + "/");

    public string HostId => hostKeys.Id;

    /// <summary>The address companions use to reach this host through the relay.</summary>
    public string CompanionAddress => new Uri(relay, $"to/{HostId}").ToString();

    public LinkStatus Status { get; private set; } = new(LinkState.Connecting, "Connecting to the relay…");

    public event EventHandler<LinkStatus>? StatusChanged;

    /// <summary>Keeps the control line open until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var delay = TimeSpan.FromSeconds(1);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var control = await connect(new Uri(relay, $"host/{HostId}"), ct);
                if (!await ProveAsync(control, ct))
                {
                    SetStatus(LinkState.Refused, "The relay didn't accept this host's key.");
                    return;
                }

                SetStatus(LinkState.Connected, "Connected to the relay");
                delay = TimeSpan.FromSeconds(1);
                while (await RelayServer.ReadJsonAsync(control, ct) is { } message)
                {
                    if (message["connect"]?.GetValue<string>() is { Length: > 0 } id && id.All(char.IsAsciiHexDigit))
                    {
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                var frames = await connect(new Uri(relay, $"accept/{id}"), ct);
                                await serve(frames, ct);
                            }
                            catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException)
                            {
                            }
                        }, ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e) when (e is IOException or WebSocketException or JsonException or InvalidOperationException or OperationCanceledException)
            {
            }

            SetStatus(LinkState.Offline, "Can't reach the relay: trying again");
            try
            {
                await Task.Delay(delay, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromSeconds(60).Ticks));
        }
    }

    private async Task<bool> ProveAsync(IFrameChannel control, CancellationToken ct)
    {
        if (await RelayServer.ReadJsonAsync(control, ct) is not { } challenge
            || challenge["challenge"]?.GetValue<string>() is not { } nonce
            || challenge["relayKey"]?.GetValue<string>() is not { } relayKey)
        {
            return false;
        }

        var proof = RelayProof.Compute(hostKeys.Agree(Convert.FromBase64String(relayKey)), Convert.FromBase64String(nonce));
        await control.SendAsync(Encoding.UTF8.GetBytes(new JsonObject
        {
            ["key"] = hostKeys.PublicText,
            ["proof"] = Convert.ToBase64String(proof),
        }.ToJsonString()), ct);
        return (await RelayServer.ReadJsonAsync(control, ct))?["ok"]?.GetValue<bool>() == true;
    }

    private void SetStatus(LinkState state, string text)
    {
        Status = new LinkStatus(state, text);
        StatusChanged?.Invoke(this, Status);
    }
}
