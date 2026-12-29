namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// Names the git worktree a copy of the app was built in, so copies running side by side can be told apart by their
/// title bars. An installed copy, or one built in the main checkout, has no name.
/// </summary>
public static class WorktreeName
{
    private const string BranchRef = "ref: refs/heads/";

    /// <summary>The title, followed by the worktree's name in brackets when there is one.</summary>
    public static string AddTo(string title, string programFolder) =>
        Find(programFolder) is { } name ? $"{title}  [{name}]" : title;

    /// <summary>
    /// The branch checked out in the worktree the folder is in, without "claude/" or "feature/": Claude Desktop gives
    /// its worktrees random folder names. The folder's name when no branch is checked out; null outside a worktree.
    /// </summary>
    public static string? Find(string programFolder)
    {
        try
        {
            for (var folder = new DirectoryInfo(programFolder); folder is not null; folder = folder.Parent)
            {
                var git = Path.Combine(folder.FullName, ".git");
                if (Directory.Exists(git))
                {
                    return null; // The main checkout.
                }

                if (!File.Exists(git))
                {
                    continue;
                }

                // In a worktree, .git is a file that points at the worktree's own part of the repository.
                var pointer = File.ReadAllText(git).Trim();
                if (!pointer.StartsWith("gitdir:", StringComparison.Ordinal) || !pointer.Replace('\\', '/').Contains("/worktrees/", StringComparison.Ordinal))
                {
                    return null;
                }

                var head = Path.Combine(folder.FullName, pointer["gitdir:".Length..].Trim(), "HEAD");
                var branch = File.Exists(head) ? File.ReadAllText(head).Trim() : "";
                if (!branch.StartsWith(BranchRef, StringComparison.Ordinal))
                {
                    return folder.Name;
                }

                branch = branch[BranchRef.Length..];
                var prefix = new[] { "claude/", "feature/" }.FirstOrDefault(p => branch.StartsWith(p, StringComparison.Ordinal)) ?? "";
                return branch[prefix.Length..];
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Only a label: the app opens without it.
        }

        return null;
    }
}
