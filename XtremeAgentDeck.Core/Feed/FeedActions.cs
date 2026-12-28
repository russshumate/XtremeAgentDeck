using System.Collections.Immutable;
using System.Text.Json;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>What can be done to a feed item in its source.</summary>
public enum FeedActionKind
{
    /// <summary>Comment on it, or reply to it.</summary>
    Comment,

    /// <summary>Take it: assign it to you.</summary>
    AssignToMe,

    /// <summary>Move it to another status, named in the request's text.</summary>
    SetStatus,

    /// <summary>Close it: finished, nothing left to do.</summary>
    Close,

    /// <summary>Add a label, named in the request's text.</summary>
    AddLabel,
}

/// <summary>One action on an item.</summary>
public sealed record FeedActionRequest(FeedActionKind Kind, string Text = "");

/// <summary>How an action went, in words fit to show.</summary>
public sealed record FeedActionResult(bool Succeeded, string Message);

/// <summary>What a source lets you do to one of its items.</summary>
/// <param name="CommentLabel">What a comment is called there ("Comment", "Reply"); blank when it can't take one.</param>
/// <param name="Statuses">The statuses it can move to from where it is.</param>
public sealed record FeedItemActions(string CommentLabel, bool CanAssign, bool CanClose, bool CanLabel, ImmutableList<string> Statuses)
{
    /// <summary>Nothing can be done in the source; it can still be dismissed or snoozed here.</summary>
    public static FeedItemActions None { get; } = new("", false, false, false, []);

    public bool CanComment => CommentLabel.Length > 0;

    public bool HasStatuses => !Statuses.IsEmpty;
}

/// <summary>A source whose items can be acted on where they appear. Every action goes back to the source.</summary>
public interface IFeedActions
{
    /// <summary>What can be done to the item now. Should not throw.</summary>
    ValueTask<FeedItemActions> ActionsForAsync(FeedItem item, CancellationToken ct);

    /// <summary>Does it in the source. Should not throw: the result says how it went.</summary>
    ValueTask<FeedActionResult> ActAsync(FeedItem item, FeedActionRequest request, CancellationToken ct);
}

/// <summary>An item taken out of the feed here: dismissed until it changes, or snoozed until a time.</summary>
/// <param name="ItemWhen">When the item last changed when it was hidden: a newer change brings it back.</param>
/// <param name="Until">When a snoozed item comes back; null for one dismissed.</param>
/// <param name="HiddenAt">When it was hidden; null in entries saved before this was kept.</param>
public sealed record HiddenItem(DateTimeOffset ItemWhen, DateTimeOffset? Until = null, DateTimeOffset? HiddenAt = null);

/// <summary>Dismissing and snoozing feed items. Kept on the device, like pauses; the source is not changed.</summary>
public static class FeedHiding
{
    public static ImmutableDictionary<string, HiddenItem> Empty { get; } = ImmutableDictionary.Create<string, HiddenItem>(StringComparer.Ordinal);

    /// <summary>Out of the feed until it changes in its source.</summary>
    public static ImmutableDictionary<string, HiddenItem> Dismiss(ImmutableDictionary<string, HiddenItem> hidden, FeedItem item, DateTimeOffset? now = null) =>
        hidden.SetItem(item.Id, new HiddenItem(item.When, HiddenAt: now));

    /// <summary>Out of the feed until the time, or until it changes in its source.</summary>
    public static ImmutableDictionary<string, HiddenItem> Snooze(ImmutableDictionary<string, HiddenItem> hidden, FeedItem item, DateTimeOffset until, DateTimeOffset? now = null) =>
        hidden.SetItem(item.Id, new HiddenItem(item.When, until, now));

    /// <summary>True when the item is hidden now.</summary>
    public static bool IsHidden(IReadOnlyDictionary<string, HiddenItem> hidden, FeedItem item, DateTimeOffset now) =>
        hidden.TryGetValue(item.Id, out var h) && item.When <= h.ItemWhen && (h.Until is not { } until || now < until);

    /// <summary>The items that show.</summary>
    public static ImmutableList<FeedItem> Visible(IEnumerable<FeedItem> items, IReadOnlyDictionary<string, HiddenItem> hidden, DateTimeOffset now) =>
        [.. items.Where(i => !IsHidden(hidden, i, now))];

    /// <summary>
    /// Forgets what no longer hides anything: snoozes that ended, and dismissals made more than 60 days ago (by when
    /// they were made, not by the item's own age, so an old item can still be dismissed).
    /// </summary>
    public static ImmutableDictionary<string, HiddenItem> Prune(ImmutableDictionary<string, HiddenItem> hidden, DateTimeOffset now) =>
        hidden.RemoveRange(hidden.Where(h => h.Value.Until is { } until ? until < now : now - (h.Value.HiddenAt ?? now) > KeptFor).Select(h => h.Key));

    /// <summary>How long a dismissal is kept.</summary>
    public static TimeSpan KeptFor { get; } = TimeSpan.FromDays(60);

    /// <summary>When "until tomorrow" ends: 8:00 the next morning, in local time.</summary>
    public static DateTimeOffset Tomorrow(DateTimeOffset now)
    {
        var local = now.ToLocalTime();
        return new DateTimeOffset(local.Date.AddDays(1).AddHours(8), local.Offset);
    }
}

/// <summary>Where dismissed and snoozed items are kept.</summary>
public interface IFeedHiddenStore
{
    ValueTask<ImmutableDictionary<string, HiddenItem>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(ImmutableDictionary<string, HiddenItem> hidden, CancellationToken ct);
}

/// <summary>Keeps them in a file in the app's data folder.</summary>
public sealed class JsonFileFeedHiddenStore(string path) : IFeedHiddenStore
{
    public static JsonFileFeedHiddenStore ForCurrentUser(string name = "feed-hidden.json") => new(AppData.PathOf(name));

    public async ValueTask<ImmutableDictionary<string, HiddenItem>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path))
            {
                return FeedHiding.Empty;
            }

            await using var stream = File.OpenRead(path);
            var read = await JsonSerializer.DeserializeAsync<Dictionary<string, HiddenItem>>(stream, cancellationToken: ct);
            return read is null ? FeedHiding.Empty : FeedHiding.Empty.AddRange(read);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return FeedHiding.Empty;
        }
    }

    public async ValueTask SaveAsync(ImmutableDictionary<string, HiddenItem> hidden, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, hidden, cancellationToken: ct);
        }

        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Keeps them in memory only (sample mode).</summary>
public sealed class InMemoryFeedHiddenStore : IFeedHiddenStore
{
    private ImmutableDictionary<string, HiddenItem> _hidden = FeedHiding.Empty;

    public ValueTask<ImmutableDictionary<string, HiddenItem>> LoadAsync(CancellationToken ct) => ValueTask.FromResult(_hidden);

    public ValueTask SaveAsync(ImmutableDictionary<string, HiddenItem> hidden, CancellationToken ct)
    {
        _hidden = hidden;
        return ValueTask.CompletedTask;
    }
}
