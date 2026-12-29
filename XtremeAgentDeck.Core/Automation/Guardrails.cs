using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace XtremeAgentDeck.Core.Automation;

/// <summary>A kind of action an agent never takes without you, and how to spot it.</summary>
/// <param name="Name">What it is, in a word or two: "Push", "Deploy".</param>
/// <param name="Commands">Patterns (regular expressions, case ignored) for shell commands that do it.</param>
/// <param name="Tools">Patterns for tool names that do it, such as an email tool's "send".</param>
public sealed record GuardedAction(string Name, ImmutableList<string> Commands, ImmutableList<string> Tools)
{
    /// <summary>False to keep it listed without stopping for it.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>"Stops" or "Off", for its row.</summary>
    public string StateText => Enabled ? "Stops for you" : "Off";

    /// <summary>What a screen reader says for its on/off button: "Push: stops for you. Turn off".</summary>
    public string ToggleName => Enabled ? $"{Name}: stops for you. Turn off" : $"{Name}: off. Turn on";

    /// <summary>True when the tool call does this.</summary>
    public bool Matches(string tool, string command) =>
        Enabled
        && ((tool is "Bash" or "PowerShell" && Commands.Any(p => Is(p, command)))
            || Tools.Any(p => Is(p, tool)));

    private static bool Is(string pattern, string text)
    {
        try
        {
            return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>
/// The Guardrails section of the host's settings: the actions an agent never takes without you. In an unattended
/// session (one a trigger started, or any session while Away mode is on) such a step always stops and lands in the
/// approvals inbox, whatever the agent's own permissions say.
/// </summary>
public sealed record GuardrailSettings
{
    public const string Section = "guardrails";

    /// <summary>The actions, each with its patterns.</summary>
    public ImmutableList<GuardedAction> Actions { get; init; } = Defaults;

    /// <summary>True to stop for these in every session, not only unattended ones.</summary>
    public bool EverySession { get; init; }

    /// <summary>Push, deploy, send email and delete data.</summary>
    public static ImmutableList<GuardedAction> Defaults { get; } =
    [
        new("Push",
            [@"\bgit\s+(-\S+\s+)*push\b", @"\bgh\s+pr\s+merge\b", @"\bgh\s+release\s+create\b"],
            []),
        new("Deploy",
            [@"(^|[;&|(]\s*)(\S*[/\\])?[\w.-]*deploy[\w.-]*(\s|$)", @"\b(az|gcloud|fly|flyctl|firebase|netlify|eb|cap|serverless|sls|wrangler)\b.*\bdeploy\b", @"\bkubectl\s+(apply|rollout|delete|scale)\b", @"\bhelm\s+(install|upgrade|uninstall)\b",
             @"\bterraform\s+(apply|destroy)\b", @"\bpulumi\s+(up|destroy)\b", @"\b(npm|pnpm|yarn)\s+publish\b",
             @"\bdotnet\s+nuget\s+push\b", @"\bdocker\s+push\b", @"\bvercel\b.*--prod\b", @"\bswa\s+deploy\b"],
            [@"deploy"]),
        new("Send email",
            [@"\bSend-MailMessage\b", @"\bsendmail\b", @"\bmail\s+-s\b", @"\bmutt\b", @"\bswaks\b", @"\bsmtp\b"],
            [@"^mcp__.*(send|forward|reply)(_|$)", @"^mcp__.*send[_-]?(mail|email|message)"]),
        new("Delete data",
            [@"\brm\s+(-\S*\s+)*-\S*[rR]", @"\bRemove-Item\b.*-Recurse", @"\brmdir\s+/s\b", @"\bdel\s+/[sq]\b",
             @"\bDROP\s+(TABLE|DATABASE|SCHEMA)\b", @"\bTRUNCATE\s+TABLE\b", @"\bDELETE\s+FROM\b",
             @"\bgit\s+clean\s+-\S*f", @"\bgit\s+reset\s+--hard\b", @"\bgit\s+branch\s+-D\b", @"\bgit\s+push\b.*--delete\b"],
            [@"^mcp__.*(delete|trash|drop|purge)"]),
    ];

    /// <summary>The first action the tool call does that needs you; null when it needs nobody.</summary>
    public GuardedAction? Check(string tool, string command) => Actions.FirstOrDefault(a => a.Matches(tool, command));

    /// <summary>The names of the actions turned on, for a line of text: "Push, Deploy, Send email, Delete data".</summary>
    public string NamesText => string.Join(", ", Actions.Where(a => a.Enabled).Select(a => a.Name));

    /// <summary>Turns one action on or off.</summary>
    public GuardrailSettings Toggle(string name) =>
        this with { Actions = [.. Actions.Select(a => a.Name == name ? a with { Enabled = !a.Enabled } : a)] };

    /// <summary>Adds a command pattern to an action, or a new action named after the pattern.</summary>
    public GuardrailSettings WithCommand(string name, string pattern)
    {
        var at = Actions.FindIndex(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0
            ? this with { Actions = Actions.SetItem(at, Actions[at] with { Commands = Actions[at].Commands.Add(pattern) }) }
            : this with { Actions = Actions.Add(new GuardedAction(name, [pattern], [])) };
    }

    /// <summary>True when the pattern is a regular expression that can be used.</summary>
    public static bool IsValidPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return false;
        }

        try
        {
            _ = new Regex(pattern);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }
}
