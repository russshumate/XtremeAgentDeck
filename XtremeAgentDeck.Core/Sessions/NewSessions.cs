using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using XtremeAgentDeck.Core.Sessions.Git;

namespace XtremeAgentDeck.Core.Sessions;

/// <summary>What to start: a task for an agent, in a repository, on a branch of its own.</summary>
/// <param name="Repository">A folder in the repository.</param>
/// <param name="Task">What the agent should do; it becomes the session's first prompt.</param>
/// <param name="Branch">The branch to create; blank for one named after the task.</param>
public sealed record NewSessionRequest(string Repository, string Task, string? Branch = null);

/// <summary>How starting a session went.</summary>
/// <param name="Succeeded">True when the worktree was made and the agent started.</param>
/// <param name="Message">One line for the user: where it started, or what went wrong.</param>
/// <param name="Folder">The new worktree, when one was made.</param>
/// <param name="Branch">The new branch, when one was made.</param>
public sealed record NewSessionResult(bool Succeeded, string Message, string? Folder = null, string? Branch = null)
{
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
    /// Creates <paramref name="branch"/> (or the first free "-2", "-3"… variant) from the repository's
    /// current commit, with a worktree for it under ".claude/worktrees" in the repository, where Claude
    /// Code keeps its own worktrees.
    /// </summary>
    public static NewSessionResult Create(string repository, string branch)
    {
        if (!Directory.Exists(repository))
        {
            return NewSessionResult.Failed($"The folder {repository} doesn't exist.");
        }

        var top = GitRunner.Run(repository, ["rev-parse", "--show-toplevel"]);
        if (top is null)
        {
            return NewSessionResult.Failed("Git isn't available on this machine.");
        }

        if (!top.Succeeded)
        {
            return NewSessionResult.Failed($"{repository} isn't in a git repository.");
        }

        // A worktree's own top level is the worktree; new work starts from the main checkout.
        var common = GitRunner.Run(repository, ["rev-parse", "--path-format=absolute", "--git-common-dir"]);
        var root = common is { Succeeded: true } && Path.GetFileName(common.Output.Trim().TrimEnd('/', '\\')) == ".git"
            ? Path.GetDirectoryName(common.Output.Trim().TrimEnd('/', '\\'))!
            : top.Output.Trim();
        root = Path.GetFullPath(root);

        var name = branch;
        for (var n = 2; BranchExists(root, name) || Directory.Exists(FolderFor(root, name)); n++)
        {
            name = $"{branch}-{n}";
        }

        var folder = FolderFor(root, name);
        var add = GitRunner.Run(root, ["worktree", "add", "-b", name, folder], TimeSpan.FromSeconds(60));
        if (add is not { Succeeded: true })
        {
            var why = add?.Error.Trim() is { Length: > 0 } error ? error.Split('\n')[^1].Trim() : "git timed out";
            return NewSessionResult.Failed($"Couldn't create the worktree: {why}");
        }

        return new NewSessionResult(true, $"Created {name} in {folder}", folder, name);
    }

    /// <summary>The worktree folder for a branch: the branch's last part, under ".claude/worktrees".</summary>
    public static string FolderFor(string root, string branch) =>
        Path.Combine(root, ".claude", "worktrees", NotSlug().Replace(branch.Split('/')[^1], "-"));

    private static bool BranchExists(string root, string branch) =>
        GitRunner.Run(root, ["rev-parse", "--verify", "--quiet", $"refs/heads/{branch}"]) is { Succeeded: true };

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotSlug();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/-]*$")]
    private static partial Regex ValidBranch();
}

/// <summary>Starts a session: makes its branch and worktree, then starts the agent there.</summary>
public sealed class SessionStarter(IAgentLauncher launcher, bool isSupported = true) : ISessionStarter
{
    public bool IsSupported => isSupported;

    public ValueTask<NewSessionResult> StartAsync(NewSessionRequest request, CancellationToken ct) =>
        new(Task.Run(() => Start(request), ct));

    private NewSessionResult Start(NewSessionRequest request)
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
        if (!Worktrees.IsValidBranch(branch))
        {
            return NewSessionResult.Failed($"\u201C{branch}\u201D isn't a valid branch name.");
        }

        var made = Worktrees.Create(request.Repository.Trim(), branch);
        if (!made.Succeeded)
        {
            return made;
        }

        // The worktree stays even if the agent won't start, so nothing is lost; say where it is.
        return launcher.Launch(made.Folder!, request.Task.Trim()) is { } error
            ? made with { Succeeded = false, Message = $"Created {made.Branch} in {made.Folder}, but the agent didn't start: {error}" }
            : made with { Message = $"Started on {made.Branch} in {made.Folder}" };
    }
}

/// <summary>
/// Starts Claude Code in a window of its own. On Windows the agent gets its own console window;
/// on macOS it opens in Terminal; on Linux in the system's terminal emulator.
/// </summary>
public sealed class ClaudeCodeLauncher(string command = "claude") : IAgentLauncher
{
    public string? Launch(string folder, string prompt) => Launch(folder, prompt, resume: null);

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

    /// <summary>How the agent is started on this system. The prompt is passed as one argument, never through a shell's parsing.</summary>
    public ProcessStartInfo StartInfo(string folder, string prompt, string? resume = null)
    {
        var resumeArgs = resume is null ? [] : new[] { "--resume", resume };
        if (OperatingSystem.IsMacOS())
        {
            // Terminal runs a shell line, so quote every part of it.
            var line = $"cd {ShellQuote(folder)} && {ShellQuote(command)} {string.Concat(resumeArgs.Select(a => ShellQuote(a) + " "))}{ShellQuote(prompt)}";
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

            linux.ArgumentList.Add(prompt);
            return linux;
        }

        // Windows: started through the shell, a console program always gets a console window of its own.
        // An .exe parses its own command line, so the prompt only needs the standard quoting; a .cmd
        // goes through cmd, which mustn't see a stray quote.
        var program = FindOnPath(command) ?? command;
        var viaCmd = program.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);
        var before = string.Concat(resumeArgs.Select(a => WindowsQuote(a) + " "));
        return new ProcessStartInfo(program, before + WindowsQuote(viaCmd ? ForCmd(prompt) : prompt))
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
