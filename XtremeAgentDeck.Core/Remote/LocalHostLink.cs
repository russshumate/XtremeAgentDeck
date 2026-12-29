using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>
/// The link for the companion on the host desktop: it calls the engine in the same process, with no relay, no
/// network and nothing to encrypt. Updates still arrive as the same messages a remote companion gets, so both
/// companions behave alike.
/// </summary>
public sealed class LocalHostLink(HostEngine engine, DeviceRef? device = null) : IHostLink
{
    private readonly DeviceRef _device = device ?? DeviceRef.ThisDesktop;

    public HostEngine Engine => engine;

    public IAsyncEnumerable<HostMessage> WatchAsync(long sinceVersion, CancellationToken ct) => engine.WatchAsync(_device, sinceVersion, ct);

    public ValueTask<SessionDetails?> GetDetailsAsync(string sessionId, CancellationToken ct) => engine.GetDetailsAsync(_device, sessionId, ct);

    public ValueTask<CommandResult> SendAsync(HostCommand command, CancellationToken ct) => engine.ExecuteAsync(_device, command, ct);

    public ValueTask<Dashboard.DailyHistory?> GetHistoryAsync(DateTimeOffset from, CancellationToken ct) => engine.GetHistoryAsync(_device, from, ct);
}
