using System.Collections.Immutable;
using System.Text.Json;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// Reads one Claude Code transcript in more depth than the board does, for the card that is open:
/// a timeline of prompts, replies, tool runs and waits, and the latest messages in full.
/// Only the most recent part of a long transcript is read.
/// </summary>
public static class TranscriptDetailsReader
{
    /// <summary>How much of the end of the transcript to read.</summary>
    public const int TailBytes = 4 * 1024 * 1024;

    /// <summary>The most timeline steps to keep.</summary>
    public const int MaxTimeline = 200;

    /// <summary>The most messages to keep in full: enough for the conversation's recent turns, small enough to send to a phone.</summary>
    public const int MaxMessages = 24;

    /// <summary>A pause before a prompt at least this long shows as a wait.</summary>
    public static readonly TimeSpan WaitThreshold = TimeSpan.FromMinutes(2);

    private const int MaxMessageLength = 4000;

    public static SessionDetails Read(string path, SessionCard card)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = stream.Length;
        if (length <= TailBytes)
        {
            return Build(TranscriptReader.ReadChunk(stream, 0, (int)length, dropFirstLine: false), card, partial: false);
        }

        var details = Build(TranscriptReader.ReadChunk(stream, length - TailBytes, TailBytes, dropFirstLine: true), card, partial: true);
        var head = TranscriptReader.ReadChunk(stream, 0, 64 * 1024, dropFirstLine: false);
        return details with { StartedAt = head.Select(FirstTimestamp).FirstOrDefault(t => t is not null) };
    }

    /// <summary>Builds the details from transcript lines, oldest first.</summary>
    public static SessionDetails Build(IEnumerable<string> lines, SessionCard card, bool partial)
    {
        var timeline = new List<TimelineEntry>();
        var messages = new List<SessionMessage>();
        var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var toolSteps = new Dictionary<string, int>(StringComparer.Ordinal);
        DateTimeOffset? started = null;
        DateTimeOffset? lastAgentAt = null;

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
                continue;
            }

            using (doc)
            {
                var o = doc.RootElement;
                if (o.ValueKind != JsonValueKind.Object || IsTrue(o, "isSidechain"))
                {
                    continue;
                }

                var at = Timestamp(o);
                if (at is { } t && started is null)
                {
                    started = t;
                }

                switch (Str(o, "type"))
                {
                    case "user" when at is { } when && !IsTrue(o, "isMeta"):
                        ReadUser(o, when);
                        break;
                    case "assistant" when at is { } when:
                        ReadAssistant(o, when);
                        lastAgentAt = when;
                        break;
                    case "system" when at is { } when && Str(o, "subtype") == "compact_boundary":
                        timeline.Add(new(when, TimelineKind.Note, "Conversation compacted"));
                        break;
                }
            }
        }

        return new SessionDetails(
            card,
            Enumerable.Reverse(timeline).Take(MaxTimeline).ToImmutableList(),
            Enumerable.Reverse(messages).Take(MaxMessages).ToImmutableList())
        {
            StartedAt = started,
            IsPartial = partial,
        };

        void ReadUser(JsonElement o, DateTimeOffset at)
        {
            if (!o.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content))
            {
                return;
            }

            if (content.ValueKind == JsonValueKind.String)
            {
                AddPrompt(content.GetString(), at);
                return;
            }

            if (content.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var part in content.EnumerateArray())
            {
                switch (Str(part, "type"))
                {
                    case "text":
                        AddPrompt(Str(part, "text"), at);
                        break;
                    case "tool_result" when IsTrue(part, "is_error") && ResultText(part) is { } text
                                            && text.Contains("doesn't want to proceed", StringComparison.OrdinalIgnoreCase):
                        var tool = Str(part, "tool_use_id") is { } id && toolNames.TryGetValue(id, out var name) ? name : "a tool";
                        timeline.Add(new(at, TimelineKind.Note, $"You turned down {tool}"));
                        break;
                    case "tool_result" when IsTrue(part, "is_error") && Str(part, "tool_use_id") is { } failed
                                            && toolSteps.TryGetValue(failed, out var step):
                        timeline[step] = timeline[step] with { Failed = true };
                        break;
                }
            }
        }

        void AddPrompt(string? text, DateTimeOffset at)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return;
            }

            if (text.StartsWith("[Request interrupted", StringComparison.Ordinal))
            {
                timeline.Add(new(at, TimelineKind.Note, "You interrupted the agent"));
                return;
            }

            if (text.TrimStart().StartsWith('<'))
            {
                // Slash commands keep their name; other wrapped text (command output, reminders) isn't a prompt.
                if (Between(text, "<command-name>", "</command-name>") is not { Length: > 0 } command)
                {
                    return;
                }

                text = command;
            }

            if (lastAgentAt is { } agent && at - agent >= WaitThreshold)
            {
                timeline.Add(new(agent, TimelineKind.Wait, $"Waited {BoardBuilder.FormatAge(at - agent)} for you"));
            }

            lastAgentAt = null;
            timeline.Add(new(at, TimelineKind.Prompt, SessionRules.OneLine(text, 160) ?? text));
            messages.Add(new(at, MessageRole.You, Cut(text)));
        }

        void ReadAssistant(JsonElement o, DateTimeOffset at)
        {
            if (!o.TryGetProperty("message", out var message) || !message.TryGetProperty("content", out var content)
                || content.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var part in content.EnumerateArray())
            {
                switch (Str(part, "type"))
                {
                    case "text" when Str(part, "text") is { Length: > 0 } text && !string.IsNullOrWhiteSpace(text):
                        timeline.Add(new(at, TimelineKind.Reply, SessionRules.OneLine(text, 160) ?? text));
                        messages.Add(new(at, MessageRole.Agent, Cut(text.Trim())));
                        break;
                    case "tool_use" when Str(part, "name") is { Length: > 0 } name:
                        var tool = SessionRules.ToolOf(name);
                        if (Str(part, "id") is { } id)
                        {
                            toolNames[id] = tool;
                            toolSteps[id] = timeline.Count;
                        }

                        var what = part.TryGetProperty("input", out var input) ? DescribeInput(input) : null;
                        timeline.Add(new(at, TimelineKind.ToolRun, what is null ? tool : $"{tool}: {what}"));
                        break;
                }
            }
        }
    }

    /// <summary>One short line on what a tool was asked to do: its description, command, file or query.</summary>
    public static string? DescribeInput(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var key in new[] { "description", "command", "file_path", "notebook_path", "pattern", "query", "url", "skill", "prompt" })
        {
            if (Str(input, key) is { Length: > 0 } value)
            {
                if (key is "file_path" or "notebook_path")
                {
                    value = Path.GetFileName(value.Replace('\\', '/').TrimEnd('/')) is { Length: > 0 } file ? file : value;
                }

                return SessionRules.OneLine(value, 100);
            }
        }

        return null;
    }

    private static string Cut(string text) =>
        text.Length <= MaxMessageLength ? text : text[..(MaxMessageLength - 1)].TrimEnd() + "…";

    private static string? Between(string text, string open, string close)
    {
        var start = text.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += open.Length;
        var end = text.IndexOf(close, start, StringComparison.Ordinal);
        return end < 0 ? null : text[start..end].Trim();
    }

    private static string? ResultText(JsonElement part)
    {
        if (!part.TryGetProperty("content", out var content))
        {
            return null;
        }

        return content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            JsonValueKind.Array => string.Join("\n", content.EnumerateArray().Select(c => Str(c, "text")).Where(t => t is not null)),
            _ => null,
        };
    }

    private static DateTimeOffset? FirstTimestamp(string line)
    {
        if (line.Length < 2 || line[0] != '{')
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            return Timestamp(doc.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTimeOffset? Timestamp(JsonElement o) =>
        DateTimeOffset.TryParse(Str(o, "timestamp"), out var at) ? at : null;

    private static bool IsTrue(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;
}
