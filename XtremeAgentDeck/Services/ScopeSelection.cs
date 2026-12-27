using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace XtremeAgentDeck.Services;

/// <summary>
/// The scope the board shows, shared by every screen that can change it (the board's picker and Settings),
/// and remembered in the scopes file.
/// </summary>
public sealed class ScopeSelection(IScopeStore store)
{
    private readonly List<Channel<string>> _watchers = [];
    private string? _current;

    /// <summary>The file the scopes are kept in, when they are kept in one.</summary>
    public string? FilePath => (store as JsonFileScopeStore)?.Path;

    /// <summary>The scopes, and the one shown.</summary>
    public ValueTask<ScopeSettings> LoadAsync(CancellationToken ct) => store.LoadAsync(ct);

    /// <summary>Shows another scope, and remembers it.</summary>
    public async ValueTask SetAsync(string? name, CancellationToken ct)
    {
        // A picker that is torn down (its page closed) clears its selection: that is not a choice.
        if (string.IsNullOrWhiteSpace(name) || string.Equals(name, _current, StringComparison.Ordinal))
        {
            return;
        }

        _current = name;
        await store.SaveActiveAsync(name == BoardScope.AllName ? null : name, ct);
        lock (_watchers)
        {
            foreach (var watcher in _watchers)
            {
                watcher.Writer.TryWrite(name);
            }
        }
    }

    /// <summary>Yields the scope's name now, then each time it changes.</summary>
    public async IAsyncEnumerable<string> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<string>();
        lock (_watchers)
        {
            _watchers.Add(channel);
        }

        try
        {
            _current ??= (await store.LoadAsync(ct)).Current.Name;
            yield return _current;
            await foreach (var name in channel.Reader.ReadAllAsync(ct))
            {
                yield return name;
            }
        }
        finally
        {
            lock (_watchers)
            {
                _watchers.Remove(channel);
            }
        }
    }
}
