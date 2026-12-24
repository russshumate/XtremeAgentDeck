using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Core.Board;

/// <summary>Supplies the sessions shown on the board.</summary>
public interface ISessionSource
{
    /// <summary>Returns every session the board should show.</summary>
    ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct);

    /// <summary>
    /// Yields the sessions now, then again each time they change, until cancelled.
    /// A source that never changes yields once.
    /// </summary>
    async IAsyncEnumerable<IReadOnlyList<SessionCard>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        yield return await GetSessionsAsync(ct);
    }

    /// <summary>
    /// Reads one session in depth, for the card that is open: its timeline and latest messages.
    /// Only the opened card pays for this; the board itself stays cheap.
    /// </summary>
    ValueTask<SessionDetails> GetDetailsAsync(SessionCard card, CancellationToken ct) =>
        ValueTask.FromResult(SessionDetails.FromCard(card));
}
