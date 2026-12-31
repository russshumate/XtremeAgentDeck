using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The session an agent tool's own app has selected now: the one you are looking at there. The app says it either by
/// its own id for the session (<paramref name="DesktopSessionId"/>, matched to <see cref="SessionCard.DesktopSessionId"/>)
/// or by the session's title, as the app shows it.
/// </summary>
/// <param name="App">The app, as a person says it: "Claude Desktop".</param>
/// <param name="Agent">The agent tool its sessions belong to (<see cref="SessionCard.Agent"/>); blank for any.</param>
public sealed record SelectedSession(string App, string Agent, string Title = "", string DesktopSessionId = "");

/// <summary>
/// Tells the host which session you have open in an agent tool's app. One per app; an agent tool other than Claude Code
/// adds its own.
/// </summary>
public interface ISelectedSessionSource
{
    /// <summary>
    /// Yields the selection now, then again each time it changes, until cancelled; null when the app isn't running or
    /// has no session selected. A source that can't see its app (another system) yields nothing.
    /// </summary>
    IAsyncEnumerable<SelectedSession?> WatchAsync(CancellationToken ct);
}

/// <summary>Where nothing reports a selected session.</summary>
public sealed class NoSelectedSession : ISelectedSessionSource
{
    public async IAsyncEnumerable<SelectedSession?> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        yield break;
    }
}

/// <summary>A selection set by hand: the samples and the checks stand in for an app with it.</summary>
public sealed class ManualSelectedSession : ISelectedSessionSource
{
    private readonly object _gate = new();
    private readonly List<Channel<SelectedSession?>> _watchers = [];

    /// <summary>The selection now.</summary>
    public SelectedSession? Current { get; private set; }

    /// <summary>Selects a session, or none.</summary>
    public void Select(SelectedSession? session)
    {
        lock (_gate)
        {
            Current = session;
            foreach (var watcher in _watchers)
            {
                watcher.Writer.TryWrite(session);
            }
        }
    }

    public async IAsyncEnumerable<SelectedSession?> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<SelectedSession?>();
        lock (_gate)
        {
            _watchers.Add(channel);
            channel.Writer.TryWrite(Current);
        }

        try
        {
            while (await channel.Reader.WaitToReadAsync(ct))
            {
                while (channel.Reader.TryRead(out var session))
                {
                    yield return session;
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _watchers.Remove(channel);
            }
        }
    }
}

/// <summary>Finds the card of the session you have open in an agent tool's app, and marks it: one card at most.</summary>
public static class OpenInApp
{
    /// <summary>
    /// How long a title must be before a cut-off one still counts as the same: an agent tool may keep a shorter copy of a
    /// long title than its app shows.
    /// </summary>
    public const int ShortenedTitleMin = 40;

    /// <summary>
    /// The card the selection names; null when none does. By the app's id for the session when it gives one; otherwise
    /// by title: the same title first, then one cut short. When several cards fit, the one the app has open (it has the
    /// app's id) wins, then one still on the board, then the latest at work.
    /// </summary>
    public static SessionCard? Match(IReadOnlyList<SessionCard> cards, SelectedSession? selected)
    {
        if (selected is null)
        {
            return null;
        }

        IEnumerable<SessionCard> mine = selected.Agent.Length == 0 ? cards : cards.Where(c => c.Agent == selected.Agent);
        if (selected.DesktopSessionId.Length > 0)
        {
            return mine.FirstOrDefault(c => c.DesktopSessionId == selected.DesktopSessionId);
        }

        var title = selected.Title.Trim();
        if (title.Length == 0)
        {
            return null;
        }

        return mine
            .Select(c => (Card: c, Fit: FitOf(c.Title.Trim(), title)))
            .Where(m => m.Fit > 0)
            .OrderByDescending(m => m.Fit)
            .ThenByDescending(m => m.Card.DesktopSessionId.Length > 0)
            .ThenBy(m => m.Card.IsArchived)
            .ThenByDescending(m => m.Card.LastActivity)
            .Select(m => m.Card)
            .FirstOrDefault();
    }

    /// <summary>2 for the same title, 1 for one cut short of the other, 0 for another title.</summary>
    private static int FitOf(string card, string selected)
    {
        if (card.Length == 0)
        {
            return 0;
        }

        if (string.Equals(card, selected, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        var (shorter, longer) = card.Length < selected.Length ? (card, selected) : (selected, card);
        return shorter.Length >= ShortenedTitleMin && longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    /// <summary>The cards with the selected one marked as open in its app, and no other.</summary>
    public static IReadOnlyList<SessionCard> Apply(IReadOnlyList<SessionCard> cards, SelectedSession? selected)
    {
        var open = Match(cards, selected);
        if (open is null && cards.All(c => c.OpenIn.Length == 0))
        {
            return cards;
        }

        return [.. cards.Select(c =>
            ReferenceEquals(c, open) ? (c.OpenIn == selected!.App ? c : c with { OpenIn = selected!.App })
            : c.OpenIn.Length > 0 ? c with { OpenIn = "" }
            : c)];
    }
}
