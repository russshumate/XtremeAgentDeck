using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace XtremeAgentDeck.Core.Updates;

/// <summary>Where new versions of the app come from, and how one is put in place.</summary>
public interface IUpdateFeed
{
    /// <summary>True when this copy was installed, so it can be replaced by a newer one.</summary>
    bool CanUpdate { get; }

    /// <summary>A version downloaded earlier that still waits for a restart; null when there is none.</summary>
    string? Downloaded { get; }

    /// <summary>The newest version, when it is newer than this copy; otherwise null.</summary>
    Task<string?> FindNewerAsync(CancellationToken ct);

    /// <summary>Downloads the version found last.</summary>
    Task DownloadAsync(CancellationToken ct);

    /// <summary>Closes the app, puts the downloaded version in place and opens it.</summary>
    Task RestartAsync();
}

/// <summary>How far an update is.</summary>
public enum UpdatePhase
{
    /// <summary>Not looked yet, or this copy can't update itself.</summary>
    Idle,
    Checking,
    UpToDate,
    Downloading,

    /// <summary>Downloaded: it takes the app's place when you restart.</summary>
    Ready,
    Failed,
}

/// <summary>What the app says about its updates.</summary>
/// <param name="Version">The newer version; blank when there is none.</param>
/// <param name="Problem">Why the last look failed; blank otherwise.</param>
public sealed record UpdateState(UpdatePhase Phase, string Version = "", string Problem = "")
{
    /// <summary>True when a restart would bring a newer version.</summary>
    public bool IsReady => Phase == UpdatePhase.Ready;

    /// <summary>One line for Settings.</summary>
    public string Text => Phase switch
    {
        UpdatePhase.Checking => "Looking for a new version…",
        UpdatePhase.UpToDate => "You have the newest version.",
        UpdatePhase.Downloading => $"Downloading version {Version}…",
        UpdatePhase.Ready => $"Version {Version} is ready. Restart to update puts it in place and opens the app again.",
        UpdatePhase.Failed => $"Couldn't look for a new version: {Problem}",
        _ => "",
    };
}

/// <summary>
/// Keeps the app up to date without getting in the way: it looks for a new version now and then, downloads it in the
/// background, and says it is ready. The app is only ever restarted when you ask.
/// </summary>
public sealed class AppUpdater(IUpdateFeed feed, TimeProvider time, Action<string>? log = null)
{
    /// <summary>How long between two looks.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(4);

    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly List<Channel<UpdateState>> _watchers = [];

    /// <summary>True when this copy was installed, so it updates itself.</summary>
    public bool CanUpdate => feed.CanUpdate;

    /// <summary>How far an update is.</summary>
    public UpdateState State { get; private set; } = feed is { CanUpdate: true, Downloaded: { } waiting }
        ? new UpdateState(UpdatePhase.Ready, waiting)
        : new UpdateState(UpdatePhase.Idle);

    /// <summary>Looks for a new version now and every few hours, until cancelled.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (!feed.CanUpdate)
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(Interval, time);
            do
            {
                await CheckAsync(ct);
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Looks for a new version, and downloads it when there is one. A version already downloaded stays ready when the
    /// look fails, or finds nothing newer.
    /// </summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        if (!feed.CanUpdate || !await _one.WaitAsync(0, ct))
        {
            return; // Someone is looking already.
        }

        var ready = State.IsReady ? State : null;
        try
        {
            if (ready is null)
            {
                Set(new UpdateState(UpdatePhase.Checking));
            }

            var version = await feed.FindNewerAsync(ct);
            if (version is null)
            {
                Set(ready ?? new UpdateState(UpdatePhase.UpToDate));
            }
            else if (version != ready?.Version)
            {
                // From here the older download is no longer what a restart would bring.
                ready = null;
                Set(new UpdateState(UpdatePhase.Downloading, version));
                await feed.DownloadAsync(ct);
                Set(new UpdateState(UpdatePhase.Ready, version));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Set(ready ?? new UpdateState(UpdatePhase.Idle));
            throw;
        }
        catch (Exception e)
        {
            log?.Invoke($"Looking for a new version failed: {e.GetType().Name}: {e.Message}");
            Set(ready ?? new UpdateState(UpdatePhase.Failed, Problem: e.Message));
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>Restarts into the downloaded version. Does nothing when none is ready.</summary>
    public async Task RestartAsync()
    {
        if (State.IsReady)
        {
            await feed.RestartAsync();
        }
    }

    /// <summary>Yields the state now, then each time it changes.</summary>
    public async IAsyncEnumerable<UpdateState> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<UpdateState>();
        lock (_watchers)
        {
            _watchers.Add(channel);
            channel.Writer.TryWrite(State);
        }

        try
        {
            await foreach (var state in channel.Reader.ReadAllAsync(ct))
            {
                yield return state;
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

    /// <summary>
    /// What to say before a restart, when agents are at work on their own: while the app is closed, nothing stops them
    /// at the steps that need you. Null when a restart is safe.
    /// </summary>
    public static string? RestartWarning(IEnumerable<Board.SessionCard> cards)
    {
        var alone = cards.Count(c => c is { HasTrigger: true, Status: Board.SessionStatus.Working });
        return alone switch
        {
            0 => null,
            1 => "An agent is working on its own. While the app restarts, nothing stops it at the steps that need you. Click again to restart anyway.",
            _ => $"{alone} agents are working on their own. While the app restarts, nothing stops them at the steps that need you. Click again to restart anyway.",
        };
    }

    private void Set(UpdateState state)
    {
        lock (_watchers)
        {
            State = state;
            foreach (var watcher in _watchers)
            {
                watcher.Writer.TryWrite(state);
            }
        }
    }
}
