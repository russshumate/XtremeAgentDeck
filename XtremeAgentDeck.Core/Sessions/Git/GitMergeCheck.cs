using System.Collections.Concurrent;

namespace XtremeAgentDeck.Core.Sessions.Git;

/// <summary>What git says about the work a session left behind: merged, uncommitted or not yet pushed.</summary>
public interface IMergeCheck
{
    /// <summary>True when <paramref name="branch"/>, in the repository that holds <paramref name="folder"/>, is merged.</summary>
    bool IsMerged(string folder, string branch);

    /// <summary>True when the working tree in <paramref name="folder"/> has changes nobody committed, new files included.</summary>
    bool HasUncommittedChanges(string folder) => false;

    /// <summary>True when <paramref name="branch"/> has commits its upstream branch doesn't have yet.</summary>
    bool HasUnpushedCommits(string folder, string branch) => false;
}

/// <summary>
/// Asks git, read-only, whether a branch is merged into the repository's main branch: either its
/// commits are all in main (locally or on origin), or its upstream branch is gone (deleted after a
/// pull request was merged, then pruned by a fetch). It also says whether a folder has uncommitted
/// changes and whether a branch is ahead of its upstream. Answers are cached per repository (and per
/// folder for changes), so many sessions in one repository cost a few git calls between refreshes.
/// Every command is read-only, and <c>git status</c> runs without optional locks so it never writes the index.
/// </summary>
public sealed class GitMergeCheck : IMergeCheck
{
    private static readonly string[] MainNames = ["main", "master", "trunk", "develop"];

    private readonly TimeProvider _time;
    private readonly TimeSpan _maxAge;
    private readonly Func<string, string[], string?> _git;
    private readonly ConcurrentDictionary<string, string?> _repoOfFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, Branches Branches)> _branches = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, bool Dirty)> _changes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One repository's branches that are merged, and those with commits not yet pushed.</summary>
    private sealed record Branches(IReadOnlySet<string> Merged, IReadOnlySet<string> Ahead);

    /// <param name="time">The clock that ages the cache.</param>
    /// <param name="maxAge">How long one repository's answer is kept.</param>
    /// <param name="git">Runs git in a folder and returns its output, or null when it fails. Defaults to the git on the PATH.</param>
    public GitMergeCheck(TimeProvider time, TimeSpan? maxAge = null, Func<string, string[], string?>? git = null)
    {
        _time = time;
        _maxAge = maxAge ?? TimeSpan.FromMinutes(2);
        _git = git ?? RunGit;
    }

    public bool IsMerged(string folder, string branch) =>
        BranchesOf(folder, branch)?.Merged.Contains(branch) == true;

    public bool HasUnpushedCommits(string folder, string branch) =>
        BranchesOf(folder, branch)?.Ahead.Contains(branch) == true;

    public bool HasUncommittedChanges(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return false;
        }

        var now = _time.GetUtcNow();
        if (!_changes.TryGetValue(folder, out var entry) || now - entry.At > _maxAge)
        {
            var status = _git(folder, ["--no-optional-locks", "status", "--porcelain", "--untracked-files=normal"]);
            entry = (now, status is not null && Lines(status).Any());
            _changes[folder] = entry;
        }

        return entry.Dirty;
    }

    /// <summary>The branches of the repository that holds the folder; null when it isn't in one.</summary>
    private Branches? BranchesOf(string folder, string branch)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(branch) || !Directory.Exists(folder))
        {
            return null;
        }

        // Worktrees of one repository share its git folder, and so share one cache entry.
        var repo = _repoOfFolder.GetOrAdd(folder, f =>
            _git(f, ["rev-parse", "--path-format=absolute", "--git-common-dir"])?.Trim() is { Length: > 0 } dir ? dir : null);
        if (repo is null)
        {
            return null;
        }

        var now = _time.GetUtcNow();
        if (!_branches.TryGetValue(repo, out var entry) || now - entry.At > _maxAge)
        {
            entry = (now, ReadBranches(folder));
            _branches[repo] = entry;
        }

        return entry.Branches;
    }

    /// <summary>
    /// The local branches that are merged (fully in a main branch, or with their upstream gone), and
    /// those ahead of their upstream.
    /// </summary>
    private Branches ReadBranches(string folder)
    {
        var merged = new HashSet<string>(StringComparer.Ordinal);
        var ahead = new HashSet<string>(StringComparer.Ordinal);
        var branches = _git(folder, ["for-each-ref", "--format=%(refname)\t%(upstream:track)", "refs/heads", "refs/remotes/origin"]);
        if (branches is null)
        {
            return new Branches(merged, ahead);
        }

        var refs = Lines(branches).Select(l => l.Split('\t')).ToList();
        var mains = refs
            .Select(r => r[0])
            .Where(r => MainNames.Any(m => r == $"refs/heads/{m}" || r == $"refs/remotes/origin/{m}"))
            .ToList();

        foreach (var main in mains)
        {
            var into = _git(folder, ["for-each-ref", $"--merged={main}", "--format=%(refname:short)", "refs/heads"]);
            if (into is not null)
            {
                merged.UnionWith(Lines(into));
            }
        }

        foreach (var r in refs)
        {
            if (!r[0].StartsWith("refs/heads/", StringComparison.Ordinal) || r.Length < 2)
            {
                continue;
            }

            var name = r[0]["refs/heads/".Length..];
            if (r[1].Contains("gone", StringComparison.Ordinal))
            {
                merged.Add(name);
            }
            else if (r[1].Contains("ahead", StringComparison.Ordinal))
            {
                ahead.Add(name);
            }
        }

        // A main branch is never "merged" work.
        merged.ExceptWith(MainNames);
        return new Branches(merged, ahead);
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Runs a read-only git command; null when git is missing, fails or takes too long.</summary>
    private static string? RunGit(string folder, string[] args) =>
        GitRunner.Run(folder, args) is { Succeeded: true } result ? result.Output : null;
}
