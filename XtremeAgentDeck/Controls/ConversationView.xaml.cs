using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Automation;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// A session's conversation as a chat, oldest turn at the top: your prompts in bubbles on the right, the agent's words
/// on the left with their markdown, each run of tool calls folded into one line that opens to list them. Only the
/// latest turns are built at first; "Show earlier turns" adds more. As the session goes on, turns that did not change
/// keep their place on screen, and a run you opened stays open.
/// </summary>
public sealed partial class ConversationView : UserControl
{
    /// <summary>How many turns show at first, and how many more each "Show earlier turns" adds.</summary>
    public const int PageSize = 30;

    public static readonly DependencyProperty TurnsProperty = DependencyProperty.Register(
        nameof(Turns), typeof(object), typeof(ConversationView), new PropertyMetadata(null, (d, e) => ((ConversationView)d).TurnsChanged(e.OldValue, e.NewValue)));

    public static readonly DependencyProperty SessionIdProperty = DependencyProperty.Register(
        nameof(SessionId), typeof(string), typeof(ConversationView), new PropertyMetadata("", (d, _) => ((ConversationView)d).Schedule()));

    private readonly ObservableCollection<TurnView> _shown = [];
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private string? _session;
    private string? _firstKey;
    private bool _scheduled;

    public ConversationView()
    {
        this.InitializeComponent();
        TurnList.ItemsSource = _shown;
    }

    /// <summary>The turns: a list of <see cref="ChatTurn"/>, oldest first.</summary>
    public object? Turns
    {
        get => GetValue(TurnsProperty);
        set => SetValue(TurnsProperty, value);
    }

    /// <summary>The session the turns belong to: a new one starts at its latest turns, with every run folded.</summary>
    public string SessionId
    {
        get => (string)GetValue(SessionIdProperty);
        set => SetValue(SessionIdProperty, value);
    }

    /// <summary>Raised when another session's conversation is shown, so its end can be brought into view.</summary>
    public event EventHandler? SessionChanged;

    /// <summary>How many turns the session has, and how many show.</summary>
    public (int All, int Shown) Count { get; private set; }

    /// <summary>Shows the next page of earlier turns.</summary>
    public void ShowEarlier()
    {
        var turns = Read(Turns);
        var first = Math.Max(0, turns.FindIndex(t => t.Key == _firstKey));
        _firstKey = turns.Count == 0 ? null : turns[Math.Max(0, first - PageSize)].Key;
        Refresh();
    }

    private void OnShowEarlier(object sender, RoutedEventArgs e) => ShowEarlier();

    private void OnToggleRun(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is PartView part)
        {
            part.IsOpen = !part.IsOpen;
            if (part.IsOpen)
            {
                _open.Add(part.Key);
            }
            else
            {
                _open.Remove(part.Key);
            }
        }
    }

    /// <summary>
    /// New turns. Bound through the board's model, the list can be MVUX's bindable copy, which changes in place as the
    /// session goes on: the view listens to it, so it updates then too.
    /// </summary>
    private void TurnsChanged(object? old, object? value)
    {
        if (old is System.Collections.Specialized.INotifyCollectionChanged was)
        {
            was.CollectionChanged -= OnTurnsChanged;
        }

        if (value is System.Collections.Specialized.INotifyCollectionChanged now)
        {
            now.CollectionChanged += OnTurnsChanged;
        }

        Schedule();
    }

    private void OnTurnsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Schedule();

    /// <summary>Both properties change together when another card opens: the update waits for the second.</summary>
    private void Schedule()
    {
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _scheduled = false;
            Refresh();
        });
    }

    private void Refresh()
    {
        var turns = Read(Turns);
        var changed = !string.Equals(_session, SessionId, StringComparison.Ordinal);
        if (changed)
        {
            _session = SessionId;
            _open.Clear();
            _shown.Clear();
            _firstKey = null;
        }

        var first = _firstKey is null ? -1 : turns.FindIndex(t => t.Key == _firstKey);
        if (first < 0)
        {
            first = Math.Max(0, turns.Count - PageSize);
            _firstKey = turns.Count == 0 ? null : turns[first].Key;
        }

        var target = turns.Skip(first).ToList();
        var kept = _shown.ToDictionary(t => t.Turn.Key, StringComparer.Ordinal);
        var next = target.Select(t => kept.TryGetValue(t.Key, out var view) && view.Turn.Signature == t.Signature ? view : new TurnView(t, _open)).ToList();
        var wanted = next.ToHashSet();

        // Turns that went away from the top first, so the rest keep their containers.
        while (_shown.Count > 0 && !wanted.Contains(_shown[0]))
        {
            _shown.RemoveAt(0);
        }

        for (var i = 0; i < next.Count; i++)
        {
            if (i < _shown.Count && ReferenceEquals(_shown[i], next[i]))
            {
                continue;
            }

            if (i < _shown.Count && !wanted.Contains(_shown[i]))
            {
                _shown[i] = next[i];
            }
            else
            {
                _shown.Insert(i, next[i]);
            }
        }

        while (_shown.Count > next.Count)
        {
            _shown.RemoveAt(_shown.Count - 1);
        }

        Count = (turns.Count, next.Count);
        EarlierButton.Visibility = first > 0 ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(EarlierButton, $"Show earlier turns: {first} more");
        EarlierText.Text = first == 1 ? "Show 1 earlier turn" : $"Show {Math.Min(first, PageSize)} earlier turns";
        EmptyText.Visibility = turns.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (changed)
        {
            SessionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The turns, whether bound as the list itself or through MVUX's bindable copy.</summary>
    private static List<ChatTurn> Read(object? value) => value switch
    {
        IEnumerable<ChatTurn> turns => [.. turns],
        System.Collections.IEnumerable items => [.. items.OfType<ChatTurn>()],
        _ => [],
    };
}

/// <summary>One turn as shown, with its parts ready to bind.</summary>
public sealed class TurnView
{
    public TurnView(ChatTurn turn, ISet<string> open)
    {
        Turn = turn;
        Parts = [.. turn.Parts.Select(p => new PartView(p, open.Contains(p.Key)))];
    }

    public ChatTurn Turn { get; }

    public IReadOnlyList<PartView> Parts { get; }

    public string Who => Turn.Who;

    public string Text => Turn.Text;

    public string TimeText => Turn.TimeText;

    public string FullTimeText => Turn.FullTimeText;

    public string Name => Turn.Name;

    /// <summary>Your prompt is only its first line: it is too old to have been sent in full.</summary>
    public bool IsMuted => Turn.Parts.FirstOrDefault() is { IsFull: false };
}

/// <summary>One part of a turn as shown: a run of tool calls can be opened and folded again.</summary>
public sealed class PartView(ChatPart part, bool open) : INotifyPropertyChanged
{
    private bool _open = open;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ChatPart Part { get; } = part;

    public string Key => Part.Key;

    public string Text => Part.Text;

    public bool IsMuted => !Part.IsFull;

    /// <summary>True while the run shows every call; folded, it shows only the ones that failed.</summary>
    public bool IsOpen
    {
        get => _open;
        set
        {
            if (_open != value)
            {
                _open = value;
                Changed();
                Changed(nameof(Steps));
                Changed(nameof(Chevron));
                Changed(nameof(Name));
                Changed(nameof(ExpandState));
            }
        }
    }

    /// <summary>The calls in view: all of them while open, else the failed ones, which never hide.</summary>
    public IReadOnlyList<ToolStep> Steps => _open ? Part.Steps : Part.Failures;

    public string Chevron => _open ? "\uE70D" : "\uE76C"; // ChevronDown, ChevronRight

    public string Name => _open ? $"{Part.Text}. Press to fold them" : $"{Part.Text}. Press to show them";

    public string ExpandState => _open ? "Expanded" : "Collapsed";

    /// <summary>The run's summary, with its first call's time.</summary>
    public string ToolTip => Part.Steps.Count > 0 ? $"{Part.Text}, from {Part.Steps[0].TimeText} to {Part.Steps[^1].TimeText}" : Part.Text;

    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Picks a turn's look: your bubble, the agent's reply, or a quiet note.</summary>
public sealed partial class TurnTemplateSelector : DataTemplateSelector
{
    public DataTemplate? You { get; set; }

    public DataTemplate? Agent { get; set; }

    public DataTemplate? Note { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is TurnView view
        ? view.Turn.Role switch { ChatRole.You => You, ChatRole.Agent => Agent, _ => Note }
        : null;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}

/// <summary>Picks a part's look: words, a folded run of tool calls, or a quiet note.</summary>
public sealed partial class PartTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Text { get; set; }

    public DataTemplate? Tools { get; set; }

    public DataTemplate? Note { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item is PartView view
        ? view.Part.Kind switch { ChatPartKind.Text => Text, ChatPartKind.Tools => Tools, _ => Note }
        : null;

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container) => SelectTemplateCore(item);
}
