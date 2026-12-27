using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// A part of your work the board can focus on, such as one project: the repositories it lives in
/// and the ticket keys it uses. A session belongs when it works in (or under) one of the
/// repositories, which takes in their worktrees, or when its title, first prompt or branch
/// mentions one of the ticket keys. Ticket sources filter with <see cref="IncludesTicket"/>.
/// </summary>
/// <param name="Name">What the scope is called on the board.</param>
/// <param name="Repositories">Repository or project folders. A leading <c>~</c> means the home folder.</param>
/// <param name="KeyPrefixes">Ticket key prefixes, such as <c>ABC-</c>; a key is the prefix followed by a number.</param>
public sealed class BoardScope(string Name, ImmutableList<string> Repositories, ImmutableList<string> KeyPrefixes)
    : IEquatable<BoardScope>
{
    public string Name { get; } = Name;

    public ImmutableList<string> Repositories { get; } = Repositories;

    public ImmutableList<string> KeyPrefixes { get; } = KeyPrefixes;

    /// <summary>The name of the scope that shows every session.</summary>
    public const string AllName = "All sessions";

    /// <summary>The scope that shows every session.</summary>
    public static BoardScope All { get; } = new(AllName, [], []);

    /// <summary>True for the scope that shows every session.</summary>
    public bool IsAll => Repositories.IsEmpty && KeyPrefixes.IsEmpty;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private ImmutableList<string>? _roots;
    private Regex? _keys;

    private ImmutableList<string> Roots => _roots ??= [.. this.Repositories.Select(Normalize).Where(r => r.Length > 0)];

    private Regex? Keys => this.KeyPrefixes.IsEmpty ? null : _keys ??= new Regex(
        $@"(?<![\p{{L}}\p{{N}}])(?:{string.Join("|", KeyPrefixes.Select(Regex.Escape))})\d+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when the session belongs to the scope.</summary>
    public bool Includes(SessionCard card) =>
        IsAll
        || IncludesFolder(card.Folder)
        || MentionsKey(card.Title)
        || MentionsKey(card.FirstPrompt)
        || MentionsKey(card.Branch);

    /// <summary>True when the folder is one of the scope's repositories or inside one.</summary>
    public bool IncludesFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || Roots.IsEmpty)
        {
            return false;
        }

        var path = Normalize(folder);
        return Roots.Any(root =>
            path.Equals(root, PathComparison)
            || (path.Length > root.Length
                && path.StartsWith(root, PathComparison)
                && path[root.Length] == Path.DirectorySeparatorChar));
    }

    /// <summary>True when the text mentions a ticket key with one of the scope's prefixes.</summary>
    public bool MentionsKey(string? text) =>
        !string.IsNullOrEmpty(text) && Keys?.IsMatch(text) == true;

    /// <summary>True when a ticket belongs to the scope: its key has one of the prefixes.</summary>
    public bool IncludesTicket(string key) =>
        IsAll || (Keys is { } keys && keys.Match(key.Trim()) is { Success: true, Index: 0 } m && m.Length == key.Trim().Length);

    /// <summary>A repository as a full path: <c>~</c> is the home folder.</summary>
    public static string Expand(string folder) => Normalize(folder) is { Length: > 0 } path ? path : folder;

    /// <summary>A full path with one kind of separator and no trailing separator; <c>~</c> is the home folder.</summary>
    internal static string Normalize(string folder)
    {
        var path = folder.Trim();
        if (path.Length == 0)
        {
            return "";
        }

        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
        {
            path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "");
        }

        path = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        try
        {
            path = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return "";
        }

        return path.Length > Path.GetPathRoot(path)?.Length ? path.TrimEnd(Path.DirectorySeparatorChar) : path;
    }

    public bool Equals(BoardScope? other) =>
        other is not null
        && Name == other.Name
        && Repositories.SequenceEqual(other.Repositories)
        && KeyPrefixes.SequenceEqual(other.KeyPrefixes);

    public override bool Equals(object? obj) => Equals(obj as BoardScope);

    public override string ToString() => Name;

    public override int GetHashCode() => HashCode.Combine(Name, Repositories.Count, KeyPrefixes.Count);
}

/// <summary>The scopes the user set up, and the one the board shows.</summary>
public sealed record ScopeSettings(ImmutableList<BoardScope> Scopes, string? Active)
{
    /// <summary>No scopes: the board shows every session.</summary>
    public static ScopeSettings None { get; } = new([], null);

    /// <summary>The names to pick from: every session first, then each scope.</summary>
    public ImmutableList<string> Names => [BoardScope.AllName, .. Scopes.Select(s => s.Name)];

    /// <summary>The scope with this name; every session when there is none.</summary>
    public BoardScope Find(string? name) =>
        Scopes.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)) ?? BoardScope.All;

    /// <summary>The scope the board shows: the active one, or every session.</summary>
    public BoardScope Current => Find(Active);
}

/// <summary>Where the scopes and the active one are kept.</summary>
public interface IScopeStore
{
    ValueTask<ScopeSettings> LoadAsync(CancellationToken ct);

    /// <summary>Remembers which scope the board shows.</summary>
    ValueTask SaveActiveAsync(string? active, CancellationToken ct);
}

/// <summary>No scopes, nothing kept: the board shows every session.</summary>
public sealed class NoScopeStore : IScopeStore
{
    public ValueTask<ScopeSettings> LoadAsync(CancellationToken ct) => ValueTask.FromResult(ScopeSettings.None);

    public ValueTask SaveActiveAsync(string? active, CancellationToken ct) => ValueTask.CompletedTask;
}

/// <summary>
/// Scopes kept in a JSON file the user writes:
/// <code>
/// {
///   "active": "Storefront",
///   "scopes": [
///     { "name": "Storefront", "repositories": ["~/code/storefront"], "keyPrefixes": ["SHOP-"] }
///   ]
/// }
/// </code>
/// A missing or damaged file means no scopes. Only <c>active</c> is ever written back.
/// </summary>
public sealed class JsonFileScopeStore(string path) : IScopeStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Path { get; } = path;

    /// <summary>The scopes file in the app's data folder for this user.</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "XtremeAgentDeck",
        "scopes.json");

    public async ValueTask<ScopeSettings> LoadAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await ReadAsync(ct) is { } file ? ToSettings(file) : ScopeSettings.None;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask SaveActiveAsync(string? active, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (await ReadAsync(ct) is not { } file || string.Equals(file.Active, active, StringComparison.Ordinal))
            {
                return;
            }

            var temp = Path + ".tmp";
            await using (var stream = File.Create(temp))
            {
                await JsonSerializer.SerializeAsync(stream, file with { Active = active }, Options, ct);
            }

            File.Move(temp, Path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Remembering the choice is a convenience; the board works without it.
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask<ScopesFile?> ReadAsync(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return null;
            }

            await using var stream = File.OpenRead(Path);
            return await JsonSerializer.DeserializeAsync<ScopesFile>(stream, Options, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static ScopeSettings ToSettings(ScopesFile file)
    {
        var scopes = (file.Scopes ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s.Name) && !string.Equals(s.Name.Trim(), BoardScope.AllName, StringComparison.OrdinalIgnoreCase))
            .Select(s => new BoardScope(
                s.Name!.Trim(),
                [.. (s.Repositories ?? []).Where(r => !string.IsNullOrWhiteSpace(r))],
                [.. (s.KeyPrefixes ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim())]))
            .Where(s => !s.IsAll)
            .DistinctBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableList();
        return new ScopeSettings(scopes, file.Active);
    }

    // The file as written. Extra properties are kept when the active scope is saved back.
    private sealed record ScopesFile
    {
        public string? Active { get; init; }

        public List<ScopeEntry>? Scopes { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }

    private sealed record ScopeEntry
    {
        public string? Name { get; init; }

        public List<string>? Repositories { get; init; }

        public List<string>? KeyPrefixes { get; init; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; init; }
    }
}
