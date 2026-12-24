using System.Text;
using System.Text.Json;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>What the board needs from one Claude Code transcript file.</summary>
public sealed record TranscriptSummary
{
    public string SessionId { get; init; } = "";
    public string? Title { get; init; }
    public string? FirstPrompt { get; init; }
    public string? LastPrompt { get; init; }
    public string? Folder { get; init; }
    public string? Branch { get; init; }
    public DateTimeOffset? LastActivity { get; init; }
    public string? LastAssistantText { get; init; }
    public string? LastToolName { get; init; }
}

/// <summary>
/// Reads a Claude Code transcript (one JSON object per line). Transcripts can grow to many
/// megabytes, so only the start and the end of the file are read.
/// </summary>
public static class TranscriptReader
{
    private const int HeadBytes = 64 * 1024;
    private const int TailBytes = 512 * 1024;

    public static TranscriptSummary Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;

        var summary = new TranscriptSummary { SessionId = Path.GetFileNameWithoutExtension(path) };

        if (length <= HeadBytes + TailBytes)
        {
            return Scan(ReadChunk(stream, 0, (int)length, dropFirstLine: false), summary, fromHead: true);
        }

        summary = Scan(ReadChunk(stream, 0, HeadBytes, dropFirstLine: false), summary, fromHead: true);
        return Scan(ReadChunk(stream, length - TailBytes, TailBytes, dropFirstLine: true), summary, fromHead: false);
    }

    /// <summary>Folds the given lines into the summary. Later lines win, except the first prompt.</summary>
    public static TranscriptSummary Scan(IEnumerable<string> lines, TranscriptSummary summary, bool fromHead)
    {
        foreach (var line in lines)
        {
            if (line.Length < 2 || line[0] != '{')
            {
                continue;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                continue; // A line still being written, or one cut by the tail window.
            }

            using (doc)
            {
                summary = Apply(doc.RootElement, summary, fromHead);
            }
        }

        return summary;
    }

    private static TranscriptSummary Apply(JsonElement o, TranscriptSummary s, bool fromHead)
    {
        var type = Str(o, "type");
        switch (type)
        {
            case "custom-title":
                return Str(o, "customTitle") is { Length: > 0 } title ? s with { Title = title } : s;
            case "last-prompt":
                return Str(o, "lastPrompt") is { Length: > 0 } prompt ? s with { LastPrompt = prompt } : s;
            case "user" or "assistant":
                break;
            default:
                return s;
        }

        if (o.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)
        {
            return s; // Subagent traffic, not the session's own conversation.
        }

        s = s with
        {
            Folder = Str(o, "cwd") ?? s.Folder,
            Branch = Str(o, "gitBranch") is { Length: > 0 } branch ? branch : s.Branch,
            LastActivity = DateTimeOffset.TryParse(Str(o, "timestamp"), out var at) && (s.LastActivity is null || at > s.LastActivity) ? at : s.LastActivity,
        };

        if (!o.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content))
        {
            return s;
        }

        if (type == "user")
        {
            var isMeta = o.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True;
            if (fromHead && s.FirstPrompt is null && !isMeta && content.ValueKind == JsonValueKind.String)
            {
                s = s with { FirstPrompt = content.GetString() };
            }

            return s;
        }

        // Assistant: remember the last thing it said and the last tool it reached for.
        if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in content.EnumerateArray())
            {
                switch (Str(part, "type"))
                {
                    case "text" when Str(part, "text") is { Length: > 0 } text:
                        s = s with { LastAssistantText = text, LastToolName = null };
                        break;
                    case "tool_use":
                        s = s with { LastToolName = Str(part, "name") };
                        break;
                }
            }
        }

        return s;
    }

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    internal static List<string> ReadChunk(FileStream stream, long offset, int count, bool dropFirstLine)
    {
        var buffer = new byte[count];
        stream.Seek(offset, SeekOrigin.Begin);
        var read = 0;
        while (read < count)
        {
            var n = stream.Read(buffer, read, count - read);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        var lines = Encoding.UTF8.GetString(buffer, 0, read).Split('\n');
        return [.. lines.Skip(dropFirstLine ? 1 : 0).Select(l => l.TrimEnd('\r'))];
    }
}
