using System.Collections.Immutable;
using System.Text.Json;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Feed;

/// <summary>A source to filter the feed by, as a button shows it.</summary>
public sealed record FeedSourceChoice(string Name, int Count, bool IsActive)
{
    /// <summary>The name that stands for every source.</summary>
    public const string AllName = "All sources";

    public string Text => $"{Name} ({Count})";

    public string Glyph => IsActive ? "\uE73E" : "";
}

/// <summary>
/// Which items you have seen. An item is unread when it changed after you last saw it, and after the list began:
/// anything older than that counts as read, so the first run doesn't mark the whole feed unread.
/// </summary>
/// <param name="Since">When the list began, or when everything was last marked read.</param>
/// <param name="Seen">When each item was last seen, by its id: the item's own change time then.</param>
public sealed record FeedSeen(DateTimeOffset Since, ImmutableDictionary<string, DateTimeOffset> Seen)
{
    public static FeedSeen StartingAt(DateTimeOffset since) => new(since, ImmutableDictionary.Create<string, DateTimeOffset>(StringComparer.Ordinal));

    public bool IsUnread(FeedItem item) =>
        item.When > Since && !(Seen.TryGetValue(item.Id, out var at) && item.When <= at);

    /// <summary>Marks the item seen as it is now; a later change makes it unread again.</summary>
    public FeedSeen MarkSeen(FeedItem item) => this with { Seen = Seen.SetItem(item.Id, item.When) };

    /// <summary>Marks everything read as of now.</summary>
    public static FeedSeen AllRead(DateTimeOffset now) => StartingAt(now);
}

/// <summary>Searching and filtering the feed: the board's search words, a source, and unread only.</summary>
public static class FeedSearch
{
    /// <summary>
    /// True when the item matches every word of the search, in its key, title, source, who, why, status or text. A
    /// blank search matches everything: the same rule as the board's cards.
    /// </summary>
    public static bool Matches(FeedItem item, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return true;
        }

        string[] fields = [item.Key, item.KeyText, item.Title, item.Source, item.Who, item.Reason, item.Status, item.Body, item.Repository];
        return search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => fields.Any(f => f.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The items with whether each is unread.</summary>
    public static ImmutableList<FeedItem> MarkUnread(IEnumerable<FeedItem> items, FeedSeen seen) =>
        [.. items.Select(i => seen.IsUnread(i) == i.IsUnread ? i : i with { IsUnread = seen.IsUnread(i) })];

    /// <summary>The sources to filter by: every source the items come from, with how many, and the one chosen marked.</summary>
    public static ImmutableList<FeedSourceChoice> Sources(IReadOnlyCollection<FeedItem> items, string? active)
    {
        var chosen = string.IsNullOrEmpty(active) ? FeedSourceChoice.AllName : active;
        return
        [
            new FeedSourceChoice(FeedSourceChoice.AllName, items.Count, chosen == FeedSourceChoice.AllName),
            .. items.GroupBy(i => i.Source, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new FeedSourceChoice(g.Key, g.Count(), g.Key.Equals(chosen, StringComparison.OrdinalIgnoreCase))),
        ];
    }

    /// <summary>The items that show: from the source chosen, unread only when asked, and matching the search.</summary>
    public static ImmutableList<FeedItem> Apply(IEnumerable<FeedItem> items, string? source, bool unreadOnly, string? search) =>
        [.. items.Where(i =>
            (string.IsNullOrEmpty(source) || source == FeedSourceChoice.AllName || i.Source.Equals(source, StringComparison.OrdinalIgnoreCase))
            && (!unreadOnly || i.IsUnread)
            && Matches(i, search))];
}

/// <summary>Keeps which feed items you have seen, on this device.</summary>
public interface IFeedSeenStore
{
    ValueTask<FeedSeen> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(FeedSeen seen, CancellationToken ct);
}

/// <summary>In a file in the app's data folder. The first run starts the list now, so nothing older is unread.</summary>
public sealed class JsonFileFeedSeenStore(string path, TimeProvider time) : IFeedSeenStore
{
    public static JsonFileFeedSeenStore ForCurrentUser(TimeProvider time) => new(AppData.PathOf("feed-seen.json"), time);

    private sealed record Saved(DateTimeOffset Since, Dictionary<string, DateTimeOffset> Seen);

    public async ValueTask<FeedSeen> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (File.Exists(path))
            {
                await using var stream = File.OpenRead(path);
                if (await JsonSerializer.DeserializeAsync<Saved>(stream, cancellationToken: ct) is { } saved)
                {
                    return new FeedSeen(saved.Since, ImmutableDictionary.CreateRange(StringComparer.Ordinal, saved.Seen ?? []));
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
        }

        var start = FeedSeen.StartingAt(time.GetUtcNow());
        await SaveAsync(start, ct);
        return start;
    }

    public async ValueTask SaveAsync(FeedSeen seen, CancellationToken ct)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, new Saved(seen.Since, seen.Seen.ToDictionary()), cancellationToken: ct);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>In memory (sample mode): the list begins an hour before the app started, so the newest samples are unread.</summary>
public sealed class InMemoryFeedSeenStore(TimeProvider time) : IFeedSeenStore
{
    private FeedSeen? _seen;

    public ValueTask<FeedSeen> LoadAsync(CancellationToken ct) => ValueTask.FromResult(_seen ??= FeedSeen.StartingAt(time.GetUtcNow().AddHours(-1)));

    public ValueTask SaveAsync(FeedSeen seen, CancellationToken ct)
    {
        _seen = seen;
        return ValueTask.CompletedTask;
    }
}
