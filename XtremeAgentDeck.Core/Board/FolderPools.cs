using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// The pool a session's folder name puts it in. Built in, with nothing to set: a folder or worktree named
/// <c>auto-3</c>, <c>long-1</c> or <c>start-2</c> counts in that pool, and holds that numbered slot of it. Then the
/// Limits' folder patterns: a session whose working folder or worktree is named, say, "bot-nightly" can count against
/// the Auto pool by the pattern "bot-*", though the Autopilot didn't start it. They come after the Shelf and the
/// Autopilot's own trigger, and before Start (<see cref="AgentSlots.PoolOf"/>).
/// </summary>
public static class FolderPools
{
    private static readonly System.Text.RegularExpressions.Regex NumberedName = new(
        "^(auto|long|start)-([0-9]+)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// The pool and slot a built-in folder name asks for: <c>auto-3</c> is Auto slot 3, <c>LONG-1</c> Long slot 1. The
    /// folder's own name is tried first, then its worktree's (<see cref="NamesOf"/>). Null when neither is named so;
    /// the slot is 0 when the number is too big to read.
    /// </summary>
    public static (SlotPool Pool, int Slot)? Numbered(string? folder)
    {
        foreach (var name in NamesOf(folder))
        {
            var match = NumberedName.Match(name);
            if (match.Success)
            {
                var pool = match.Groups[1].Value.ToUpperInvariant() switch
                {
                    "AUTO" => SlotPool.Auto,
                    "LONG" => SlotPool.Long,
                    _ => SlotPool.Start,
                };
                return (pool, int.TryParse(match.Groups[2].Value, out var slot) ? slot : 0);
            }
        }

        return null;
    }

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

    /// <summary>
    /// The pool the folder's name puts a session in: the built-in names first (<see cref="Numbered"/>), then Auto's
    /// patterns, then Long's; null when none match.
    /// </summary>
    public static SlotPool? PoolFor(string? folder, LimitSettings limits) => Numbered(folder)?.Pool ?? PatternPool(folder, limits);

    /// <summary>The pool the Limits' patterns put the folder in: Auto's first, then Long's; null when none match.</summary>
    private static SlotPool? PatternPool(string? folder, LimitSettings limits)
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

    /// <summary>
    /// The cards with the pool their folder's name puts them in marked, and the slot a built-in name asks for, so
    /// <see cref="AgentSlots.PoolOf"/> and <see cref="AgentSlots.Assign"/> see them.
    /// </summary>
    public static ImmutableList<SessionCard> Mark(IEnumerable<SessionCard> cards, LimitSettings? limits)
    {
        var settings = limits ?? new LimitSettings();
        return [.. cards.Select(c =>
        {
            var numbered = Numbered(c.Folder);
            var pool = numbered?.Pool ?? PatternPool(c.Folder, settings);
            var slot = numbered?.Slot ?? 0;
            return pool == c.FolderPool && slot == c.FolderSlot ? c : c with { FolderPool = pool, FolderSlot = slot };
        })];
    }
}
