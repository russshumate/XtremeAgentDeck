using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Sessions.Git;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Core.Sessions;

/// <summary>What to start: a task for an agent, in a repository, on a branch of its own.</summary>
/// <param name="Repository">A folder in the repository.</param>
/// <param name="Task">What the agent should do; it becomes the session's first prompt.</param>
/// <param name="Branch">The branch to create; blank for one named after the task.</param>
public sealed record NewSessionRequest(string Repository, string Task, string? Branch = null)
{
    /// <summary>What to do when the branch already exists.</summary>
    public BranchUse Use { get; init; } = BranchUse.Ask;

    /// <summary>True when the agent may only read: it can't change files until you say go ahead (a summary first).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>
    /// A file, as a path inside the repository, that must be in the new worktree for the agent to start, such as the
    /// repository's instructions for unattended work. When it is missing, nothing starts and no worktree is left behind.
    /// </summary>
    public string? RequiredFile { get; init; }

    /// <summary>Told how setting up the new worktree goes, one line at a time, while it does.</summary>
    public Action<string>? OnProgress { get; init; }
}

/// <summary>What to do when a new session's branch already exists.</summary>
public enum BranchUse
{
    /// <summary>Start nothing, and say the branch exists, so you can choose.</summary>
    Ask,

    /// <summary>Start on the existing branch: in its worktree when it has one, else in a new worktree for it.</summary>
    Existing,

    /// <summary>Make a second branch with a free name ("-2", "-3"…).</summary>
    NewName,
}

/// <summary>A branch that is already there for a piece of work.</summary>
/// <param name="Name">The branch name, without "origin/".</param>
/// <param name="IsRemoteOnly">True when only the remote has it, such as a branch a teammate pushed.</param>
/// <param name="Folder">The worktree it is checked out in, when it is.</param>
public sealed record ExistingBranch(string Name, bool IsRemoteOnly, string? Folder)
{
    /// <summary>One line about it, for the form.</summary>
    public string Text => IsRemoteOnly ? $"{Name} (on origin)" : Folder is { Length: > 0 } f ? $"{Name} (in {f})" : Name;
}

/// <summary>How starting a session went.</summary>
/// <param name="Succeeded">True when the worktree was made and the agent started.</param>
/// <param name="Message">One line for the user: where it started, or what went wrong.</param>
/// <param name="Folder">The new worktree, when one was made.</param>
/// <param name="Branch">The new branch, when one was made.</param>
public sealed record NewSessionResult(bool Succeeded, string Message, string? Folder = null, string? Branch = null)
{
    /// <summary>The branch that already exists, when that is why nothing started.</summary>
    public string? ExistingBranch { get; init; }

    /// <summary>What went wrong while the worktree was made ready, one line each; the work started all the same.</summary>
    public ImmutableList<string> Warnings { get; init; } = [];

    /// <summary>The worktree's own development ports, when the repository gives them.</summary>
    public WorktreePorts? Ports { get; init; }

    /// <summary>True when the worktree was made for this start, so it is new and needs setting up.</summary>
    public bool IsNewWorktree { get; init; }

    public static NewSessionResult Failed(string message) => new(false, message);
}

/// <summary>Starts new agent sessions.</summary>
public interface ISessionStarter
{
    /// <summary>False where sessions can't be started (a browser or a phone, until they can ask the host).</summary>
    bool IsSupported { get; }

    ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct);
}

/// <summary>Starts an agent in a folder.</summary>
public interface IAgentLauncher
{
    /// <summary>Starts the agent in <paramref name="folder"/> with <paramref name="prompt"/> as its first prompt; null on success, else why not.</summary>
    string? Launch(string folder, string prompt);

    /// <summary>Starts the agent; with <paramref name="readOnly"/>, in a mode where it reads and plans but changes nothing.</summary>
    string? Launch(string folder, string prompt, bool readOnly) => Launch(folder, prompt);
}

/// <summary>Makes a branch and a git worktree for it.</summary>
public static partial class Worktrees
{
    private const int MaxSlug = 40;

    /// <summary>A branch name for a task: "agent/" and its first words, such as "agent/add-a-cart-page".</summary>
    public static string BranchFor(string task)
    {
        var words = NotSlug().Replace(task.ToLowerInvariant(), " ")
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Take(8);
        var slug = new StringBuilder();
        foreach (var word in words)
        {
            if (slug.Length > 0 && slug.Length + 1 + word.Length > MaxSlug)
            {
                break;
            }

            slug.Append(slug.Length > 0 ? "-" : "").Append(word.Length > MaxSlug ? word[..MaxSlug] : word);
        }

        return "agent/" + (slug.Length > 0 ? slug.ToString() : "task");
    }

    /// <summary>True when git would accept the name as a new branch.</summary>
    public static bool IsValidBranch(string branch) =>
        !string.IsNullOrWhiteSpace(branch) && ValidBranch().IsMatch(branch) && !branch.Contains("..", StringComparison.Ordinal)
        && !branch.EndsWith('/') && !branch.EndsWith(".lock", StringComparison.Ordinal) && !branch.Contains("//", StringComparison.Ordinal);

    /// <summary>
    /// Creates <paramref name="branch"/> with a worktree for it under ".claude/worktrees" in the repository, where
    /// Claude Code keeps its own worktrees. It starts from the latest main branch: the remote is fetched first, and
    /// the branch starts from the remote's main branch (<see cref="StartPoint.Of"/>). When the fetch fails it starts
    /// from what was fetched last, and the result says so; a repository with no remote starts from its current
    /// commit. When the branch already exists (here or on the remote) nothing is made unless <paramref name="newName"/>
    /// asks for the first free "-2", "-3"… variant: the result names the existing branch instead, so you can choose.
    /// </summary>
    public static NewSessionResult Create(string repository, string branch, bool newName = false, RepositorySetup? setup = null)
    {
        if (RootOf(repository) is not { } root)
        {
            return Unreachable(repository);
        }

        var start = StartPoint.Of(root, setup);
        bool Taken(string name) => BranchExists(root, name) || (start.Remote is { } remote && RemoteBranchExists(root, name, remote));
        if (!newName && Taken(branch))
        {
            return NewSessionResult.Failed($"The branch {branch} already exists. Start on it, or ask for a new branch.") with { ExistingBranch = branch };
        }

        var (from, warning) = Latest(root, start);
        var name = branch;
        for (var n = 2; Taken(name) || Directory.Exists(FolderFor(root, name)); n++)
        {
            name = $"{branch}-{n}";
        }

        var folder = FolderFor(root, name);
        // No tracking: the new branch is the work's own, not a copy of main to push back to it.
        var add = GitRunner.Run(root, ["worktree", "add", "--no-track", "-b", name, folder, .. from is null ? Array.Empty<string>() : [from]], TimeSpan.FromSeconds(120));
        var made = from is null ? "" : $" from {from.Replace("refs/remotes/", "").Replace("refs/heads/", "")}";
        return add is { Succeeded: true }
            ? new NewSessionResult(true, $"Created {name}{made} in {folder}", folder, name)
            {
                IsNewWorktree = true,
                Warnings = warning is null ? [] : [warning],
            }
            : NewSessionResult.Failed($"Couldn't create the worktree: {Why(add)}");
    }

    /// <summary>
    /// Fetches the start point's branch and says where new work starts: the remote's branch, as fetched. When the fetch
    /// fails, what was fetched last, with a warning; null (the current commit) for a repository with no remote.
    /// </summary>
    private static (string? From, string? Warning) Latest(string root, StartPoint start)
    {
        if (start.Remote is not { } remote)
        {
            return (start.Branch is { } local && BranchExists(root, local) ? $"refs/heads/{local}" : null, null);
        }

        string[] args = start.Branch is { } b ? ["fetch", "--quiet", remote, b] : ["fetch", "--quiet", remote];
        var fetch = GitRunner.Run(root, args, TimeSpan.FromSeconds(90));
        var branch = start.Branch ?? StartPoint.DefaultBranchOf(root, remote);
        var fetched = branch is not null && RemoteBranchExists(root, branch, remote) ? $"refs/remotes/{remote}/{branch}" : null;
        string? warning = null;
        if (fetch is not { Succeeded: true })
        {
            warning = fetched is null
                ? $"Couldn't fetch {remote} ({Why(fetch)}), so the work starts from the main checkout's current commit."
                : $"Couldn't fetch {remote} ({Why(fetch)}), so the work starts from {remote}/{branch} as last fetched.";
        }
        else if (fetched is null)
        {
            warning = $"{remote} has no branch {branch ?? "to start from"}, so the work starts from the main checkout's current commit.";
        }

        return (fetched, warning);
    }

    /// <summary>
    /// Starts on a branch that already exists: in the worktree that has it checked out, or in a new worktree
    /// for it. A branch only on origin (a teammate's, say) gets a local branch that tracks it.
    /// </summary>
    public static NewSessionResult Attach(string repository, string branch)
    {
        if (RootOf(repository) is not { } root)
        {
            return Unreachable(repository);
        }

        if (CheckedOut(root).TryGetValue(branch, out var existing))
        {
            return new NewSessionResult(true, $"Using {branch} in {existing}", existing, branch);
        }

        var folder = FolderFor(root, branch);
        for (var n = 2; Directory.Exists(folder); n++)
        {
            folder = FolderFor(root, branch) + $"-{n}";
        }

        string[] args;
        if (BranchExists(root, branch))
        {
            args = ["worktree", "add", folder, branch];
        }
        else if (RemoteBranchExists(root, branch))
        {
            args = ["worktree", "add", "--track", "-b", branch, folder, $"origin/{branch}"];
        }
        else
        {
            return NewSessionResult.Failed($"There is no branch {branch} here or on origin.");
        }

        var add = GitRunner.Run(root, args, TimeSpan.FromSeconds(60));
        return add is { Succeeded: true }
            ? new NewSessionResult(true, $"Checked out {branch} in {folder}", folder, branch) { IsNewWorktree = true }
            : NewSessionResult.Failed($"Couldn't check out {branch}: {Why(add)}");
    }

    /// <summary>
    /// The branches already there for a ticket: local and on origin, named after its key
    /// ("agent/shop-41-…", "SHOP-41"), with the worktree each is checked out in. Read-only.
    /// </summary>
    public static IReadOnlyList<ExistingBranch> FindFor(string repository, string key)
    {
        if (string.IsNullOrWhiteSpace(key) || RootOf(repository) is not { } root)
        {
            return [];
        }

        var refs = GitRunner.Run(root, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes/origin"]);
        if (refs is not { Succeeded: true })
        {
            return [];
        }

        var local = new List<string>();
        var remote = new List<string>();
        foreach (var line in refs.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("refs/heads/", StringComparison.Ordinal))
            {
                local.Add(line["refs/heads/".Length..]);
            }
            else if (line.StartsWith("refs/remotes/origin/", StringComparison.Ordinal) && line != "refs/remotes/origin/HEAD")
            {
                remote.Add(line["refs/remotes/origin/".Length..]);
            }
        }

        var checkedOut = CheckedOut(root);
        return local.Concat(remote.Except(local, StringComparer.Ordinal))
            .Where(b => Board.TicketLinks.BranchNames(b, key))
            .Select(b => new ExistingBranch(b, !local.Contains(b, StringComparer.Ordinal), checkedOut.GetValueOrDefault(b)))
            .ToList();
    }

    /// <summary>True when the file, a path inside the worktree, is there; a path that leads outside it never is.</summary>
    public static bool HasFile(string folder, string relative)
    {
        var root = Path.GetFullPath(folder);
        var full = Path.GetFullPath(Path.Combine(root, relative.Trim().TrimStart('/', '\\')));
        var inside = full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return inside && File.Exists(full);
    }

    /// <summary>Removes a worktree made for a start that didn't happen, and its branch; true when it went.</summary>
    public static bool Remove(string repository, string folder, string branch)
    {
        if (RootOf(repository) is not { } root)
        {
            return false;
        }

        var removed = GitRunner.Run(root, ["worktree", "remove", "--force", folder], TimeSpan.FromSeconds(60)) is { Succeeded: true };
        if (removed)
        {
            GitRunner.Run(root, ["branch", "-D", branch], TimeSpan.FromSeconds(20));
        }

        return removed;
    }

    /// <summary>The main checkout of the repository that holds the folder; null when it isn't in one.</summary>
    public static string? RootOf(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository) || !Directory.Exists(repository))
        {
            return null;
        }

        var top = GitRunner.Run(repository, ["rev-parse", "--show-toplevel"]);
        if (top is not { Succeeded: true })
        {
            return null;
        }

        // A worktree's own top level is the worktree; new work starts from the main checkout.
        var common = GitRunner.Run(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"]);
        var root = common is { Succeeded: true } && Path.GetFileName(common.Output.Trim().TrimEnd('/', '\\')) == ".git"
            ? Path.GetDirectoryName(common.Output.Trim().TrimEnd('/', '\\'))!
            : top.Output.Trim();
        return Path.GetFullPath(root);
    }

    /// <summary>Why a repository can't be used, in words.</summary>
    private static NewSessionResult Unreachable(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository) || !Directory.Exists(repository))
        {
            return NewSessionResult.Failed($"The folder {repository} doesn't exist.");
        }

        return GitRunner.Run(repository, ["--version"]) is null
            ? NewSessionResult.Failed("Git isn't available on this machine.")
            : NewSessionResult.Failed($"{repository} isn't in a git repository.");
    }

    /// <summary>Each branch checked out in a worktree of the repository, and where.</summary>
    private static Dictionary<string, string> CheckedOut(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (GitRunner.Run(root, ["worktree", "list", "--porcelain"]) is not { Succeeded: true } list)
        {
            return result;
        }

        string? folder = null;
        foreach (var line in list.Output.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("worktree ", StringComparison.Ordinal))
            {
                folder = Path.GetFullPath(line["worktree ".Length..]);
            }
            else if (line.StartsWith("branch refs/heads/", StringComparison.Ordinal) && folder is not null)
            {
                result[line["branch refs/heads/".Length..]] = folder;
            }
        }

        return result;
    }

    private static string Why(GitResult? result) =>
        result?.Error.Trim() is { Length: > 0 } error ? error.Split('\n')[^1].Trim() : "git timed out";

    /// <summary>The worktree folder for a branch: the branch's last part, under ".claude/worktrees".</summary>
    public static string FolderFor(string root, string branch) =>
        Path.Combine(root, ".claude", "worktrees", NotSlug().Replace(branch.Split('/')[^1], "-"));

    private static bool BranchExists(string root, string branch) =>
        GitRunner.Run(root, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]) is { Succeeded: true };

    private static bool RemoteBranchExists(string root, string branch, string remote = "origin") =>
        GitRunner.Run(root, ["rev-parse", "--verify", "--quiet", $"refs/remotes/{remote}/{branch}"]) is { Succeeded: true };

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]*$")]
    private static partial Regex ValidBranch();
}

/// <summary>Starts a session: makes its branch and worktree, then starts the agent there.</summary>
public sealed class SessionStarter(IAgentLauncher launcher, bool isSupported = true, ISettingsStore? settings = null) : ISessionStarter
{
    public bool IsSupported => isSupported;

    public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct) =>
        new(Task.Run(async () => Start(request, await SetupOf(request.Repository, ct)), ct));

    /// <summary>The settings of the repository the work starts in; null when it has none.</summary>
    private async Task<RepositorySetup?> SetupOf(string repository, CancellationToken ct) =>
        settings is null || string.IsNullOrWhiteSpace(repository)
            ? null
            : (await settings.LoadAsync(RepositorySettings.Section, new RepositorySettings(), ct)).For(Worktrees.RootOf(repository.Trim()) ?? repository.Trim());

    private NewSessionResult Start(NewSessionRequest request, RepositorySetup? setup)
    {
        if (!IsSupported)
        {
            return NewSessionResult.Failed("Sessions are started on the desktop that runs the agents.");
        }

        if (string.IsNullOrWhiteSpace(request.Repository))
        {
            return NewSessionResult.Failed("Pick a repository.");
        }

        if (string.IsNullOrWhiteSpace(request.Task))
        {
            return NewSessionResult.Failed("Describe the task.");
        }

        var branch = string.IsNullOrWhiteSpace(request.Branch) ? Worktrees.BranchFor(request.Task) : request.Branch.Trim();
        if (request.Use != BranchUse.Existing && setup is not null)
        {
            // A name the Deck made gets the repository's own prefix; an existing branch keeps its name.
            branch = setup.BranchName(branch);
        }

        if (!Worktrees.IsValidBranch(branch))
        {
            return NewSessionResult.Failed($"\u201C{branch}\u201D isn't a valid branch name.");
        }

        request.OnProgress?.Invoke("Making the worktree");
        var made = request.Use == BranchUse.Existing
            ? Worktrees.Attach(request.Repository.Trim(), branch)
            : Worktrees.Create(request.Repository.Trim(), branch, newName: request.Use == BranchUse.NewName, setup);
        if (!made.Succeeded)
        {
            return made;
        }

        var folder = made.Folder!;
        var root = Worktrees.RootOf(folder) ?? request.Repository.Trim();
        var log = new StringBuilder();
        var warnings = made.Warnings;
        foreach (var warning in warnings)
        {
            log.AppendLine(warning);
        }

        if (made.IsNewWorktree && setup is not null)
        {
            warnings = warnings.AddRange(WorktreeSetup.CopyFiles(root, folder, setup, log));
        }

        if (request.RequiredFile is { Length: > 0 } required && !Worktrees.HasFile(folder, required))
        {
            // Nothing happened in it yet, so a worktree made for this start goes again.
            var removed = made.IsNewWorktree && request.Use != BranchUse.Existing && Worktrees.Remove(root, folder, made.Branch!);
            return NewSessionResult.Failed($"{required} isn't in {(removed ? "the new worktree" : folder)}, so the agent didn't start. "
                + "It holds the repository's rules for unattended work: commit it to the repository, or change the repository's instructions file in Settings.");
        }

        WorktreePorts? ports = null;
        if (made.IsNewWorktree && setup is not null)
        {
            ports = WorktreePorts.Assign(root, folder, setup);
            if (ports is not null)
            {
                log.AppendLine($"Development ports: {ports.Text}.");
            }

            // A failed step leaves the worktree as it is: nothing is lost, and the agent can pick it up from there.
            warnings = warnings.AddRange(WorktreeSetup.RunSteps(folder, setup, ports, request.OnProgress, log));
        }

        var logFile = WorktreeSetup.Keep(folder, log.ToString());
        if (!warnings.IsEmpty && logFile.Length > 0)
        {
            warnings = warnings.Add($"The setup log is {logFile}.");
        }

        made = made with { Warnings = warnings, Ports = ports };
        request.OnProgress?.Invoke("Starting the agent");
        var prompt = PromptWith(request.Task.Trim(), ports, warnings);

        // The worktree stays even if the agent won't start, so nothing is lost; say where it is.
        var setupNote = warnings.IsEmpty ? "" : $" Setup: {warnings[0]}";
        return launcher.Launch(folder, prompt, request.ReadOnly) is { } error
            ? made with { Succeeded = false, Message = $"Created {made.Branch} in {folder}, but the agent didn't start: {error}" }
            : made with { Message = $"Started on {made.Branch} in {folder}.{setupNote}" };
    }

    /// <summary>
    /// The agent's first prompt: the task, then what it needs to know about its worktree, when there is anything: its
    /// own ports, and what went wrong while it was set up.
    /// </summary>
    public static string PromptWith(string task, WorktreePorts? ports, IReadOnlyList<string> warnings)
    {
        var notes = new List<string>();
        if (ports is not null)
        {
            notes.Add($"This worktree's own development ports are {ports.Text} ({WorktreePorts.PortVariable} and {WorktreePorts.PortsVariable} hold them in its setup steps): "
                + "use them when you run the app, so it can run next to other worktrees.");
        }

        if (warnings.Count > 0)
        {
            notes.Add("Setting up this worktree didn't fully work: " + string.Join(" ", warnings) + " Fix or work around that first, and say so in your report.");
        }

        return notes.Count == 0 ? task : $"{task}\n\nAbout this worktree: {string.Join(" ", notes)}";
    }
}

/// <summary>
/// Starts Claude Code in a window of its own. On Windows the agent gets its own console window;
/// on macOS it opens in Terminal; on Linux in the system's terminal emulator.
/// </summary>
public sealed class ClaudeCodeLauncher(string command = "claude") : IAgentLauncher
{
    public string? Launch(string folder, string prompt) => Launch(folder, prompt, resume: null);

    /// <summary>Starts the agent; read-only starts it in Claude Code's plan mode, where it reads and plans but edits nothing.</summary>
    public string? Launch(string folder, string prompt, bool readOnly)
    {
        if (!readOnly)
        {
            return Launch(folder, prompt, resume: null);
        }

        try
        {
            using var process = Process.Start(StartInfo(folder, prompt, resume: null, options: ReadOnlyOptions));
            return process is null ? "the process didn't start" : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"couldn't run {command} ({e.Message})";
        }
    }

    /// <summary>Claude Code's plan mode: it reads and plans, and asks before it changes anything.</summary>
    public static IReadOnlyList<string> ReadOnlyOptions { get; } = ["--permission-mode", "plan"];

    /// <summary>Starts the agent; with <paramref name="resume"/>, it picks that session up again with the prompt as your next message.</summary>
    public string? Launch(string folder, string prompt, string? resume)
    {
        try
        {
            using var process = Process.Start(StartInfo(folder, prompt, resume));
            return process is null ? "the process didn't start" : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"couldn't run {command} ({e.Message})";
        }
    }

    /// <summary>Opens a session again in a terminal, ready to type, with no new prompt.</summary>
    public string? Resume(string folder, string sessionId)
    {
        try
        {
            using var process = Process.Start(StartInfo(folder, null, sessionId));
            return process is null ? "the terminal didn't start" : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return $"couldn't run {command} ({e.Message})";
        }
    }

    /// <summary>
    /// How the agent is started on this system. The prompt is passed as one argument, never through a shell's
    /// parsing; with no prompt, the agent waits for you to type.
    /// </summary>
    public ProcessStartInfo StartInfo(string folder, string? prompt, string? resume = null, IReadOnlyList<string>? options = null)
    {
        var resumeArgs = (options ?? []).Concat(resume is null ? [] : new[] { "--resume", resume }).ToArray();
        if (OperatingSystem.IsMacOS())
        {
            // Terminal runs a shell line, so quote every part of it.
            var line = $"cd {ShellQuote(folder)} && {ShellQuote(command)} {string.Concat(resumeArgs.Select(a => ShellQuote(a) + " "))}{(prompt is null ? "" : ShellQuote(prompt))}".TrimEnd();
            var script = $"tell application \"Terminal\" to do script \"{line.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
            var mac = new ProcessStartInfo("osascript") { UseShellExecute = false };
            mac.ArgumentList.Add("-e");
            mac.ArgumentList.Add(script);
            mac.ArgumentList.Add("-e");
            mac.ArgumentList.Add("tell application \"Terminal\" to activate");
            return mac;
        }

        if (OperatingSystem.IsLinux())
        {
            var linux = new ProcessStartInfo("x-terminal-emulator") { UseShellExecute = false, WorkingDirectory = folder };
            linux.ArgumentList.Add("-e");
            linux.ArgumentList.Add(command);
            foreach (var arg in resumeArgs)
            {
                linux.ArgumentList.Add(arg);
            }

            if (prompt is not null)
            {
                linux.ArgumentList.Add(prompt);
            }

            return linux;
        }

        // Windows: started through the shell, a console program always gets a console window of its own.
        // An .exe parses its own command line, so the prompt only needs the standard quoting; a .cmd
        // goes through cmd, which mustn't see a stray quote.
        var program = FindOnPath(command) ?? command;
        var viaCmd = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        var before = string.Concat(resumeArgs.Select(a => WindowsQuote(a) + " "));
        var last = prompt is null ? "" : WindowsQuote(viaCmd ? ForCmd(prompt) : prompt);
        return new ProcessStartInfo(program, (before + last).TrimEnd())
        {
            UseShellExecute = true,
            WorkingDirectory = folder,
        };
    }

    /// <summary>A prompt cmd can carry: no double quotes, and one line (cmd ends the command at a line break).</summary>
    public static string ForCmd(string prompt) =>
        string.Join("  ", prompt.Replace('"', '\'').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>Finds a program on the PATH, preferring an .exe; null when it isn't there.</summary>
    public static string? FindOnPath(string command)
    {
        if (Path.IsPathRooted(command))
        {
            return File.Exists(command) ? command : null;
        }

        var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var ext in new[] { ".exe", ".cmd", ".bat", "" })
        {
            foreach (var dir in dirs)
            {
                var candidate = Path.Combine(dir.Trim('"'), command + ext);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    /// <summary>Quotes one argument the way Windows programs split their command line.</summary>
    public static string WindowsQuote(string arg)
    {
        var quoted = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }

            // Backslashes before a quote are doubled, and the quote is escaped.
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }

        // Backslashes before the closing quote are doubled too.
        return quoted.Append('\\', backslashes * 2).Append('"').ToString();
    }

    /// <summary>Quotes text for a POSIX shell: in single quotes, with each single quote closed, escaped and reopened.</summary>
    public static string ShellQuote(string text) => "'" + text.Replace("'", "'\\''") + "'";
}
