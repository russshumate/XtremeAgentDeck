using System.Threading.Channels;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>A two-way pipe of whole messages ("frames"): a WebSocket, a relay, or memory in tests.</summary>
public interface IFrameChannel : IAsyncDisposable
{
    /// <summary>Sends one frame.</summary>
    ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct);

    /// <summary>The next frame; null once the other side has closed.</summary>
    ValueTask<byte[]?> ReceiveAsync(CancellationToken ct);
}

/// <summary>Two frame channels joined in memory: what one sends, the other receives.</summary>
public sealed class MemoryFrameChannel : IFrameChannel
{
    private readonly Channel<byte[]> _inbox;
    private readonly Channel<byte[]> _outbox;

    private MemoryFrameChannel(Channel<byte[]> inbox, Channel<byte[]> outbox)
    {
        _inbox = inbox;
        _outbox = outbox;
    }

    /// <summary>A pair of channels joined to each other.</summary>
    public static (MemoryFrameChannel A, MemoryFrameChannel B) CreatePair()
    {
        var ab = Channel.CreateUnbounded<byte[]>();
        var ba = Channel.CreateUnbounded<byte[]>();
        return (new MemoryFrameChannel(ba, ab), new MemoryFrameChannel(ab, ba));
    }

    /// <summary>Frames sent from this side, before the other side reads them; tests use it to look at or tamper with traffic.</summary>
    public Func<byte[], byte[]?>? OnSend { get; set; }

    public ValueTask SendAsync(ReadOnlyMemory<byte> frame, CancellationToken ct)
    {
        var bytes = frame.ToArray();
        if (OnSend is { } hook)
        {
            bytes = hook(bytes)!;
            if (bytes is null)
            {
                return ValueTask.CompletedTask; // Dropped.
            }
        }

        return _outbox.Writer.TryWrite(bytes) ? ValueTask.CompletedTask : ValueTask.FromException(new IOException("The channel is closed."));
    }

    public async ValueTask<byte[]?> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            return await _inbox.Reader.ReadAsync(ct);
        }
        catch (ChannelClosedException)
        {
            return null;
        }
    }

    public ValueTask DisposeAsync()
    {
        _outbox.Writer.TryComplete();
        _inbox.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
