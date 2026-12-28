using System.Collections.Immutable;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Board;

/// <summary>A session you put on hold: when, and what it waits for.</summary>
/// <param name="At">When you paused it.</param>
/// <param name="Note">What it waits for, in your words; blank when you didn't say.</param>
public sealed record PauseEntry(DateTimeOffset At, string Note);

/// <summary>
/// The sessions you put on hold. Pausing is your choice, kept by the board itself: it never touches the
/// agent's files. A paused session stays in Paused when it goes idle or ends, and leaves when you resume
/// it or send it new work (a prompt after the pause).
/// </summary>
public static class SessionPauses
{
    /// <summary>Entries older than this are forgotten when the list is saved.</summary>
    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(90);

    /// <summary>No paused sessions.</summary>
    public static IImmutableDictionary<string, PauseEntry> Empty { get; } =
        ImmutableDictionary.Create<string, PauseEntry>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when you sent the session new work after pausing it, which ends the pause.</summary>
    public static bool HasNewWork(SessionCard card, PauseEntry pause) =>
        card.LastPromptAt is { } prompt && prompt > pause.At;

    /// <summary>Moves every paused card to Paused, with when and why, unless it has had new work since.</summary>
    public static ImmutableList<SessionCard> Apply(IEnumerable<SessionCard> cards, IImmutableDictionary<string, PauseEntry> pauses) =>
        cards.Select(card => pauses.TryGetValue(card.Id, out var pause) && !HasNewWork(card, pause)
            ? card with { Status = SessionStatus.Paused, Wait = WaitKind.None, PausedAt = pause.At, PauseNote = pause.Note }
            : card).ToImmutableList();

    /// <summary>Pauses a session as of now, with an optional note on what it waits for.</summary>
    public static IImmutableDictionary<string, PauseEntry> Pause(
        IImmutableDictionary<string, PauseEntry> pauses, string id, string? note, DateTimeOffset now) =>
        pauses.SetItem(id, new PauseEntry(now, (note ?? "").Trim()));

    /// <summary>Takes a session off hold: it goes back to the column its state says.</summary>
    public static IImmutableDictionary<string, PauseEntry> Resume(IImmutableDictionary<string, PauseEntry> pauses, string id) =>
        pauses.Remove(id);

    /// <summary>
    /// The list without pauses that are over: older than <see cref="KeepFor"/>, or for a session on the
    /// board that has had new work since.
    /// </summary>
    public static IImmutableDictionary<string, PauseEntry> Prune(
        IImmutableDictionary<string, PauseEntry> pauses, IEnumerable<SessionCard> cards, DateTimeOffset now)
    {
        var resumed = cards.Where(c => pauses.TryGetValue(c.Id, out var p) && HasNewWork(c, p)).Select(c => c.Id);
        var old = pauses.Where(e => now - e.Value.At > KeepFor).Select(e => e.Key);
        return pauses.RemoveRange(resumed.Concat(old).ToList());
    }
}

/// <summary>Keeps the paused sessions between runs.</summary>
public interface IPauseStore
{
    ValueTask<IImmutableDictionary<string, PauseEntry>> LoadAsync(CancellationToken ct);

    ValueTask SaveAsync(IImmutableDictionary<string, PauseEntry> pauses, CancellationToken ct);
}

/// <summary>Keeps the paused sessions in a small JSON file in the app's own data folder.</summary>
public sealed class JsonFilePauseStore(string path) : IPauseStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The store in the app's data folder for this user; the sample sessions get a file of their own.</summary>
    public static JsonFilePauseStore ForCurrentUser(string fileName = "paused.json") => new(System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "XtremeAgentDeck",
        fileName));

    public string Path { get; } = path;

    public async ValueTask<IImmutableDictionary<string, PauseEntry>> LoadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return SessionPauses.Empty;
            }

            await using var stream = File.OpenRead(Path);
            var entries = await JsonSerializer.DeserializeAsync<Dictionary<string, PauseEntry>>(stream, cancellationToken: ct);
            return SessionPauses.Empty.AddRange((entries ?? []).Where(e => e.Value is not null));
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return SessionPauses.Empty; // A damaged file only means nothing shows as paused.
        }
    }

    public async ValueTask SaveAsync(IImmutableDictionary<string, PauseEntry> pauses, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, pauses.ToDictionary(e => e.Key, e => e.Value), cancellationToken: ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}
