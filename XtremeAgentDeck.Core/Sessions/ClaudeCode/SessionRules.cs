using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>A Claude Code process that is running now, from its entry in the sessions folder.</summary>
public sealed record LiveSession(int Pid, string SessionId, string? Folder, string? Name, string? Status);

/// <summary>How a Claude Code session becomes a card: its column, title, project and detail line.</summary>
public static partial class SessionRules
{
    public const string AgentName = "Claude Code";

    private static readonly string[] MainBranches = ["main", "master", "trunk", "develop", "HEAD"];

    /// <summary>
    /// The column a session belongs in.
    /// Running and busy: Working. Running and idle: it has stopped and waits for you.
    /// Ended on a work branch: ready to review. Ended anywhere else: done.
    /// </summary>
    public static SessionStatus StatusOf(LiveSession? live, TranscriptSummary transcript, Func<string, bool>? folderExists = null)
    {
        if (live is not null)
        {
            return string.Equals(live.Status, "busy", StringComparison.OrdinalIgnoreCase)
                ? SessionStatus.Working
                : SessionStatus.NeedsYou;
        }

        // A session whose folder is gone (a worktree cleaned up after its work shipped) is done.
        folderExists ??= Directory.Exists;
        if (transcript.Folder is { Length: > 0 } folder && !folderExists(folder))
        {
            return SessionStatus.Done;
        }

        return IsWorkBranch(transcript.Branch) ? SessionStatus.ReadyToReview : SessionStatus.Done;
    }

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
        FirstNonEmpty(live?.Name, transcript.Title, OneLine(transcript.FirstPrompt, 80))
        ?? (folder.Length > 0 ? Path.GetFileName(folder.TrimEnd('\\', '/')) : "Untitled session");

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

    public static string DetailOf(SessionStatus status, LiveSession? live, TranscriptSummary transcript) => status switch
    {
        SessionStatus.Working => transcript.LastToolName is { Length: > 0 } tool ? $"Using {ToolOf(tool)}" : "Working",
        SessionStatus.NeedsYou when live?.Status is { Length: > 0 } s && !s.Equals("idle", StringComparison.OrdinalIgnoreCase)
            => $"Waiting: {s}",
        _ => OneLine(transcript.LastAssistantText, 140) ?? OneLine(transcript.LastPrompt, 140) ?? "",
    };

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

    [GeneratedRegex(@"\[([^\]]*)\]\([^)]*\)")]
    private static partial Regex MarkdownLink();
}
