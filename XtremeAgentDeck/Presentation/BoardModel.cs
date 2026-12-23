namespace XtremeAgentDeck.Presentation;

/// <summary>The board screen: every session as a card, in a column that says what it is waiting for.</summary>
public partial record BoardModel(ISessionSource Sessions, IThemeService Theme, TimeProvider Time)
{
    /// <summary>The columns, in board order, with their cards.</summary>
    public IListFeed<BoardColumn> Columns => ListFeed.Async(LoadColumns);

    /// <summary>One line that counts the cards in each column.</summary>
    public IFeed<string> Summary => Feed.Async(async ct =>
        string.Join("  ·  ", (await LoadColumns(ct)).Select(c => $"{c.Count} {c.Title.ToLowerInvariant()}")));

    /// <summary>Switches between the light and dark themes.</summary>
    public async ValueTask ToggleTheme() =>
        await Theme.SetThemeAsync(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    private async ValueTask<IImmutableList<BoardColumn>> LoadColumns(CancellationToken ct) =>
        BoardBuilder.Build(await Sessions.GetSessionsAsync(ct), Time.GetUtcNow());
}
