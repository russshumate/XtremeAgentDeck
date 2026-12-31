using System.Diagnostics;
using System.Text;
using System.Text.Json;
using XtremeAgentDeck.Core.Sessions.Git;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Sessions;

/// <summary>Where new work starts: a remote's branch, as git reports it unless the repository's settings say.</summary>
/// <param name="Remote">The remote; null for a repository with none.</param>
/// <param name="Branch">The branch; null when neither the settings nor git name one.</param>
public sealed record StartPoint(string? Remote, string? Branch)
{
    /// <summary>
    /// The remote and branch new work in the repository starts from. Each comes from the repository's settings when
    /// they name it; else from git: the remote the default branch tracks, and that remote's default branch.
    /// </summary>
    public static StartPoint Of(string root, RepositorySetup? setup)
    {
        var remote = setup?.Remote.Trim() is { Length: > 0 } r ? r : null;
        var branch = setup?.MainBranch.Trim() is { Length: > 0 } b ? b : null;
        var remotes = Lines(GitRunner.Run(root, ["remote"]));
        if (remote is null && remotes.Count > 0)
        {
            // Each local branch with the remote and branch it tracks.
            var tracking = Lines(GitRunner.Run(root, ["for-each-ref", "--format=%(refname:short)%09%(upstream:remotename)%09%(upstream:short)", "refs/heads"]))
                .Select(l => l.Split('\t'))
                .Where(p => p.Length == 3 && p[1].Length > 0)
                .Select(p => (Local: p[0], Remote: p[1], Upstream: p[2]))
                .ToList();
            var configured = GitRunner.Run(root, ["config", "--get", "init.defaultBranch"]) is { Succeeded: true } c ? c.Output.Trim() : null;
            var names = new[] { branch, configured, "main", "master" }.Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal);
            var main = names.Select(n => tracking.FirstOrDefault(t => t.Local == n)).FirstOrDefault(t => t.Local is not null);
            if (main.Local is not null)
            {
                remote = main.Remote;
                branch ??= main.Upstream.StartsWith(main.Remote + "/", StringComparison.Ordinal) ? main.Upstream[(main.Remote.Length + 1)..] : null;
            }
            else
            {
                remote = remotes.Count == 1 ? remotes[0] : tracking.FirstOrDefault().Remote ?? remotes[0];
            }
        }

        if (remote is not null && branch is null)
        {
            branch = DefaultBranchOf(root, remote);
        }

        return new StartPoint(remote, branch);
    }

    /// <summary>The remote's default branch, as last fetched; null when git doesn't know it.</summary>
    public static string? DefaultBranchOf(string root, string remote)
    {
        if (GitRunner.Run(root, ["symbolic-ref", "--quiet", "--short", $"refs/remotes/{remote}/HEAD"]) is { Succeeded: true } head
            && head.Output.Trim() is { } name && name.StartsWith(remote + "/", StringComparison.Ordinal))
        {
            return name[(remote.Length + 1)..];
        }

        return new[] { "main", "master" }.FirstOrDefault(b => GitRunner.Run(root, ["rev-parse", "--verify", "--quiet", $"refs/remotes/{remote}/{b}"]) is { Succeeded: true });
    }

    internal static List<string> Lines(GitResult? result) =>
        result is { Succeeded: true } ? [.. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)] : [];
}

/// <summary>Development ports of a worktree's own, so several worktrees of one repository can run at once.</summary>
/// <param name="First">The first port.</param>
/// <param name="Count">How many, from the first on.</param>
public sealed record WorktreePorts(int First, int Count)
{
    /// <summary>The environment variable setup steps read the first port from.</summary>
    public const string PortVariable = "WORKTREE_PORT";

    /// <summary>The environment variable with every port, separated by commas.</summary>
    public const string PortsVariable = "WORKTREE_PORTS";

    private static readonly object Gate = new();

    public int Last => First + Count - 1;

    /// <summary>"5110–5119", or "5110" for one.</summary>
    public string Text => Count == 1 ? $"{First}" : $"{First}\u2013{Last}";

    public IEnumerable<int> All => Enumerable.Range(First, Count);

    /// <summary>
    /// The ports for a new worktree: the lowest block no other worktree of the repository holds. Block 0 is the main
    /// checkout's, from the repository's first port. Blocks are kept in the repository's git folder, which git never
    /// tracks, and a block whose worktree is gone is free again. Null when the repository gives no ports.
    /// </summary>
    public static WorktreePorts? Assign(string root, string folder, RepositorySetup? setup)
    {
        if (setup is not { GivesPorts: true } || GitFolder(root) is not { } git)
        {
            return null;
        }

        var file = Path.Combine(git, "worktree-ports.json");
        lock (Gate)
        {
            Dictionary<string, int> blocks;
            try
            {
                blocks = File.Exists(file) ? JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file)) ?? [] : [];
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                blocks = [];
            }

            var key = Path.GetFullPath(folder);
            foreach (var gone in blocks.Keys.Where(k => !Directory.Exists(k) && k != key).ToList())
            {
                blocks.Remove(gone);
            }

            if (!blocks.TryGetValue(key, out var block))
            {
                var taken = blocks.Values.ToHashSet();
                block = Enumerable.Range(1, int.MaxValue - 1).First(n => !taken.Contains(n));
                blocks[key] = block;
            }

            var first = setup.FirstPort + block * setup.PortCount;
            if (first + setup.PortCount - 1 > 65535)
            {
                return null;
            }

            try
            {
                File.WriteAllText(file, JsonSerializer.Serialize(blocks, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // The ports still hold for this start; the next one may pick the same block, and says so by its ports.
            }

            return new WorktreePorts(first, setup.PortCount);
        }
    }

    /// <summary>The repository's own git folder, shared by its worktrees.</summary>
    private static string? GitFolder(string root) =>
        GitRunner.Run(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"]) is { Succeeded: true } common
            ? Path.GetFullPath(common.Output.Trim())
            : null;
}

/// <summary>How making a worktree ready went.</summary>
/// <param name="Problems">What went wrong, one line each; empty when everything did what it should.</param>
/// <param name="Log">The setup log, kept in the worktree's own git folder; blank when nothing was logged.</param>
public sealed record SetupOutcome(IReadOnlyList<string> Problems, string Log)
{
    public bool Succeeded => Problems.Count == 0;
}

/// <summary>Makes a new worktree ready to work in: the local files git doesn't hold, then the repository's setup steps.</summary>
public static class WorktreeSetup
{
    /// <summary>How long one setup step may run.</summary>
    public static TimeSpan StepTimeout { get; set; } = TimeSpan.FromMinutes(20);

    /// <summary>Copies the repository's listed local files from the main checkout into the worktree; problems, one line each.</summary>
    public static IReadOnlyList<string> CopyFiles(string root, string folder, RepositorySetup setup, StringBuilder? log = null)
    {
        var problems = new List<string>();
        foreach (var entry in setup.CopyFiles.Select(f => f.Trim()).Where(f => f.Length > 0))
        {
            var relative = entry.Replace('\\', '/').TrimStart('/');
            if (Path.IsPathRooted(entry) || relative.Split('/').Contains(".."))
            {
                problems.Add($"{entry} isn't a path inside the repository, so it wasn't copied.");
                continue;
            }

            var from = Path.Combine(root, relative);
            var to = Path.Combine(folder, relative);
            try
            {
                if (File.Exists(from))
                {
                    if (File.Exists(to))
                    {
                        log?.AppendLine($"{relative} is already in the worktree (git has it): left as it is.");
                        continue;
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(from, to);
                    log?.AppendLine($"Copied {relative}.");
                }
                else if (Directory.Exists(from))
                {
                    var count = CopyFolder(from, to);
                    log?.AppendLine($"Copied {relative} ({count} files).");
                }
                else
                {
                    problems.Add($"{relative} isn't in the main checkout, so it wasn't copied.");
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                problems.Add($"Couldn't copy {relative}: {e.Message}");
            }
        }

        return problems;
    }

    private static int CopyFolder(string from, string to)
    {
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Runs the repository's setup steps in the worktree, in order, each through the system's shell with the worktree's
    /// ports in <see cref="WorktreePorts.PortVariable"/> and <see cref="WorktreePorts.PortsVariable"/>. Stops at the first
    /// that fails: the rest most likely need it.
    /// </summary>
    public static IReadOnlyList<string> RunSteps(string folder, RepositorySetup setup, WorktreePorts? ports, Action<string>? progress = null, StringBuilder? log = null)
    {
        var steps = setup.SetupSteps.Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            progress?.Invoke($"Setting up the worktree: step {i + 1} of {steps.Count}, {step}");
            log?.AppendLine($"$ {step}");
            var (exit, output) = Run(folder, step, ports);
            log?.Append(output);
            if (exit != 0)
            {
                var last = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault();
                var why = exit == -1 ? $"took longer than {StepTimeout.TotalMinutes:0} minutes" : $"exited with {exit}";
                log?.AppendLine($"Step {i + 1} {why}.");
                return [$"Setup step {i + 1} of {steps.Count} ({step}) {why}{(last is { Length: > 0 } ? $": {Short(last)}" : ".")}"];
            }
        }

        return [];
    }

    private static string Short(string line) => line.Length > 160 ? line[..157] + "..." : line;

    /// <summary>Runs one command line in the folder; the exit code (-1 when it timed out) and what it printed.</summary>
    private static (int Exit, string Output) Run(string folder, string command, WorktreePorts? ports)
    {
        ProcessStartInfo info;
        if (OperatingSystem.IsWindows())
        {
            // /s keeps the command line as it is, quotes and all, inside the outer pair.
            info = new ProcessStartInfo("cmd.exe", $"/d /s /c \"{command}\"");
        }
        else
        {
            info = new ProcessStartInfo("/bin/sh");
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(command);
        }

        info.WorkingDirectory = folder;
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        info.RedirectStandardInput = true;
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (ports is not null)
        {
            info.Environment[WorktreePorts.PortVariable] = ports.First.ToString(System.Globalization.CultureInfo.InvariantCulture);
            info.Environment[WorktreePorts.PortsVariable] = string.Join(",", ports.All);
        }

        try
        {
            using var process = Process.Start(info);
            if (process is null)
            {
                return (-2, "The shell didn't start.\n");
            }

            process.StandardInput.Close();
            var output = new StringBuilder();
            var gate = new object();
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) { lock (gate) { output.AppendLine(e.Data); } } };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) { lock (gate) { output.AppendLine(e.Data); } } };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(StepTimeout))
            {
                try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return (-1, output.ToString());
            }

            process.WaitForExit();
            lock (gate)
            {
                return (process.ExitCode, output.ToString());
            }
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return (-2, $"Couldn't run it: {e.Message}\n");
        }
    }

    /// <summary>Keeps the setup log in the worktree's own git folder, which git never tracks and removes with the worktree.</summary>
    public static string Keep(string folder, string text)
    {
        if (text.Length == 0 || GitRunner.Run(folder, ["rev-parse", "--absolute-git-dir"]) is not { Succeeded: true } git)
        {
            return "";
        }

        try
        {
            var path = Path.Combine(git.Output.Trim(), "setup.log");
            File.WriteAllText(path, text);
            return Path.GetFullPath(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }
}
