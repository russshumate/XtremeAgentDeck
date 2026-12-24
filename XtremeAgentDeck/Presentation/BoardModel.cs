using System.Runtime.CompilerServices;

namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The board screen: every session as a card, in a lane for its project and a column that says
/// what it is waiting for.
/// </summary>
public partial record BoardModel(ISessionSource Source, IThemeService Theme, TimeProvider Time)
{
    /// <summary>The sessions, renewed each time they change. Everything else on the screen derives from it.</summary>
    private IFeed<IImmutableList<SessionCard>> Sessions { get; } =
        Feed.AsyncEnumerable(ct => Watch(Source, ct));

    /// <summary>What the search box holds. Every word must appear somewhere on a card.</summary>
    public IState<string> Search => State<string>.Value(this, () => "");

    /// <summary>The projects whose lanes show only their header.</summary>
    public IState<IImmutableSet<string>> Folded =>
        State<IImmutableSet<string>>.Value(this, NoLanesFolded);

    /// <summary>The cards that match the search.</summary>
    private IFeed<IImmutableList<SessionCard>> Matching =>
        Feed.Combine(Sessions, Search).Select(x =>
            (IImmutableList<SessionCard>)x.Item1.Where(card => BoardBuilder.Matches(card, x.Item2)).ToImmutableList());

    /// <summary>One lane per project. While searching, every lane with a match is open.</summary>
    public IListFeed<BoardLane> Lanes =>
        Feed.Combine(Matching, Folded, Search)
            .Select(x => (IImmutableList<BoardLane>)BoardBuilder.BuildLanes(
                x.Item1,
                Time.GetUtcNow(),
                string.IsNullOrWhiteSpace(x.Item3) ? new HashSet<string>(x.Item2, StringComparer.OrdinalIgnoreCase) : null))
            .AsListFeed();

    /// <summary>The column headers across the top, with the number of matching cards in each.</summary>
    public IListFeed<BoardColumn> Columns =>
        Matching.Select(cards => (IImmutableList<BoardColumn>)BoardBuilder.Build(cards, Time.GetUtcNow())).AsListFeed();

    /// <summary>One line that counts the matching cards in each column.</summary>
    public IFeed<string> Summary => Feed.Combine(Matching, Search).Select(x =>
    {
        var counts = string.Join("  ·  ", BoardBuilder.Build(x.Item1, Time.GetUtcNow())
            .Select(c => $"{c.Count} {c.Title.ToLowerInvariant()}"));
        return string.IsNullOrWhiteSpace(x.Item2) ? counts : $"Matching \u201C{x.Item2.Trim()}\u201D:  {counts}";
    });

    /// <summary>True when no card matches the search.</summary>
    public IFeed<bool> NothingMatches => Feed.Combine(Matching, Search).Select(x => x.Item1.Count == 0 && !string.IsNullOrWhiteSpace(x.Item2));

    /// <summary>The id of the card whose details are open; blank when none is.</summary>
    public IState<string> OpenCardId => State<string>.Value(this, () => "");

    /// <summary>The open card, read in depth. Renewed when the sessions change, so a running session stays live.</summary>
    public IFeed<SessionDetails> Details =>
        Feed.Combine(Sessions, OpenCardId).SelectAsync(async (x, ct) =>
            x.Item1.FirstOrDefault(c => c.Id == x.Item2) is { } card
                ? await Source.GetDetailsAsync(card, ct)
                : null!);

    /// <summary>True while a card's details are open.</summary>
    public IFeed<bool> IsDetailsOpen =>
        Feed.Combine(Sessions, OpenCardId).Select(x => x.Item2.Length > 0 && x.Item1.Any(c => c.Id == x.Item2));

    /// <summary>Opens a card's details.</summary>
    public async ValueTask OpenCard(string id, CancellationToken ct) =>
        await OpenCardId.UpdateAsync(_ => id, ct);

    /// <summary>Closes the details and goes back to the board.</summary>
    public async ValueTask CloseDetails(CancellationToken ct) =>
        await OpenCardId.UpdateAsync(_ => "", ct);

    /// <summary>Folds a project's lane, or unfolds it.</summary>
    public async ValueTask ToggleLane(string project, CancellationToken ct) =>
        await Folded.UpdateAsync(set => set is null ? null : set.Contains(project) ? set.Remove(project) : set.Add(project), ct);

    /// <summary>Folds every lane.</summary>
    public async ValueTask FoldAll(CancellationToken ct)
    {
        var lanes = await Lanes;
        await Folded.UpdateAsync(set => set?.Union(lanes?.Select(l => l.Project) ?? []), ct);
    }

    /// <summary>Unfolds every lane.</summary>
    public async ValueTask UnfoldAll(CancellationToken ct) =>
        await Folded.UpdateAsync(set => set?.Clear(), ct);

    /// <summary>Empties the search box.</summary>
    public async ValueTask ClearSearch(CancellationToken ct) =>
        await Search.UpdateAsync(_ => "", ct);

    /// <summary>Switches between the light and dark themes.</summary>
    public async ValueTask ToggleTheme() =>
        await Theme.SetThemeAsync(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    private static IImmutableSet<string> NoLanesFolded() => ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    private static async IAsyncEnumerable<IImmutableList<SessionCard>> Watch(
        ISessionSource source, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var list in source.WatchAsync(ct))
        {
            yield return list.ToImmutableList();
        }
    }
}
