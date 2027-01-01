using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>A Claude Code process that is running now, from its entry in the sessions folder.</summary>
/// <param name="Entrypoint">What runs the process, such as "claude-desktop" or "cli".</param>
/// <param name="HostSessionId">The app's own id for the session, when an app hosts it (Claude Desktop's "local_…").</param>
/// <param name="StartedAt">When the process started; background work from an earlier process of the session died with it.</param>
public sealed record LiveSession(int Pid, string SessionId, string? Folder, string? Name, string? Status,
    string? Entrypoint = null, string? HostSessionId = null, DateTimeOffset? StartedAt = null);

/// <summary>How a Claude Code session becomes a card: its column, title, project and detail line.</summary>
public static partial class SessionRules
{
    public const string AgentName = "Claude Code";

    private static readonly string[] MainBranches = ["main", "master", "trunk", "develop", "HEAD"];

    /// <summary>Tools whose whole job is to ask you something; a call to one waits for you even while the session says busy.</summary>
    private static readonly string[] AskingTools = ["AskUserQuestion", "ExitPlanMode"];

    /// <summary>
    /// The column a session belongs in.
    /// <list type="bullet">
    /// <item>Running and busy: Working, unless it is asking you something.</item>
    /// <item>Running, its turn ended, on a work branch whose own work is merged, with no uncommitted changes: ready to
    /// archive, though its process is still open.</item>
    /// <item>Running and asking only whether to archive or close it (<see cref="AsksToArchive"/>): ready to archive when the
    /// rules for an ended session say its work has shipped, else it waits for you like any other question.</item>
    /// <item>Running and not busy otherwise (a question, a permission prompt, work not known to be merged): it waits for you.</item>
    /// <item>Ended, with its folder gone (a worktree cleaned up after its work shipped): ready to archive.</item>
    /// <item>Ended with uncommitted changes in its folder: ready to review, whatever its branch.</item>
    /// <item>Ended on a work branch: ready to archive once the branch is merged, else ready to review.</item>
    /// <item>Ended on a main branch: ready to review while it has commits not yet pushed, else ready to archive.</item>
    /// </list>
    /// For an ended session, a new branch with no commits of its own counts as merged, which is right only when it left
    /// nothing behind: that is why uncommitted changes are looked at first. A running session may only have started, or
    /// be talking something over, so it needs evidence that work of its own was merged (<paramref name="hasMergedWork"/>);
    /// without it, it stays in Needs you. A session that is ready to archive can therefore still have a process: what
    /// removes its folder must check for one. An open ticket is the board's own
    /// check, made later (<see cref="Board.TicketLinks.Settle"/>), since the agent's files don't know about tickets.
    /// </summary>
    public static SessionStatus StatusOf(
        LiveSession? live,
        TranscriptSummary transcript,
        Func<string, bool>? folderExists = null,
        Func<string, string, bool>? isMerged = null,
        Func<string, bool>? hasChanges = null,
        Func<string, string, bool>? isAhead = null,
        Func<string, string, bool>? hasMergedWork = null)
    {
        if (live is not null)
        {
            return WaitOf(live, transcript) switch
            {
                WaitKind.None => SessionStatus.Working,
                WaitKind.TurnEnded when transcript.Folder is { Length: > 0 } at && IsWorkBranch(transcript.Branch)
                    && hasMergedWork?.Invoke(at, transcript.Branch!) == true
                    && hasChanges?.Invoke(at) == false => SessionStatus.ReadyToArchive,
                WaitKind.Question when AsksToArchive(live, transcript)
                    && EndedStatusOf(transcript, folderExists, isMerged, hasChanges, isAhead) == SessionStatus.ReadyToArchive
                    => SessionStatus.ReadyToArchive,
                _ => SessionStatus.NeedsYou,
            };
        }

        return EndedStatusOf(transcript, folderExists, isMerged, hasChanges, isAhead);
    }

    private static SessionStatus EndedStatusOf(
        TranscriptSummary transcript,
        Func<string, bool>? folderExists,
        Func<string, string, bool>? isMerged,
        Func<string, bool>? hasChanges,
        Func<string, string, bool>? isAhead)
    {
        folderExists ??= Directory.Exists;
        if (transcript.Folder is not { Length: > 0 } folder)
        {
            return SessionStatus.ReadyToArchive;
        }

        if (!folderExists(folder))
        {
            return SessionStatus.ReadyToArchive;
        }

        if (hasChanges?.Invoke(folder) == true)
        {
            return SessionStatus.ReadyToReview;
        }

        if (!IsWorkBranch(transcript.Branch))
        {
            return transcript.Branch is { Length: > 0 } main && isAhead?.Invoke(folder, main) == true
                ? SessionStatus.ReadyToReview
                : SessionStatus.ReadyToArchive;
        }

        return isMerged?.Invoke(folder, transcript.Branch!) == true
            ? SessionStatus.ReadyToArchive
            : SessionStatus.ReadyToReview;
    }

    /// <summary>Why an ended session waits for a review, when git is the reason; null otherwise.</summary>
    public static string? ReviewReasonOf(
        TranscriptSummary transcript, Func<string, bool>? hasChanges = null, Func<string, string, bool>? isAhead = null)
    {
        if (transcript.Folder is not { Length: > 0 } folder)
        {
            return null;
        }

        if (hasChanges?.Invoke(folder) == true)
        {
            return "Uncommitted changes";
        }

        return !IsWorkBranch(transcript.Branch) && transcript.Branch is { Length: > 0 } main && isAhead?.Invoke(folder, main) == true
            ? "Commits not pushed yet"
            : null;
    }

    /// <summary>
    /// What a running session waits for, worked out from its status and the end of its transcript:
    /// <list type="bullet">
    /// <item>A call to a tool that asks you something (a question, a plan to approve) with no answer yet: a question.</item>
    /// <item>Busy otherwise: not waiting.</item>
    /// <item>Any status other than busy or idle (Claude Code waiting on you): a permission prompt, or a question when the pending call asks one.</item>
    /// <item>Idle with a tool call still waiting for its result: held at a permission prompt.</item>
    /// <item>Idle after a reply that ends in a question: a question.</item>
    /// <item>Idle with work of its own still running in the background (<see cref="TranscriptSummary.BackgroundTasks"/>):
    /// not waiting, since the agent picks up again by itself when that work reports back.</item>
    /// <item>Idle otherwise: the turn ended.</item>
    /// </list>
    /// An ended session (<paramref name="live"/> null) waits for nothing.
    /// </summary>
    public static WaitKind WaitOf(LiveSession? live, TranscriptSummary transcript)
    {
        if (live is null)
        {
            return WaitKind.None;
        }

        var pending = transcript.PendingTools.LastOrDefault();
        if (pending is not null && IsAskingTool(pending.Name))
        {
            return WaitKind.Question;
        }

        if (string.Equals(live.Status, "busy", StringComparison.OrdinalIgnoreCase))
        {
            return WaitKind.None;
        }

        if (pending is not null || !string.Equals(live.Status, "idle", StringComparison.OrdinalIgnoreCase) && live.Status is { Length: > 0 })
        {
            return WaitKind.Permission;
        }

        if (EndsInQuestion(transcript.LastToolName is null ? transcript.LastAssistantText : null))
        {
            return WaitKind.Question;
        }

        return transcript.BackgroundTasks.IsEmpty ? WaitKind.TurnEnded : WaitKind.None;
    }

    /// <summary>
    /// The transcript with only the background work that can still bring the agent back on its own:
    /// <list type="bullet">
    /// <item>the session's process runs (an ended process took its background work with it),</item>
    /// <item>the work started under this process, not an earlier one of the same session,</item>
    /// <item>it started after the last prompt you typed, so it belongs to the turn that just ended: a watch started
    /// turns ago doesn't keep a session that has since talked to you at work.</item>
    /// </list>
    /// A turn that a task's own notification started (a watch that fired and was started again) isn't a prompt of
    /// yours, so a session that keeps its own watches going stays at work until it asks you something. Work has no age
    /// limit: the session needs you once it ends, not before.
    /// </summary>
    public static TranscriptSummary WithLiveBackground(LiveSession? live, TranscriptSummary transcript)
    {
        if (transcript.BackgroundTasks.IsEmpty)
        {
            return transcript;
        }

        if (live is null)
        {
            return transcript with { BackgroundTasks = [] };
        }

        var kept = transcript.BackgroundTasks.RemoveAll(task =>
            task.StartedAt is { } at
            && ((live.StartedAt is { } processStart && at < processStart)
                || (transcript.LastPromptAt is { } prompt && at < prompt)));
        return kept.Count == transcript.BackgroundTasks.Count ? transcript : transcript with { BackgroundTasks = kept };
    }

    /// <summary>
    /// What runs in the background, in a few words: "tests", "a build", "tests and a build", "3 tasks"; blank when
    /// nothing does.
    /// </summary>
    public static string BackgroundOf(IReadOnlyCollection<BackgroundTask> tasks)
    {
        var kinds = tasks.Select(KindOf).Distinct(StringComparer.Ordinal).ToList();
        return kinds.Count switch
        {
            0 => "",
            1 when tasks.Count > 1 && kinds[0] == "a command" => $"{tasks.Count} commands",
            1 => kinds[0],
            2 => $"{kinds[0]} and {kinds[1]}",
            _ => $"{tasks.Count} tasks",
        };
    }

    private static string KindOf(BackgroundTask task)
    {
        if (ToolOf(task.Tool) is "Agent" or "Task")
        {
            return "an agent";
        }

        var what = task.What ?? "";
        return what switch
        {
            _ when TestWords().IsMatch(what) => "tests",
            _ when BuildWords().IsMatch(what) => "a build",
            _ when WatchWords().IsMatch(what) => "a watch",
            _ => "a command",
        };
    }

    /// <summary>True when the last line of the text ends with a question mark.</summary>
    public static bool EndsInQuestion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var last = text.TrimEnd().Split('\n')[^1].TrimEnd('*', '_', ' ', ')');
        return last.EndsWith('?');
    }

    /// <summary>
    /// True when a running session stopped on a question that only offers to archive or close it, such as "Archive this
    /// session?" or "Shall I close it?": its last reply ends that way and it called no tool after. A question that asks
    /// anything more ("Should I merge it and archive this session?") is a real question.
    /// </summary>
    public static bool AsksToArchive(LiveSession? live, TranscriptSummary transcript) =>
        WaitOf(live, transcript) == WaitKind.Question && transcript.LastToolName is null && transcript.PendingTools.Count == 0
        && IsArchiveQuestion(transcript.LastAssistantText);

    /// <summary>True when the text's last sentence is a short question about archiving or closing the session.</summary>
    public static bool IsArchiveQuestion(string? text)
    {
        if (!EndsInQuestion(text))
        {
            return false;
        }

        var line = text!.TrimEnd().Split('\n')[^1].Replace("**", "").Replace("`", "").Trim().TrimEnd('_', ')', ' ');
        var sentence = SentenceEnd().Split(line)[^1].Trim().TrimStart('*', '_', '-', '>', ' ');
        return ArchiveQuestion().IsMatch(sentence);
    }

    private static bool IsBusy(LiveSession live) => string.Equals(live.Status, "busy", StringComparison.OrdinalIgnoreCase);

    private static bool IsAskingTool(string tool) => AskingTools.Contains(ToolOf(tool), StringComparer.Ordinal);

    /// <summary>The branch as shown on a card: blank when the session wasn't on a named branch.</summary>
    public static string BranchOf(string? branch) =>
        string.IsNullOrWhiteSpace(branch) || branch == "HEAD" ? "" : branch;

    /// <summary>A tool's short name: MCP tools drop their "mcp__server__" prefix.</summary>
    public static string ToolOf(string tool)
    {
        if (!tool.StartsWith("mcp__", StringComparison.Ordinal))
        {
            return tool;
        }

        var cut = tool.IndexOf("__", 5, StringComparison.Ordinal);
        return cut > 0 ? tool[(cut + 2)..] : tool[5..];
    }

    public static bool IsWorkBranch(string? branch) =>
        !string.IsNullOrWhiteSpace(branch) && !MainBranches.Contains(branch, StringComparer.OrdinalIgnoreCase);

    public static string TitleOf(LiveSession? live, TranscriptSummary transcript, string folder) =>
        FirstNonEmpty(live?.Name, transcript.Title, OneLine(transcript.FirstPrompt, 80), OneLine(transcript.SummaryTitle, 80))
        ?? (folder.Length > 0 ? Path.GetFileName(folder.TrimEnd('\\', '/')) : "Untitled session");

    /// <summary>
    /// The card's name with Claude Desktop's record in hand: the name its sidebar shows wins, so a session is called the
    /// same in both places, then <paramref name="title"/> (<see cref="TitleOf(LiveSession?, TranscriptSummary, string)"/>).
    /// The slot this board put in front of a name is left out, and a free slot's plain name ("Auto slot 1") doesn't count,
    /// so a slot-first name the board asked for reads the same on the card before and after Claude Desktop applies it.
    /// </summary>
    public static string TitleOf(DesktopRecord? desktop, string title) =>
        XtremeAgentDeck.Core.Board.SlotNames.WorkOf(desktop?.Title) is { Length: > 0 } name ? name : title;

    /// <summary>
    /// The project a folder belongs to. A worktree under ".claude/worktrees" belongs to the
    /// repository that holds it.
    /// </summary>
    public static string ProjectOf(string folder)
    {
        if (folder.Length == 0)
        {
            return "Unknown project";
        }

        var parts = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = parts.Length - 2; i >= 1; i--)
        {
            if (parts[i].Equals("worktrees", StringComparison.OrdinalIgnoreCase)
                && parts[i - 1].Equals(".claude", StringComparison.OrdinalIgnoreCase)
                && i - 2 >= 0)
            {
                return parts[i - 2];
            }
        }

        return parts.Length > 0 ? parts[^1] : folder;
    }

    /// <summary>
    /// The repository folder a session's folder belongs to: a worktree under ".claude/worktrees"
    /// belongs to the folder that holds it.
    /// </summary>
    public static string RepositoryOf(string folder)
    {
        var trimmed = folder.TrimEnd('\\', '/');
        foreach (var marker in new[] { "\\.claude\\worktrees\\", "/.claude/worktrees/" })
        {
            var at = trimmed.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at > 0)
            {
                return trimmed[..at];
            }
        }

        return trimmed;
    }

    public static string DetailOf(SessionStatus status, LiveSession? live, TranscriptSummary transcript)
    {
        var pending = transcript.PendingTools.LastOrDefault();
        return (status, WaitOf(live, transcript)) switch
        {
            (SessionStatus.Working, WaitKind.None) when live is not null && !IsBusy(live) && BackgroundOf(transcript.BackgroundTasks) is { Length: > 0 } work
                => $"Running in the background: {work}",
            (SessionStatus.Working, _) => transcript.LastToolName is { Length: > 0 } tool ? $"Using {ToolOf(tool)}" : "Working",
            (_, WaitKind.Question) when pending is not null && IsAskingTool(pending.Name)
                => ToolOf(pending.Name) == "ExitPlanMode" ? "Asks you to approve a plan" : $"Asks: {OneLine(pending.What, 130) ?? "a question"}",
            (_, WaitKind.Permission) when pending is not null
                => $"Permission: {ToolOf(pending.Name)}" + (OneLine(pending.What, 110) is { } what ? $" · {what}" : ""),
            (_, WaitKind.Permission) when live?.Status is { Length: > 0 } s => $"Waiting: {s}",
            _ => OneLine(transcript.LastAssistantText, 140) ?? OneLine(transcript.LastPrompt, 140) ?? "",
        };
    }

    /// <summary>The most of a question a card carries; the rest is in the session's conversation.</summary>
    public const int MaxQuestion = 3000;

    /// <summary>
    /// The whole of what a session that waits for you asks, or said last: the question it asks with a tool, or its last
    /// words when its turn ended. Blank for any other card. A very long one is cut, and says so.
    /// </summary>
    public static string QuestionOf(SessionStatus status, WaitKind wait, TranscriptSummary transcript)
    {
        if (status != SessionStatus.NeedsYou || wait == WaitKind.Permission)
        {
            return "";
        }

        var pending = transcript.PendingTools.LastOrDefault();
        var text = pending is not null && IsAskingTool(pending.Name) ? pending.What ?? transcript.LastAssistantText : transcript.LastAssistantText;
        text = text?.Trim() ?? "";
        return text.Length <= MaxQuestion ? text : text[..MaxQuestion].TrimEnd() + "\u2026 (cut here: open the card for the rest)";
    }

    /// <summary>The first non-blank line of the text, cut to the given length.</summary>
    public static string? OneLine(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var line = text.Split('\n').Select(l => l.Trim().TrimStart('#', '*', '-', '>', ' ')).FirstOrDefault(l => l.Length > 0);
        if (line is null)
        {
            return null;
        }

        // Plain text on a card: links keep their words, code and emphasis lose their marks.
        line = MarkdownLink().Replace(line, "$1");
        line = line.Replace("**", "").Replace("`", "");

        return line.Length <= max ? line : line[..(max - 1)].TrimEnd() + "…";
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// A question that only offers to archive or close the session: a few words of asking ("shall I", "do you want me
    /// to", "ready to"), then "archive" or "close", maybe "it", "this session" or "the session", and the question mark.
    /// </summary>
    [GeneratedRegex(
        @"^(?:(?:shall|should|can|may|do|you|want|would|like|me|to|i|ready|ok|okay|good)\s+)*(?:archive|close)(?:\s+(?:it|this\s+session|the\s+session))?(?:\s+now)?\s*\?$",
        RegexOptions.IgnoreCase)]
    private static partial Regex ArchiveQuestion();

    [GeneratedRegex(@"\b(?:tests?|testing|ui-test|pytest|jest|vitest|xunit|nunit|spec|checks?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TestWords();

    [GeneratedRegex(@"\b(?:build|builds|building|msbuild|compile|publish|pack|tsc|webpack|vite)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BuildWords();

    [GeneratedRegex(@"\b(?:watch|watches|watching|monitor|tail|serve|server)\b", RegexOptions.IgnoreCase)]
    private static partial Regex WatchWords();

    [GeneratedRegex(@"(?<=[.!?])\s+")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();
}
