using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>A worktree made for a session, and whether it can go.</summary>
/// <param name="Path">Its folder.</param>
/// <param name="Repository">The main checkout it belongs to.</param>
/// <param name="Branch">The branch checked out in it.</param>
/// <param name="SizeBytes">How much room it takes, -1 when not measured.</param>
/// <param name="Created">When it was made.</param>
/// <param name="IsMerged">True when its branch is merged into the main branch.</param>
/// <param name="HasChanges">True when it has uncommitted changes: it is never cleaned up then.</param>
public sealed record WorktreeInfo(string Path, string Repository, string Branch, long SizeBytes, DateTimeOffset Created, bool IsMerged, bool HasChanges)
{
    /// <summary>True when the session that worked in it was archived.</summary>
    public bool IsArchived { get; init; }

    /// <summary>True when a session's process still runs in it: it is never cleaned up then, merged or not.</summary>
    public bool IsRunning { get; init; }

    /// <summary>The title of the session that worked in it, when one is known.</summary>
    public string Session { get; init; } = "";

    /// <summary>True when its branch has commits that are on no remote: work that exists only here.</summary>
    public bool HasUnpushed { get; init; }

    /// <summary>Why it holds unfinished work, when it does; blank when it doesn't.</summary>
    [JsonIgnore]
    public string UnfinishedText =>
        HasChanges ? "it has uncommitted changes"
        : !IsMerged && HasUnpushed ? "its branch has commits that aren't merged or pushed"
        : "";

    /// <summary>True when it can be removed: merged or archived, nothing uncommitted, and no session running in it.</summary>
    [JsonIgnore]
    public bool CanClean => !HasChanges && !IsRunning && (IsMerged || IsArchived);

    /// <summary>Why it stays, or why it may go.</summary>
    [JsonIgnore]
    public string StateText =>
        HasChanges ? "Has uncommitted changes: kept"
        : IsRunning ? "Its session is still running: kept"
        : IsMerged ? "Merged: can go"
        : IsArchived ? "Session archived: can go"
        : "Work not merged yet: kept";

    [JsonIgnore]
    public string SizeText => SizeBytes < 0 ? "?" : Housekeeping.Size(SizeBytes);

    [JsonIgnore]
    public string Name => System.IO.Path.GetFileName(Path.TrimEnd('/', '\\'));

    /// <summary>"agent/shop-41 · 410 MB · made 6 days ago · Show delivery dates".</summary>
    [JsonIgnore]
    public string DetailText
    {
        get
        {
            var days = (int)(DateTimeOffset.UtcNow - Created).TotalDays;
            var age = days switch { < 1 => "made today", 1 => "made yesterday", _ => $"made {days} days ago" };
            return string.Join(" · ", new[] { Branch, SizeText, age, Session }.Where(p => p.Length > 0));
        }
    }
}

/// <summary>What the housekeeping found: the worktrees, the free disk space, and any warning.</summary>
public sealed record HousekeepingReport(ImmutableList<WorktreeInfo> Worktrees, long FreeBytes, DateTimeOffset At)
{
    public static HousekeepingReport Empty { get; } = new([], -1, DateTimeOffset.MinValue);

    /// <summary>Warnings, such as low disk space or too many agents; empty when all is well.</summary>
    public ImmutableList<string> Warnings { get; init; } = [];

    [JsonIgnore]
    public bool HasWarnings => !Warnings.IsEmpty;

    [JsonIgnore]
    public string WarningsText => string.Join("\n", Warnings);

    [JsonIgnore]
    public int CanCleanCount => Worktrees.Count(w => w.CanClean);

    /// <summary>"6 worktrees, 2.4 GB; 3 can be cleaned up (900 MB). 42 GB free."</summary>
    [JsonIgnore]
    public string SummaryText => At == DateTimeOffset.MinValue
        ? "Not looked yet."
        : $"{Worktrees.Count} worktree{(Worktrees.Count == 1 ? "" : "s")}, {Housekeeping.Size(Worktrees.Where(w => w.SizeBytes > 0).Sum(w => w.SizeBytes))}; "
          + $"{CanCleanCount} can be cleaned up ({Housekeeping.Size(Worktrees.Where(w => w.CanClean && w.SizeBytes > 0).Sum(w => w.SizeBytes))})."
          + (FreeBytes >= 0 ? $" {Housekeeping.Size(FreeBytes)} free." : "");
}

/// <summary>The Housekeeping section of the host's settings.</summary>
public sealed record HousekeepingSettings
{
    public const string Section = "housekeeping";

    /// <summary>Warn when the disk with the worktrees has less free space than this, in gigabytes.</summary>
    public int MinFreeGb { get; init; } = 10;

    /// <summary>Clean up merged worktrees on their own after this many days; 0 to never (the default).</summary>
    public int AutoCleanMergedAfterDays { get; init; }

    /// <summary>
    /// True when archiving a card archives its session in Claude Desktop too, and putting it back puts it back there,
    /// through the helper session (see <see cref="Sessions.ClaudeCode.DesktopHelperState"/>). Off by default.
    /// </summary>
    public bool ArchiveInDesktop { get; init; }
}

/// <summary>Finds the worktrees made for sessions, measures them, and removes the ones that may go.</summary>
public interface IWorktreeKeeper
{
    /// <summary>Every worktree under ".claude/worktrees" in these repositories.</summary>
    IReadOnlyList<WorktreeInfo> Scan(IEnumerable<string> repositories);

    /// <summary>Free space on the disk that holds a folder, in bytes; -1 when unknown.</summary>
    long FreeBytes(string folder);

    /// <summary>Removes a worktree, never one with uncommitted changes. Null on success, else why not.</summary>
    string? Remove(WorktreeInfo worktree);
}

/// <summary>How full one pool of agent slots is.</summary>
/// <param name="Pool">The pool.</param>
/// <param name="Running">The sessions holding a slot in it, those over its size included.</param>
/// <param name="Max">Its size.</param>
public sealed record PoolUse(Board.SlotPool Pool, int Running, int Max);

/// <summary>Housekeeping for worktrees, disk space and running agents.</summary>
public static class Housekeeping
{
    /// <summary>A size as people read it: "900 MB", "2.4 GB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024L * 1024 => $"{Math.Max(0, bytes / 1024)} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024 * 1024)} MB",
        _ => (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture) + " GB",
    };

    /// <summary>The warnings for what was found: low disk space, more agents in a pool than its size allows.</summary>
    public static ImmutableList<string> Warnings(long freeBytes, HousekeepingSettings settings, IEnumerable<PoolUse> pools)
    {
        var warnings = ImmutableList.CreateBuilder<string>();
        if (freeBytes >= 0 && freeBytes < settings.MinFreeGb * 1024L * 1024 * 1024)
        {
            warnings.Add($"Low disk space: {Size(freeBytes)} free, under the {settings.MinFreeGb} GB you set. Clean up worktrees, or free some room.");
        }

        foreach (var use in pools.Where(p => p.Running > p.Max))
        {
            warnings.Add(use.Pool switch
            {
                Board.SlotPool.Auto => $"{use.Running} Autopilot sessions are running, more than the {use.Max} Auto slots you allow. New Autopilot work waits for a free slot until fewer run.",
                Board.SlotPool.Long => $"{use.Running} long-lasting sessions are at work, more than the {use.Max} Long slots you allow.",
                _ => $"{use.Running} sessions you started are running, more than the {use.Max} Start slots you allow. New work you start waits for a free slot until fewer run.",
            });
        }

        return warnings.ToImmutable();
    }
}

/// <summary>The real worktrees, read and removed with git.</summary>
public sealed class GitWorktreeKeeper : IWorktreeKeeper
{
    public IReadOnlyList<WorktreeInfo> Scan(IEnumerable<string> repositories)
    {
        var found = new List<WorktreeInfo>();
        foreach (var repository in repositories.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            if (GitRunner.Run(repository, ["worktree", "list", "--porcelain"]) is not { Succeeded: true } list)
            {
                continue;
            }

            var main = MainBranch(repository);
            var merged = main is null ? [] : Branches(repository, ["branch", "--merged", main, "--format=%(refname:short)"]);
            string? folder = null;
            foreach (var line in list.Output.Split('\n', StringSplitOptions.TrimEntries))
            {
                if (line.StartsWith("worktree ", StringComparison.Ordinal))
                {
                    folder = System.IO.Path.GetFullPath(line["worktree ".Length..]);
                }
                else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal) && folder is not null && IsSessionWorktree(folder))
                {
                    var branch = line["branch refs/heads/".Length..];
                    var changes = GitRunner.Run(folder, ["status", "--porcelain"]) is { Succeeded: true } status && status.Output.Trim().Length > 0;
                    var unpushed = GitRunner.Run(folder, ["rev-list", "--count", "HEAD", "--not", "--remotes"]) is { Succeeded: true } count
                        && int.TryParse(count.Output.Trim(), out var n) && n > 0;
                    found.Add(new WorktreeInfo(folder, repository, branch, SizeOf(folder), new DateTimeOffset(Directory.GetCreationTimeUtc(folder), TimeSpan.Zero),
                        merged.Contains(branch), changes) { HasUnpushed = unpushed });
                    folder = null;
                }
            }
        }

        return found;
    }

    public long FreeBytes(string folder)
    {
        try
        {
            return new DriveInfo(System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(folder))!).AvailableFreeSpace;
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }

    public string? Remove(WorktreeInfo worktree)
    {
        if (!IsSessionWorktree(worktree.Path))
        {
            return "It isn't a worktree made for a session.";
        }

        // Checked again now: something may have changed since it was listed.
        if (GitRunner.Run(worktree.Path, ["status", "--porcelain"]) is not { Succeeded: true } status || status.Output.Trim().Length > 0)
        {
            return "It has uncommitted changes, so it stays.";
        }

        // Never forced: git refuses a worktree with changes or one that is locked, and so does this.
        var removed = GitRunner.Run(worktree.Repository, ["worktree", "remove", worktree.Path], TimeSpan.FromMinutes(2));
        return removed is { Succeeded: true } ? null : $"git didn't remove it: {removed?.Error.Trim().Split('\n')[^1] ?? "it timed out"}";
    }

    /// <summary>True for a folder under a repository's ".claude/worktrees", where sessions get their worktrees.</summary>
    public static bool IsSessionWorktree(string folder)
    {
        var parts = System.IO.Path.GetFullPath(folder).Replace('\\', '/').TrimEnd('/').Split('/');
        return parts.Length >= 3 && parts[^2] == "worktrees" && parts[^3] == ".claude";
    }

    private static string? MainBranch(string repository)
    {
        foreach (var name in new[] { "main", "master" })
        {
            if (GitRunner.Run(repository, ["rev-parse", "--verify", "--quiet", $"refs/heads/{name}"]) is { Succeeded: true })
            {
                return name;
            }
        }

        return null;
    }

    private static HashSet<string> Branches(string repository, string[] args) =>
        GitRunner.Run(repository, args) is { Succeeded: true } result
            ? [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(b => b.TrimStart('*', '+', ' '))]
            : [];

    /// <summary>The folder's size, its files added up; -1 when it couldn't be read.</summary>
    private static long SizeOf(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Sum(f => f.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return -1;
        }
    }
}

/// <summary>Made-up worktrees for the sample host.</summary>
public sealed class SampleWorktreeKeeper(TimeProvider time) : IWorktreeKeeper
{
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);

    public IReadOnlyList<WorktreeInfo> Scan(IEnumerable<string> repositories)
    {
        var now = time.GetUtcNow();
        WorktreeInfo Tree(string name, string branch, int mb, int days, bool merged, bool changes) =>
            new($"~/code/agent-deck/.claude/worktrees/{name}", "~/code/agent-deck", branch, mb * 1024L * 1024, now.AddDays(-days), merged, changes) { HasUnpushed = !merged };
        return
        [
            .. new[]
            {
                Tree("deck-33-card-reuse", "agent/deck-33-card-reuse", 410, 6, merged: true, changes: false),
                Tree("deck-35-scopes", "agent/deck-35-scopes", 380, 4, merged: true, changes: false),
                Tree("deck-26-ticket-to-work", "agent/deck-26-ticket-to-work", 450, 2, merged: false, changes: false),
                Tree("deck-21-settings", "agent/deck-21-settings", 520, 1, merged: false, changes: true),
                Tree("deck-12-feed-panel", "agent/deck-12-feed-panel", 470, 1, merged: false, changes: true),
            }.Where(w => !_removed.Contains(w.Path)),
        ];
    }

    public long FreeBytes(string folder) => 42L * 1024 * 1024 * 1024;

    public string? Remove(WorktreeInfo worktree)
    {
        if (worktree.HasChanges)
        {
            return "It has uncommitted changes, so it stays.";
        }

        _removed.Add(worktree.Path);
        return null;
    }
}
