using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Presentation;

/// <summary>The board screen: every session as a card, in a column that says what it is waiting for.</summary>
public partial record BoardModel(ISessionSource Sessions, IThemeService Theme, TimeProvider Time)
{
    /// <summary>The board, rebuilt each time the sessions change. Shared by the columns and the summary.</summary>
    private IFeed<IImmutableList<BoardColumn>> Board { get; } = Feed.AsyncEnumerable(ct => WatchColumns(Sessions, Time, ct));

    /// <summary>The columns, in board order, with their cards.</summary>
    public IListFeed<BoardColumn> Columns => Board.AsListFeed();

    /// <summary>One line that counts the cards in each column.</summary>
    public IFeed<string> Summary => Board.Select(columns =>
        string.Join("  ·  ", columns.Select(c => $"{c.Count} {c.Title.ToLowerInvariant()}")));

    /// <summary>Switches between the light and dark themes.</summary>
    public async ValueTask ToggleTheme() =>
        await Theme.SetThemeAsync(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    private static async IAsyncEnumerable<IImmutableList<BoardColumn>> WatchColumns(
        ISessionSource sessions, TimeProvider time, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var list in sessions.WatchAsync(ct))
        {
            yield return BoardBuilder.Build(list, time.GetUtcNow());
        }
    }
}
