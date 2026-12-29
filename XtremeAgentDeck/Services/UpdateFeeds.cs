using XtremeAgentDeck.Core.Updates;

namespace XtremeAgentDeck.Services;

/// <summary>A copy that doesn't update itself: built from source, in a browser, or on a phone.</summary>
public sealed class NoUpdateFeed : IUpdateFeed
{
    public bool CanUpdate => false;

    public string? Downloaded => null;

    public Task<string?> FindNewerAsync(CancellationToken ct) => Task.FromResult<string?>(null);

    public Task DownloadAsync(CancellationToken ct) => Task.CompletedTask;

    public Task RestartAsync() => Task.CompletedTask;
}

/// <summary>
/// Made-up updates for the sample sessions: the look at start finds nothing, so the board stays as it was, and the
/// next one finds a new version. Restarting does nothing.
/// </summary>
public sealed class SampleUpdateFeed : IUpdateFeed
{
    private int _looks;

    public bool CanUpdate => true;

    public string? Downloaded => null;

    public Task<string?> FindNewerAsync(CancellationToken ct) =>
        Task.FromResult(Interlocked.Increment(ref _looks) > 1 ? "9.9.9" : null);

    public Task DownloadAsync(CancellationToken ct) => Task.CompletedTask;

    public Task RestartAsync() => Task.CompletedTask;
}
