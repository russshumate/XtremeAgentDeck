using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>Tokens one model call used, as Claude Code records them in a transcript.</summary>
public sealed record TokenUsage(long Input, long Output, long CacheWrite5m, long CacheWrite1h, long CacheRead)
{
    public static TokenUsage None { get; } = new(0, 0, 0, 0, 0);

    public long Total => Input + Output + CacheWrite5m + CacheWrite1h + CacheRead;

    public static TokenUsage operator +(TokenUsage a, TokenUsage b) =>
        new(a.Input + b.Input, a.Output + b.Output, a.CacheWrite5m + b.CacheWrite5m, a.CacheWrite1h + b.CacheWrite1h, a.CacheRead + b.CacheRead);
}

/// <summary>A model's prices in US dollars per million tokens.</summary>
public sealed record ModelPrice(decimal Input, decimal Output, decimal CacheWrite5m, decimal CacheWrite1h, decimal CacheRead)
{
    public decimal CostOf(TokenUsage u) =>
        (u.Input * Input + u.Output * Output + u.CacheWrite5m * CacheWrite5m + u.CacheWrite1h * CacheWrite1h + u.CacheRead * CacheRead) / 1_000_000m;
}

/// <summary>
/// What model calls cost at the Claude API's list prices (from Anthropic's pricing page). A session on a subscription
/// pays no such price, so this is an estimate of the API-equivalent cost, good for limits and comparisons.
/// </summary>
public static class PriceTable
{
    // Most specific first: "opus-5-6" before "opus-5".
    private static readonly (string Model, ModelPrice Price)[] Prices =
    [
        ("fable-5-2", new(8m, 40m, 10m, 16m, 0.20m)),
        ("mythos-5-2", new(8m, 40m, 10m, 16m, 0.20m)),
        ("fable-5-1", new(10m, 50m, 12.5m, 20m, 0.25m)),
        ("mythos-5-1", new(10m, 50m, 12.5m, 20m, 0.25m)),
        ("fable-5", new(10m, 50m, 12.5m, 20m, 1m)),
        ("mythos-5", new(10m, 50m, 12.5m, 20m, 1m)),
        ("opus-5-6", new(4m, 20m, 5m, 8m, 0.20m)),
        ("opus-5-5", new(4m, 20m, 5m, 8m, 0.20m)),
        ("opus-5", new(5m, 25m, 6.25m, 10m, 0.50m)),
        ("opus-4-8", new(5m, 25m, 6.25m, 10m, 0.50m)),
        ("opus-4-7", new(5m, 25m, 6.25m, 10m, 0.50m)),
        ("opus-4-6", new(5m, 25m, 6.25m, 10m, 0.50m)),
        ("opus-4-5", new(5m, 25m, 6.25m, 10m, 0.50m)),
        ("opus-4", new(15m, 75m, 18.75m, 30m, 1.50m)),
        ("sonnet-5-6", new(2m, 10m, 2.5m, 4m, 0.10m)),
        ("sonnet-5-5", new(2m, 10m, 2.5m, 4m, 0.10m)),
        ("sonnet-5", new(2m, 10m, 2.5m, 4m, 0.20m)),
        ("sonnet-4", new(3m, 15m, 3.75m, 6m, 0.30m)),
        ("haiku-5-5", new(0.10m, 0.50m, 0.125m, 0.20m, 0.01m)),
        ("haiku-4-5", new(1m, 5m, 1.25m, 2m, 0.10m)),
    ];

    /// <summary>The price used for a model the table doesn't know: the most capable everyday model's, so a limit errs high.</summary>
    public static ModelPrice Fallback { get; } = new(4m, 20m, 5m, 8m, 0.20m);

    public static ModelPrice For(string? model)
    {
        var id = (model ?? "").ToLowerInvariant();
        foreach (var (name, price) in Prices)
        {
            if (id.Contains(name, StringComparison.Ordinal))
            {
                return price;
            }
        }

        return Fallback;
    }
}

/// <summary>What a session has cost, in all and per day.</summary>
public sealed record SessionSpend(decimal Total, IReadOnlyDictionary<DateOnly, decimal> ByDay)
{
    public static SessionSpend None { get; } = new(0m, new Dictionary<DateOnly, decimal>());
}

/// <summary>
/// Reads the usage Claude Code records for each model call in its transcripts, a file at a time and only what was added
/// since the last read, and works out what each session cost and what each day cost.
/// </summary>
public sealed class UsageTracker(TimeZoneInfo? zone = null)
{
    private readonly TimeZoneInfo _zone = zone ?? TimeZoneInfo.Local;
    private readonly ConcurrentDictionary<string, FileUsage> _files = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the session in this transcript has cost so far.</summary>
    public SessionSpend Read(string path)
    {
        var file = _files.GetOrAdd(path, _ => new FileUsage());
        lock (file)
        {
            file.CatchUp(path, _zone);
            return file.Spend();
        }
    }

    /// <summary>What every transcript read so far cost on a day (in this time zone).</summary>
    public decimal SpentOn(DateOnly day) =>
        _files.Values.Sum(f =>
        {
            lock (f)
            {
                return f.Spend().ByDay.TryGetValue(day, out var cost) ? cost : 0m;
            }
        });

    /// <summary>The day a moment falls on, here.</summary>
    public DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, _zone).DateTime);

    private sealed class FileUsage
    {
        private long _offset;
        private string _partial = "";

        // One entry per model call: Claude Code writes a line per content block, each with the same message id.
        private readonly Dictionary<string, (DateOnly Day, decimal Cost)> _calls = new(StringComparer.Ordinal);

        public void CatchUp(string path, TimeZoneInfo zone)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length < _offset)
                {
                    // Rewritten from the start.
                    _offset = 0;
                    _partial = "";
                    _calls.Clear();
                }

                stream.Seek(_offset, SeekOrigin.Begin);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = _partial + reader.ReadToEnd();
                _offset = stream.Length;
                var lines = text.Split('\n');
                _partial = lines[^1];
                foreach (var line in lines[..^1])
                {
                    Take(line, zone);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Being written or moved: read again next time.
            }
        }

        private void Take(string line, TimeZoneInfo zone)
        {
            if (!line.Contains("\"usage\"", StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var o = doc.RootElement;
                if (Str(o, "type") != "assistant" || !o.TryGetProperty("message", out var message) || !message.TryGetProperty("usage", out var usage))
                {
                    return;
                }

                var id = Str(message, "id") ?? Str(o, "uuid") ?? Guid.NewGuid().ToString("N");
                var at = DateTimeOffset.TryParse(Str(o, "timestamp"), out var t) ? t : DateTimeOffset.UtcNow;
                var tokens = UsageOf(usage);
                var cost = PriceTable.For(Str(message, "model")).CostOf(tokens);
                _calls[id] = (DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime), cost);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
            }
        }

        public SessionSpend Spend()
        {
            var byDay = new Dictionary<DateOnly, decimal>();
            foreach (var (day, cost) in _calls.Values)
            {
                byDay[day] = byDay.GetValueOrDefault(day) + cost;
            }

            return new SessionSpend(byDay.Values.Sum(), byDay);
        }
    }

    /// <summary>The tokens in a usage object; cache writes split into 5-minute and 1-hour ones when it says.</summary>
    public static TokenUsage UsageOf(JsonElement usage)
    {
        var write = Long(usage, "cache_creation_input_tokens");
        long write1h = 0;
        if (usage.TryGetProperty("cache_creation", out var creation) && creation.ValueKind == JsonValueKind.Object)
        {
            write1h = Long(creation, "ephemeral_1h_input_tokens");
        }

        return new TokenUsage(Long(usage, "input_tokens"), Long(usage, "output_tokens"), Math.Max(0, write - write1h), write1h, Long(usage, "cache_read_input_tokens"));
    }

    private static long Long(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.TryGetInt64(out var n) ? n : 0;

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

/// <summary>Something that knows what one session cost on each day: what the dashboard's history keeps.</summary>
public interface ISessionSpend
{
    /// <summary>What the session cost on each day it ran; null when it can't say.</summary>
    IReadOnlyDictionary<DateOnly, decimal>? SpendByDay(Board.SessionCard card);
}

/// <summary>Something that knows what the agents cost on a day: what the daily spend limit is checked against.</summary>
public interface ISpendMeter
{
    /// <summary>The estimated cost of every session's model calls on the day the moment falls on.</summary>
    decimal SpentOn(DateTimeOffset day);
}
