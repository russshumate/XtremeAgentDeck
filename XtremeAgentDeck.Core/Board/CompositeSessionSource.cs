using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// Puts the sessions of several agent tools on one board. Each source is watched on its own; the board
/// gets every source's latest sessions together, and a card's details come from the source it came from.
/// </summary>
public sealed class CompositeSessionSource(IEnumerable<ISessionSource> sources) : ISessionSource
{
    private readonly ISessionSource[] _sources = [.. sources];
    private readonly ConcurrentDictionary<string, ISessionSource> _owners = new(StringComparer.Ordinal);

    /// <summary>The sources, in the order they were given.</summary>
    public IReadOnlyList<ISessionSource> Sources => _sources;

    public async ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct)
    {
        var lists = await Task.WhenAll(_sources.Select(s => s.GetSessionsAsync(ct).AsTask()));
        return Merge(lists.Select((cards, i) => (_sources[i], cards)));
    }

    public async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var latest = new IReadOnlyList<SessionCard>?[_sources.Length];
        var changes = Channel.CreateUnbounded<(int Index, IReadOnlyList<SessionCard> Cards)>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pumps = _sources.Select((source, i) => Task.Run(async () =>
        {
            await foreach (var cards in source.WatchAsync(stop.Token))
            {
                await changes.Writer.WriteAsync((i, cards), stop.Token);
            }
        }, stop.Token)).ToArray();
        _ = Task.WhenAll(pumps).ContinueWith(_ => changes.Writer.TryComplete(), TaskScheduler.Default);

        try
        {
            await foreach (var (index, cards) in changes.Reader.ReadAllAsync(ct))
            {
                latest[index] = cards;
                // Wait until every source has spoken once, so the board does not flicker in source by source.
                if (latest.All(l => l is not null))
                {
                    yield return Merge(latest.Select((l, i) => (_sources[i], l!)));
                }
            }
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    public ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct) =>
        _owners.TryGetValue(card.Id, out var owner)
            ? owner.GetDetailsAsync(card, ct)
            : ValueTask.FromResult(SessionDetails.FromCard(card));

    private IReadOnlyList<SessionCard> Merge(IEnumerable<(ISessionSource Source, IReadOnlyList<SessionCard> Cards)> lists)
    {
        var merged = new List<SessionCard>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (source, cards) in lists)
        {
            foreach (var card in cards)
            {
                if (seen.Add(card.Id))
                {
                    _owners[card.Id] = source;
                    merged.Add(card);
                }
            }
        }

        return merged;
    }
}
