using XtremeAgentDeck.Core.Connections;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Presentation;

/// <summary>A scope in the Settings list, and whether the board shows it.</summary>
public sealed record ScopeChoice(string Name, bool IsActive)
{
    public string Glyph => IsActive ? "\uE73E" : "";
}

/// <summary>What a connection row shows: whether it is connected, as whom, and when it last synced.</summary>
public sealed record ConnectionRow(bool IsConnected, string Title, string Status, string Site, string Email, string Projects)
{
    public bool IsDisconnected => !IsConnected;
}

/// <summary>
/// The Settings screen: one page for every setting, in sections. Connections come first; the Board
/// section holds how the board looks and what it shows. A new kind of setting is a new section.
/// </summary>
public partial record SettingsModel(
    ConnectionService Connections,
    OutlookConnection Outlook,
    GitHubConnection GitHub,
    ISettingsStore Settings,
    ScopeSelection Scopes,
    FeedHub Hub,
    IThemeService Theme,
    INavigator Navigator,
    HostRuntime Runtime,
    RemoteAccess Remote,
    DeckNotifications Notices,
    AppUpdater Updater,
    UpdateRestart Restart)
{
    // ── About: the version, and updates ─────────────────────────────────────────

    /// <summary>The app and its version.</summary>
    public string VersionText => $"XtremeAgentDeck {BuildInfo.Version}";

    /// <summary>True when this copy was installed, so it updates itself.</summary>
    public bool CanUpdate => Updater.CanUpdate;

    private IFeed<UpdateState> Updates => Feed.AsyncEnumerable(Updater.WatchAsync);

    /// <summary>How far an update is.</summary>
    public IState<string> UpdateText => State.FromFeed(this, Updates.Select(u =>
        Updater.CanUpdate ? u.Text : "This copy wasn't installed, so it doesn't update itself."));

    /// <summary>True when a new version is downloaded and waits for a restart.</summary>
    public IState<bool> UpdateReady => State.FromFeed(this, Updates.Select(u => u.IsReady));

    /// <summary>What a click on Restart to update has to say, when the app stays open.</summary>
    public IState<string> RestartMessage => State<string>.Value(this, () => "");

    /// <summary>Looks for a new version now.</summary>
    public async ValueTask CheckForUpdates(CancellationToken ct) => await Updater.CheckAsync(ct);

    /// <summary>Restarts into the new version; warns first when agents are at work on their own.</summary>
    public async ValueTask RestartToUpdate(CancellationToken ct)
    {
        var message = await Restart.ClickAsync();
        await RestartMessage.UpdateAsync(_ => message, ct);
    }

    // ── Notifications ───────────────────────────────────────────────────────────

    public IState<bool> NotifyNeedsYou => State<bool>.Value(this, () => Notices.Settings.NeedsYou);

    public IState<bool> NotifyApprovals => State<bool>.Value(this, () => Notices.Settings.Approvals);

    public IState<bool> NotifyFinished => State<bool>.Value(this, () => Notices.Settings.Finished);

    public IState<bool> NotifyFailed => State<bool>.Value(this, () => Notices.Settings.Failed);

    public IState<bool> QuietHours => State<bool>.Value(this, () => Notices.Settings.QuietHours);

    /// <summary>When quiet hours start, as "22:00".</summary>
    public IState<string> QuietFrom => State<string>.Value(this, () => TimeText(Notices.Settings.QuietFrom));

    /// <summary>When quiet hours end, as "07:00".</summary>
    public IState<string> QuietTo => State<string>.Value(this, () => TimeText(Notices.Settings.QuietTo));

    public IState<string> NotificationsMessage => State<string>.Value(this, () => "");

    /// <summary>Saves which notifications to show, and quiet hours.</summary>
    public async ValueTask SaveNotifications(CancellationToken ct)
    {
        if (!TryMinutes(await QuietFrom, out var from) || !TryMinutes(await QuietTo, out var to))
        {
            await NotificationsMessage.UpdateAsync(_ => "Write quiet hours as times, such as 22:00 and 07:00.", ct);
            return;
        }

        await Notices.SaveAsync(new NotificationSettings(
            await NotifyNeedsYou, await NotifyApprovals, await NotifyFinished, await NotifyFailed, await QuietHours, from, to), ct);
        await NotificationsMessage.UpdateAsync(_ => "Saved.", ct);
    }

    private static string TimeText(int minutes) => $"{minutes / 60:00}:{minutes % 60:00}";

    private static bool TryMinutes(string? text, out int minutes)
    {
        minutes = 0;
        if (TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1))
        {
            minutes = (int)time.TotalMinutes;
            return true;
        }

        return false;
    }

    // ── Answering from companions: Claude Code's hooks ───────────────────────────

    /// <summary>The Claude Code settings file the hooks go in.</summary>
    public string ClaudeSettingsFile => HookInstaller.UserSettingsPath();

    /// <summary>The same file as shown on screen: the home folder as "~", so a screenshot shows no user name.</summary>
    public string ClaudeSettingsText =>
        ClaudeSettingsFile.Replace(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "~", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the deck's hooks are in Claude Code's settings.</summary>
    public IState<string> HooksText => State.Async(this, ct => ValueTask.FromResult(HooksStatus()));

    /// <summary>Puts the deck's hooks into Claude Code's settings, so replies, steering and approvals reach its sessions.</summary>
    public async ValueTask InstallHooks(CancellationToken ct)
    {
        try
        {
            HookInstaller.Install(ClaudeSettingsFile, HookInstaller.CommandFor(Environment.ProcessPath ?? "XtremeAgentDeck"));
            await HooksText.UpdateAsync(_ => HooksStatus() + " New sessions use them; restart open ones to pick them up.", ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await HooksText.UpdateAsync(_ => $"Couldn't change {ClaudeSettingsFile}: {e.Message}", ct);
        }
    }

    /// <summary>Takes the deck's hooks out of Claude Code's settings, leaving everything else.</summary>
    public async ValueTask RemoveHooks(CancellationToken ct)
    {
        try
        {
            HookInstaller.Uninstall(ClaudeSettingsFile);
            await HooksText.UpdateAsync(_ => HooksStatus(), ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            await HooksText.UpdateAsync(_ => $"Couldn't change {ClaudeSettingsFile}: {e.Message}", ct);
        }
    }

    private string HooksStatus()
    {
        try
        {
            return HookInstaller.IsInstalled(ClaudeSettingsFile)
                ? "Installed: companions can answer, steer and approve Claude Code sessions."
                : "Not installed: companions can see sessions, but answers and approvals stay at the desktop.";
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    // ── Privacy ─────────────────────────────────────────────────────────────────

    /// <summary>Words to hide from companions, one per line: customer names, internal host names.</summary>
    public IState<string> HiddenWords => State.Async(this, async ct => string.Join("\n", (await Remote.LoadMaskingAsync(ct)).WordList));

    /// <summary>Patterns to hide from companions, one regular expression per line.</summary>
    public IState<string> HiddenPatterns => State.Async(this, async ct => string.Join("\n", (await Remote.LoadMaskingAsync(ct)).PatternList));

    /// <summary>How saving the privacy lists went.</summary>
    public IState<string> PrivacyMessage => State<string>.Value(this, () => "");

    /// <summary>Saves the words and patterns to hide.</summary>
    public async ValueTask SavePrivacy(CancellationToken ct)
    {
        static ImmutableList<string> Lines(string? text) =>
            [.. (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

        var words = Lines(await HiddenWords);
        var patterns = Lines(await HiddenPatterns);
        var bad = patterns.Where(p => !SecretMasker.IsValidPattern(p)).ToList();
        await Remote.SaveMaskingAsync(new MaskingSettings(words, [.. patterns.Except(bad)]), ct);
        await PrivacyMessage.UpdateAsync(_ => bad.Count == 0
            ? $"Saved. {words.Count} words and {patterns.Count} patterns are hidden from companions, on top of keys, tokens and passwords."
            : $"Saved, without {string.Join(", ", bad)}: not a valid pattern.", ct);
    }

    // ── Devices ─────────────────────────────────────────────────────────────────

    /// <summary>True on the host: it pairs devices and keeps the connections' tokens.</summary>
    public bool IsHost => Runtime.IsHost;

    /// <summary>True on a companion: it is paired with a host and keeps no tokens of its own.</summary>
    public bool IsCompanion => Runtime.IsCompanion;

    /// <summary>True when the feed's connections are kept on this machine, by this app or beside the Hub.</summary>
    public bool HasConnections => Runtime.IsOnThisMachine;

    /// <summary>Opens the host's Devices screen: pairing, and the paired devices.</summary>
    public async ValueTask OpenDevices(CancellationToken ct) => await Navigator.NavigateRouteAsync(this, "Devices", cancellation: ct);

    /// <summary>Opens a companion's Connect screen: its host, and pairing again.</summary>
    public async ValueTask OpenConnect(CancellationToken ct) => await Navigator.NavigateRouteAsync(this, "Connect", cancellation: ct);

    // ── Connections ─────────────────────────────────────────────────────────────

    /// <summary>The Jira row as it stands; renewed after connecting, testing or disconnecting.</summary>
    public IState<ConnectionRow> Jira => State.Async(this, LoadJiraRow);

    /// <summary>The site typed in the form.</summary>
    public IState<string> JiraSite => State<string>.Value(this, () => "");

    /// <summary>The email typed in the form.</summary>
    public IState<string> JiraEmail => State<string>.Value(this, () => "");

    /// <summary>
    /// The API token typed in the form. It only passes through here on its way to the secure store, is
    /// cleared once connected, and is never shown again.
    /// </summary>
    public IState<string> JiraToken => State<string>.Value(this, () => "");

    /// <summary>The projects (spaces) to watch, as typed: "SHOP, BILL".</summary>
    public IState<string> JiraProjects => State<string>.Value(this, () => "");

    /// <summary>The project that problems reported from the app are filed in, as typed; blank for the first watched.</summary>
    public IState<string> JiraReportProject => State<string>.Value(this, () => "");

    /// <summary>How the last action on the Jira row went.</summary>
    public IState<string> JiraMessage => State<string>.Value(this, () => "");

    /// <summary>True when this device can keep tokens in a secure store.</summary>
    public bool CanStoreSecrets => Connections.CanStoreSecrets;

    /// <summary>Checks the site, email and token with Jira, then keeps them.</summary>
    public async ValueTask ConnectJira(CancellationToken ct)
    {
        await JiraMessage.UpdateAsync(_ => "Connecting…", ct);
        var result = await Connections.ConnectJiraAsync(await JiraSite, await JiraEmail, await JiraToken, await JiraProjects, ct);
        if (result.Succeeded)
        {
            await JiraToken.UpdateAsync(_ => "", ct);
            Hub.RefreshSoon();
        }

        await JiraMessage.UpdateAsync(_ => result.Message, ct);
        await RefreshJira(ct);
    }

    /// <summary>Signs in with the stored token to check it still works.</summary>
    public async ValueTask TestJira(CancellationToken ct)
    {
        await JiraMessage.UpdateAsync(_ => "Testing…", ct);
        var result = await Connections.TestJiraAsync(ct);
        await JiraMessage.UpdateAsync(_ => result.Message, ct);
    }

    /// <summary>Saves the projects to watch.</summary>
    public async ValueTask SaveJiraProjects(CancellationToken ct)
    {
        await Connections.SaveJiraProjectsAsync(await JiraProjects, ct);
        await Connections.SaveJiraReportProjectAsync(await JiraReportProject, ct);
        Hub.RefreshSoon();
        var left = SettingsText.NotProjectKeys(await JiraProjects).AddRange(SettingsText.NotProjectKeys(await JiraReportProject));
        await JiraMessage.UpdateAsync(_ => SettingsText.Saved("the projects to watch, and the one for reports", left, "project keys, such as SHOP"), ct);
        await RefreshJira(ct);
    }

    /// <summary>Forgets the connection and removes its token from the secure store.</summary>
    public async ValueTask DisconnectJira(CancellationToken ct)
    {
        await Connections.DisconnectJiraAsync(ct);
        Hub.RefreshSoon();
        await JiraMessage.UpdateAsync(_ => "Disconnected. The token was removed from the secure store.", ct);
        await RefreshJira(ct);
    }

    private async ValueTask RefreshJira(CancellationToken ct)
    {
        var row = await LoadJiraRow(ct);
        await Jira.UpdateAsync(_ => row, ct);
    }

    private async ValueTask<ConnectionRow> LoadJiraRow(CancellationToken ct)
    {
        var connection = await Connections.GetJiraAsync(ct);
        if (connection is null)
        {
            return new ConnectionRow(false, "Jira", "Not connected", "", "", "");
        }

        await JiraSite.UpdateAsync(_ => connection.Site, ct);
        await JiraEmail.UpdateAsync(_ => connection.Email, ct);
        await JiraProjects.UpdateAsync(_ => string.Join(", ", connection.Projects), ct);
        await JiraReportProject.UpdateAsync(_ => connection.ReportProject, ct);
        var synced = Hub.Snapshot().Sources.FirstOrDefault(s => s.Id == "jira")?.LastFetched;
        var status = $"Connected as {connection.AccountName}"
            + (synced is { } at ? $"  ·  last synced {at.ToLocalTime():HH:mm}" : "");
        var projects = connection.Projects.IsEmpty ? "Every project" : string.Join(", ", connection.Projects);
        return new ConnectionRow(true, "Jira", status, connection.Site, connection.Email, projects);
    }

    // ── GitHub ──────────────────────────────────────────────────────────────────

    /// <summary>The GitHub row as it stands.</summary>
    public IState<ConnectionRow> GitHubRow => State.Async(this, LoadGitHubRow);

    /// <summary>
    /// The token typed in the form. It only passes through here on its way to the secure store, is cleared once
    /// connected, and is never shown again.
    /// </summary>
    public IState<string> GitHubToken => State<string>.Value(this, () => "");

    /// <summary>The repositories to watch, as typed: "owner/name, owner/other".</summary>
    public IState<string> GitHubRepositories => State<string>.Value(this, () => "");

    public IState<string> GitHubMessage => State<string>.Value(this, () => "");

    /// <summary>Checks the token with GitHub, then keeps it in the secure store.</summary>
    public async ValueTask ConnectGitHub(CancellationToken ct)
    {
        await GitHubMessage.UpdateAsync(_ => "Connecting…", ct);
        var typed = await GitHubRepositories;
        var result = await GitHub.ConnectAsync(await GitHubToken, typed, ct);
        if (result.Succeeded && SettingsText.NotRepositories(typed) is { Count: > 0 } left)
        {
            result = result with { Message = $"{result.Message} Left out {string.Join(", ", left)}: write repositories as owner/name." };
        }

        if (result.Succeeded)
        {
            await GitHubToken.UpdateAsync(_ => "", ct);
        }

        await GitHubMessage.UpdateAsync(_ => result.Message, ct);
        await RefreshGitHub(ct);
    }

    /// <summary>Saves the repositories to watch.</summary>
    public async ValueTask SaveGitHubRepositories(CancellationToken ct)
    {
        var typed = await GitHubRepositories;
        await GitHub.SaveRepositoriesAsync(typed, ct);
        await GitHubMessage.UpdateAsync(_ => SettingsText.Saved("the repositories to watch", SettingsText.NotRepositories(typed), "owner/name, such as octo-org/storefront"), ct);
        await RefreshGitHub(ct);
    }

    /// <summary>Forgets the account and removes the token from the secure store.</summary>
    public async ValueTask DisconnectGitHub(CancellationToken ct)
    {
        await GitHub.DisconnectAsync(ct);
        await GitHubMessage.UpdateAsync(_ => "Disconnected. The token was removed from the secure store.", ct);
        await RefreshGitHub(ct);
    }

    private async ValueTask RefreshGitHub(CancellationToken ct)
    {
        var row = await LoadGitHubRow(ct);
        await GitHubRow.UpdateAsync(_ => row, ct);
    }

    private async ValueTask<ConnectionRow> LoadGitHubRow(CancellationToken ct)
    {
        var saved = await GitHub.LoadAsync(ct);
        await GitHubRepositories.UpdateAsync(_ => string.Join(", ", saved.Repositories), ct);
        return saved.IsConnected
            ? new ConnectionRow(true, "GitHub", $"Connected as {saved.Login}", "", "", string.Join(", ", saved.Repositories))
            : new ConnectionRow(false, "GitHub", "Not connected", "", "", "");
    }

    // ── Teammates' agents ──────────────────────────────────────────────────────

    /// <summary>The folder shared with teammates, where their agents leave messages.</summary>
    public IState<string> TeamFolder => State.Async(this, async ct => (await Settings.LoadAsync(TeamSettings.Section, new TeamSettings(), ct)).Folder);

    /// <summary>Your name there.</summary>
    public IState<string> TeamMe => State.Async(this, async ct => (await Settings.LoadAsync(TeamSettings.Section, new TeamSettings(), ct)).Me);

    public IState<string> TeamMessage => State<string>.Value(this, () => "");

    /// <summary>Saves the shared folder and your name, and reads it at once.</summary>
    public async ValueTask SaveTeam(CancellationToken ct)
    {
        var folder = (await TeamFolder ?? "").Trim();
        var me = (await TeamMe ?? "").Trim();
        await Settings.SaveAsync(TeamSettings.Section, new TeamSettings(folder, me), ct);
        Hub.RefreshSoon();
        await TeamMessage.UpdateAsync(_ => folder.Length == 0 || me.Length == 0
            ? "Saved. Enter both the folder and your name to see teammates' messages."
            : Directory.Exists(folder) ? "Saved. Messages for you show in the feed." : $"Saved, but {folder} isn't there yet.", ct);
    }

    // ── Outlook ─────────────────────────────────────────────────────────────────

    /// <summary>The Outlook row as it stands.</summary>
    public IState<ConnectionRow> OutlookRow => State.Async(this, LoadOutlookRow);

    /// <summary>The application (client) ID of the app registration to sign in with.</summary>
    public IState<string> OutlookClientId => State<string>.Value(this, () => "");

    /// <summary>The directory to sign in to; "common" for any account.</summary>
    public IState<string> OutlookTenant => State<string>.Value(this, () => "common");

    /// <summary>Senders whose mail needs you, as typed.</summary>
    public IState<string> OutlookSenders => State<string>.Value(this, () => "");

    /// <summary>Words in a subject that make mail need you, as typed.</summary>
    public IState<string> OutlookKeywords => State<string>.Value(this, () => "");

    /// <summary>How signing in goes: the code to type and where, then the result.</summary>
    public IState<string> OutlookMessage => State<string>.Value(this, () => "");

    /// <summary>
    /// Signs in with Microsoft: shows a code to type on Microsoft's page, waits for you to finish there, then keeps
    /// the sign-in in the secure store. The app never sees your password.
    /// </summary>
    public async ValueTask SignInOutlook(CancellationToken ct)
    {
        await OutlookMessage.UpdateAsync(_ => "Asking Microsoft for a code…", ct);
        var (prompt, message) = await Outlook.StartSignInAsync(await OutlookClientId, await OutlookTenant, ct);
        await OutlookMessage.UpdateAsync(_ => message, ct);
        if (prompt is null)
        {
            return;
        }

        var result = await Outlook.FinishSignInAsync(prompt, ct);
        await OutlookMessage.UpdateAsync(_ => result.Message, ct);
        await RefreshOutlook(ct);
    }

    /// <summary>Saves which senders and words make mail need you.</summary>
    public async ValueTask SaveOutlookRules(CancellationToken ct)
    {
        await Outlook.SaveRulesAsync(await OutlookSenders, await OutlookKeywords, ct);
        await OutlookMessage.UpdateAsync(_ => "Saved the rules.", ct);
    }

    /// <summary>Signs out and removes the sign-in from the secure store.</summary>
    public async ValueTask DisconnectOutlook(CancellationToken ct)
    {
        await Outlook.DisconnectAsync(ct);
        await OutlookMessage.UpdateAsync(_ => "Signed out. The sign-in was removed from the secure store.", ct);
        await RefreshOutlook(ct);
    }

    private async ValueTask RefreshOutlook(CancellationToken ct)
    {
        var row = await LoadOutlookRow(ct);
        await OutlookRow.UpdateAsync(_ => row, ct);
    }

    private async ValueTask<ConnectionRow> LoadOutlookRow(CancellationToken ct)
    {
        var saved = await Outlook.LoadAsync(ct);
        await OutlookClientId.UpdateAsync(_ => saved.ClientId, ct);
        await OutlookTenant.UpdateAsync(_ => saved.Tenant, ct);
        await OutlookSenders.UpdateAsync(_ => string.Join(", ", saved.Senders), ct);
        await OutlookKeywords.UpdateAsync(_ => string.Join(", ", saved.Keywords), ct);
        return saved.IsSignedIn
            ? new ConnectionRow(true, "Outlook", $"Signed in as {saved.Account}", "", saved.Account, "")
            : new ConnectionRow(false, "Outlook", "Not connected", "", "", "");
    }

    // ── Board ───────────────────────────────────────────────────────────────────

    /// <summary>The scopes to pick from, with the one the board shows marked. The same choice as the board's own picker.</summary>
    public IListFeed<ScopeChoice> ScopeChoices => Feed.Combine(
            Feed.Async(async ct => (await Scopes.LoadAsync(ct)).Names),
            Feed.AsyncEnumerable(Scopes.WatchAsync))
        .Select(x => (IImmutableList<ScopeChoice>)x.Item1.Select(name => new ScopeChoice(name, name == x.Item2)).ToImmutableList())
        .AsListFeed();

    /// <summary>Shows another scope on the board.</summary>
    public async ValueTask PickScope(string name, CancellationToken ct) => await Scopes.SetAsync(name, ct);

    /// <summary>How many days back sessions that ended still show.</summary>
    public IState<double> HistoryDays => State.Async(this, async ct =>
            (double)(await Settings.LoadAsync(BoardSettings.Section, new BoardSettings(), ct)).HistoryDays)
        .ForEach(async (days, ct) => await Settings.SaveAsync(
            BoardSettings.Section, new BoardSettings(double.IsNaN(days) ? BoardSettings.DefaultHistoryDays : Math.Clamp((int)Math.Round(days), 1, 365)), ct));

    /// <summary>The scopes file, to edit by hand.</summary>
    public string ScopesFile => Scopes.FilePath ?? "";

    // ── Agents ──────────────────────────────────────────────────────────────────

    /// <summary>The agent tool found on this desktop, or where the agents run.</summary>
    public string AgentToolText => !Runtime.IsOnThisMachine
        ? "The agents run on the desktop this device is paired with."
        : StartFacts.AgentTool is { Length: > 0 } tool
            ? $"{tool} found on this desktop. Its sessions are on the board."
            : "No agent tool found on this desktop. Install Claude Code and start a session: it shows on the board on its own.";

    // ── Autopilot ───────────────────────────────────────────────────────────────

    /// <summary>Triggers and rules, limits and what never happens without you, in a line each.</summary>
    public IImmutableList<SettingsLine> AutopilotLines => SettingsText.Autopilot(Runtime.Board.Autopilot ?? new AutopilotState());

    /// <summary>Opens the Autopilot screen, where they are set.</summary>
    public async ValueTask OpenAutopilot(CancellationToken ct) => await Navigator.NavigateRouteAsync(this, "Autopilot", cancellation: ct);

    // ── Display ─────────────────────────────────────────────────────────────────

    /// <summary>What the system asks for, in a sentence.</summary>
    public string DisplaySystemText => SystemDisplay.System.SystemText;

    /// <summary>High contrast even when the system's is off. Applies the next time the app starts.</summary>
    public IState<bool> AlwaysHighContrast => State.Async(this, async ct =>
        (await Settings.LoadAsync(DisplaySettings.Section, new DisplaySettings(), ct)).AlwaysHighContrast);

    /// <summary>Fewer animations even when the system doesn't ask. Applies at once.</summary>
    public IState<bool> AlwaysReduceMotion => State.Async(this, async ct =>
        (await Settings.LoadAsync(DisplaySettings.Section, new DisplaySettings(), ct)).AlwaysReduceMotion);

    /// <summary>Turns "Always use high contrast" on or off, from its box.</summary>
    public async ValueTask SetHighContrast(bool on, CancellationToken ct)
    {
        await AlwaysHighContrast.UpdateAsync(_ => on, ct);
        await SaveDisplay(s => s with { AlwaysHighContrast = on }, ct);
    }

    /// <summary>Turns "Always reduce motion" on or off, from its box.</summary>
    public async ValueTask SetReduceMotion(bool on, CancellationToken ct)
    {
        await AlwaysReduceMotion.UpdateAsync(_ => on, ct);
        await SaveDisplay(s => s with { AlwaysReduceMotion = on }, ct);
    }

    /// <summary>What the app does now, and what waits for a restart.</summary>
    public IState<string> DisplayMessage => State<string>.Value(this, () => DisplayNow());

    private async ValueTask SaveDisplay(Func<DisplaySettings, DisplaySettings> change, CancellationToken ct)
    {
        var saved = change(await Settings.LoadAsync(DisplaySettings.Section, new DisplaySettings(), ct));
        await Settings.SaveAsync(DisplaySettings.Section, saved, ct);
        SystemDisplay.Update(saved);
        var restart = SystemDisplay.WouldBe(saved).HighContrast != SystemDisplay.Current.HighContrast;
        await DisplayMessage.UpdateAsync(_ => DisplayNow() + (restart ? " High contrast changes the next time the app starts." : ""), ct);
    }

    private static string DisplayNow() =>
        $"Now: high contrast {(SystemDisplay.Current.HighContrast ? "on" : "off")}, animations {(SystemDisplay.Current.ReduceMotion ? "reduced" : "on")}.";

    /// <summary>Light and dark don't apply while high contrast is on: the system's colours are used then.</summary>
    public bool ShowsThemeSwitch => !SystemDisplay.Current.HighContrast;

    /// <summary>Switches between the light and dark themes.</summary>
    public async ValueTask ToggleTheme() =>
        await Theme.SetThemeAsync(Theme.IsDark ? AppTheme.Light : AppTheme.Dark);

    /// <summary>Shows the first-run welcome again, on the board.</summary>
    public async ValueTask ShowWelcome(CancellationToken ct)
    {
        await WelcomeFile.SaveAsync(WelcomeFile.Load() with { Done = false }, ct);
        WelcomeRequest.Ask();
        await Navigator.NavigateBackAsync(this, cancellation: ct);
    }

    /// <summary>Back to the board.</summary>
    public async ValueTask GoBack(CancellationToken ct) => await Navigator.NavigateBackAsync(this, cancellation: ct);
}
