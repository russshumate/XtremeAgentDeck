using System.Collections.Immutable;
using System.Globalization;

namespace XtremeAgentDeck.Core.Board;

/// <summary>Who a turn of the conversation belongs to.</summary>
public enum ChatRole
{
    /// <summary>Your prompt.</summary>
    You,

    /// <summary>The agent's reply and the work it did for it.</summary>
    Agent,

    /// <summary>A quiet line between turns: the conversation was compacted, before anything was said.</summary>
    Note,
}

/// <summary>What one part of a turn is.</summary>
public enum ChatPartKind
{
    /// <summary>Words, in markdown.</summary>
    Text,

    /// <summary>A run of consecutive tool calls, shown folded as one line.</summary>
    Tools,

    /// <summary>A quiet line: a wait, an interruption, a turned-down tool.</summary>
    Note,
}

/// <summary>One tool call in a run.</summary>
/// <param name="At">When the agent made it.</param>
/// <param name="Tool">The tool's short name: Bash, Read, Edit.</param>
/// <param name="What">What it was asked to do, in one short line; blank when the transcript doesn't say.</param>
/// <param name="Failed">True when the tool reported an error.</param>
public sealed record ToolStep(DateTimeOffset At, string Tool, string What, bool Failed = false)
{
    /// <summary>The line shown for the step when its run is unfolded.</summary>
    public string Text => What.Length > 0 ? $"{Tool}: {What}" : Tool;

    /// <summary>True when the tool didn't report an error.</summary>
    public bool Succeeded => !Failed;

    /// <summary>"  Failed" after a failed step's line; blank otherwise.</summary>
    public string FailedText => Failed ? "  Failed" : "";

    /// <summary>What a screen reader says for the step.</summary>
    public string Name => Failed ? $"{Text}. Failed" : Text;

    /// <summary>A Segoe Fluent glyph: what kind of tool, or a warning when it failed.</summary>
    public string Glyph => Failed ? "\uE7BA" : Conversation.KindOf(Tool) switch
    {
        ToolKind.Command => "\uE756", // CommandPrompt
        ToolKind.Read => "\uE8A5",    // Document
        ToolKind.Edit => "\uE70F",    // Edit
        ToolKind.Search or ToolKind.WebSearch => "\uE721", // Search
        ToolKind.Fetch => "\uE774",   // Globe
        ToolKind.Agent => "\uE716",   // People
        ToolKind.Plan => "\uE9D5",    // Checklist
        _ => "\uE90F",                // Repair
    };

    /// <summary>The time of day of the step, as a tooltip.</summary>
    public string TimeText => At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
}

/// <summary>One part of a turn: words, a folded run of tool calls, or a quiet note.</summary>
/// <param name="Key">Stays the same while the conversation grows, so the view can keep a run unfolded.</param>
/// <param name="Kind">What the part is.</param>
/// <param name="Text">The words (markdown) or the note; for a run, its summary.</param>
/// <param name="Steps">The tool calls of a run; empty otherwise.</param>
/// <param name="IsFull">False when only the first line of the words is known: the message was too old to be sent in full.</param>
public sealed record ChatPart(string Key, ChatPartKind Kind, string Text, ImmutableList<ToolStep> Steps, bool IsFull = true)
{
    public bool IsText => Kind == ChatPartKind.Text;

    public bool IsTools => Kind == ChatPartKind.Tools;

    public bool IsNote => Kind == ChatPartKind.Note;

    /// <summary>The run's failed calls, which stay in view while the run is folded.</summary>
    public ImmutableList<ToolStep> Failures => [.. Steps.Where(s => s.Failed)];

    public bool HasFailures => Steps.Any(s => s.Failed);

    /// <summary>What a screen reader says for the folded run.</summary>
    public string Name => IsTools ? $"{Text}. Press to show them" : Text;
}

/// <summary>One turn of the conversation: your prompt, or the agent's reply with the work it did for it.</summary>
/// <param name="Key">Stays the same while the conversation grows.</param>
/// <param name="Role">Whose turn it is.</param>
/// <param name="Who">"You", or the agent's name.</param>
/// <param name="At">When the turn began.</param>
/// <param name="Parts">What was said and done, in order.</param>
public sealed record ChatTurn(string Key, ChatRole Role, string Who, DateTimeOffset At, ImmutableList<ChatPart> Parts)
{
    public bool IsYou => Role == ChatRole.You;

    public bool IsAgent => Role == ChatRole.Agent;

    public bool IsNote => Role == ChatRole.Note;

    /// <summary>A quiet time for the turn: the time of day, with the date when it wasn't today.</summary>
    public string TimeText => Conversation.TimeOf(At, DateTimeOffset.Now);

    /// <summary>The full date and time, for the tooltip.</summary>
    public string FullTimeText => At.ToLocalTime().ToString("dddd, MMM d, yyyy, HH:mm", CultureInfo.InvariantCulture);

    /// <summary>What a screen reader says for the turn: who said it, and when.</summary>
    public string Name => IsNote ? Parts.FirstOrDefault()?.Text ?? "" : $"{Who}, {TimeText}";

    /// <summary>The words of a prompt, for its bubble.</summary>
    public string Text => Parts.FirstOrDefault(p => p.IsText)?.Text ?? "";

    /// <summary>A signature that changes whenever the turn shows something new.</summary>
    public string Signature => string.Join("|", Parts.Select(p => $"{p.Kind}:{p.Steps.Count}:{p.Steps.Count(s => s.Failed)}:{p.Text.Length}:{p.IsFull}"));
}

/// <summary>What kind of work a tool does, for the summary of a run.</summary>
public enum ToolKind
{
    Command,
    Read,
    Edit,
    Search,
    WebSearch,
    Fetch,
    Agent,
    Plan,
    Other,
}

/// <summary>
/// Groups a session's timeline and messages into the turns of a conversation, oldest first: each prompt a turn of
/// its own, each reply a turn with the agent's words and its tool calls, a run of consecutive calls folded into one part.
/// Works from what any host sends: the timeline gives the order and the tool calls, the messages the words in full.
/// </summary>
public static class Conversation
{
    /// <summary>Builds the turns.</summary>
    /// <param name="timeline">The session's steps, newest first, as <see cref="SessionDetails.Timeline"/> holds them.</param>
    /// <param name="messages">The latest messages in full, newest first, as <see cref="SessionDetails.Messages"/> holds them.</param>
    /// <param name="agent">The agent's name, for its turns.</param>
    public static ImmutableList<ChatTurn> Build(IEnumerable<TimelineEntry> timeline, IEnumerable<SessionMessage> messages, string agent = "Agent")
    {
        var builder = new Builder(string.IsNullOrWhiteSpace(agent) ? "Agent" : agent);
        var said = messages.Reverse().ToList();
        var m = 0;
        foreach (var entry in timeline.Reverse())
        {
            // Messages from before this step that the timeline doesn't hold (it was cut, or never had them).
            while (m < said.Count && said[m].At < entry.At)
            {
                builder.Say(said[m++]);
            }

            switch (entry.Kind)
            {
                case TimelineKind.Prompt or TimelineKind.Reply:
                    var role = entry.Kind == TimelineKind.Prompt ? MessageRole.You : MessageRole.Agent;
                    if (m < said.Count && said[m].At == entry.At && said[m].Role == role)
                    {
                        builder.Say(said[m++]);
                    }
                    else
                    {
                        builder.Say(new SessionMessage(entry.At, role, entry.Text), full: false);
                    }

                    break;
                case TimelineKind.ToolRun:
                    builder.Tool(entry);
                    break;
                default:
                    builder.Note(entry.At, entry.Text);
                    break;
            }
        }

        while (m < said.Count)
        {
            builder.Say(said[m++]);
        }

        return builder.Finish();
    }

    /// <summary>One line for a run of tool calls: "Ran 12 commands", "Read 3 files, ran 4 commands, 1 failed".</summary>
    public static string Summarize(IReadOnlyList<ToolStep> steps)
    {
        if (steps.Count == 0)
        {
            return "";
        }

        var phrases = new List<string>();
        var others = steps.Where(s => KindOf(s.Tool) == ToolKind.Other).ToList();
        var anyKnown = others.Count < steps.Count;
        foreach (var kind in steps.Select(s => KindOf(s.Tool)).Distinct())
        {
            var n = steps.Count(s => KindOf(s.Tool) == kind);
            phrases.Add(kind switch
            {
                ToolKind.Command => $"ran {Count(n, "command")}",
                ToolKind.Read => $"read {Count(n, "file")}",
                ToolKind.Edit => $"edited {Count(n, "file")}",
                ToolKind.Search => $"searched {Times(n)}",
                ToolKind.WebSearch => $"searched the web {Times(n)}",
                ToolKind.Fetch => $"fetched {Count(n, "page")}",
                ToolKind.Agent => $"started {Count(n, "agent")}",
                ToolKind.Plan => n == 1 ? "updated the plan" : $"updated the plan {Times(n)}",
                _ when others.Select(s => s.Tool).Distinct(StringComparer.Ordinal).Count() == 1 => $"used {others[0].Tool}" + (n == 1 ? "" : $" {Times(n)}"),
                _ => $"used {Count(n, anyKnown ? "other tool" : "tool")}",
            });
        }

        var failed = steps.Count(s => s.Failed);
        if (failed > 0)
        {
            phrases.Add($"{failed} failed");
        }

        var line = string.Join(", ", phrases);
        return char.ToUpperInvariant(line[0]) + line[1..];
    }

    /// <summary>What kind of work a tool does.</summary>
    public static ToolKind KindOf(string tool) => tool switch
    {
        "Bash" or "PowerShell" or "BashOutput" or "KillShell" or "KillBash" or "Monitor" => ToolKind.Command,
        "Read" or "NotebookRead" => ToolKind.Read,
        "Edit" or "MultiEdit" or "Write" or "NotebookEdit" => ToolKind.Edit,
        "Grep" or "Glob" or "LS" or "ToolSearch" => ToolKind.Search,
        "WebSearch" => ToolKind.WebSearch,
        "WebFetch" => ToolKind.Fetch,
        "Task" or "Agent" => ToolKind.Agent,
        "TodoWrite" or "update_plan" => ToolKind.Plan,
        _ => ToolKind.Other,
    };

    /// <summary>A turn's time: "14:32" today, "Dec 29, 14:32" another day.</summary>
    public static string TimeOf(DateTimeOffset at, DateTimeOffset now)
    {
        var local = at.ToLocalTime();
        return local.Date == now.ToLocalTime().Date
            ? local.ToString("HH:mm", CultureInfo.InvariantCulture)
            : local.ToString("MMM d, HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>A tool step from a timeline line: "Bash: run the tests" is the tool Bash, asked to run the tests.</summary>
    public static ToolStep StepOf(TimelineEntry entry)
    {
        var cut = entry.Text.IndexOf(": ", StringComparison.Ordinal);
        return cut > 0
            ? new ToolStep(entry.At, entry.Text[..cut], entry.Text[(cut + 2)..].Trim(), entry.Failed)
            : new ToolStep(entry.At, entry.Text.Trim(), "", entry.Failed);
    }

    private static string Count(int n, string thing) => n == 1 ? $"1 {thing}" : $"{n} {thing}s";

    private static string Times(int n) => n switch { 1 => "once", 2 => "twice", _ => $"{n} times" };

    private sealed class Builder(string agent)
    {
        private readonly List<ChatTurn> _turns = [];
        private readonly Dictionary<string, int> _keys = new(StringComparer.Ordinal);
        private readonly List<ChatPart> _parts = [];
        private readonly List<ToolStep> _tools = [];
        private ChatRole? _role;
        private DateTimeOffset _at;

        public void Say(SessionMessage message, bool full = true)
        {
            if (message.Role == MessageRole.You)
            {
                Close();
                Open(ChatRole.You, message.At);
                _parts.Add(new(PartKey(), ChatPartKind.Text, message.Text, [], full));
                Close();
                return;
            }

            AgentTurn(message.At);
            FlushTools();
            _parts.Add(new(PartKey(), ChatPartKind.Text, message.Text, [], full));
        }

        public void Tool(TimelineEntry entry)
        {
            AgentTurn(entry.At);
            _tools.Add(StepOf(entry));
        }

        public void Note(DateTimeOffset at, string text)
        {
            if (_role == ChatRole.Agent)
            {
                FlushTools();
                _parts.Add(new(PartKey(), ChatPartKind.Note, text, []));
                return;
            }

            Close();
            Open(ChatRole.Note, at);
            _parts.Add(new(PartKey(), ChatPartKind.Note, text, []));
            Close();
        }

        public ImmutableList<ChatTurn> Finish()
        {
            Close();
            return [.. _turns];
        }

        private void AgentTurn(DateTimeOffset at)
        {
            if (_role != ChatRole.Agent)
            {
                Close();
                Open(ChatRole.Agent, at);
            }
        }

        private void Open(ChatRole role, DateTimeOffset at)
        {
            _role = role;
            _at = at;
        }

        private void FlushTools()
        {
            if (_tools.Count == 0)
            {
                return;
            }

            _parts.Add(new(PartKey(), ChatPartKind.Tools, Summarize(_tools), [.. _tools]));
            _tools.Clear();
        }

        private void Close()
        {
            FlushTools();
            if (_role is { } role && _parts.Count > 0)
            {
                var key = $"{role}-{_at.UtcTicks}";
                _keys[key] = _keys.TryGetValue(key, out var seen) ? seen + 1 : 0;
                var unique = _keys[key] == 0 ? key : $"{key}-{_keys[key]}";
                _turns.Add(new(unique, role, role == ChatRole.You ? "You" : role == ChatRole.Agent ? agent : "", _at,
                    [.. _parts.Select(p => p with { Key = $"{unique}/{p.Key}" })]));
            }

            _parts.Clear();
            _role = null;
        }

        private string PartKey() => _parts.Count.ToString(CultureInfo.InvariantCulture);
    }
}
