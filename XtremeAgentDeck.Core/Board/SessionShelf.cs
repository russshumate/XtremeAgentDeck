using System.Collections.Immutable;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The Shelf: sessions meant to stay open for weeks (one that watches something, say) kept off the board without
/// archiving them. A shelved session keeps running and stays on the Shelf whatever it does, unlike an archived one,
/// which comes back when it does something new. The Shelf still says when one of them needs you.
/// </summary>
public static class SessionShelf
{
    /// <summary>Nothing on the Shelf.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Empty { get; } =
        ImmutableDictionary.Create<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts a session on the Shelf, as of now.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Shelve(IImmutableDictionary<string, DateTimeOffset> shelf, string id, DateTimeOffset now) =>
        shelf.SetItem(id, now);

    /// <summary>Puts a session back on the board.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> PutBack(IImmutableDictionary<string, DateTimeOffset> shelf, string id) =>
        shelf.Remove(id);

    /// <summary>The cards with those on the Shelf marked, so each counts against the Long pool of agent slots.</summary>
    public static ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset> shelf) =>
        [.. cards.Select(c => c.IsShelved == shelf.ContainsKey(c.Id) ? c : c with { IsShelved = shelf.ContainsKey(c.Id) })];

    /// <summary>The cards that stay on the board: every one not on the Shelf.</summary>
    public static ImmutableList<SessionCard> OffShelf(IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset> shelf) =>
        [.. cards.Where(c => !shelf.ContainsKey(c.Id))];

    /// <summary>The cards on the Shelf: those that need you first, then the most recently active.</summary>
    public static ImmutableList<SessionCard> OnShelf(IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset> shelf) =>
        [.. cards.Where(c => shelf.ContainsKey(c.Id))
            .OrderByDescending(c => c.Status == SessionStatus.NeedsYou)
            .ThenByDescending(c => c.LastActivity)];

    /// <summary>The Shelf button's label: how many are on it, and how many of those need you.</summary>
    public static string ButtonText(IReadOnlyCollection<SessionCard> shelved)
    {
        var needs = shelved.Count(c => c.Status == SessionStatus.NeedsYou);
        return needs == 0 ? $"Shelf ({shelved.Count})" : $"Shelf ({shelved.Count} · {needs} need{(needs == 1 ? "s" : "")} you)";
    }

    /// <summary>Forgets sessions that are gone from every list the board reads.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Prune(IImmutableDictionary<string, DateTimeOffset> shelf, IEnumerable<SessionCard> cards, DateTimeOffset now)
    {
        var known = cards.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return shelf.RemoveRange(shelf.Where(e => !known.Contains(e.Key) && now - e.Value > TimeSpan.FromDays(180)).Select(e => e.Key).ToList());
    }
}

/// <summary>Keeps the Shelf between runs.</summary>
public interface IShelfStore
{
    ValueTask<IImmutableDictionary<string, DateTimeOffset>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(IImmutableDictionary<string, DateTimeOffset> shelf, CancellationToken ct);
}

/// <summary>Keeps the Shelf in a small JSON file in the app's data folder.</summary>
public sealed class JsonFileShelfStore(string path) : IShelfStore
{
    public static JsonFileShelfStore ForCurrentUser(string fileName = "shelf.json") => new(Settings.AppData.PathOf(fileName));

    /// <summary>The Shelf for the made-up samples: its own file, starting with the long-lasting sample sessions on it.</summary>
    public static JsonFileShelfStore ForSamples() => new(Settings.AppData.PathOf("sample-shelf.json"))
    {
        Seed = SessionShelf.Empty.AddRange(SampleSessionSource.Shelved.Select(id => KeyValuePair.Create(id, DateTimeOffset.UnixEpoch))),
    };

    /// <summary>What the Shelf holds before anything was ever saved; empty unless given.</summary>
    public IImmutableDictionary<string, DateTimeOffset> Seed { get; init; } = SessionShelf.Empty;

    public async ValueTask<IImmutableDictionary<string, DateTimeOffset>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(path))
            {
                return Seed;
            }

            await using var stream = File.OpenRead(path);
            var entries = await JsonSerializer.DeserializeAsync<Dictionary<string, DateTimeOffset>>(stream, cancellationToken: ct);
            return SessionShelf.Empty.AddRange(entries ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return SessionShelf.Empty;
        }
    }

    public async ValueTask SaveAsync(IImmutableDictionary<string, DateTimeOffset> shelf, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, shelf.ToDictionary(e => e.Key, e => e.Value), cancellationToken: ct);
        }

        File.Move(temp, path, overwrite: true);
    }
}
