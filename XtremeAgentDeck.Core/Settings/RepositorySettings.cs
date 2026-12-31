using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// The Repositories section: what the Deck knows about each repository it starts work in, by folder. Instructions every
/// Autopilot session reads first, and how a new worktree is made ready. Never holds a secret.
/// </summary>
public sealed record RepositorySettings
{
    public const string Section = "repositories";

    /// <summary>Each repository, by its folder.</summary>
    public ImmutableList<RepositorySetup> Repositories { get; init; } = [];

    /// <summary>
    /// The repository a folder belongs to: the one whose folder is the folder or holds it (a worktree under the
    /// repository counts), the closest one when several do. Null when none does.
    /// </summary>
    public RepositorySetup? For(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        var wanted = Plain(folder);
        return Repositories
            .Where(r => r.Folder.Trim().Length > 0)
            .Select(r => (Repository: r, Folder: Plain(r.Folder)))
            .Where(r => wanted == r.Folder || wanted.StartsWith(r.Folder + "/", StringComparison.Ordinal))
            .OrderByDescending(r => r.Folder.Length)
            .Select(r => r.Repository)
            .FirstOrDefault();
    }

    /// <summary>The settings with one repository's replaced (or added), matched by its folder.</summary>
    public RepositorySettings With(RepositorySetup repository)
    {
        var at = Repositories.FindIndex(r => Plain(r.Folder) == Plain(repository.Folder));
        return this with { Repositories = at >= 0 ? Repositories.SetItem(at, repository) : Repositories.Add(repository) };
    }

    /// <summary>The settings without the repository in that folder.</summary>
    public RepositorySettings Without(string folder) =>
        this with { Repositories = Repositories.RemoveAll(r => Plain(r.Folder) == Plain(folder)) };

    /// <summary>A folder as compared: full, forward slashes, no slash at the end; any case on Windows.</summary>
    public static string Plain(string folder)
    {
        string full;
        try
        {
            full = Path.GetFullPath(folder.Trim());
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            full = folder.Trim();
        }

        var plain = full.Replace('\\', '/').TrimEnd('/');
        return OperatingSystem.IsWindows() ? plain.ToLowerInvariant() : plain;
    }
}

/// <summary>One repository's settings. Every field is optional: blank means what the Deck did before.</summary>
/// <param name="Folder">The repository's main checkout.</param>
public sealed record RepositorySetup(string Folder)
{
    /// <summary>The branch names the Deck makes start with this, unless a repository says otherwise.</summary>
    public const string DefaultBranchPrefix = "agent/";

    /// <summary>How many ports each worktree gets when the repository gives a first port and no count.</summary>
    public const int DefaultPortsPerWorktree = 10;

    /// <summary>
    /// A file in the repository, such as "docs/agent-rules.md", that every session the Autopilot starts there reads
    /// first and follows: the repository owner's rules for unattended work. Blank for none.
    /// </summary>
    public string InstructionsFile { get; init; } = "";

    /// <summary>The remote new work starts from; blank for the one git reports (the remote the default branch tracks).</summary>
    public string Remote { get; init; } = "";

    /// <summary>The branch new work starts from; blank for the remote's default branch.</summary>
    public string MainBranch { get; init; } = "";

    /// <summary>What new branch names start with, such as "agent/"; blank for <see cref="DefaultBranchPrefix"/>.</summary>
    public string BranchPrefix { get; init; } = "";

    /// <summary>Local files git ignores, copied from the main checkout into each new worktree: paths inside the repository.</summary>
    public ImmutableList<string> CopyFiles { get; init; } = [];

    /// <summary>Commands run in each new worktree, in order, such as a restore or a first build.</summary>
    public ImmutableList<string> SetupSteps { get; init; } = [];

    /// <summary>The first development port of the main checkout; 0 when worktrees get no ports of their own.</summary>
    public int FirstPort { get; init; }

    /// <summary>How many ports each worktree gets; 0 for <see cref="DefaultPortsPerWorktree"/>.</summary>
    public int PortsPerWorktree { get; init; }

    /// <summary>True when the repository has instructions for unattended sessions.</summary>
    [JsonIgnore]
    public bool HasInstructions => InstructionsFile.Trim().Length > 0;

    /// <summary>The prefix branch names get here.</summary>
    [JsonIgnore]
    public string Prefix => BranchPrefix.Trim() is { Length: > 0 } p ? p : DefaultBranchPrefix;

    /// <summary>How many ports each worktree gets.</summary>
    [JsonIgnore]
    public int PortCount => PortsPerWorktree > 0 ? Math.Min(PortsPerWorktree, 1000) : DefaultPortsPerWorktree;

    /// <summary>True when worktrees get development ports of their own.</summary>
    [JsonIgnore]
    public bool GivesPorts => FirstPort is > 0 and < 65535;

    /// <summary>A branch name the Deck made ("agent/…") with this repository's prefix instead; any other name stays.</summary>
    public string BranchName(string branch) =>
        branch.StartsWith(DefaultBranchPrefix, StringComparison.Ordinal) && Prefix != DefaultBranchPrefix
            ? Prefix + branch[DefaultBranchPrefix.Length..]
            : branch;
}
