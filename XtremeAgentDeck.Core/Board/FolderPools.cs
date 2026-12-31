using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The Limits' folder patterns: a session whose working folder or worktree is named, say, "auto-1" can count against
/// the Auto pool by the pattern "auto-*", though the Autopilot didn't start it. They come after the Shelf and the
/// Autopilot's own trigger, and before Start (<see cref="AgentSlots.PoolOf"/>).
/// </summary>
public static class FolderPools
{
    /// <summary>The patterns typed in a box: split on commas, semicolons and new lines, trimmed, blanks and repeats dropped.</summary>
    public static ImmutableList<string> Parse(string? text) =>
        [.. (text ?? "").Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('/', '\\').Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>The patterns as saved: "auto-*, bot-*".</summary>
    public static string Tidy(string? text) => string.Join(", ", Parse(text));

    /// <summary>True when the name matches the pattern, case ignored; <c>*</c> stands for any run of characters, even none.</summary>
    public static bool Matches(string pattern, string name)
    {
        if (pattern.Length == 0 || name.Length == 0)
        {
            return false;
        }

        // Greedy match with back-tracking to the last star: linear enough for folder names.
        int p = 0, n = 0, star = -1, mark = 0;
        while (n < name.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(name[n]))
            {
                p++;
                n++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = n;
            }
            else if (star >= 0)
            {
                p = star + 1;
                n = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }

    /// <summary>
    /// The names a folder goes by for the patterns: its own name, and the name of the worktree it is in (the folder
    /// right under a "worktrees" folder), when that differs.
    /// </summary>
    public static ImmutableList<string> NamesOf(string? folder)
    {
        var parts = (folder ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return [];
        }

        var names = ImmutableList.Create(parts[^1]);
        var at = Array.FindLastIndex(parts, p => p.Equals("worktrees", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < parts.Length && !parts[at + 1].Equals(parts[^1], StringComparison.OrdinalIgnoreCase))
        {
            names = names.Add(parts[at + 1]);
        }

        return names;
    }

    /// <summary>The pool the folder's name puts a session in: Auto's patterns first, then Long's; null when none match.</summary>
    public static SlotPool? PoolFor(string? folder, LimitSettings limits)
    {
        if (limits.AutoFolders.Length == 0 && limits.LongFolders.Length == 0)
        {
            return null;
        }

        var names = NamesOf(folder);
        bool Any(string patterns) => Parse(patterns).Any(p => names.Any(n => Matches(p, n)));
        return Any(limits.AutoFolders) ? SlotPool.Auto : Any(limits.LongFolders) ? SlotPool.Long : null;
    }

    /// <summary>The patterns in words, after the limits' saved message: " Folders named auto-* count as Auto." Blank when none are set.</summary>
    public static string SavedText(LimitSettings limits)
    {
        var parts = new List<string>();
        if (limits.AutoFolders.Length > 0)
        {
            parts.Add($"{limits.AutoFolders} count as Auto");
        }

        if (limits.LongFolders.Length > 0)
        {
            parts.Add($"{limits.LongFolders} count as Long");
        }

        return parts.Count == 0 ? "" : $" Folders named {string.Join("; ", parts)}.";
    }

    /// <summary>The cards with the pool their folder's name puts them in marked, so <see cref="AgentSlots.PoolOf"/> sees it.</summary>
    public static ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards, LimitSettings? limits)
    {
        var settings = limits ?? new LimitSettings();
        return [.. cards.Select(c => PoolFor(c.Folder, settings) is var pool && pool == c.FolderPool ? c : c with { FolderPool = pool })];
    }
}
