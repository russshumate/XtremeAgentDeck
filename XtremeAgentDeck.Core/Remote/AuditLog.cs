using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Remote;

/// <summary>One line of the audit log: which device did what, to which session, when, and how it went.</summary>
public sealed record AuditEntry(
    DateTimeOffset At,
    string DeviceId,
    string DeviceName,
    string Action,
    string SessionId = "",
    string SessionTitle = "",
    string Detail = "",
    bool Succeeded = true)
{
    public string TimeText => At.ToLocalTime().ToString("MMM d, HH:mm:ss");

    /// <summary>"Ana's phone replied to Add a cart page: Use Postgres", for the list.</summary>
    public string Line
    {
        get
        {
            var text = new StringBuilder($"{DeviceName}: {Action}");
            if (SessionTitle.Length > 0)
            {
                text.Append($" · {SessionTitle}");
            }

            if (Detail.Length > 0)
            {
                text.Append($" · \u201C{Detail}\u201D");
            }

            if (!Succeeded)
            {
                text.Append(" (failed)");
            }

            return text.ToString();
        }
    }
}

/// <summary>Where the host keeps its log of remote actions. Entries are only ever added.</summary>
public interface IAuditLog
{
    ValueTask AppendAsync(AuditEntry entry, CancellationToken ct);

    /// <summary>The latest entries, newest first.</summary>
    ValueTask<ImmutableList<AuditEntry>> RecentAsync(int count, CancellationToken ct);

    /// <summary>Raised after each new entry.</summary>
    event EventHandler<AuditEntry>? Appended;
}

/// <summary>The log in memory: tests and demos.</summary>
public sealed class InMemoryAuditLog : IAuditLog
{
    private readonly List<AuditEntry> _entries = [];

    public event EventHandler<AuditEntry>? Appended;

    public ImmutableList<AuditEntry> Entries
    {
        get
        {
            lock (_entries)
            {
                return [.. _entries];
            }
        }
    }

    public ValueTask AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        lock (_entries)
        {
            _entries.Add(entry);
        }

        Appended?.Invoke(this, entry);
        return ValueTask.CompletedTask;
    }

    public ValueTask<ImmutableList<AuditEntry>> RecentAsync(int count, CancellationToken ct)
    {
        lock (_entries)
        {
            return ValueTask.FromResult(_entries.AsEnumerable().Reverse().Take(count).ToImmutableList());
        }
    }
}

/// <summary>
/// The log as a file of JSON lines in the app's data folder, appended to and never rewritten. When it grows past a
/// limit it is moved aside (one older file is kept) and a new one begins.
/// </summary>
public sealed class JsonLinesAuditLog(string path, long maxBytes = 5 * 1024 * 1024) : IAuditLog
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public string Path { get; } = path;

    public event EventHandler<AuditEntry>? Appended;

    public async ValueTask AppendAsync(AuditEntry entry, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            if (File.Exists(Path) && new FileInfo(Path).Length > maxBytes)
            {
                File.Move(Path, Path + ".1", overwrite: true);
            }

            await File.AppendAllTextAsync(Path, JsonSerializer.Serialize(entry, Options) + "\n", ct);
        }
        finally
        {
            _gate.Release();
        }

        Appended?.Invoke(this, entry);
    }

    public async ValueTask<ImmutableList<AuditEntry>> RecentAsync(int count, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!File.Exists(Path))
            {
                return [];
            }

            var lines = await File.ReadAllLinesAsync(Path, ct);
            var entries = new List<AuditEntry>();
            for (var i = lines.Length - 1; i >= 0 && entries.Count < count; i--)
            {
                try
                {
                    if (lines[i].Length > 0 && JsonSerializer.Deserialize<AuditEntry>(lines[i], Options) is { } entry)
                    {
                        entries.Add(entry);
                    }
                }
                catch (JsonException)
                {
                    // A torn line (a crash mid-write) is skipped.
                }
            }

            return [.. entries];
        }
        finally
        {
            _gate.Release();
        }
    }
}
