using System.Collections.Immutable;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The sessions taken off the board, and when. The list is the board's own: archiving never
/// touches the agent's files. A session that does something after it was archived comes back.
/// </summary>
public static class SessionArchive
{
    /// <summary>Entries older than this are forgotten when the list is saved.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(90);

    /// <summary>True when the card was archived and has done nothing since.</summary>
    public static bool IsArchived(SessionCard card, IImmutableDictionary<string, DateTimeOffset> archive) =>
        archive.TryGetValue(card.Id, out var at) && card.LastActivity <= at;

    /// <summary>Marks every card that is archived.</summary>
    public static ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards, IImmutableDictionary<string, DateTimeOffset> archive) =>
        cards.Select(c => IsArchived(c, archive) == c.IsArchived ? c : c with { IsArchived = !c.IsArchived }).ToImmutableList();

    /// <summary>The cards to show: archived ones only when asked for.</summary>
    public static ImmutableList<SessionCard> Visible(IEnumerable<SessionCard> marked, bool showArchived) =>
        marked.Where(c => showArchived || !c.IsArchived).ToImmutableList();

    /// <summary>Archives a session as of now. Archiving after its last activity keeps it off until it does something new.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Archive(
        IImmutableDictionary<string, DateTimeOffset> archive, string id, DateTimeOffset now) => archive.SetItem(id, now);

    /// <summary>Puts a session back on the board.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Restore(IImmutableDictionary<string, DateTimeOffset> archive, string id) =>
        archive.Remove(id);

    /// <summary>The archive without entries older than <see cref="KeepFor"/>.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Prune(IImmutableDictionary<string, DateTimeOffset> archive, DateTimeOffset now) =>
        archive.RemoveRange(archive.Where(e => now - e.Value > KeepFor).Select(e => e.Key).ToList());

    /// <summary>An empty archive.</summary>
    public static IImmutableDictionary<string, DateTimeOffset> Empty { get; } =
        ImmutableDictionary.Create<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Keeps the archive between runs.</summary>
public interface IArchiveStore
{
    ValueTask<IImmutableDictionary<string, DateTimeOffset>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(IImmutableDictionary<string, DateTimeOffset> archive, CancellationToken ct);
}

/// <summary>Keeps the archive in a small JSON file in the app's own data folder.</summary>
public sealed class JsonFileArchiveStore(string path) : IArchiveStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// The store in the app's data folder for this user. The made-up sample sessions get a file
    /// of their own, so archiving them in a demo never mixes with the real archive.
    /// </summary>
    public static JsonFileArchiveStore ForCurrentUser(string fileName = "archive.json") => new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "XtremeAgentDeck",
        fileName));

    public string Path { get; } = path;

    public async ValueTask<IImmutableDictionary<string, DateTimeOffset>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return SessionArchive.Empty;
            }

            await using var stream = File.OpenRead(Path);
            var entries = await JsonSerializer.DeserializeAsync<Dictionary<string, DateTimeOffset>>(stream, cancellationToken: ct);
            return SessionArchive.Empty.AddRange(entries ?? []);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return SessionArchive.Empty; // A damaged file is not worth failing over: the board just shows everything.
        }
    }

    public async ValueTask SaveAsync(IImmutableDictionary<string, DateTimeOffset> archive, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, archive.ToDictionary(e => e.Key, e => e.Value), cancellationToken: ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
