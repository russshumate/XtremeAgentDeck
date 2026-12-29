namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The first-run welcome, beside the board: the agent tool found, then answering from anywhere, pairing a device and
/// connecting the feeds, each skippable. It shows until it is closed once.
/// </summary>
public partial record BoardModel
{
    /// <summary>True while the welcome shows.</summary>
    public IState<bool> WelcomeOpen => State<bool>.Value(this, () =>
        FirstRun.ShowsOnStart(WelcomeFile.Load(), Runtime.IsOnThisMachine, App.IsSampleDemo(), StartFacts.FirstRunForced));

    /// <summary>The steps skipped this time.</summary>
    public IState<IImmutableSet<string>> WelcomeSkipped => State<IImmutableSet<string>>.Value(this, () => (IImmutableSet<string>)ImmutableHashSet<string>.Empty);

    /// <summary>Changes after a step is done here, so the steps are worked out again.</summary>
    public IState<int> WelcomeRound => State<int>.Value(this, () => 0);

    /// <summary>In the sample sessions, the hooks are only pretended: Claude Code's real settings are never touched.</summary>
    public IState<bool> SampleHooksInstalled => State<bool>.Value(this, () => false);

    /// <summary>What the welcome knows about this machine.</summary>
    private IFeed<WelcomeFacts> WelcomeFactsNow => Feed.Combine(AllSessions, FeedSnapshots, WelcomeRound, SampleHooksInstalled).Select(x =>
        new WelcomeFacts(
            AgentTool: Runtime.IsSample && App.IsSampleDemo() ? "Claude Code" : StartFacts.AgentTool,
            Sessions: x.Item1.Count,
            ShowsSamples: Runtime.IsSample && !App.IsSampleDemo(),
            HooksInstalled: Runtime.IsSample ? x.Item4 : HooksInstalledHere(),
            PairedDevices: Remote.View().Devices.Count,
            ConnectedFeeds: [.. x.Item2.Sources.Where(s => s.IsConnected).Select(s => s.Name)]));

    /// <summary>The steps not skipped, in order.</summary>
    public IListFeed<WelcomeStep> WelcomeSteps => Feed.Combine(WelcomeFactsNow, WelcomeSkipped)
        .Select(x => (IImmutableList<WelcomeStep>)FirstRun.Steps(x.Item1).Where(s => x.Item2?.Contains(s.Id) != true).ToImmutableList())
        .AsListFeed();

    /// <summary>One line under the heading.</summary>
    public IFeed<string> WelcomeSummary => Feed.Combine(WelcomeFactsNow, WelcomeSkipped)
        .Select(x => FirstRun.Summary(FirstRun.Steps(x.Item1), x.Item2?.ToHashSet() ?? []));

    /// <summary>"Show the made-up sample sessions instead", as saved.</summary>
    public IState<bool> WelcomeSamples => State<bool>.Value(this, () => WelcomeFile.Load().SampleSessions);

    /// <summary>How the last step went.</summary>
    public IState<string> WelcomeMessage => State<string>.Value(this, () => "");

    /// <summary>Does a step: installs the hooks, or opens Devices or Settings.</summary>
    public async ValueTask DoWelcomeStep(string id, CancellationToken ct)
    {
        switch (id)
        {
            case "hooks":
                await WelcomeMessage.UpdateAsync(_ => InstallHooksHere(), ct);
                await WelcomeRound.UpdateAsync(n => n + 1, ct);
                break;
            case "pair":
                await Navigator.NavigateViewModelAsync<SettingsModel>(this, cancellation: ct);
                await Navigator.NavigateRouteAsync(this, "Devices", cancellation: ct);
                break;
            case "feeds":
                await Navigator.NavigateViewModelAsync<SettingsModel>(this, cancellation: ct);
                break;
        }
    }

    /// <summary>Leaves a step out this time.</summary>
    public async ValueTask SkipWelcomeStep(string id, CancellationToken ct) =>
        await WelcomeSkipped.UpdateAsync(s => (s ?? ImmutableHashSet<string>.Empty).Add(id), ct);

    /// <summary>Shows the welcome again, as asked from Settings.</summary>
    public async ValueTask OpenWelcome(CancellationToken ct)
    {
        await WelcomeSkipped.UpdateAsync(_ => ImmutableHashSet<string>.Empty, ct);
        await WelcomeRound.UpdateAsync(n => n + 1, ct);
        await WelcomeOpen.UpdateAsync(_ => true, ct);
    }

    /// <summary>Closes the welcome for good. Settings can show it again.</summary>
    public async ValueTask CloseWelcome(CancellationToken ct)
    {
        await WelcomeOpen.UpdateAsync(_ => false, ct);
        await WelcomeFile.SaveAsync(WelcomeFile.Load() with { Done = true }, ct);
    }

    /// <summary>Shows the made-up sample sessions instead of the real ones, or the real ones again, from the next start.</summary>
    public async ValueTask SetWelcomeSamples(bool on, CancellationToken ct)
    {
        await WelcomeSamples.UpdateAsync(_ => on, ct);
        await WelcomeFile.SaveAsync(WelcomeFile.Load() with { SampleSessions = on }, ct);
        await WelcomeMessage.UpdateAsync(_ => on == Runtime.IsSample
            ? ""
            : on ? "The sample sessions show the next time the app starts." : "Your own sessions show the next time the app starts.", ct);
    }

    private bool HooksInstalledHere()
    {
        try
        {
            return Runtime.IsOnThisMachine && HookInstaller.IsInstalled(HookInstaller.UserSettingsPath());
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private string InstallHooksHere()
    {
        if (Runtime.IsSample)
        {
            _ = SampleHooksInstalled.UpdateAsync(_ => true, CancellationToken.None);
            return "Installed (the sample sessions only pretend: Claude Code's settings weren't touched).";
        }

        try
        {
            HookInstaller.Install(HookInstaller.UserSettingsPath(), HookInstaller.CommandFor(Environment.ProcessPath ?? "XtremeAgentDeck"));
            return "Installed. New sessions use the hooks; restart open ones to pick them up.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return $"Couldn't install the hooks: {e.Message}";
        }
    }
}
