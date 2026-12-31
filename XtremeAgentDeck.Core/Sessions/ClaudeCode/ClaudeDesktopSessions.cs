using System.Collections.Immutable;
using System.Collections.Concurrent;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// What Claude Desktop keeps about one of its Claude Code sessions, as far as the board needs it: its own id, its name
/// in the sidebar, and whether it is archived there.
/// </summary>
/// <param name="Id">Claude Desktop's id for the session ("local_…").</param>
/// <param name="Title">Its name in Claude Desktop's sidebar.</param>
/// <param name="TitleSource">Who named it: "user" when the person typed the name, "tool" or "auto" otherwise.</param>
/// <param name="ArchivedAt">When it was archived in Claude Desktop; null while it isn't.</param>
/// <param name="ScheduledTask">The scheduled task it is a run of, if it is one; blank otherwise.</param>
public sealed record DesktopRecord(string Id, string Title = "", string TitleSource = "", DateTimeOffset? ArchivedAt = null, string ScheduledTask = "")
{
    /// <summary>True when the session is archived in Claude Desktop.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsArchived => ArchivedAt is not null;

    /// <summary>True when the person named the session themselves: the board leaves such a name alone.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NamedByPerson => TitleSource.Equals("user", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Reads Claude Desktop's record of each Claude Code session it has: one small JSON file per session, under
/// <c>claude-code-sessions</c> in Claude Desktop's data folder. Only reads; it never changes those files. A file is
/// read again only when it changed, so the hundreds an old install keeps cost little.
/// </summary>
/// <param name="folder">Claude Desktop's <c>claude-code-sessions</c> folder; blank reads nothing.</param>
public sealed class ClaudeDesktopSessions(string folder)
{
    private readonly ConcurrentDictionary<string, (long Length, DateTime WrittenUtc, Entry? Entry)> _cache = new(StringComparer.OrdinalIgnoreCase);

    private sealed record Entry(DesktopRecord Record, ImmutableArray<string> CliIds);

    /// <summary>The folder it reads.</summary>
    public string Folder { get; } = folder;

    /// <summary>
    /// Claude Desktop's sessions folder on this machine: under %APPDATA%\Claude on Windows, ~/Library/Application
    /// Support/Claude on macOS, and $XDG_CONFIG_HOME/Claude (or ~/.config/Claude) elsewhere.
    /// </summary>
    public static string DefaultFolder()
    {
        string root;
        if (OperatingSystem.IsWindows())
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        }
        else if (OperatingSystem.IsMacOS())
        {
            root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support");
        }
        else
        {
            root = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config
                ? config
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        }

        return Path.Combine(root, "Claude", "claude-code-sessions");
    }

    /// <summary>
    /// Every session Claude Desktop knows, by Claude Code's own session id (the one the board's cards carry). A session
    /// Claude Desktop picked up again under a new Claude Code id is found by its earlier ids too.
    /// </summary>
    public IReadOnlyDictionary<string, DesktopRecord> Read()
    {
        var result = new Dictionary<string, DesktopRecord>(StringComparer.OrdinalIgnoreCase);
        if (Folder.Length == 0 || !Directory.Exists(Folder))
        {
            return result;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(Folder, "local_*.json", SearchOption.AllDirectories).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return result;
        }

        foreach (var path in files)
        {
            seen.Add(path);
            if (EntryOf(path) is not { } entry)
            {
                continue;
            }

            // The current id wins over an earlier one another record may still list.
            for (var i = 0; i < entry.CliIds.Length; i++)
            {
                if (i == 0 || !result.ContainsKey(entry.CliIds[i]))
                {
                    result[entry.CliIds[i]] = entry.Record;
                }
            }
        }

        foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            _cache.TryRemove(gone, out _);
        }

        return result;
    }

    private Entry? EntryOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (_cache.TryGetValue(path, out var cached) && cached.Length == info.Length && cached.WrittenUtc == info.LastWriteTimeUtc)
            {
                return cached.Entry;
            }

            var entry = Parse(File.ReadAllBytes(path));
            _cache[path] = (info.Length, info.LastWriteTimeUtc, entry);
            return entry;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // Being written right now, most likely: the next look reads it.
        }
    }

    /// <summary>One record file read: null when it isn't one the board can use (damaged, or no Claude Code session).</summary>
    public static (DesktopRecord Record, ImmutableArray<string> CliIds)? ParseRecord(ReadOnlySpan<byte> json) =>
        Parse(json) is { } entry ? (entry.Record, entry.CliIds) : null;

    private static Entry? Parse(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            DateTimeOffset? Ms(string name) =>
                root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms) && ms > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
                    : null;

            var id = Str("sessionId");
            var cli = Str("cliSessionId");
            if (id.Length == 0 || cli.Length == 0)
            {
                return null;
            }

            var ids = ImmutableArray.CreateBuilder<string>();
            ids.Add(cli);
            if (root.TryGetProperty("priorCliSessionIds", out var prior) && prior.ValueKind == JsonValueKind.Array)
            {
                ids.AddRange(prior.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString() ?? "")
                    .Where(p => p.Length > 0 && !p.Equals(cli, StringComparison.OrdinalIgnoreCase)));
            }

            var archived = root.TryGetProperty("isArchived", out var flag) && flag.ValueKind == JsonValueKind.True;
            var record = new DesktopRecord(
                id,
                Str("title"),
                Str("titleSource"),
                // When it was archived, if Claude Desktop says; else its last activity, else "some time ago".
                archived ? Ms("archiveSetAtMs") ?? Ms("lastActivityAt") ?? DateTimeOffset.UnixEpoch : null,
                Str("scheduledTaskId"));
            return new Entry(record, ids.ToImmutable());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
