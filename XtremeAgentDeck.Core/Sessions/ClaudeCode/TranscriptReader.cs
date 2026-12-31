using System.Collections.Immutable;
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

    /// <summary>When you last typed a prompt to the session (not a tool result or a system note).</summary>
    public DateTimeOffset? LastPromptAt { get; init; }
    public string? Folder { get; init; }
    public string? Branch { get; init; }
    public DateTimeOffset? LastActivity { get; init; }
    public string? LastAssistantText { get; init; }
    public string? LastToolName { get; init; }

    /// <summary>Tool calls the agent made that have no result yet, oldest first.</summary>
    public ImmutableList<PendingTool> PendingTools { get; init; } = [];

    /// <summary>
    /// Work the agent started in the background (a command run in the background, an agent launched to run on its own)
    /// that has not reported back yet, oldest first. Claude Code records the start in the tool's result and the end as a
    /// task notification; the agent picks up again by itself when one arrives.
    /// </summary>
    public ImmutableList<BackgroundTask> BackgroundTasks { get; init; } = [];

    /// <summary>Where the session was started, as Claude Code records it: "claude-desktop", "cli", "sdk-ts".</summary>
    public string? Entrypoint { get; init; }

    /// <summary>The Claude Code version that wrote the latest message, when it says.</summary>
    public string? Version { get; init; }

    /// <summary>An older transcript's own summary line, a title when there is no custom one.</summary>
    public string? SummaryTitle { get; init; }

    /// <summary>The lines that were read as JSON.</summary>
    public int LinesRead { get; init; }

    /// <summary>The lines that were not JSON (cut, half-written, or another format).</summary>
    public int LinesUnreadable { get; init; }

    /// <summary>The messages of the session's own conversation that were read (yours and the agent's).</summary>
    public int MessagesRead { get; init; }

    /// <summary>The record types the reader doesn't know, kept to tell a format change from a broken file.</summary>
    public ImmutableHashSet<string> UnknownTypes { get; init; } = [];

    /// <summary>Why the session couldn't be read, when it couldn't; null when it could.</summary>
    public string? Problem { get; init; }
}

/// <summary>A tool call still waiting for its result: running, or held at a permission prompt or question.</summary>
/// <param name="Id">The tool call's id.</param>
/// <param name="Name">The tool's name, as the agent called it.</param>
/// <param name="What">One line on what it was asked to do, or the question it asks.</param>
public sealed record PendingTool(string Id, string Name, string? What);

/// <summary>Work an agent runs in the background, from its start until it reports back.</summary>
/// <param name="Id">Claude Code's id for the task, as its notification names it.</param>
/// <param name="Tool">The tool that started it, such as Bash or Agent.</param>
/// <param name="What">One line on what it runs: the tool's description or command.</param>
/// <param name="StartedAt">When it was started.</param>
public sealed record BackgroundTask(string Id, string Tool, string? What, DateTimeOffset? StartedAt);

/// <summary>
/// Reads a Claude Code transcript (one JSON object per line). Transcripts can grow to many
/// megabytes, so only the start and the end of the file are read.
/// </summary>
public static class TranscriptReader
{
    private const int HeadBytes = 64 * 1024;
    private const int TailBytes = 512 * 1024;

    /// <summary>
    /// Reads what the board needs from a transcript. Never throws for a file it can't make sense of: the summary
    /// then says why in <see cref="TranscriptSummary.Problem"/>, with whatever could still be read.
    /// </summary>
    public static TranscriptSummary Read(string path)
    {
        var summary = new TranscriptSummary { SessionId = Path.GetFileNameWithoutExtension(path) };
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;

            if (length <= HeadBytes + TailBytes)
            {
                summary = Scan(ReadChunk(stream, 0, (int)length, dropFirstLine: false), summary, fromHead: true);
            }
            else
            {
                summary = Scan(ReadChunk(stream, 0, HeadBytes, dropFirstLine: false), summary, fromHead: true);
                summary = Scan(ReadChunk(stream, length - TailBytes, TailBytes, dropFirstLine: true), summary, fromHead: false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return summary with { Problem = $"its file couldn't be opened ({e.Message.TrimEnd('.')})" };
        }

        return summary with { Problem = ClaudeCodeFormat.ProblemOf(summary) };
    }

    /// <summary>Folds the given lines into the summary. Later lines win, except the first prompt.</summary>
    public static TranscriptSummary Scan(IEnumerable<string> lines, TranscriptSummary summary, bool fromHead)
    {
        // Calls from the head of a long file can't be matched with results in the part not read.
        summary = summary with { PendingTools = [], BackgroundTasks = [] };
        foreach (var line in lines)
        {
            if (line.Contains(TaskNotification, StringComparison.Ordinal))
            {
                // Background work that reported back, whatever record carries the notice: the queue it waits in, the
                // message that hands it to the agent, or a note folded into a turn already under way.
                summary = Finished(line, summary);
            }

            if (line.Length < 2 || line[0] != '{')
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    summary = summary with { LinesUnreadable = summary.LinesUnreadable + 1 };
                }

                continue;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                // A line still being written, or one cut by the tail window.
                summary = summary with { LinesUnreadable = summary.LinesUnreadable + 1 };
                continue;
            }

            using (doc)
            {
                summary = summary with { LinesRead = summary.LinesRead + 1 };
                try
                {
                    summary = Apply(doc.RootElement, summary, fromHead);
                }
                catch (Exception e) when (e is InvalidOperationException or FormatException or KeyNotFoundException)
                {
                    // A record whose fields aren't the shape expected: skip it, keep the rest.
                    summary = summary with { LinesUnreadable = summary.LinesUnreadable + 1 };
                }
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
            case "summary":
                return Str(o, "summary") is { Length: > 0 } said ? s with { SummaryTitle = said } : s;
            case "user" or "assistant":
                break;
            case { } other when !ClaudeCodeFormat.KnownRecordTypes.Contains(other):
                // A record type from a newer Claude Code: it changes nothing on the card.
                return s.UnknownTypes.Contains(other) || s.UnknownTypes.Count >= 50 ? s : s with { UnknownTypes = s.UnknownTypes.Add(other) };
            default:
                return s;
        }

        if (o.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True)
        {
            return s; // Subagent traffic, not the session's own conversation.
        }

        s = s with
        {
            MessagesRead = s.MessagesRead + 1,
            Version = Str(o, "version") is { Length: > 0 } version ? version : s.Version,
            Entrypoint = s.Entrypoint ?? (Str(o, "entrypoint") is { Length: > 0 } entry ? entry : null),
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
            if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                {
                    if (Str(part, "type") == "tool_result" && Str(part, "tool_use_id") is { } done)
                    {
                        var call = s.PendingTools.FirstOrDefault(p => p.Id == done);
                        if (BackgroundIdOf(o) is { } taskId && s.BackgroundTasks.All(b => b.Id != taskId))
                        {
                            var started = DateTimeOffset.TryParse(Str(o, "timestamp"), out var startedAt) ? startedAt : (DateTimeOffset?)null;
                            s = s with { BackgroundTasks = s.BackgroundTasks.Add(new BackgroundTask(taskId, call?.Name ?? "", call?.What, started)) };
                        }

                        s = s with { PendingTools = s.PendingTools.RemoveAll(p => p.Id == done) };
                    }
                }
            }

            var isMeta = o.TryGetProperty("isMeta", out var meta) && meta.ValueKind == JsonValueKind.True;
            if (!isMeta && IsTypedPrompt(content) && !IsTaskNotification(o, content) && DateTimeOffset.TryParse(Str(o, "timestamp"), out var promptAt)
                && (s.LastPromptAt is null || promptAt > s.LastPromptAt))
            {
                s = s with { LastPromptAt = promptAt };
            }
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
                        if (Str(part, "id") is { } id && Str(part, "name") is { } name)
                        {
                            var input = part.TryGetProperty("input", out var i) ? i : default;
                            s = s with { PendingTools = s.PendingTools.Add(new PendingTool(id, name, QuestionOf(input) ?? TranscriptDetailsReader.DescribeInput(input))) };
                        }

                        break;
                }
            }
        }

        return s;
    }

    private const string TaskNotification = "<task-notification>";

    /// <summary>
    /// The id of the background task a tool result started, when it started one: a command sent to the background
    /// (from the start, or moved there while it ran), or an agent launched to run on its own.
    /// </summary>
    private static string? BackgroundIdOf(JsonElement o)
    {
        if (!o.TryGetProperty("toolUseResult", out var result) || result.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (Str(result, "backgroundTaskId") is { Length: > 0 } id)
        {
            return id;
        }

        return result.TryGetProperty("isAsync", out var isAsync) && isAsync.ValueKind == JsonValueKind.True
            && Str(result, "agentId") is { Length: > 0 } agent
            ? agent
            : null;
    }

    /// <summary>Drops the background tasks a line's task notifications say have ended (completed, failed or stopped).</summary>
    private static TranscriptSummary Finished(string line, TranscriptSummary s)
    {
        if (s.BackgroundTasks.IsEmpty)
        {
            return s;
        }

        foreach (System.Text.RegularExpressions.Match match in TaskIdPattern.Matches(line))
        {
            var id = match.Groups[1].Value;
            s = s with { BackgroundTasks = s.BackgroundTasks.RemoveAll(b => b.Id == id) };
        }

        return s;
    }

    private static readonly System.Text.RegularExpressions.Regex TaskIdPattern =
        new(@"<task-id>([^<\\]+)</task-id>", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>True when a user message is a background task's notice to the agent rather than something you typed.</summary>
    private static bool IsTaskNotification(JsonElement o, JsonElement content) =>
        (o.TryGetProperty("origin", out var origin) && Str(origin, "kind") == "task-notification")
        || (content.ValueKind == JsonValueKind.String && content.GetString()!.TrimStart().StartsWith(TaskNotification, StringComparison.Ordinal));

    /// <summary>True when a user message is something you typed: text, not the results of tool calls.</summary>
    private static bool IsTypedPrompt(JsonElement content) =>
        content.ValueKind == JsonValueKind.String
        || (content.ValueKind == JsonValueKind.Array && content.EnumerateArray().Any(p => Str(p, "type") == "text")
            && !content.EnumerateArray().Any(p => Str(p, "type") == "tool_result"));

    /// <summary>The first question of an AskUserQuestion call, if the input has one.</summary>
    private static string? QuestionOf(JsonElement input) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty("questions", out var qs)
            && qs.ValueKind == JsonValueKind.Array && qs.GetArrayLength() > 0
            ? Str(qs[0], "question")
            : null;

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
