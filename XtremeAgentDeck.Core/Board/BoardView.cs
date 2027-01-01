using System.Collections.ObjectModel;
using System.ComponentModel;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The board as long-lived objects the screen binds to. Each new arrangement of the board is
/// applied to the objects already on screen: a lane, column or card whose data did not change
/// keeps its object (and so its container, focus and automation peer); a changed card updates
/// in place; only cards that appear, leave or change place are added, removed or moved.
/// </summary>
/// <remarks>Not thread-safe: apply on the thread that owns the screen.</remarks>
public sealed class BoardView
{
    private readonly Dictionary<string, CardView> _cards = new(StringComparer.Ordinal);

    /// <summary>One lane per project, in board order.</summary>
    public ObservableCollection<LaneView> Lanes { get; } = [];

    /// <summary>Brings the board up to date with a new arrangement of its lanes.</summary>
    public void Apply(IReadOnlyList<BoardLane> lanes)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CardView CardFor(SessionCard card)
        {
            seen.Add(card.Id);
            if (_cards.TryGetValue(card.Id, out var view))
            {
                view.Update(card);
            }
            else
            {
                _cards[card.Id] = view = new CardView(card);
            }

            return view;
        }

        ListReconciler.Reconcile(
            Lanes,
            lanes,
            lane => lane.Project,
            view => view.Project,
            lane => new LaneView(lane.Project),
            (view, lane) => view.Update(lane, CardFor),
            StringComparer.OrdinalIgnoreCase);

        foreach (var id in _cards.Keys.Where(id => !seen.Contains(id)).ToList())
        {
            _cards.Remove(id);
        }
    }
}

/// <summary>One project's lane on screen. Its columns are created once and kept.</summary>
public sealed class LaneView(string project) : ObservableObject
{
    private BoardLane? _lane;

    public string Project { get; private set; } = project;

    /// <summary>Every column, in board order.</summary>
    public ObservableCollection<ColumnView> Columns { get; } = [];

    /// <summary>The columns that have cards, for layouts that stack them.</summary>
    public ObservableCollection<ColumnView> NonEmptyColumns { get; } = [];

    public bool IsFolded => _lane?.IsFolded ?? false;

    public bool IsOpen => !IsFolded;

    public int Count => _lane?.Count ?? 0;

    public int NeedsYouCount => _lane?.NeedsYouCount ?? 0;

    public string CountsText => _lane?.CountsText ?? "";

    public string FoldGlyph => _lane?.FoldGlyph ?? "";

    internal void Update(BoardLane lane, Func<SessionCard, CardView> cardFor)
    {
        var old = _lane;
        _lane = lane;

        ListReconciler.Reconcile(
            Columns,
            lane.Columns,
            column => column.Status,
            view => view.Status,
            column => new ColumnView(column.Status, column.Title),
            (view, column) => view.Update(column, cardFor));

        ListReconciler.Reconcile(
            NonEmptyColumns,
            Columns.Where(c => !c.IsEmpty).ToList(),
            column => column.Status,
            view => view.Status,
            column => column,
            (_, _) => { });

        if (old is null || old.Project != lane.Project)
        {
            Project = lane.Project;
            Changed(nameof(Project));
        }

        if (old is null || old.IsFolded != lane.IsFolded)
        {
            Changed(nameof(IsFolded), nameof(IsOpen), nameof(FoldGlyph));
        }

        if (old is null || old.CountsText != lane.CountsText)
        {
            Changed(nameof(Count), nameof(NeedsYouCount), nameof(CountsText));
        }
    }
}

/// <summary>One column of a lane on screen.</summary>
public sealed class ColumnView(SessionStatus status, string title) : ObservableObject
{
    public SessionStatus Status { get; } = status;

    public string Title { get; } = title;

    public ObservableCollection<CardView> Cards { get; } = [];

    public int Count => Cards.Count;

    public bool IsEmpty => Cards.Count == 0;

    internal void Update(BoardColumn column, Func<SessionCard, CardView> cardFor)
    {
        var count = Cards.Count;
        ListReconciler.Reconcile(
            Cards,
            column.Cards,
            card => card.Id,
            view => view.Id,
            cardFor,
            (view, card) => cardFor(card));

        if (count != Cards.Count)
        {
            Changed(nameof(Count), nameof(IsEmpty));
        }
    }
}

/// <summary>
/// One session card on screen. It keeps its object while the session lasts; when the session
/// changes, every property is announced as changed and the bindings refresh in place.
/// </summary>
public sealed class CardView(SessionCard card) : ObservableObject
{
    public SessionCard Card { get; private set; } = card;

    public string Id => Card.Id;
    public string Title => Card.Title;
    public string Project => Card.Project;
    public string Branch => Card.Branch;
    public string Agent => Card.Agent;
    public SessionStatus Status => Card.Status;
    public string Detail => Card.Detail;
    public DateTimeOffset LastActivity => Card.LastActivity;
    public string AgeText => Card.AgeText;
    public string Folder => Card.Folder;
    public WaitKind Wait => Card.Wait;
    public bool IsArchived => Card.IsArchived;
    public string ArchivedText => Card.ArchivedText;
    public bool HasDesktopNote => Card.HasDesktopNote;
    public string DesktopNote => Card.DesktopNote;

    /// <summary>True when the session works in a numbered slot's folder: the card shows the slot as a tag ("start-2").</summary>
    public bool HasFolderSlot => Card.HasFolderSlot;

    /// <summary>The slot tag: "start-2".</summary>
    public string FolderSlotName => Card.FolderSlotName;

    /// <summary>The slot tag's colour key, its folder's pool: "Start", "Long", "Auto".</summary>
    public string FolderSlotKind => Card.FolderSlotKind;

    /// <summary>The slot tag's tooltip and spoken name: "Works in slot start-2 (the start-2 folder)".</summary>
    public string FolderSlotTip => Card.FolderSlotTip;
    public bool OffersArchive => Card.OffersArchive;
    public bool IsPaused => Card.IsPaused;
    public bool HasPauseNote => Card.HasPauseNote;
    public string PauseNote => Card.PauseNote;
    public string PausedForText => Card.PausedForText;
    public double Opacity => Card.Opacity;
    public bool IsUrgent => Card.IsUrgent;
    public bool HasWait => Card.HasWait;
    public bool IsTurnEnded => Card.IsTurnEnded;
    public string WaitGlyph => Card.WaitGlyph;
    public string WaitText => Card.WaitText;
    public Uri? SourceLink => Card.SourceLink;
    public bool HasSource => Card.HasSource;
    public string SourceText => Card.SourceText;
    public bool HasReadProblem => Card.HasReadProblem;
    public TicketList Tickets => Card.Tickets;
    public bool HasTickets => Card.HasTickets;
    public bool ShowsSourceOnly => Card.ShowsSourceOnly;
    public string ReadProblemText => Card.ReadProblemText;
    public bool HasReport => Card.HasReport;
    public string CostText => Card.CostText;
    public bool HasProgress => Card.HasProgress;
    public string ProgressText => Card.ProgressText;
    public bool ProgressNeedsAttention => Card.ProgressNeedsAttention;
    public bool ProgressIsFine => Card.HasProgress && !Card.ProgressNeedsAttention;

    /// <summary>The agent, after what the session cost so far: "$1.24 · Claude Code".</summary>
    public string AgentText => Card.HasCost ? $"{Card.CostText} · {Card.Agent}" : Card.Agent;
    public string ReportText => Card.ReportText;
    public bool ShowsSlot => Card.ShowsSlot;
    public string SlotText => Card.SlotText;
    public bool IsOverLimit => Card.IsOverLimit;
    public bool InSlot => Card.Slot > 0;

    /// <summary>True when the card is the session you have open in its agent tool's app: it gets a strong border.</summary>
    public bool IsOpenInApp => Card.IsOpenInApp;

    /// <summary>The mark in words: "Open in Claude Desktop".</summary>
    public string OpenInText => Card.OpenInText;

    /// <summary>The colour of the card's edge, by its pool: "Start", "Long", "Auto", or "None" when it holds no slot.</summary>
    public string SlotKind => Card.SlotKind;

    /// <summary>
    /// What a screen reader says for the card: its title, its column and what it waits for, then the project and how
    /// long ago it last did something. "Fix the login. Needs you: Permission. shop, 5m ago."
    /// </summary>
    public string SpokenName => SpokenNameOf(Card);

    /// <inheritdoc cref="SpokenName"/>
    public static string SpokenNameOf(SessionCard card)
    {
        var state = BoardBuilder.SpokenTitleOf(card.Status);
        if (card.Status == SessionStatus.NeedsYou && card.WaitText.Length > 0)
        {
            state += ": " + card.WaitText;
        }
        else if (card.IsPaused && card.PausedForText.Length > 0)
        {
            state += ", " + card.PausedForText;
        }

        if (card.IsArchived)
        {
            state += ", archived";
        }

        if (card.ShowsSlot)
        {
            state += ", " + card.SlotSpoken;
        }

        if (card.IsOpenInApp)
        {
            state += ", open in " + card.OpenIn;
        }

        if (card.HasFolderSlot)
        {
            state += ", works in slot " + card.FolderSlotName;
        }

        var where = card.AgeText.Length > 0 ? $"{card.Project}, {card.AgeText} ago" : card.Project;
        return string.Join(". ", new[] { card.Title, state, where }.Where(p => p.Length > 0)) + ".";
    }

    public bool HasTrigger => Card.HasTrigger;
    public string Trigger => Card.Trigger;
    public bool HasSetupProblem => Card.HasSetupProblem;
    public string Setup => Card.Setup;

    /// <summary>Takes the session's latest state. Returns true when anything on the card changed.</summary>
    public bool Update(SessionCard card)
    {
        if (card == Card)
        {
            return false;
        }

        Card = card;
        Changed(string.Empty);
        return true;
    }
}

/// <summary>A minimal <see cref="INotifyPropertyChanged"/> base.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed(params string[] names)
    {
        foreach (var name in names)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}

/// <summary>Brings an observable list in line with a new list, touching only what differs.</summary>
public static class ListReconciler
{
    /// <summary>
    /// Makes <paramref name="target"/> hold one item per entry of <paramref name="source"/>, in the same
    /// order. Items whose key is still there are kept (and updated); the rest are removed; new keys are
    /// created (and then updated, before they are added); kept items out of place are moved. Unchanged lists raise no events at all.
    /// </summary>
    public static void Reconcile<TItem, TSource, TKey>(
        ObservableCollection<TItem> target,
        IReadOnlyList<TSource> source,
        Func<TSource, TKey> keyOfSource,
        Func<TItem, TKey> keyOfItem,
        Func<TSource, TItem> create,
        Action<TItem, TSource> update,
        IEqualityComparer<TKey>? comparer = null)
        where TKey : notnull
    {
        comparer ??= EqualityComparer<TKey>.Default;
        var wanted = new HashSet<TKey>(source.Select(keyOfSource), comparer);

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!wanted.Contains(keyOfItem(target[i])))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < source.Count; i++)
        {
            var key = keyOfSource(source[i]);
            if (i < target.Count && comparer.Equals(keyOfItem(target[i]), key))
            {
                update(target[i], source[i]);
                continue;
            }

            var at = -1;
            for (var j = i + 1; j < target.Count; j++)
            {
                if (comparer.Equals(keyOfItem(target[j]), key))
                {
                    at = j;
                    break;
                }
            }

            if (at >= 0)
            {
                target.Move(at, i);
                update(target[i], source[i]);
            }
            else
            {
                var item = create(source[i]);
                update(item, source[i]);
                target.Insert(i, item);
            }
        }

        // Duplicate keys in the source can leave extra items at the end.
        while (target.Count > source.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }
}
