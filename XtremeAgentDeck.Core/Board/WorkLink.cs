using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Sessions;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// Ties a session to the ticket or email it was started from. The link travels in the session's first
/// prompt, on a line of its own ("Source: https://…"), so the card finds it again from what the agent tool
/// already writes, with nothing extra to store.
/// </summary>
public static partial class WorkLink
{
    private const string SourcePrefix = "Source: ";

    /// <summary>The task for a session started from an item: what to work on, the item's text, and the link back.</summary>
    public static string TaskFor(string key, string title, string body, string url)
    {
        var heading = key.Length > 0 ? $"Work on {key}: {title}" : $"Work on: {title}";
        var parts = new List<string> { heading };
        if (!string.IsNullOrWhiteSpace(body))
        {
            parts.Add(body.Trim());
        }

        if (url.Length > 0)
        {
            parts.Add(SourcePrefix + url);
        }

        return string.Join("\n\n", parts);
    }

    /// <summary>The branch for a session started from an item: its key, then its first words ("agent/shop-41-show-delivery-dates").</summary>
    public static string BranchFor(string key, string title) =>
        Worktrees.BranchFor(key.Length > 0 ? $"{key} {title}" : title);

    /// <summary>
    /// The link back to the item a session was started from, if its first prompt has one. Found anywhere in
    /// the prompt, so it survives a prompt that was put on one line.
    /// </summary>
    public static Uri? SourceIn(string? prompt)
    {
        if (string.IsNullOrEmpty(prompt) || SourceLine().Match(prompt) is not { Success: true } match)
        {
            return null;
        }

        return Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var uri) ? uri : null;
    }

    [GeneratedRegex(@"(?:^|\s)Source: ((?:https?|agentdeck)://\S+)")]
    private static partial Regex SourceLine();

    /// <summary>A short name for a link: its last path segment, such as a ticket key.</summary>
    /// <remarks>A link to a message in a mail site ("outlook.office.com", "mail.example.com") is named "Email".</remarks>
    public static string NameOf(Uri? link) =>
        link is null ? ""
        : link.Scheme == "agentdeck" ? "Message"
        : (link.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || link.Host.StartsWith("github.", StringComparison.OrdinalIgnoreCase))
            && link.Segments.Length >= 5 && link.Segments[^2].Trim('/') is "issues" or "pull"
            ? $"{link.Segments[2].Trim('/')}#{link.Segments[^1].Trim('/')}"
        : link.Host.StartsWith("outlook.", StringComparison.OrdinalIgnoreCase) || link.Host.StartsWith("mail.", StringComparison.OrdinalIgnoreCase) ? "Email"
        : link.Segments.LastOrDefault()?.Trim('/') is { Length: > 0 } last ? Uri.UnescapeDataString(last) : link.Host;

    /// <summary>A card's title from a task: its first line, without "Work on KEY:".</summary>
    public static string TitleOf(string task)
    {
        var line = task.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? task;
        foreach (var prefix in new[] { "Summarize ", "Work on " })
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal) && line.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon)
            {
                return line[(colon + 2)..];
            }
        }

        return line.Length > 80 ? line[..79] + "…" : line;
    }
}
