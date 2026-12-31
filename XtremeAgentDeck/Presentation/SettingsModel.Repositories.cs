using System.Collections.Immutable;
using XtremeAgentDeck.Core.Board;
using XtremeAgentDeck.Core.Sessions.ClaudeCode;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Presentation;

/// <summary>A repository in the Settings list: its folder, and what is set for it in a few words.</summary>
public sealed record RepositoryRow(string Folder, string Summary)
{
    /// <summary>What a screen reader says for its Edit button.</summary>
    public string EditName => $"Edit the settings of {Folder}";
}

public partial record SettingsModel
{
    // ── Repositories: instructions for unattended work, and how a new worktree is made ready ──

    /// <summary>The repositories the Deck knows: those with settings, the board's and the scopes'.</summary>
    public IListState<RepositoryRow> RepositoryRows => ListState.Async(this, LoadRepositoryRows);

    /// <summary>The repository being edited: its main checkout.</summary>
    public IState<string> RepoFolder => State<string>.Value(this, () => "");

    public IState<string> RepoInstructions => State<string>.Value(this, () => "");

    public IState<string> RepoRemote => State<string>.Value(this, () => "");

    public IState<string> RepoMainBranch => State<string>.Value(this, () => "");

    public IState<string> RepoBranchPrefix => State<string>.Value(this, () => "");

    /// <summary>The local files to copy into each new worktree, one per line.</summary>
    public IState<string> RepoCopyFiles => State<string>.Value(this, () => "");

    /// <summary>The setup steps, one command per line.</summary>
    public IState<string> RepoSetupSteps => State<string>.Value(this, () => "");

    public IState<string> RepoFirstPort => State<string>.Value(this, () => "");

    public IState<string> RepoPortsPerWorktree => State<string>.Value(this, () => "");

    public IState<string> RepositoryMessage => State<string>.Value(this, () => "");

    /// <summary>The form in a few words, as it will be saved: "C:\code\shop: Instructions: docs/agent-rules.md · 2 setup steps".</summary>
    public IFeed<string> RepoPreview => Feed.Combine(RepoFolder, RepoInstructions, RepoSetupSteps, RepoCopyFiles, RepoFirstPort, RepoPortsPerWorktree)
        .Select(f => string.IsNullOrWhiteSpace(f.Item1)
            ? "Pick a repository above, or enter its folder."
            : $"{f.Item1.Trim()}: " + SummaryOf(new RepositorySetup(f.Item1.Trim())
            {
                InstructionsFile = (f.Item2 ?? "").Trim(),
                SetupSteps = Lines(f.Item3),
                CopyFiles = Lines(f.Item4),
                FirstPort = int.TryParse(f.Item5, out var first) ? first : 0,
                PortsPerWorktree = int.TryParse(f.Item6, out var per) ? per : 0,
            }));

    /// <summary>Fills the form with a repository's settings, or blank ones for a repository with none yet.</summary>
    public async ValueTask EditRepository(string folder, CancellationToken ct)
    {
        var saved = (await LoadRepositoriesAsync(ct)).For(folder) is { } found && RepositorySettings.Plain(found.Folder) == RepositorySettings.Plain(folder)
            ? found
            : new RepositorySetup(folder);
        await RepoFolder.UpdateAsync(_ => folder, ct);
        await RepoInstructions.UpdateAsync(_ => saved.InstructionsFile, ct);
        await RepoRemote.UpdateAsync(_ => saved.Remote, ct);
        await RepoMainBranch.UpdateAsync(_ => saved.MainBranch, ct);
        await RepoBranchPrefix.UpdateAsync(_ => saved.BranchPrefix, ct);
        await RepoCopyFiles.UpdateAsync(_ => string.Join("\n", saved.CopyFiles), ct);
        await RepoSetupSteps.UpdateAsync(_ => string.Join("\n", saved.SetupSteps), ct);
        await RepoFirstPort.UpdateAsync(_ => saved.FirstPort > 0 ? $"{saved.FirstPort}" : "", ct);
        await RepoPortsPerWorktree.UpdateAsync(_ => saved.PortsPerWorktree > 0 ? $"{saved.PortsPerWorktree}" : "", ct);
        await RepositoryMessage.UpdateAsync(_ => "", ct);
    }

    /// <summary>Saves the repository in the form, keeping every other repository's settings.</summary>
    public async ValueTask SaveRepository(CancellationToken ct)
    {
        var folder = (await RepoFolder ?? "").Trim();
        if (folder.Length == 0)
        {
            await RepositoryMessage.UpdateAsync(_ => "Enter the repository's folder: its main checkout.", ct);
            return;
        }

        if (!TryPort(await RepoFirstPort, 65535, out var firstPort) || !TryPort(await RepoPortsPerWorktree, 1000, out var perWorktree))
        {
            await RepositoryMessage.UpdateAsync(_ => "Write ports as whole numbers, such as 5100 and 10, or leave them blank.", ct);
            return;
        }

        var instructions = (await RepoInstructions ?? "").Trim();
        if (Path.IsPathRooted(instructions) || instructions.Replace('\\', '/').Split('/').Contains(".."))
        {
            await RepositoryMessage.UpdateAsync(_ => "The instructions file is a path inside the repository, such as docs/agent-rules.md.", ct);
            return;
        }

        var setup = new RepositorySetup(folder)
        {
            InstructionsFile = instructions,
            Remote = (await RepoRemote ?? "").Trim(),
            MainBranch = (await RepoMainBranch ?? "").Trim(),
            BranchPrefix = (await RepoBranchPrefix ?? "").Trim(),
            CopyFiles = Lines(await RepoCopyFiles),
            SetupSteps = Lines(await RepoSetupSteps),
            FirstPort = firstPort,
            PortsPerWorktree = perWorktree,
        };
        await Settings.SaveAsync(RepositorySettings.Section, (await LoadRepositoriesAsync(ct)).With(setup), ct);
        await RepositoryRows.UpdateAsync(_ => [], ct);
        var rows = await LoadRepositoryRows(ct);
        await RepositoryRows.UpdateAsync(_ => rows, ct);
        var missing = instructions.Length > 0 && Directory.Exists(folder) && !File.Exists(Path.Combine(folder, instructions))
            ? $" {instructions} isn't in {folder} yet: until it is committed there, the Autopilot starts nothing in this repository."
            : "";
        await RepositoryMessage.UpdateAsync(_ => $"Saved. New worktrees and Autopilot sessions in {folder} use these settings.{missing}", ct);
    }

    /// <summary>Forgets the settings of the repository in the form.</summary>
    public async ValueTask RemoveRepository(CancellationToken ct)
    {
        var folder = (await RepoFolder ?? "").Trim();
        if (folder.Length == 0)
        {
            return;
        }

        await Settings.SaveAsync(RepositorySettings.Section, (await LoadRepositoriesAsync(ct)).Without(folder), ct);
        var rows = await LoadRepositoryRows(ct);
        await RepositoryRows.UpdateAsync(_ => rows, ct);
        await EditRepository(folder, ct);
        await RepositoryMessage.UpdateAsync(_ => $"Removed. {folder} works as it did before: no instructions and no setup.", ct);
    }

    private ValueTask<RepositorySettings> LoadRepositoriesAsync(CancellationToken ct) =>
        Settings.LoadAsync(RepositorySettings.Section, new RepositorySettings(), ct);

    private async ValueTask<IImmutableList<RepositoryRow>> LoadRepositoryRows(CancellationToken ct)
    {
        var saved = await LoadRepositoriesAsync(ct);
        var scopes = await Scopes.LoadAsync(ct);
        var known = saved.Repositories.Select(r => r.Folder)
            .Concat((Runtime.Engine?.Cards ?? []).Where(c => c.Folder.Length > 0).OrderByDescending(c => c.LastActivity).Select(c => SessionRules.RepositoryOf(c.Folder)))
            .Concat(scopes.Scopes.SelectMany(s => s.Repositories).Select(BoardScope.Expand))
            .Where(f => !string.IsNullOrWhiteSpace(f))
            .DistinctBy(RepositorySettings.Plain)
            .Take(20);
        return known.Select(f => new RepositoryRow(f, SummaryOf(saved.For(f) is { } s && RepositorySettings.Plain(s.Folder) == RepositorySettings.Plain(f) ? s : null)))
            .ToImmutableList();
    }

    /// <summary>"Instructions: docs/agent-rules.md · 2 setup steps · ports from 5100", or "Nothing set".</summary>
    public static string SummaryOf(RepositorySetup? setup)
    {
        if (setup is null)
        {
            return "Nothing set: new worktrees start from the latest main, with no setup.";
        }

        var parts = new List<string>();
        if (setup.HasInstructions)
        {
            parts.Add($"Instructions: {setup.InstructionsFile}");
        }

        if (setup.CopyFiles.Count > 0)
        {
            parts.Add(setup.CopyFiles.Count == 1 ? "1 file copied" : $"{setup.CopyFiles.Count} files copied");
        }

        if (setup.SetupSteps.Count > 0)
        {
            parts.Add(setup.SetupSteps.Count == 1 ? "1 setup step" : $"{setup.SetupSteps.Count} setup steps");
        }

        if (setup.GivesPorts)
        {
            parts.Add($"ports from {setup.FirstPort}, {setup.PortCount} each");
        }

        if (setup.Remote.Length > 0 || setup.MainBranch.Length > 0)
        {
            parts.Add($"starts from {(setup.Remote.Length > 0 ? setup.Remote : "its remote")}'s {(setup.MainBranch.Length > 0 ? setup.MainBranch : "default branch")}");
        }

        if (setup.BranchPrefix.Length > 0)
        {
            parts.Add($"branches {setup.BranchPrefix}…");
        }

        return parts.Count == 0 ? "Nothing set: new worktrees start from the latest main, with no setup." : string.Join(" · ", parts);
    }

    private static ImmutableList<string> Lines(string? text) =>
        [.. (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static bool TryPort(string? text, int max, out int value)
    {
        value = 0;
        return string.IsNullOrWhiteSpace(text)
            || (int.TryParse(text.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out value) && value is > 0 && value <= max);
    }
}
