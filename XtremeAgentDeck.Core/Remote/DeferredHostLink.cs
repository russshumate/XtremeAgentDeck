using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// A link that is set later: a companion's board starts before the device is paired, and reads the host as soon as it
/// is. Setting another link (pairing again with another host) moves the board over to it.
/// </summary>
public sealed class DeferredHostLink : IHostLink
{
    private TaskCompletionSource<IHostLink> _link = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private CancellationTokenSource _current = new();

    /// <summary>The link in use, once there is one.</summary>
    public IHostLink? Current => _link.Task.IsCompletedSuccessfully ? _link.Task.Result : null;

    /// <summary>Raised when a link is set or cleared.</summary>
    public event EventHandler? Changed;

    /// <summary>Uses a link from now on. A board watching the old one ends, and watches this one instead.</summary>
    public void Set(IHostLink? link)
    {
        var old = _current;
        _current = new CancellationTokenSource();
        if (_link.Task.IsCompleted)
        {
            _link = new TaskCompletionSource<IHostLink>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        if (link is not null)
        {
            _link.TrySetResult(link);
        }

        old.Cancel();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async IAsyncEnumerable<HostMessage> WatchAsync(long sinceVersion, [EnumeratorCancellation] CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var link = await _link.Task.WaitAsync(ct);
            using var both = CancellationTokenSource.CreateLinkedTokenSource(ct, _current.Token);
            var enumerator = link.WatchAsync(sinceVersion, both.Token).GetAsyncEnumerator(both.Token);
            try
            {
                while (true)
                {
                    try
                    {
                        if (!await enumerator.MoveNextAsync())
                        {
                            break;
                        }
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        break; // Moved to another link.
                    }

                    yield return enumerator.Current;
                }
            }
            finally
            {
                await enumerator.DisposeAsync();
            }

            // A link that ended on its own (refused) waits for the next one; a new host starts from scratch.
            sinceVersion = 0;
            if (ReferenceEquals(Current, link))
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, _current.Token).WaitAsync(ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                }
            }
        }
    }

    public async ValueTask<SessionDetails?> GetDetailsAsync(string sessionId, CancellationToken ct) =>
        Current is { } link ? await link.GetDetailsAsync(sessionId, ct) : null;

    public async ValueTask<Dashboard.DailyHistory?> GetHistoryAsync(DateTimeOffset from, CancellationToken ct) =>
        Current is { } link ? await link.GetHistoryAsync(from, ct) : null;

    public async ValueTask<CommandResult> SendAsync(HostCommand command, CancellationToken ct) =>
        Current is { } link ? await link.SendAsync(command, ct) : CommandResult.Failed("This device isn't paired with a host yet.");
}
