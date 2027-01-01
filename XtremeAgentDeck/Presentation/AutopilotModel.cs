using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Automation;

namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The Autopilot screen: what the host does with new work on its own, and the guardrails around it. Everything here
/// lives on the host; this screen reads it and edits it through commands, the same on the desktop and on a companion.
/// </summary>
public partial record AutopilotModel(HostRuntime Runtime, INavigator Navigator, FeedHub Hub, IDispatcher Dispatcher)
{
    /// <summary>Where the host's autopilot stands, as last heard.</summary>
    private IFeed<AutopilotState> StateNow => Feed.AsyncEnumerable(WatchState);

    private AutopilotState Latest => Runtime.Board.Autopilot ?? new AutopilotState();

    private async IAsyncEnumerable<AutopilotState> WatchState([EnumeratorCancellation] CancellationToken ct)
    {
        var changes = System.Threading.Channels.Channel.CreateBounded<bool>(1);
        void OnChanged(object? s, AutopilotState e) => changes.Writer.TryWrite(true);
        Runtime.Board.AutopilotChanged += OnChanged;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                yield return Latest;
                await changes.Reader.ReadAsync(ct);
            }
        }
        finally
        {
            Runtime.Board.AutopilotChanged -= OnChanged;
        }
    }

    /// <summary>A line on how the last change went.</summary>
    public IState<string> Message => State<string>.Value(this, () => "");

    public async ValueTask GoBack(CancellationToken ct) => await Navigator.NavigateBackAsync(this, cancellation: ct);

    private async ValueTask Send(AutomationCommand command, CancellationToken ct)
    {
        var result = await Runtime.Link.SendAsync(command, ct);
        await Message.UpdateAsync(_ => result.Message, ct);
    }

    // ── What the autopilot did ──────────────────────────────────────────────────

    /// <summary>What the autopilot did lately, newest first.</summary>
    public IListFeed<AutopilotEvent> Recent => StateNow.Select(s => (IImmutableList<AutopilotEvent>)s.Recent).AsListFeed();

    /// <summary>True when it did nothing yet.</summary>
    public IFeed<bool> HasNoRecent => StateNow.Select(s => s.Recent.IsEmpty);

    /// <summary>True on the sample host, where a made-up ticket can arrive to show triggers at work.</summary>
    public bool IsSample => Runtime.IsSample && Hub.Sources.OfType<SampleFeedSource>().Any();

    /// <summary>Sample host only: a new ticket arrives, assigned to you, with the start rule's label.</summary>
    public async ValueTask SimulateTicket(CancellationToken ct) => await Arrive(summarize: false, ct);

    /// <summary>Sample host only: a new ticket arrives with the summarize rule's label.</summary>
    public async ValueTask SimulateSummaryTicket(CancellationToken ct) => await Arrive(summarize: true, ct);

    private async ValueTask Arrive(bool summarize, CancellationToken ct)
    {
        if (Hub.Sources.OfType<SampleFeedSource>().FirstOrDefault() is { } samples)
        {
            var item = samples.Arrive(summarize);
            Hub.RefreshSoon();
            await Message.UpdateAsync(_ => $"{item.Key} arrived in the feed, labelled {item.Labels[0]}.", ct);
        }
    }

    // ── Limits ──────────────────────────────────────────────────────────────────

    /// <summary>The slots in one line: agents running, work waiting, builds.</summary>
    public IFeed<string> SlotsText => StateNow.Select(s => s.SlotsText);

    /// <summary>The Start pool's size, as typed: sessions you start.</summary>
    public IState<string> MaxStart => State<string>.Value(this, () => Latest.Limits.MaxStart.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The Long pool's size, as typed: long-lasting sessions, on the Shelf.</summary>
    public IState<string> MaxLong => State<string>.Value(this, () => Latest.Limits.MaxLong.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The Auto pool's size, as typed: sessions the Autopilot starts.</summary>
    public IState<string> MaxAuto => State<string>.Value(this, () => Latest.Limits.MaxAuto.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Folder-name patterns that count as Auto, as typed: "auto-*, bot-*".</summary>
    public IState<string> AutoFolders => State<string>.Value(this, () => Latest.Limits.AutoFolders);

    /// <summary>Folder-name patterns that count as Long, as typed: "long-*".</summary>
    public IState<string> LongFolders => State<string>.Value(this, () => Latest.Limits.LongFolders);

    /// <summary>The most heavy builds and test runs at once, as typed.</summary>
    public IState<string> MaxHeavyJobs => State<string>.Value(this, () => Latest.Limits.MaxHeavyJobs.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Today's spend against the limit.</summary>
    public IFeed<string> SpendText => StateNow.Select(s => s.SpendText);

    /// <summary>The daily spend limit in dollars, as typed; 0 for none.</summary>
    public IState<string> DailyLimit => State<string>.Value(this, () => Latest.Limits.DailySpendLimit.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>
    /// "Not saved yet." while the limits as typed differ from the host's; empty once they match. It also says the boxes'
    /// words have reached the model, so Save sends what is on screen.
    /// </summary>
    public IFeed<string> LimitsUnsaved => Feed.Combine(Feed.Combine(MaxStart, MaxLong, MaxAuto), MaxHeavyJobs, DailyLimit, StateNow, Feed.Combine(AutoFolders, LongFolders))
        .Select(x => IsSaved(x.Item1, x.Item2, x.Item3, x.Item4.Limits, x.Item5) ? "" : "Not saved yet.");

    private static bool IsSaved((string? Start, string? Long, string? Auto) pools, string? heavy, string? daily, LimitSettings saved, (string? Auto, string? Long) folders)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        return FolderPools.Tidy(folders.Auto) == saved.AutoFolders && FolderPools.Tidy(folders.Long) == saved.LongFolders
            && int.TryParse(pools.Start, out var s) && s == saved.MaxStart
            && int.TryParse(pools.Long, out var l) && l == saved.MaxLong
            && int.TryParse(pools.Auto, out var a) && a == saved.MaxAuto
            && int.TryParse(heavy, out var h) && h == saved.MaxHeavyJobs
            && decimal.TryParse((daily ?? "").Trim().TrimStart('$'), System.Globalization.NumberStyles.Number, invariant, out var d) && d == saved.DailySpendLimit;
    }

    /// <summary>Saves the limits on the host.</summary>
    public async ValueTask SaveLimits(CancellationToken ct)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        if (!int.TryParse(await MaxStart, out var start) || start < 1 || !int.TryParse(await MaxLong, out var @long) || @long < 1
            || !int.TryParse(await MaxAuto, out var auto) || auto < 1 || !int.TryParse(await MaxHeavyJobs, out var heavy) || heavy < 1)
        {
            await Message.UpdateAsync(_ => "Write the limits as whole numbers, 1 or more.", ct);
            return;
        }

        if (!decimal.TryParse((await DailyLimit ?? "").Trim().TrimStart('$'), System.Globalization.NumberStyles.Number, invariant, out var spend) || spend < 0)
        {
            await Message.UpdateAsync(_ => "Write the daily limit in dollars, such as 25, or 0 for no limit.", ct);
            return;
        }

        await Send(new SaveLimitsCommand(Latest.Limits with
        {
            MaxStart = start, MaxLong = @long, MaxAuto = auto, MaxHeavyJobs = heavy, DailySpendLimit = spend,
            AutoFolders = FolderPools.Tidy(await AutoFolders), LongFolders = FolderPools.Tidy(await LongFolders),
        }), ct);
    }

    // ── Never without you ───────────────────────────────────────────────────────

    /// <summary>The actions an agent never takes without you, each with its patterns.</summary>
    public IListFeed<GuardedAction> GuardedActions => StateNow.Select(s => (IImmutableList<GuardedAction>)s.Guardrails.Actions).AsListFeed();

    /// <summary>Where they apply, in a line.</summary>
    public IFeed<string> GuardrailsText => StateNow.Select(s => s.Guardrails.NamesText is { Length: > 0 } names
        ? $"{names} always stop for your approval {(s.Guardrails.EverySession ? "in every session" : "in unattended sessions: those a trigger started, and every session while Away mode is on")}."
        : "Nothing stops for your approval: unattended agents may push, deploy, send email and delete data.");

    /// <summary>The switch's words.</summary>
    public IFeed<string> EverySessionText => StateNow.Select(s => s.Guardrails.EverySession ? "Only in unattended sessions" : "In every session");

    /// <summary>Turns one action on or off.</summary>
    public async ValueTask ToggleGuard(string name, CancellationToken ct) =>
        await Send(new SaveGuardrailsCommand(Latest.Guardrails.Toggle(name)), ct);

    /// <summary>Applies the guardrails to every session, or only unattended ones.</summary>
    public async ValueTask ToggleEverySession(CancellationToken ct) =>
        await Send(new SaveGuardrailsCommand(Latest.Guardrails with { EverySession = !Latest.Guardrails.EverySession }), ct);

    /// <summary>The name of the action a new pattern belongs to.</summary>
    public IState<string> GuardName => State<string>.Value(this, () => "Deploy");

    /// <summary>A new command pattern (a regular expression).</summary>
    public IState<string> GuardPattern => State<string>.Value(this, () => "");

    /// <summary>Adds a command pattern to an action, or a new action.</summary>
    public async ValueTask AddGuardPattern(CancellationToken ct)
    {
        var name = (await GuardName ?? "").Trim();
        var pattern = (await GuardPattern ?? "").Trim();
        if (name.Length == 0 || pattern.Length == 0)
        {
            await Message.UpdateAsync(_ => "Name the action, and write the command pattern to stop at.", ct);
            return;
        }

        await Send(new SaveGuardrailsCommand(Latest.Guardrails.WithCommand(name, pattern)), ct);
        await GuardPattern.UpdateAsync(_ => "", ct);
    }

    // ── Housekeeping ────────────────────────────────────────────────────────────

    /// <summary>The worktrees made for sessions, and what each may do.</summary>
    public IListFeed<WorktreeInfo> WorktreeList => StateNow.Select(s => (IImmutableList<WorktreeInfo>)s.Housekeeping.Worktrees).AsListFeed();

    /// <summary>"6 worktrees, 2.4 GB; 3 can be cleaned up."</summary>
    public IFeed<string> HousekeepingText => StateNow.Select(s => s.Housekeeping.SummaryText);

    /// <summary>Low disk space, too many agents.</summary>
    public IFeed<string> HousekeepingWarnings => StateNow.Select(s => s.Housekeeping.WarningsText);

    public IFeed<bool> HasHousekeepingWarnings => StateNow.Select(s => s.Housekeeping.HasWarnings);

    public IState<string> MinFreeGb => State<string>.Value(this, () => Latest.HousekeepingSettings.MinFreeGb.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public IState<string> AutoCleanDays => State<string>.Value(this, () => Latest.HousekeepingSettings.AutoCleanMergedAfterDays.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>Looks at the worktrees and disk space again.</summary>
    public async ValueTask ScanWorktrees(CancellationToken ct) => await Send(new ScanWorktreesCommand(), ct);

    /// <summary>Removes every worktree that may go: merged or archived, with nothing uncommitted.</summary>
    public async ValueTask CleanWorktrees(CancellationToken ct)
    {
        var paths = Latest.Housekeeping.Worktrees.Where(w => w.CanClean).Select(w => w.Path).ToImmutableList();
        if (paths.IsEmpty)
        {
            await Message.UpdateAsync(_ => "Nothing can be cleaned up: every worktree holds work that isn't merged, or uncommitted changes.", ct);
            return;
        }

        await Send(new CleanWorktreesCommand(paths), ct);
    }

    /// <summary>Saves the disk space warning and the clean-up rule.</summary>
    public async ValueTask SaveHousekeeping(CancellationToken ct)
    {
        if (!int.TryParse(await MinFreeGb, out var gb) || gb < 0 || !int.TryParse(await AutoCleanDays, out var days) || days < 0)
        {
            await Message.UpdateAsync(_ => "Write whole numbers: gigabytes, and days (0 to never clean up on its own).", ct);
            return;
        }

        await Send(new SaveHousekeepingCommand(Latest.HousekeepingSettings with { MinFreeGb = gb, AutoCleanMergedAfterDays = days }), ct);
    }

    // ── Claude Desktop ──────────────────────────────────────────────────────────

    /// <summary>Whether a helper listens in Claude Desktop, in a line.</summary>
    public IFeed<string> DesktopHelperText => StateNow.Select(s => s.DesktopHelper.Text);

    /// <summary>True while a helper listens.</summary>
    public IFeed<bool> DesktopHelperListening => StateNow.Select(s => s.DesktopHelper.Listening);

    /// <summary>What to ask a Claude Code session in Claude Desktop to make it the helper.</summary>
    public IFeed<string> DesktopHelperPrompt => StateNow.Select(s => s.DesktopHelper.Prompt);

    /// <summary>Whether archiving a card archives its session in Claude Desktop too, as edited.</summary>
    public IState<bool> ArchiveInDesktop => State<bool>.Value(this, () => Latest.HousekeepingSettings.ArchiveInDesktop);

    /// <summary>Copies the helper's instructions, to paste into a new Claude Code session in Claude Desktop.</summary>
    public async ValueTask CopyHelperPrompt(CancellationToken ct)
    {
        var prompt = Latest.DesktopHelper.Prompt;
        if (prompt.Length == 0)
        {
            await Message.UpdateAsync(_ => "The host hasn't said how to start its helper yet. Try again in a moment.", ct);
            return;
        }

        await Dispatcher.ExecuteAsync(_ => Services.TextClipboard.Copy(prompt), ct);
        await Message.UpdateAsync(_ => "Copied. In Claude Desktop, start a new Claude Code session, paste this as its first message, and leave it open.", ct);
    }

    /// <summary>Saves whether archiving reaches Claude Desktop.</summary>
    public async ValueTask SaveDesktopHelper(CancellationToken ct) =>
        await Send(new SaveHousekeepingCommand(Latest.HousekeepingSettings with { ArchiveInDesktop = await ArchiveInDesktop }), ct);

    // ── Triggers ────────────────────────────────────────────────────────────────

    /// <summary>Whether triggers run, in a line.</summary>
    public IFeed<string> TriggersText => StateNow.Select(s => s.Triggers.StateText);

    /// <summary>True while the kill switch holds triggers.</summary>
    public IFeed<bool> TriggersPaused => StateNow.Select(s => s.Triggers.IsPaused);

    /// <summary>Resumes triggers after the kill switch.</summary>
    public async ValueTask ResumeTriggers(CancellationToken ct) => await Send(new ResumeTriggersCommand(), ct);

    /// <summary>The switch's words.</summary>
    public IFeed<string> TriggersButtonText => StateNow.Select(s => s.Triggers.IsOn ? "Turn triggers off" : "Turn triggers on");

    /// <summary>The rules, in the order they are tried.</summary>
    public IListFeed<TriggerRule> Rules => StateNow.Select(s => (IImmutableList<TriggerRule>)s.Triggers.Rules).AsListFeed();

    /// <summary>True when there is no rule yet.</summary>
    public IFeed<bool> HasNoRules => StateNow.Select(s => s.Triggers.Rules.IsEmpty);

    /// <summary>Turns triggers on or off. Turning them on doesn't act on what is in the feed already.</summary>
    public async ValueTask ToggleTriggers(CancellationToken ct) =>
        await Send(new SaveTriggersCommand(Latest.Triggers with { IsOn = !Latest.Triggers.IsOn }), ct);

    /// <summary>The source choices: any source, then each of the host's.</summary>
    public IFeed<IImmutableList<string>> SourceChoices => StateNow.Select(s =>
        (IImmutableList<string>)ImmutableList.Create(AnySource).AddRange(s.Sources.Count > 0 ? s.Sources : ["Jira", "GitHub", "Outlook", "Team"]));

    public const string AnySource = "Any source";

    /// <summary>What a rule can do, in words.</summary>
    public IImmutableList<string> ActionChoices { get; } =
        [.. new[] { NewWorkAction.WaitForYou, NewWorkAction.Summarize, NewWorkAction.Start }.Select(a => new TriggerRule { Action = a }.ActionText)];

    public IState<string> RuleSource => State<string>.Value(this, () => AnySource);

    public IState<string> RuleFilter => State<string>.Value(this, () => "");

    public IState<string> RuleAction => State<string>.Value(this, () => new TriggerRule { Action = NewWorkAction.Summarize }.ActionText);

    public IState<string> RuleLabel => State<string>.Value(this, () => "");

    public IState<string> RuleRepository => State<string>.Value(this, () => "");

    public IState<bool> RuleMineOnly => State<bool>.Value(this, () => true);

    /// <summary>The rule the form describes, in the words the list will show.</summary>
    public IFeed<string> NewRuleText => Feed.Combine(Feed.Combine(RuleSource, RuleFilter, RuleAction), Feed.Combine(RuleLabel, RuleRepository, RuleMineOnly))
        .Select(x => RuleFrom(x.Item1.Item1, x.Item1.Item2, x.Item1.Item3, x.Item2.Item1, x.Item2.Item2, x.Item2.Item3).Summary);

    private static TriggerRule RuleFrom(string? source, string? filter, string? actionText, string? label, string? repository, bool mineOnly) => new()
    {
        Source = source is null or AnySource ? "" : source,
        Filter = (filter ?? "").Trim(),
        Action = Enum.GetValues<NewWorkAction>().FirstOrDefault(a => new TriggerRule { Action = a }.ActionText == actionText),
        Label = (label ?? "").Trim(),
        Repository = (repository ?? "").Trim(),
        MineOnly = mineOnly,
    };

    /// <summary>Adds a rule from the form, at the end of the list.</summary>
    public async ValueTask AddRule(CancellationToken ct)
    {
        var rule = RuleFrom(await RuleSource, await RuleFilter, await RuleAction, await RuleLabel, await RuleRepository, await RuleMineOnly);
        await Send(new SaveTriggersCommand(Latest.Triggers.WithRule(rule)), ct);
        if (Latest.Triggers.Rules.Any(r => r.Id == rule.Id))
        {
            await RuleFilter.UpdateAsync(_ => "", ct);
            await RuleLabel.UpdateAsync(_ => "", ct);
        }
    }

    /// <summary>Removes a rule.</summary>
    public async ValueTask RemoveRule(string id, CancellationToken ct) =>
        await Send(new SaveTriggersCommand(Latest.Triggers.WithoutRule(id)), ct);

    /// <summary>
    /// The label a ticket filed from the Feed with "Start an agent on it" also gets, so trigger rules treat it the same
    /// way whoever files it; blank for none.
    /// </summary>
    public IState<string> AutoStartLabel => State<string>.Value(this, () => Latest.Triggers.AutoStartLabel);

    /// <summary>The auto-start label as saved, in a line.</summary>
    public IFeed<string> AutoStartLabelText => StateNow.Select(s => AutoStartText(s.Triggers.AutoStartLabelText));

    private static string AutoStartText(string label) => label.Length > 0
        ? $"Tickets filed with “Start an agent on it” also get the label {label}."
        : "Tickets filed with “Start an agent on it” get no extra label.";

    /// <summary>Saves the auto-start label with the trigger settings, on the host.</summary>
    public async ValueTask SaveAutoStartLabel(CancellationToken ct)
    {
        var wanted = Latest.Triggers with { AutoStartLabel = await AutoStartLabel ?? "" };
        var result = await Runtime.Link.SendAsync(new SaveTriggersCommand(wanted), ct);
        await Message.UpdateAsync(_ => result.Succeeded ? AutoStartText(wanted.AutoStartLabelText) : result.Message, ct);
        if (result.Succeeded)
        {
            await AutoStartLabel.UpdateAsync(_ => wanted.AutoStartLabelText, ct);
        }
    }

    /// <summary>Turns one rule off, or on again, keeping it.</summary>
    public async ValueTask ToggleRule(string id, CancellationToken ct)
    {
        if (Latest.Triggers.Rules.FirstOrDefault(r => r.Id == id) is { } rule)
        {
            await Send(new SaveTriggersCommand(Latest.Triggers.WithRule(rule with { Enabled = !rule.Enabled })), ct);
        }
    }
}
