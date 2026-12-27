using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// Where the app keeps its settings, one section per feature. A new kind of setting is a new section:
/// it reads and writes only its own part, and leaves every other section as it was.
/// Never holds a password or token; those go to the operating system's secure store.
/// </summary>
public interface ISettingsStore
{
    /// <summary>Reads a section; the default when the section is missing or cannot be read.</summary>
    ValueTask<T> LoadAsync<T>(string section, T fallback, CancellationToken ct);

    /// <summary>Saves a section, keeping the others.</summary>
    ValueTask SaveAsync<T>(string section, T value, CancellationToken ct);
}

/// <summary>Settings in memory only: for tests, samples and demos.</summary>
public sealed class InMemorySettingsStore : ISettingsStore
{
    private readonly Dictionary<string, string> _sections = [];

    public ValueTask<T> LoadAsync<T>(string section, T fallback, CancellationToken ct)
    {
        lock (_sections)
        {
            return ValueTask.FromResult(_sections.TryGetValue(section, out var json)
                ? JsonSerializer.Deserialize<T>(json, SettingsJson.Options) ?? fallback
                : fallback);
        }
    }

    public ValueTask SaveAsync<T>(string section, T value, CancellationToken ct)
    {
        lock (_sections)
        {
            _sections[section] = JsonSerializer.Serialize(value, SettingsJson.Options);
        }

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Settings in one JSON file, one property per section. Written through a temporary file, so a crash
/// never leaves half a file. A damaged file reads as no settings.
/// </summary>
public sealed class JsonFileSettingsStore(string path) : ISettingsStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The file.</summary>
    public string Path { get; } = path;

    /// <summary>settings.json in the app's data folder.</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "XtremeAgentDeck",
        "settings.json");

    public async ValueTask<T> LoadAsync<T>(string section, T fallback, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await ReadRoot(ct);
            if (root[section] is not { } node)
            {
                return fallback;
            }

            try
            {
                return node.Deserialize<T>(SettingsJson.Options) ?? fallback;
            }
            catch (JsonException)
            {
                return fallback;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask SaveAsync<T>(string section, T value, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var root = await ReadRoot(ct);
            root[section] = JsonSerializer.SerializeToNode(value, SettingsJson.Options);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var temp = Path + ".tmp";
            await File.WriteAllTextAsync(temp, root.ToJsonString(SettingsJson.Options), ct);
            File.Move(temp, Path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<JsonObject> ReadRoot(CancellationToken ct)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return [];
            }

            var text = await File.ReadAllTextAsync(Path, ct);
            return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject ?? [];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}

internal static class SettingsJson
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}

/// <summary>The Board section: how the board looks and what it shows.</summary>
/// <param name="HistoryDays">How many days back sessions that ended still show.</param>
public sealed record BoardSettings(int HistoryDays = BoardSettings.DefaultHistoryDays)
{
    public const int DefaultHistoryDays = 7;

    public const string Section = "board";

    /// <summary>The history window, kept between 1 day and a year.</summary>
    public TimeSpan HistoryWindow => TimeSpan.FromDays(Math.Clamp(HistoryDays, 1, 365));
}
