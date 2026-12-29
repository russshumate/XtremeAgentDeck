using System.Security.Cryptography;
using System.Text.Json;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// Where a Deck on the same machine finds the Hub: a loopback port, the Hub's key and a secret, in a small file in the
/// data folder that only this user can read. All three change each time the Hub starts.
/// </summary>
public sealed record LocalHubInfo(int Port, string HubKey, string Secret)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string DefaultPath => PathFor(isSample: false);

    /// <summary>The file for the real sessions, or for the made-up ones: the two can run side by side.</summary>
    public static string PathFor(bool isSample) => AppData.PathOf(isSample ? "sample-hub.json" : "hub.json");

    /// <summary>Reads the file; null when there is none, or it isn't whole.</summary>
    public static LocalHubInfo? Read(string path)
    {
        try
        {
            return File.Exists(path)
                && JsonSerializer.Deserialize<LocalHubInfo>(File.ReadAllText(path), Json) is { Port: > 0 and < 65536, HubKey.Length: > 0, Secret.Length: > 0 } info
                ? info
                : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(string path) => PrivateFile.Write(path, JsonSerializer.Serialize(this, Json));

    // Never in a log or an error message.
    public override string ToString() => $"LocalHubInfo {{ Port = {Port} }}";
}

/// <summary>
/// The Hub's door for a Deck on the same machine: loopback only, on a port of its own choosing. Whoever can read the
/// file is this user, so there is no pairing: the Deck counts as this desktop, with full control and nothing masked.
/// </summary>
/// <remarks>
/// The secret goes into the handshake and is never sent. That proves both sides: a program without the file gets
/// nothing, and one that took over the port of a Hub that is gone can't pass for it.
/// </remarks>
public sealed class LocalHubEndpoint(HostEngine engine, string hubName) : IAsyncDisposable
{
    private readonly WebSocketListener _listener = new(ListenScope.ThisComputer, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly DeviceKeys _keys = DeviceKeys.Create();
    private readonly string _secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private string? _infoPath;

    public int Port => _listener.Port;

    /// <summary>The protocol version it speaks; tests use another one.</summary>
    public int Protocol { get; init; } = ProtocolVersion.Current;

    /// <summary>Closes the Hub when asked to; null when the program behind this door isn't one to close that way.</summary>
    public Action? Quit { get; init; }

    /// <summary>How long a connection has to prove itself.</summary>
    public TimeSpan HandshakeTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Starts listening and writes where to find it.</summary>
    public void Start(string infoPath)
    {
        _listener.Start();
        new LocalHubInfo(Port, _keys.PublicText, _secret).Write(infoPath);
        _infoPath = infoPath;
        _ = _listener.RunAsync(
            (socket, path, _, ct) => path == "/deck" ? ServeAsync(new WebSocketFrameChannel(socket), ct) : Task.CompletedTask,
            _stop.Token);
    }

    private async Task ServeAsync(IFrameChannel frames, CancellationToken ct)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            using var handshake = CancellationTokenSource.CreateLinkedTokenSource(connection.Token);
            handshake.CancelAfter(HandshakeTimeout);
            var channel = await SecureChannel.AcceptAsync(frames, _keys, hello => hello.IsPairing ? _secret : null, handshake.Token);

            // The first message only opens when the Deck has the secret; without it, this throws and the door closes.
            if (channel is null
                || await channel.ReceiveAsync(handshake.Token) is not { } first
                || ProtocolCodec.DecodeCompanion(first) is not Introduce intro)
            {
                return;
            }

            await channel.SendAsync(
                ProtocolCodec.Encode(new Welcome(hubName, DeviceRef.ThisDesktop.Id) { Run = engine.RunId, Protocol = Protocol }), handshake.Token);
            if (intro.Protocol != Protocol)
            {
                return; // The Deck has the Hub's version now, and says what to do about it.
            }

            await CompanionService.RunAsync(engine, DeviceRef.ThisDesktop, channel, CloseAsync, connection.Token, Quit);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or JsonException or CryptographicException or System.Net.WebSockets.WebSocketException)
        {
        }
        finally
        {
            await CloseAsync();
        }

        async Task CloseAsync()
        {
            try
            {
                await connection.CancelAsync();
            }
            catch (ObjectDisposedException)
            {
            }

            await frames.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        await _listener.DisposeAsync();
        if (_infoPath is not null && LocalHubInfo.Read(_infoPath)?.Secret == _secret)
        {
            File.Delete(_infoPath);
        }
    }
}

/// <summary>
/// The Deck's link to the Hub on the same machine, without pairing. It reads the Hub's file on every try, so it finds a
/// Hub that was started again, or one that wasn't running yet.
/// </summary>
public sealed class LocalHubLink : ConnectedHostLink
{
    private readonly string _infoPath;
    private readonly DeviceKeys _keys = DeviceKeys.Create();

    public LocalHubLink(string infoPath, TimeProvider? time = null)
        : base(time)
    {
        _infoPath = infoPath;
        FirstRetryDelay = TimeSpan.FromMilliseconds(250);
        MaxRetryDelay = TimeSpan.FromSeconds(2); // Nothing to spare on this machine: be back soon after the Hub is.
        RequestTimeout = TimeSpan.FromMinutes(2); // Starting a session can take a while: a new worktree of a big repository.
    }

    /// <summary>The protocol version it speaks; tests use another one.</summary>
    public int Protocol { get; init; } = ProtocolVersion.Current;

    protected override string HostName => "the Hub";

    protected override Introduce Introduction => new("This desktop", "") { Protocol = Protocol };

    // Updating the Hub or starting it again puts these right, so keep trying.
    protected override bool RefusalIsFinal => false;

    protected override bool AnnouncesRetries => false; // It tries every second or two; the words would only flicker.

    protected override string UnreachableText => "The Hub isn't running on this computer. Waiting for it.";

    protected override string TurnedAwayText => "The Hub closed the connection. Trying again.";

    protected override string? ReasonToRefuse(Welcome welcome) =>
        welcome.Protocol == Protocol ? null
        : welcome.Protocol < Protocol ? "The Hub is an older version than this app. Update the Hub, or start it again if you just updated."
        : "This app is an older version than the Hub. Update the app, or start it again if you just updated.";

    protected override Task<SecureChannel?> OpenAsync(CancellationToken ct) => OpenAsync(_infoPath, _keys, ct);

    /// <summary>
    /// Asks the Hub on this machine to close, and waits until it has. False when none is running, or it is the app
    /// itself with a board on screen, which only its own window closes.
    /// </summary>
    public static async Task<bool> QuitHubAsync(string infoPath, TimeSpan wait, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(wait);
        try
        {
            await using var channel = await OpenAsync(infoPath, DeviceKeys.Create(), timeout.Token);
            if (channel is null)
            {
                return false;
            }

            await channel.SendAsync(ProtocolCodec.Encode(new Introduce("Stop", "") { Protocol = ProtocolVersion.Current }), timeout.Token);
            if (await channel.ReceiveAsync(timeout.Token) is null)
            {
                return false;
            }

            await channel.SendAsync(ProtocolCodec.Encode(new QuitHub()), timeout.Token);
            while (await channel.ReceiveAsync(timeout.Token) is not null)
            {
            }

            return true;
        }
        catch (Exception e) when (e is IOException or System.Net.WebSockets.WebSocketException)
        {
            return true; // It closed on us, which is what was asked.
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private static async Task<SecureChannel?> OpenAsync(string infoPath, DeviceKeys keys, CancellationToken ct)
    {
        if (LocalHubInfo.Read(infoPath) is not { } info)
        {
            return null;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        IFrameChannel? frames = null;
        try
        {
            frames = await WebSocketFrameChannel.ConnectAsync(new Uri($"ws://127.0.0.1:{info.Port}/deck"), timeout.Token);
            return await SecureChannel.ConnectForPairingAsync(frames, keys, Convert.FromBase64String(info.HubKey), info.Secret, timeout.Token);
        }
        catch (Exception e) when (e is HandshakeException or FormatException or IOException or System.Net.WebSockets.WebSocketException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            // The Hub is gone and left its file, or something else has its port now: the same as not running.
            if (frames is not null)
            {
                await frames.DisposeAsync();
            }

            return null;
        }
    }
}
