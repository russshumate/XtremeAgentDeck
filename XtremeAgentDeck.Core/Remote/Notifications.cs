using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>What a notification is about.</summary>
public enum NotificationKind
{
    /// <summary>A session asks you something, or finished its turn and waits for you.</summary>
    NeedsYou,

    /// <summary>A step waits for your yes.</summary>
    Approval,

    /// <summary>A session's work is ready for a review, or done.</summary>
    Finished,

    /// <summary>A session stopped on an error.</summary>
    Failed,
}

/// <summary>One notification, with what you can do from it.</summary>
/// <param name="Key">What it is about, so a newer one replaces it: the session or approval.</param>
/// <param name="Count">How many events it stands for, when a burst was folded into one.</param>
public sealed record DeckNotification(
    string Key,
    NotificationKind Kind,
    string Title,
    string Body,
    DateTimeOffset At,
    string? SessionId = null,
    string? ApprovalId = null,
    int Count = 1)
{
    public bool CanApprove => Kind == NotificationKind.Approval && ApprovalId is not null && Count == 1;

    public bool CanReply => Kind == NotificationKind.NeedsYou && SessionId is not null && Count == 1;

    public bool CanOpen => SessionId is not null;

    public string Glyph => Kind switch
    {
        NotificationKind.Approval => "\uE72E",
        NotificationKind.NeedsYou => "\uE897",
        NotificationKind.Finished => "\uE8FB",
        _ => "\uE7BA",
    };
}

/// <summary>The Notifications section of the settings: which kinds to show, and quiet hours.</summary>
/// <param name="QuietFrom">When quiet hours start, in minutes after midnight (local time).</param>
/// <param name="QuietTo">When they end.</param>
public sealed record NotificationSettings(
    bool NeedsYou = true,
    bool Approvals = true,
    bool Finished = true,
    bool Failed = true,
    bool QuietHours = false,
    int QuietFrom = 22 * 60,
    int QuietTo = 7 * 60)
{
    public const string Section = "notifications";

    public bool Wants(NotificationKind kind) => kind switch
    {
        NotificationKind.NeedsYou => NeedsYou,
        NotificationKind.Approval => Approvals,
        NotificationKind.Finished => Finished,
        _ => Failed,
    };

    /// <summary>True during quiet hours, which may run past midnight.</summary>
    public bool IsQuiet(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (!QuietHours || QuietFrom == QuietTo)
        {
            return false;
        }

        var local = TimeZoneInfo.ConvertTime(now, zone);
        var minute = local.Hour * 60 + local.Minute;
        return QuietFrom < QuietTo ? minute >= QuietFrom && minute < QuietTo : minute >= QuietFrom || minute < QuietTo;
    }
}

/// <summary>
/// Turns changes to the board and the approvals into notifications: a session that comes to need you, a new step
/// waiting for your yes, work that finished or failed. Only changes notify; what was already there when the device
/// connected doesn't. Several at once become one. Every text is masked.
/// </summary>
public sealed class NotificationPlanner(SecretMasker masker, TimeProvider time)
{
    private Dictionary<string, SessionCard>? _cards;
    private HashSet<string>? _approvals;

    public NotificationSettings Settings { get; set; } = new();

    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

    /// <summary>The notifications for a new state of the board.</summary>
    public IReadOnlyList<DeckNotification> OnBoard(IReadOnlyList<SessionCard> cards)
    {
        var before = _cards;
        _cards = cards.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (before is null)
        {
            return []; // The board as it was on connecting: nothing new.
        }

        var now = time.GetUtcNow();
        var events = new List<DeckNotification>();
        foreach (var card in cards)
        {
            before.TryGetValue(card.Id, out var old);
            if (card.HasSetupProblem && old?.Setup != card.Setup)
            {
                events.Add(new($"setup:{card.Id}", NotificationKind.Failed, $"{masker.Mask(card.Title)}: setup didn't fully work", masker.Mask(card.Setup), now, card.Id));
            }
            else if (IsFailed(card) && (old is null || !IsFailed(old)))
            {
                events.Add(new($"failed:{card.Id}", NotificationKind.Failed, masker.Mask(card.Title), masker.Mask(card.Detail), now, card.Id));
            }
            else if (card.Wait is WaitKind.Question or WaitKind.TurnEnded && (old is null || old.Wait != card.Wait || old.Status != card.Status))
            {
                var what = card.Wait == WaitKind.Question ? "asks you" : "waits for you";
                events.Add(new($"needs:{card.Id}", NotificationKind.NeedsYou, $"{masker.Mask(card.Title)} {what}", masker.Mask(card.Detail), now, card.Id));
            }
            else if (card.Status is SessionStatus.ReadyToReview or SessionStatus.ReadyToArchive && old is { Status: SessionStatus.Working or SessionStatus.NeedsYou })
            {
                var what = card.Status == SessionStatus.ReadyToArchive ? "is ready to archive" : "is ready for a review";
                events.Add(new($"done:{card.Id}", NotificationKind.Finished, $"{masker.Mask(card.Title)} {what}", masker.Mask(card.Detail), now, card.Id));
            }
        }

        return Shown(events);
    }

    /// <summary>The notifications for a new list of approvals: one for each that wasn't there before.</summary>
    public IReadOnlyList<DeckNotification> OnApprovals(IReadOnlyList<Approval> approvals)
    {
        var before = _approvals;
        _approvals = [.. approvals.Select(a => a.Id)];
        if (before is null)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var events = approvals
            .Where(a => !before.Contains(a.Id))
            .Select(a => new DeckNotification(
                $"approval:{a.Id}",
                NotificationKind.Approval,
                $"{masker.Mask(a.Title)} wants to run {a.Tool}",
                masker.Mask(a.Request),
                now,
                a.SessionId,
                a.Id))
            .ToList();
        return Shown(events);
    }

    private IReadOnlyList<DeckNotification> Shown(List<DeckNotification> events)
    {
        if (Settings.IsQuiet(time.GetUtcNow(), Zone))
        {
            return [];
        }

        var wanted = events.Where(e => Settings.Wants(e.Kind)).ToList();
        // A burst of one kind is one notification.
        return [.. wanted.GroupBy(e => e.Kind).Select(g => g.Count() == 1 ? g.First() : Folded(g.Key, [.. g]))];
    }

    internal static DeckNotification Folded(NotificationKind kind, IReadOnlyList<DeckNotification> group)
    {
        var count = group.Sum(n => n.Count);
        var title = kind switch
        {
            NotificationKind.Approval => $"{count} steps wait for your yes",
            NotificationKind.NeedsYou => $"{count} sessions need you",
            NotificationKind.Finished => $"{count} sessions finished",
            _ => $"{count} sessions failed",
        };
        return new DeckNotification($"group:{kind}", kind, title, string.Join("\n", group.Select(n => n.Title).Distinct().Take(4)), group[^1].At, Count: count);
    }

    private static bool IsFailed(SessionCard card) =>
        card.Status != SessionStatus.Working
        && (card.Detail.StartsWith("Error", StringComparison.OrdinalIgnoreCase) || card.Detail.StartsWith("Failed", StringComparison.OrdinalIgnoreCase)
            || card.Detail.Contains(" failed", StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The notifications on screen. A new one of the same kind soon after another joins it instead of stacking, so a burst
/// stays one notification; one about the same session or step replaces the old.
/// </summary>
public sealed class NotificationStack(TimeProvider time)
{
    private ImmutableList<DeckNotification> _shown = [];

    /// <summary>How soon after another a notification of the same kind joins it.</summary>
    public TimeSpan GroupWithin { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>The most notifications on screen at once.</summary>
    public int MaxShown { get; init; } = 3;

    /// <summary>The notifications on screen, newest first.</summary>
    public ImmutableList<DeckNotification> Shown => _shown;

    private ImmutableHashSet<string> _unseen = [];

    /// <summary>How many of those on screen came (or came again) since you last looked at them: a folded dock shows it.</summary>
    public int Unseen => _shown.Count(n => _unseen.Contains(n.Key));

    /// <summary>How many notifications ever came, so a view can tell a new one from a dismissed one.</summary>
    public long Arrived { get; private set; }

    /// <summary>Raised when what is on screen changes.</summary>
    public event EventHandler? Changed;

    public void Add(IEnumerable<DeckNotification> notifications)
    {
        var before = _shown;
        foreach (var n in notifications)
        {
            Arrived++;
            var now = time.GetUtcNow();
            var same = _shown.FirstOrDefault(s => s.Key == n.Key);
            var recent = _shown.FirstOrDefault(s => s.Kind == n.Kind && s.Key != n.Key && now - s.At < GroupWithin);
            if (same is not null)
            {
                _shown = _shown.Remove(same).Insert(0, n);
            }
            else if (recent is not null)
            {
                _shown = _shown.Remove(recent).Insert(0, NotificationPlanner.Folded(n.Kind, [recent, n]));
            }
            else
            {
                _shown = _shown.Insert(0, n);
            }
        }

        _shown = [.. _shown.Take(MaxShown)];
        _unseen = _unseen.Intersect(_shown.Select(n => n.Key)).Union(_shown.Where(n => !before.Contains(n)).Select(n => n.Key));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>You looked at the notifications: none is new any more.</summary>
    public void MarkSeen()
    {
        if (!_unseen.IsEmpty)
        {
            _unseen = [];
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Clear all: takes every notification off the screen.</summary>
    public void Clear()
    {
        if (!_shown.IsEmpty)
        {
            _shown = [];
            _unseen = [];
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dismiss(string key)
    {
        _shown = _shown.RemoveAll(n => n.Key == key);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Takes away an approval's notification once it is decided (here or anywhere else).</summary>
    public void Keep(Func<DeckNotification, bool> stillValid)
    {
        var kept = _shown.RemoveAll(n => !stillValid(n));
        if (kept.Count != _shown.Count)
        {
            _shown = kept;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>
/// Where the notifications are docked and whether the dock is open, kept for the next start. On a phone they are always a
/// sheet at the bottom, opened by hand, whatever this says.
/// </summary>
public sealed record NotificationDockSettings
{
    public const string Section = "notificationDock";

    public const string Right = "right", Bottom = "bottom";

    /// <summary>"right" or "bottom".</summary>
    public string Edge { get; init; } = Right;

    /// <summary>False when the dock is folded to a narrow strip with a count.</summary>
    public bool Expanded { get; init; } = true;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBottom => Edge == Bottom;

    /// <summary>The same settings, docked at the other edge.</summary>
    public NotificationDockSettings Flipped() => this with { Edge = IsBottom ? Right : Bottom };
}
