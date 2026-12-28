using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>Frames over a WebSocket: one binary message per frame.</summary>
public sealed class WebSocketFrameChannel(WebSocket socket, int maxFrame = WebSocketFrameChannel.DefaultMaxFrame) : IFrameChannel
{
    /// <summary>The largest frame accepted: a whole board or a long transcript fits with room to spare.</summary>
    public const int DefaultMaxFrame = 8 * 1024 * 1024;

    private readonly SemaphoreSlim _sendGate = new(1, 1);

    public WebSocket Socket => socket;

    public async ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        await _sendGate.WaitAsync(ct);
        try
        {
            await socket.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, ct);
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public async ValueTask<byte[]?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var message = new MemoryStream();
        while (true)
        {
            ValueWebSocketReceiveResult result;
            try
            {
                result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
            }
            catch (WebSocketException)
            {
                return null;
            }

            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            message.Write(buffer, 0, result.Count);
            if (message.Length > maxFrame)
            {
                await CloseQuietly(WebSocketCloseStatus.MessageTooBig);
                return null;
            }

            if (result.EndOfMessage)
            {
                return message.ToArray();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseQuietly(WebSocketCloseStatus.NormalClosure);
        socket.Dispose();
    }

    private async Task CloseQuietly(WebSocketCloseStatus status)
    {
        try
        {
            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await socket.CloseOutputAsync(status, null, timeout.Token);
            }
        }
        catch (Exception e) when (e is WebSocketException or OperationCanceledException or ObjectDisposedException or IOException)
        {
        }
    }

    /// <summary>Connects to a WebSocket address, such as ws://192.168.1.20:47615/link.</summary>
    public static async Task<WebSocketFrameChannel> ConnectAsync(Uri address, CancellationToken ct)
    {
        var socket = new ClientWebSocket();
        if (!OperatingSystem.IsBrowser())
        {
            // Ping every 15 s and give up after 20 s without an answer, so a dead link (a laptop lid closed,
            // a phone off the Wi-Fi) is noticed and reconnected instead of waiting on a connection that is gone.
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);
            socket.Options.KeepAliveTimeout = TimeSpan.FromSeconds(20);
        }

        try
        {
            await socket.ConnectAsync(address, ct);
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        return new WebSocketFrameChannel(socket);
    }
}

/// <summary>Which addresses may connect to a listener.</summary>
public enum ListenScope
{
    /// <summary>Only this computer (the loopback address).</summary>
    ThisComputer,

    /// <summary>This computer and devices on the same local network; never the internet.</summary>
    LocalNetwork,

    /// <summary>Any address. Only for the relay, which is meant to be reached from anywhere and can read nothing.</summary>
    Anywhere,
}

/// <summary>
/// A small WebSocket server on a TCP port, for the host and the relay. It answers only WebSocket upgrades on one path;
/// anything else gets a 404. With <see cref="ListenScope.LocalNetwork"/> it still refuses any connection that doesn't
/// come from a private address, so a port forwarded by mistake doesn't open it to the internet.
/// </summary>
public sealed class WebSocketListener : IAsyncDisposable
{
    private const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private readonly TcpListener _listener;
    private readonly ListenScope _scope;
    private readonly CancellationTokenSource _stop = new();

    public WebSocketListener(ListenScope scope, int port)
    {
        _scope = scope;
        _listener = new TcpListener(scope == ListenScope.ThisComputer ? IPAddress.Loopback : IPAddress.Any, port);
    }

    /// <summary>The port it listens on (the one picked, when asked for port 0).</summary>
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Starts listening.</summary>
    public void Start() => _listener.Start();

    /// <summary>
    /// Accepts connections until stopped, handing each upgraded WebSocket and the path it asked for to
    /// <paramref name="serve"/>, each on its own task.
    /// </summary>
    public async Task RunAsync(Func<WebSocket, string, EndPoint?, CancellationToken, Task> serve, CancellationToken ct)
    {
        using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _stop.Token);
        var token = both.Token;
        while (!token.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(token);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    var remote = client.Client.RemoteEndPoint;
                    if (!IsAllowed(remote))
                    {
                        return;
                    }

                    var socket = await UpgradeAsync(client.GetStream(), token);
                    if (socket.Socket is null)
                    {
                        return;
                    }

                    try
                    {
                        await serve(socket.Socket, socket.Path, remote, token);
                    }
                    catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or CryptographicException)
                    {
                    }
                    finally
                    {
                        socket.Socket.Dispose();
                    }
                }
            }, CancellationToken.None);
        }
    }

    /// <summary>True when an address may connect under this listener's scope.</summary>
    public bool IsAllowed(EndPoint? remote) =>
        remote is IPEndPoint ip && (_scope == ListenScope.Anywhere || IPAddress.IsLoopback(ip.Address) || (_scope == ListenScope.LocalNetwork && IsPrivate(ip.Address)));

    /// <summary>True for addresses that only a local network can have: 10/8, 172.16/12, 192.168/16, link-local, and their IPv6 kin.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (IPAddress.IsLoopback(address))
        {
            return true;
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254);
        }

        return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal;
    }

    /// <summary>The addresses other devices on the local network can reach this computer at.</summary>
    public static IReadOnlyList<IPAddress> LocalAddresses()
    {
        try
        {
            return
            [
                .. System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                        && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
                    .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                    .Select(a => a.Address)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork && IsPrivate(a) && !a.ToString().StartsWith("169.254.", StringComparison.Ordinal))
                    .Distinct(),
            ];
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            return [];
        }
    }

    private static async Task<(WebSocket? Socket, string Path)> UpgradeAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        string request;
        try
        {
            request = await ReadHeadAsync(stream, timeout.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or InvalidDataException)
        {
            return (null, "");
        }

        var lines = request.Split("\r\n");
        var start = lines[0].Split(' ');
        var headers = lines.Skip(1)
            .Select(l => l.Split(':', 2))
            .Where(p => p.Length == 2)
            .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First()[1].Trim(), StringComparer.OrdinalIgnoreCase);

        if (start.Length < 3 || start[0] != "GET"
            || !headers.TryGetValue("Upgrade", out var upgrade) || !upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase)
            || !headers.TryGetValue("Sec-WebSocket-Key", out var key) || key.Length == 0)
        {
            await WriteAsync(stream, "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n", ct);
            return (null, "");
        }

        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + WebSocketGuid)));
        await WriteAsync(stream, $"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n", ct);
        var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(15), KeepAliveTimeout = TimeSpan.FromSeconds(20) });
        return (socket, start[1].Split('?')[0]);
    }

    private static async Task<string> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 8192)
        {
            if (await stream.ReadAsync(one, ct) == 0)
            {
                throw new IOException("Closed before the request ended.");
            }

            head.Add(one[0]);
            if (head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n')
            {
                return Encoding.ASCII.GetString([.. head]);
            }
        }

        throw new InvalidDataException("Request head too long.");
    }

    private static Task WriteAsync(NetworkStream stream, string text, CancellationToken ct) =>
        stream.WriteAsync(Encoding.ASCII.GetBytes(text), ct).AsTask();

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
    }
}
