using System.Collections.Immutable;
using XtremeAgentDeck.Core.Automation;
using XtremeAgentDeck.Core.Connections;

namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// The Settings page's own words: what the Autopilot section sums up, and what a list typed in a box left out. The
/// same wording on every device.
/// </summary>
public static class SettingsText
{
    /// <summary>
    /// The Autopilot section in three lines: triggers and their rules, the limits, and what never happens without
    /// you. The settings themselves are on the Autopilot screen.
    /// </summary>
    public static ImmutableList<SettingsLine> Autopilot(AutopilotState state)
    {
        var limits = state.Limits;
        var spend = limits.DailySpendLimit > 0 ? $", and up to ${limits.DailySpendLimit:0.00} a day" : ", with no daily spend limit";
        var guards = state.Guardrails.NamesText is { Length: > 0 } names
            ? $"{names} always stop for your approval {(state.Guardrails.EverySession ? "in every session" : "in unattended sessions")}."
            : "Nothing stops for your approval.";
        return
        [
            new("Triggers and rules", state.Triggers.StateText),
            new("Limits", $"Agent slots: {limits.MaxAuto} for the Autopilot, {limits.MaxStart} to start, {limits.MaxLong} long-lasting; {limits.MaxHeavyJobs} build{(limits.MaxHeavyJobs == 1 ? "" : "s")} or test run{(limits.MaxHeavyJobs == 1 ? "" : "s")}{spend}.{Board.FolderPools.SavedText(limits)}"),
            new("Never without you", guards),
        ];
    }

    /// <summary>The entries typed in a repositories box that aren't owner/name, and so weren't kept.</summary>
    public static ImmutableList<string> NotRepositories(string? text) => Rejected(text, GitHubSettings.ParseRepositories,
        r =>
        {
            var name = r.Replace("https://github.com/", "", StringComparison.OrdinalIgnoreCase).TrimEnd('/');
            return name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        }, StringComparer.OrdinalIgnoreCase);

    /// <summary>The entries typed in a projects box that aren't project keys, and so weren't kept.</summary>
    public static ImmutableList<string> NotProjectKeys(string? text) => Rejected(text, JiraConnection.ParseProjects,
        p => p.TrimEnd('-').ToUpperInvariant(), StringComparer.Ordinal);

    /// <summary>"Saved." or "Saved, without x and y: write them as …".</summary>
    public static string Saved(string what, IReadOnlyList<string> left, string shape) => left.Count == 0
        ? $"Saved {what}."
        : $"Saved {what}, without {string.Join(", ", left)}: write {(left.Count == 1 ? "it" : "them")} as {shape}.";

    private static ImmutableList<string> Rejected(string? text, Func<string?, ImmutableList<string>> parse, Func<string, string> shape, StringComparer compare)
    {
        var kept = parse(text).ToHashSet(compare);
        return [.. (text ?? "").Split([',', ' ', ';', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e.Trim())
            .Where(e => !kept.Contains(shape(e)))
            .Distinct(compare)];
    }
}

/// <summary>A labelled line in a Settings summary.</summary>
public sealed record SettingsLine(string Label, string Text);
