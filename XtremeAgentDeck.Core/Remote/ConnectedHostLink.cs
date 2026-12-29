using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// A link to a host in another process, on this machine or another: encrypted, and kept open. After a dropout it
/// connects again on its own and asks only for what it missed. Requests made while offline fail at once with a
/// message, rather than hang. How the host is found and proven is up to each kind of link.
/// </summary>
public abstract class ConnectedHostLink(TimeProvider? time = null) : IHostLink, IAsyncDisposable
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<HostMessage>> _pending = new();
    private readonly CancellationTokenSource _closed = new();
    private SecureChannel? _channel;
    private int _nextRequest;
    private long _lastVersion;
    private string? _run;

    /// <summary>True when the host lets this device only look, as it said when the link opened.</summary>
    public bool IsReadOnly { get; protected set; }

    /// <summary>The part of the host's board shared with this device; blank for every session.</summary>
    public string SharedScope { get; protected set; } = "";

    /// <summary>The host's name, for messages.</summary>
    protected abstract string HostName { get; }

    /// <summary>What this device says about itself when it connects.</summary>
    protected abstract Introduce Introduction { get; }

    /// <summary>
    /// Finds the host and proves both sides to each other. Null when it can't be reached now; throws
    /// <see cref="HandshakeException"/> when it turned this device away.
    /// </summary>
    protected abstract Task<SecureChannel?> OpenAsync(CancellationToken ct);

    /// <summary>Why the link can't go on with this host, or null when it can.</summary>
    protected virtual string? ReasonToRefuse(Welcome welcome) => null;

    /// <summary>True when a refusal is final; false to keep trying, for a host that may be replaced by one that fits.</summary>
    protected virtual bool RefusalIsFinal => true;

    /// <summary>True to say "Connecting…" on every try; false to leave the reason the last one failed on screen.</summary>
    protected virtual bool AnnouncesRetries => true;

    /// <summary>What the status says when the host can't be reached.</summary>
    protected virtual string UnreachableText => $"Can't reach {HostName}: trying again";

    /// <summary>What the status says when the host closes the connection instead of answering.</summary>
    protected virtual string TurnedAwayText => $"{HostName} turned this device away. Pair it again.";

    /// <summary>What the status says once connected.</summary>
    protected virtual string ConnectedText(Welcome welcome) => $"Connected to {HostName}";

    /// <summary>The longest wait between tries to connect again.</summary>
    public TimeSpan MaxRetryDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>The first wait before connecting again.</summary>
    public TimeSpan FirstRetryDelay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a request waits for its answer.</summary>
    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromSeconds(30);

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
        if (AnnouncesRetries)
        {
            SetStatus(LinkState.Connecting, "Connecting…");
        }

        SecureChannel? channel = null;
        try
        {
            channel = await OpenAsync(ct);
            if (channel is null)
            {
                SetStatus(LinkState.Offline, UnreachableText);
                return false;
            }

            await channel.SendAsync(ProtocolCodec.Encode(Introduction), ct);
            var first = await channel.ReceiveAsync(ct);
            if (first is null || ProtocolCodec.DecodeHost(first) is not Welcome welcome)
            {
                SetStatus(LinkState.Refused, TurnedAwayText);
                return RefusalIsFinal;
            }

            if (ReasonToRefuse(welcome) is { } reason)
            {
                SetStatus(LinkState.Refused, reason);
                return RefusalIsFinal;
            }

            if (welcome.Run != _run)
            {
                // The host was started again and counts its board from the start: a version from its last run means
                // nothing now, even one it has reached again, so ask for the whole board.
                _run = welcome.Run;
                _lastVersion = 0;
            }

            _channel = channel;
            Connections++;
            IsReadOnly = welcome.ReadOnly;
            SharedScope = welcome.SharedScope;
            SetStatus(LinkState.Connected, ConnectedText(welcome));
            await channel.SendAsync(ProtocolCodec.Encode(new Subscribe(_lastVersion)), ct);
            while (await channel.ReceiveAsync(ct) is { } bytes)
            {
                var message = ProtocolCodec.DecodeHost(bytes);
                int? requestId = message switch
                {
                    DetailsReply reply => reply.RequestId,
                    HistoryReply reply => reply.RequestId,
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

            SetStatus(LinkState.Offline, $"Lost the connection to {HostName}: trying again");
            return false;
        }
        catch (HandshakeException e)
        {
            SetStatus(LinkState.Refused, e.Message);
            return RefusalIsFinal;
        }
        catch (Exception e) when (e is IOException or JsonException or CryptographicException or System.Net.WebSockets.WebSocketException)
        {
            SetStatus(LinkState.Offline, $"Lost the connection to {HostName}: trying again");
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

            if (channel is not null)
            {
                await channel.DisposeAsync();
            }

            output.TryComplete();
        }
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

    public async ValueTask<Dashboard.DailyHistory?> GetHistoryAsync(DateTimeOffset from, CancellationToken ct)
    {
        try
        {
            return await RequestAsync(id => new HistoryRequest(id, from), ct) is HistoryReply { History: { } history } ? history : null;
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
        var channel = _channel ?? throw new IOException($"Not connected to {HostName} right now.");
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

    protected void SetStatus(LinkState state, string text)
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
