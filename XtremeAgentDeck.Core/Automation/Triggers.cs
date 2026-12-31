using System.Collections.Immutable;
using XtremeAgentDeck.Core.Feed;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>What happens to new work that a rule matches.</summary>
public enum NewWorkAction
{
    /// <summary>Nothing starts: the item waits in the feed for you, as it always did.</summary>
    WaitForYou,

    /// <summary>An agent reads the item and its context, writes a short summary and a next step, then waits for your go-ahead.</summary>
    Summarize,

    /// <summary>An agent starts on it in a branch and worktree of its own, with no one at the desk.</summary>
    Start,
}

/// <summary>
/// One trigger rule: for new items from a source that match a filter, what to do. Rules are tried in order and the
/// first that matches decides; an item no rule matches waits for you.
/// </summary>
public sealed record TriggerRule
{
    /// <summary>The label an item must carry before a rule starts an agent on it, when the rule names none.</summary>
    public const string DefaultStartLabel = "agent-ok";

    /// <summary>A stable id, to edit or remove the rule.</summary>
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>The source's name as the feed shows it ("Jira", "GitHub", "Outlook", "Team"); blank for any source.</summary>
    public string Source { get; init; } = "";

    /// <summary>
    /// Words the item must match, like the search box: each word in its key, title, status, labels or text.
    /// "key:SHOP" asks for keys that start with SHOP; "status:To Do" for a status.
    /// </summary>
    public string Filter { get; init; } = "";

    /// <summary>What happens to an item the rule matches.</summary>
    public NewWorkAction Action { get; init; } = NewWorkAction.WaitForYou;

    /// <summary>
    /// The label an item must carry for the rule to match. A rule that starts agents always needs one
    /// (<see cref="DefaultStartLabel"/> when blank), so nothing starts by surprise.
    /// </summary>
    public string Label { get; init; } = "";

    /// <summary>The repository folder new work starts in; blank for the scope's repository, when it has exactly one.</summary>
    public string Repository { get; init; } = "";

    /// <summary>True when only items that are yours (assigned to you, addressed to you) match.</summary>
    public bool MineOnly { get; init; } = true;

    /// <summary>False to keep a rule without using it.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The label the rule asks for, after the start rule's default.</summary>
    public string RequiredLabel => Label.Trim() is { Length: > 0 } label ? label : Action == NewWorkAction.Start ? DefaultStartLabel : "";

    /// <summary>True when the rule matches the item: its source, the label it needs, its filter, and whose it is.</summary>
    public bool Matches(FeedItem item)
    {
        if (!Enabled || item.IsDone)
        {
            return false;
        }

        if (Source.Length > 0 && !Source.Equals(item.Source, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (MineOnly && !item.IsMine)
        {
            return false;
        }

        if (RequiredLabel is { Length: > 0 } label && !item.Labels.Contains(label, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        return TriggerFilter.Matches(item, Filter);
    }

    /// <summary>What the rule does, in words.</summary>
    public string ActionText => Action switch
    {
        NewWorkAction.Start => "Start an agent on its own",
        NewWorkAction.Summarize => "Read and summarize first, then wait for you",
        _ => "Wait for you",
    };

    /// <summary>One line on the rule, for its row: "Jira · label agent-ok · key:SHOP → Start an agent on its own".</summary>
    public string Summary
    {
        get
        {
            var parts = new List<string> { Source.Length > 0 ? Source : "Any source" };
            if (MineOnly)
            {
                parts.Add("yours");
            }

            if (RequiredLabel.Length > 0)
            {
                parts.Add($"label {RequiredLabel}");
            }

            if (Filter.Trim().Length > 0)
            {
                parts.Add($"\u201C{Filter.Trim()}\u201D");
            }

            var where = Action != NewWorkAction.WaitForYou && Repository.Trim().Length > 0 ? $" in {Repository.Trim()}" : "";
            return $"{string.Join(" · ", parts)} \u2192 {ActionText}{where}{(Enabled ? "" : " (off)")}";
        }
    }
}

/// <summary>A rule's filter: the search box's words, plus "key:" and "status:" and "label:" for one field.</summary>
public static class TriggerFilter
{
    public static bool Matches(FeedItem item, string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return true;
        }

        var plain = new List<string>();
        foreach (var term in Terms(filter))
        {
            var colon = term.IndexOf(':');
            if (colon > 0 && colon < term.Length - 1)
            {
                var field = term[..colon].ToLowerInvariant();
                var value = term[(colon + 1)..];
                var ok = field switch
                {
                    "key" => item.Key.StartsWith(value, StringComparison.OrdinalIgnoreCase),
                    "status" => item.Status.Equals(value, StringComparison.OrdinalIgnoreCase),
                    "label" => item.Labels.Contains(value, StringComparer.OrdinalIgnoreCase),
                    "repo" => item.Repository.Contains(value, StringComparison.OrdinalIgnoreCase),
                    _ => (bool?)null,
                };
                if (ok == false)
                {
                    return false;
                }

                if (ok == true)
                {
                    continue;
                }
            }

            plain.Add(term);
        }

        string[] fields = [item.Key, item.KeyText, item.Title, item.Status, item.Body, item.Repository, .. item.Labels];
        return plain.All(word => fields.Any(f => f.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>The filter's terms; a quoted part ("status:\"In Review\"") stays one term.</summary>
    private static IEnumerable<string> Terms(string filter)
    {
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in filter)
        {
            if (c == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }

                continue;
            }

            current.Append(c);
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}

/// <summary>What a rule decided for one item.</summary>
/// <param name="Action">What happens to it.</param>
/// <param name="Rule">The rule that decided; null when none matched and the item waits for you.</param>
public sealed record TriggerDecision(NewWorkAction Action, TriggerRule? Rule)
{
    public static TriggerDecision WaitForYou { get; } = new(NewWorkAction.WaitForYou, null);
}

/// <summary>
/// The Triggers section of the host's settings: whether triggers run at all, the rules, and whether something paused
/// them. Off until you turn it on.
/// </summary>
public sealed record TriggerSettings
{
    public const string Section = "triggers";

    /// <summary>True when triggers act on new work. Off by default: nothing starts until you turn it on.</summary>
    public bool IsOn { get; init; }

    /// <summary>The rules, in the order they are tried.</summary>
    public ImmutableList<TriggerRule> Rules { get; init; } = [];

    /// <summary>When triggers were last turned on: items already in the feed then are not new work.</summary>
    public DateTimeOffset? OnSince { get; init; }

    /// <summary>Why triggers are paused, such as "the kill switch"; blank when they aren't.</summary>
    public string PausedBy { get; init; } = "";

    /// <summary>When they were paused.</summary>
    public DateTimeOffset? PausedAt { get; init; }

    /// <summary>True when something paused the triggers until you resume them.</summary>
    public bool IsPaused => PausedBy.Length > 0;

    /// <summary>
    /// The label a ticket filed with "Start an agent on it" also gets, so trigger rules treat it the same way whoever
    /// files it; blank (the default) for none.
    /// </summary>
    public string AutoStartLabel { get; init; } = "";

    /// <summary>The auto-start label, tidied: one label, no spaces; blank for none.</summary>
    public string AutoStartLabelText => Board.TicketDraft.ParseLabels(AutoStartLabel).FirstOrDefault() ?? "";

    /// <summary>The first enabled rule that matches the item, or wait for you.</summary>
    public TriggerDecision Decide(FeedItem item) =>
        Rules.FirstOrDefault(r => r.Matches(item)) is { } rule ? new(rule.Action, rule) : TriggerDecision.WaitForYou;

    /// <summary>Adds a rule, or replaces the one with the same id.</summary>
    public TriggerSettings WithRule(TriggerRule rule)
    {
        var at = Rules.FindIndex(r => r.Id == rule.Id);
        return this with { Rules = at >= 0 ? Rules.SetItem(at, rule) : Rules.Add(rule) };
    }

    /// <summary>Removes a rule.</summary>
    public TriggerSettings WithoutRule(string id) => this with { Rules = Rules.RemoveAll(r => r.Id == id) };

    /// <summary>One line on where triggers stand.</summary>
    public string StateText => !IsOn
        ? "Triggers are off: new work waits for you."
        : IsPaused
            ? $"Triggers are paused by {PausedBy}. Nothing starts until you resume them."
            : Rules.Count(r => r.Enabled) is 0 ? "Triggers are on, but no rule is set: new work waits for you."
            : $"Triggers are on, with {Rules.Count(r => r.Enabled)} rule{(Rules.Count(r => r.Enabled) == 1 ? "" : "s")}.";
}

/// <summary>Example rules for the sample host, off until turned on: for demos and screenshots.</summary>
public static class SampleRules
{
    public static TriggerSettings Triggers { get; } = new()
    {
        Rules =
        [
            new TriggerRule { Id = "sample-start", Source = "Tickets", Action = NewWorkAction.Start, Label = TriggerRule.DefaultStartLabel, Repository = "~/code/agent-deck" },
            new TriggerRule { Id = "sample-summarize", Source = "Tickets", Action = NewWorkAction.Summarize, Label = "summarize", Repository = "~/code/agent-deck" },
        ],
    };
}
