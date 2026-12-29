using System.Collections.Immutable;

namespace XtremeAgentDeck.Core.Board;

/// <summary>
/// What the welcome says about this machine: which agent tool was found and how many sessions it has, and how far
/// the setup is (hooks, paired devices, feeds).
/// </summary>
/// <param name="AgentTool">The agent tool found, such as "Claude Code"; blank when none was.</param>
/// <param name="Sessions">How many of its sessions the board shows.</param>
/// <param name="ShowsSamples">The board shows the made-up sample sessions.</param>
/// <param name="HooksInstalled">The deck's hooks are in the agent tool's settings.</param>
/// <param name="PairedDevices">How many devices are paired with this desktop.</param>
/// <param name="ConnectedFeeds">The names of the feed sources that are connected.</param>
public sealed record WelcomeFacts(
    string AgentTool,
    int Sessions,
    bool ShowsSamples,
    bool HooksInstalled,
    int PairedDevices,
    ImmutableList<string> ConnectedFeeds)
{
    public bool FoundAgentTool => AgentTool.Length > 0;
}

/// <summary>One thing to set up on the first run: what it is, whether it is done, and the button that does it.</summary>
/// <param name="Id">"agents", "hooks", "pair" or "feeds".</param>
/// <param name="Title">The step in a few words.</param>
/// <param name="Text">What it gives you, or what was found.</param>
/// <param name="ActionText">The button's words; blank for a step with nothing to press.</param>
/// <param name="IsDone">Already set up: shown with a tick, its button left out.</param>
public sealed record WelcomeStep(string Id, string Title, string Text, string ActionText, bool IsDone)
{
    public bool HasAction => !IsDone && ActionText.Length > 0;

    /// <summary>A tick when done, otherwise the step's own mark.</summary>
    public string Glyph => IsDone ? "\uE73E" : Id switch
    {
        "agents" => "\uE99A",  // Robot: an agent
        "hooks" => "\uE8BD",   // Message
        "pair" => "\uE8EA",    // Phone
        "feeds" => "\uE8F1",   // Library
        _ => "\uE946",
    };

    /// <summary>What a screen reader says for the step's button: the button and the step it belongs to.</summary>
    public string ActionName => $"{ActionText}: {Title}";
}

/// <summary>The first-run welcome: when it shows, and its steps. Every step can be skipped.</summary>
public static class FirstRun
{
    /// <summary>
    /// The welcome shows on a desktop whose sessions are its own (the host, or a Deck beside the Hub) until it is
    /// closed once; never on a companion elsewhere, which pairs from its Connect screen instead. The sample sessions
    /// (a demo) skip it unless it is asked for with --first-run.
    /// </summary>
    public static bool ShowsOnStart(WelcomeSettings saved, bool isOnThisMachine, bool isSampleDemo, bool forced) =>
        forced || (isOnThisMachine && !isSampleDemo && !saved.Done);

    /// <summary>The steps, in order: the agent tool found, answering from anywhere, pairing a device, the feeds.</summary>
    public static ImmutableList<WelcomeStep> Steps(WelcomeFacts facts)
    {
        var agents = facts.FoundAgentTool
            ? new WelcomeStep("agents", $"{facts.AgentTool} found",
                facts.Sessions == 1 ? "Its 1 session is on the board." : $"Its {facts.Sessions} sessions are on the board, each a card in the column for what it waits on.",
                "", IsDone: true)
            : new WelcomeStep("agents", "No agent sessions found",
                "Install Claude Code and start a session: it shows on the board on its own. Until then, the board shows made-up sample sessions to try things on.",
                "", IsDone: false);
        if (facts.FoundAgentTool && facts.ShowsSamples)
        {
            agents = agents with { Text = $"You chose the sample sessions. {facts.AgentTool}'s own sessions show again when you turn them off below." };
        }

        var hooks = new WelcomeStep("hooks", "Answer sessions from anywhere",
            facts.HooksInstalled
                ? "The deck's hooks are installed: replies, steering and approvals reach your sessions from any device."
                : "Adds a hook to Claude Code's settings, so you can reply, steer and approve from your phone or another computer. Your other settings stay as they are.",
            "Install hooks", facts.HooksInstalled);

        var pair = new WelcomeStep("pair", "Pair a phone or laptop",
            facts.PairedDevices switch
            {
                0 => "Scan a code to see this board and act on it from another device. Nothing is opened to the internet.",
                1 => "1 device is paired.",
                var n => $"{n} devices are paired.",
            },
            "Pair a device", facts.PairedDevices > 0);

        var feeds = new WelcomeStep("feeds", "Connect your feeds",
            facts.ConnectedFeeds.IsEmpty
                ? "Jira, GitHub, Outlook and teammates' agents bring the work waiting to be started into the Feed, next to the board."
                : $"Connected: {string.Join(", ", facts.ConnectedFeeds)}. Add more in Settings.",
            "Open Settings", !facts.ConnectedFeeds.IsEmpty);

        return [agents, hooks, pair, feeds];
    }

    /// <summary>One line under the heading: how many steps are left.</summary>
    public static string Summary(IReadOnlyList<WelcomeStep> steps, IReadOnlySet<string> skipped)
    {
        var left = steps.Count(s => !s.IsDone && s.HasAction && !skipped.Contains(s.Id));
        return left switch
        {
            0 => "You're set up. Everything here is also in Settings.",
            1 => "One thing left to set up, if you want it. Each step can be skipped, and everything here is also in Settings.",
            _ => $"{left} things to set up, if you want them. Each step can be skipped, and everything here is also in Settings.",
        };
    }
}

/// <summary>
/// The welcome's own settings: whether it was closed, and whether the board shows the sample sessions instead of
/// the real ones (applies the next time the app starts).
/// </summary>
public sealed record WelcomeSettings(bool Done = false, bool SampleSessions = false)
{
    public const string Section = "welcome";
}
