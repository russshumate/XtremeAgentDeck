namespace XtremeAgentDeck.Core.Board;

/// <summary>Supplies the sessions shown on the board.</summary>
public interface ISessionSource
{
    /// <summary>Returns every session the board should show.</summary>
    ValueTask<IReadOnlyList<SessionCard>> GetSessionsAsync(CancellationToken ct);
}
