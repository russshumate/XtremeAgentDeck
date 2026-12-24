using System.Collections.Concurrent;
using System.Diagnostics;

namespace XtremeAgentDeck.Core.Sessions.Git;

/// <summary>Says whether a session's branch has already been merged.</summary>
public interface IMergeCheck
{
    /// <summary>True when <paramref name="branch"/>, in the repository that holds <paramref name="folder"/>, is merged.</summary>
    bool IsMerged(string folder, string branch);
}

/// <summary>
/// Asks git, read-only, whether a branch is merged into the repository's main branch: either its
/// commits are all in main (locally or on origin), or its upstream branch is gone (deleted after a
/// pull request was merged, then pruned by a fetch). Answers are cached per repository, so many
/// sessions in one repository cost a few git calls between refreshes.
/// </summary>
public sealed class GitMergeCheck : IMergeCheck
{
    private static readonly string[] MainNames = ["main", "master", "trunk", "develop"];

    private readonly TimeProvider _time;
    private readonly TimeSpan _maxAge;
    private readonly Func<string, string[], string?> _git;
    private readonly ConcurrentDictionary<string, string?> _repoOfFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, IReadOnlySet<string> Merged)> _merged = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="time">The clock that ages the cache.</param>
    /// <param name="maxAge">How long one repository's answer is kept.</param>
    /// <param name="git">Runs git in a folder and returns its output, or null when it fails. Defaults to the git on the PATH.</param>
    public GitMergeCheck(TimeProvider time, TimeSpan? maxAge = null, Func<string, string[], string?>? git = null)
    {
        _time = time;
        _maxAge = maxAge ?? TimeSpan.FromMinutes(2);
        _git = git ?? RunGit;
    }

    public bool IsMerged(string folder, string branch)
    {
        if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(branch) || !Directory.Exists(folder))
        {
            return false;
        }

        // Worktrees of one repository share its git folder, and so share one cache entry.
        var repo = _repoOfFolder.GetOrAdd(folder, f =>
            _git(f, ["rev-parse", "--path-format=absolute", "--git-common-dir"])?.Trim() is { Length: > 0 } dir ? dir : null);
        if (repo is null)
        {
            return false;
        }

        var now = _time.GetUtcNow();
        if (!_merged.TryGetValue(repo, out var entry) || now - entry.At > _maxAge)
        {
            entry = (now, ReadMerged(folder));
            _merged[repo] = entry;
        }

        return entry.Merged.Contains(branch);
    }

    /// <summary>The local branches that are merged: fully in a main branch, or with their upstream gone.</summary>
    private IReadOnlySet<string> ReadMerged(string folder)
    {
        var merged = new HashSet<string>(StringComparer.Ordinal);
        var branches = _git(folder, ["for-each-ref", "--format=%(refname)\t%(upstream:track)", "refs/heads", "refs/remotes/origin"]);
        if (branches is null)
        {
            return merged;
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
            if (r[0].StartsWith("refs/heads/", StringComparison.Ordinal) && r.Length > 1 && r[1].Contains("gone", StringComparison.Ordinal))
            {
                merged.Add(r[0]["refs/heads/".Length..]);
            }
        }

        // A main branch is never "merged" work.
        merged.ExceptWith(MainNames);
        return merged;
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Runs a read-only git command; null when git is missing, fails or takes too long.</summary>
    private static string? RunGit(string folder, string[] args)
    {
        try
        {
            var info = new ProcessStartInfo("git")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            info.ArgumentList.Add("-C");
            info.ArgumentList.Add(folder);
            foreach (var a in args)
            {
                info.ArgumentList.Add(a);
            }

            // Never take git's optional locks: the board only looks.
            info.Environment["GIT_OPTIONAL_LOCKS"] = "0";

            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return null;
            }

            return process.ExitCode == 0 ? output.Result : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
