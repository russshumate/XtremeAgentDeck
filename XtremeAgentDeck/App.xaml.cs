using System.Diagnostics.CodeAnalysis;
using Uno.Resizetizer;

namespace XtremeAgentDeck;

public partial class App : Application
{
    /// <summary>
    /// Initializes the singleton application object. This is the first line of authored code
    /// executed, and as such is the logical equivalent of main() or WinMain().
    /// </summary>
    public App()
    {
        this.InitializeComponent();

        // Errors are kept among the last log lines, so a report of a problem can say what went wrong.
        UnhandledException += (_, e) => RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} Error: {e.Exception?.GetType().Name}: {e.Message}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
            RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} Error in the background: {e.Exception.InnerException?.GetType().Name}: {e.Exception.InnerException?.Message}");
    }

    protected Window? MainWindow { get; private set; }
    protected IHost? Host { get; private set; }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Uno.Extensions APIs are used in a way that is safe for trimming in this template context.")]
    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A second copy of the app on this machine (a companion beside its host) keeps its own data folder.
        if (ArgumentAfter("--data-dir") is { } dataDir)
        {
            AppData.UseFolder(dataDir);
        }

        var builder = this.CreateBuilder(args)
            // Add navigation support for toolkit controls such as TabBar and NavigationView
            .UseToolkitNavigation()
            .Configure(host => host
#if DEBUG
                // Switch to Development environment when running in DEBUG
                .UseEnvironment(Environments.Development)
#endif
                .UseLogging(configure: (context, logBuilder) =>
                {
                    // Configure log levels for different categories of logging
                    logBuilder
                        .SetMinimumLevel(
                            context.HostingEnvironment.IsDevelopment() ?
                                LogLevel.Information :
                                LogLevel.Warning)

                        // Default filters for core Uno Platform namespaces
                        .CoreLogLevel(LogLevel.Warning);

                    // The last lines stay in memory, masked into a report when you report a problem.
                    logBuilder.AddProvider(new RecentLogProvider(RecentLog.Shared));

                    // Uno Platform namespace filter groups
                    // Uncomment individual methods to see more detailed logging
                    //// Generic Xaml events
                    //logBuilder.XamlLogLevel(LogLevel.Debug);
                    //// Layout specific messages
                    //logBuilder.XamlLayoutLogLevel(LogLevel.Debug);
                    //// Storage messages
                    //logBuilder.StorageLogLevel(LogLevel.Debug);
                    //// Binding related messages
                    //logBuilder.XamlBindingLogLevel(LogLevel.Debug);
                    //// Binder memory references tracking
                    //logBuilder.BinderMemoryReferenceLogLevel(LogLevel.Debug);
                    //// DevServer and HotReload related
                    //logBuilder.HotReloadCoreLogLevel(LogLevel.Information);
                    //// Debug JS interop
                    //logBuilder.WebAssemblyLogLevel(LogLevel.Debug);

                }, enableUnoLogging: true)
                .UseConfiguration(configure: configBuilder =>
                    configBuilder
                        .EmbeddedSource<App>()
                        .Section<AppConfig>()
                )
                .UseHttp((context, services) => {
#if DEBUG
                // DelegatingHandler will be automatically injected
                services.AddTransient<DelegatingHandler, DebugHttpHandler>();
#endif

})
                .ConfigureServices((context, services) =>
                {
                    services.AddSingleton(TimeProvider.System);
                    services.AddSingleton<IArchiveStore>(_ => IsSampleMode()
                        ? JsonFileArchiveStore.ForCurrentUser("sample-archive.json")
                        : JsonFileArchiveStore.ForCurrentUser());

                    // The host: an engine over this desktop's agents. The board on this desktop is a companion
                    // like any other, reading the engine through the local link. A companion elsewhere reads its
                    // host over the network, once paired.
                    services.AddSingleton(sp =>
                    {
                        if (IsCompanionMode())
                        {
                            return HostRuntime.ForCompanion();
                        }

                        var agents = ChooseSessionSource(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ISettingsStore>());
                        var time = sp.GetRequiredService<TimeProvider>();
                        // The sample host starts make-believe sessions: nothing touches a repository in a demo.
                        var sampleStarter = agents is SampleSessionSource sampleAgents ? new SampleSessionStarter(sampleAgents, time) : null;
                        ISessionStarter starter = sampleStarter is not null
                            ? sampleStarter
                            : new SessionStarter(
                                new ClaudeCodeLauncher(),
                                isSupported: OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
                        // Heavy builds and test runs take turns across every agent; the hooks hold one until there is a slot.
                        var heavyJobs = new HeavyJobGate(time);
                        IAgentControl control;
                        if (agents is SampleSessionSource samples)
                        {
                            control = new SampleAgentControl(samples, time);
                        }
                        else
                        {
                            // Claude Code's hooks call the host here; the deck's hook command finds it through hooks.json.
                            var broker = new HookBroker(time) { HeavyJobs = heavyJobs };
                            var endpoint = new HookEndpoint(broker);
                            endpoint.Start(HookEndpointInfo.DefaultPath);
                            control = new ClaudeCodeControl(broker, new ClaudeCodeLauncher(), new SystemProcessControl());
                        }

                        // The host keeps the paused sessions, so a pause made on any device shows on every device.
                        var pauses = agents is SampleSessionSource
                            ? JsonFilePauseStore.ForCurrentUser("sample-paused.json")
                            : JsonFilePauseStore.ForCurrentUser();
                        var runtime = HostRuntime.ForHost(agents, starter, control, isSample: agents is SampleSessionSource, pauses);
                        // The autopilot works next to the engine: trigger rules, limits and guardrails, kept on the host.
                        var hub = sp.GetRequiredService<FeedHub>();
                        var scopes = sp.GetRequiredService<IScopeStore>();
                        var autopilot = new Autopilot(
                            runtime.Engine!,
                            sp.GetRequiredService<ISettingsStore>(),
                            time,
                            agents is SampleSessionSource ? new InMemorySettingsStore() : new JsonFileSettingsStore(AppData.PathOf("autopilot.json")))
                        {
                            RepositoryExists = agents is SampleSessionSource ? _ => true : Directory.Exists,
                            HeavyJobs = heavyJobs,
                            // Today's spend, from the usage the agent tool records (made up on the sample host).
                            Spend = agents as ISpendMeter,
                            // Housekeeping: the worktrees made for sessions, disk space, and running agents (made up on the sample host).
                            WorktreeKeeper = agents is SampleSessionSource ? new SampleWorktreeKeeper(time) : new GitWorktreeKeeper(),
                            MoreRepositories = async ct => [.. (await scopes.LoadAsync(ct)).Scopes.SelectMany(scope => scope.Repositories)],
                            ArchivedSessions = async ct => (await sp.GetRequiredService<IArchiveStore>().LoadAsync(ct)).Keys.ToHashSet(),
                            // What a finished session changed, for review in the app (made up on the sample host).
                            ChangesOf = agents is SampleSessionSource ? card => SampleDiffs.For(card.Branch) : card => GitDiff.Read(card.Folder),
                            // Finished work is followed to its pull request, merge, deployment and ticket (made up on the sample host).
                            Follower = new WorkFollower(
                                agents is SampleSessionSource
                                    ? new SamplePullRequests(time)
                                    : new GitHubPullRequests(sp.GetRequiredService<GitHubConnection>(), sp.GetRequiredService<GitHubClient>()),
                                time)
                            {
                                RepositoryOf = agents is SampleSessionSource ? _ => "example/agent-deck" : WorkFollower.FromGitRemote,
                                TicketOf = card => TicketKeys.In(card)
                                    .Select(key => hub.Snapshot().Tickets.TryGetValue(key, out var ticket) ? ((string Key, bool? Closed)?)(key, ticket.IsDone) : null)
                                    .FirstOrDefault(t => t is not null),
                            },
                            SourceNames = [.. hub.Sources.Select(s => s.Name)],
                            // A rule with no repository starts in the scope's, when the item's scope has exactly one.
                            RepositoryFor = async (item, ct) => (await scopes.LoadAsync(ct)).Scopes
                                .FirstOrDefault(scope => scope.Repositories.Count == 1 && new FeedQuery(scope).Includes(item))?.Repositories[0],
                        };
                        runtime.Autopilot = autopilot;
                        // Actions an agent never takes without you stop for approval in unattended sessions.
                        switch (control)
                        {
                            case ClaudeCodeControl claude:
                                claude.Broker.Guard = autopilot.GuardFor;
                                break;
                            case SampleAgentControl sample:
                                sample.Guard = (card, tool, request) => autopilot.GuardFor(tool, request, card.Folder, card.Title);
                                sample.Starter = sampleStarter;
                                break;
                        }

                        _ = StartAutopilotAsync(autopilot, hub, agents is SampleSessionSource, runtime.Stopping);
                        OpenLocalDoor(runtime.Engine!);
                        return runtime;
                    });
                    // Opening a session in Claude Desktop happens on the desktop that runs it.
                    services.AddSingleton<ISessionOpener>(_ => IsCompanionMode() ? new NoSessionOpener()
                        : IsSampleMode() ? new SampleSessionOpener()
                        : new ClaudeDesktopOpener(new SystemProcessRunner(), new ClaudeCodeLauncher()));
                    services.AddSingleton<RemoteAccess>();
                    services.AddSingleton<DeckNotifications>();
                    services.AddSingleton<CompanionConnection>();
                    services.AddSingleton<ISessionSource>(sp => sp.GetRequiredService<HostRuntime>().Board);
                    services.AddSingleton<ISessionStarter>(sp => sp.GetRequiredService<HostRuntime>().Starter);
                    // The Shelf is kept by whoever shows the board.
                    services.AddSingleton<IShelfStore>(_ => IsSampleMode()
                        ? JsonFileShelfStore.ForCurrentUser("sample-shelf.json")
                        : JsonFileShelfStore.ForCurrentUser());
                    // Which feed items you have seen, for Unread only.
                    services.AddSingleton<IFeedSeenStore>(sp => IsSampleMode()
                        ? new InMemoryFeedSeenStore(sp.GetRequiredService<TimeProvider>())
                        : JsonFileFeedSeenStore.ForCurrentUser(sp.GetRequiredService<TimeProvider>()));
                    // Dismissed and snoozed feed items are kept by whoever shows the board.
                    services.AddSingleton<IFeedHiddenStore>(_ => IsSampleMode() ? new InMemoryFeedHiddenStore() : JsonFileFeedHiddenStore.ForCurrentUser());
                    services.AddSingleton<IScopeStore>(_ => IsSampleMode()
                        ? new NoScopeStore()
                        : new JsonFileScopeStore(ScopesFilePath()));

                    // Feed sources: every one plugs in as an IFeedSource; the hub polls each on its own schedule.
                    if (IsCompanionMode())
                    {
                        // The feed lives on the host, with its tokens; a companion has no sources of its own yet.
                    }
                    else if (IsSampleMode())
                    {
                        services.AddSingleton<IFeedSource>(sp => new SampleFeedSource(sp.GetRequiredService<TimeProvider>()));
                        services.AddSingleton<IFeedSource>(sp => new SampleMailSource(sp.GetRequiredService<TimeProvider>()));
                        services.AddSingleton<IFeedSource>(sp => new SampleTeamSource(sp.GetRequiredService<TimeProvider>()));
                        services.AddSingleton<IFeedSource>(sp => new SampleGitHubSource(sp.GetRequiredService<TimeProvider>()));
                    }
                    else
                    {
                        services.AddSingleton<IFeedSource>(sp => new JiraFeedSource(
                            sp.GetRequiredService<ConnectionService>(), sp.GetRequiredService<JiraClient>()));
                        services.AddSingleton<IFeedSource>(sp => new OutlookFeedSource(
                            sp.GetRequiredService<OutlookConnection>(), sp.GetRequiredService<GraphMailClient>(), sp.GetRequiredService<TimeProvider>()));
                        services.AddSingleton<IFeedSource>(sp => new TeamFeedSource(sp.GetRequiredService<ISettingsStore>()));
                        services.AddSingleton<IFeedSource>(sp => new GitHubFeedSource(
                            sp.GetRequiredService<GitHubConnection>(), sp.GetRequiredService<GitHubClient>(), sp.GetRequiredService<TimeProvider>()));
                    }

                    services.AddSingleton<ScopeSelection>();

                    // Settings: one file, a section per feature. Tokens go to the operating system's secure store.
                    services.AddSingleton<ISettingsStore>(_ => IsSampleMode() && !IsCompanionMode()
                        ? new InMemorySettingsStore()
                        : new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath));
                    // Phones keep the companion's device key in the app's private storage, so a paired phone stays paired.
                    services.AddSingleton<ISecretStore>(_ =>
                        OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() ? new AppFileSecretStore(AppData.PathOf("device-secrets.json"))
                        : IsSampleMode() ? new InMemorySecretStore()
                        : SecretStores.ForThisMachine());
                    services.AddSingleton(_ => new JiraClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
                    services.AddSingleton<ConnectionService>();
                    // GitHub: a token in the secure store, and the repositories to watch.
                    services.AddSingleton(_ => new GitHubClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
                    services.AddSingleton(sp => new GitHubConnection(
                        sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<GitHubClient>()));
                    // Outlook: Microsoft's sign-in (device code) and Graph. The sign-in is kept in the secure store.
                    services.AddSingleton(_ => new MicrosoftSignIn(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
                    services.AddSingleton(_ => new GraphMailClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
                    services.AddSingleton(sp => new OutlookConnection(
                        sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ISecretStore>(),
                        sp.GetRequiredService<MicrosoftSignIn>(), sp.GetRequiredService<GraphMailClient>(), sp.GetRequiredService<TimeProvider>()));

                    services.AddSingleton(sp =>
                    {
                        var hub = new FeedHub(sp.GetServices<IFeedSource>(), sp.GetRequiredService<TimeProvider>()) { Log = RecentLog.Shared };
                        // A connection that changed is read again at once.
                        sp.GetRequiredService<ConnectionService>().Changed += (_, _) => hub.RefreshSoon();
                        sp.GetRequiredService<OutlookConnection>().Changed += (_, _) => hub.RefreshSoon();
                        sp.GetRequiredService<GitHubConnection>().Changed += (_, _) => hub.RefreshSoon();
                        return hub;
                    });
                })
                .UseNavigation(ReactiveViewModelMappings.ViewModelMappings, RegisterRoutes)
            );
        MainWindow = builder.Window;
        MainWindow.Title = WorktreeName.AddTo("XtremeAgentDeck", AppContext.BaseDirectory);

        #if DEBUG
        MainWindow.UseStudio();
#endif
                MainWindow.SetWindowIcon();

        var invite = IsCompanionMode() ? ArgumentAfter("--pair") : null;
        var paired = !IsCompanionMode() || IsLocalHubMode() || invite is not null || IsPairedCompanion();
        Host = await MainWindow.InitializeNavigationAsync(
            () => Task.FromResult(builder.Build()),
            initialRoute: paired ? "Board" : "Connect"
        );

        // Open the host's door if it was left open, or connect the companion to its host.
        var remote = Host.Services.GetRequiredService<RemoteAccess>();
        var companion = Host.Services.GetRequiredService<CompanionConnection>();
        _ = remote.IsAvailable ? remote.InitializeAsync(CancellationToken.None) : StartCompanionAsync(companion, invite);

        // --ui-test <report.xml>: run the app's own UI checks, write the report, and end with their exit code.
        if (UiSelfTest.ReportPathFromArgs() is { } report)
        {
            var code = await new UiSelfTest(MainWindow, report).RunAsync();
            EndWith(code);
        }
    }

    /// <summary>
    /// Ends the UI checks with their exit code. On Linux it skips the native clean-up of a normal exit: the window's
    /// drawing threads are still running then, and now and then crash on what was just cleaned up, which would fail
    /// checks that all passed. The report is written by now, so nothing is lost.
    /// </summary>
    private static void EndWith(int code)
    {
        Console.Out.Flush();
        Console.Error.Flush();
        if (OperatingSystem.IsLinux())
        {
            ExitNow(code);
        }

        Environment.Exit(code);
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "_exit")]
    private static extern void ExitNow(int code);

    /// <summary>
    /// The real Claude Code sessions on a desktop that has them; the made-up sample sessions
    /// anywhere else, or when asked for with XTREMEAGENTDECK_SAMPLE_SESSIONS=1 or the
    /// --sample-sessions argument (for screenshots and demos).
    /// </summary>
    private static ISessionSource ChooseSessionSource(TimeProvider time, ISettingsStore settings)
    {
        var wantSample = IsSampleMode();
        var isDesktop = OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
        if (!wantSample && isDesktop)
        {
            // Read once at start: a new history window applies the next time the app starts.
            var board = settings.LoadAsync(BoardSettings.Section, new BoardSettings(), CancellationToken.None).AsTask().GetAwaiter().GetResult();
            // --claude-home <folder> reads another Claude Code data folder (CLAUDE_CONFIG_DIR does the same), for checks.
            var options = new ClaudeCodeOptions { RecentWindow = board.HistoryWindow };
            options = ArgumentAfter("--claude-home") is { } home ? options with { Home = Path.GetFullPath(home) } : options;
            var claude = new ClaudeCodeSessionSource(options, time);
            if (claude.IsAvailable)
            {
                return claude;
            }
        }

        return new SampleSessionSource(time);
    }

    /// <summary>
    /// Connects the companion to its host; with --pair &lt;link&gt; (an invite opened from the host's screen), pairs first,
    /// under the name given with --device-name if there is one.
    /// </summary>
    private static async Task StartCompanionAsync(CompanionConnection companion, string? invite)
    {
        if (IsLocalHubMode())
        {
            await companion.UseLocalHubAsync(LocalHubPath());
            return;
        }

        await companion.InitializeAsync(CancellationToken.None);
        if (invite is not null)
        {
            await companion.PairAsync(invite, "", ArgumentAfter("--device-name") ?? "", CancellationToken.None);
        }
    }

    /// <summary>
    /// True when this copy is a companion of a host elsewhere: always in a browser or on a phone, and on a desktop when
    /// started with --companion.
    /// </summary>
    internal static bool IsCompanionMode() =>
        Environment.GetCommandLineArgs().Contains("--companion", StringComparer.OrdinalIgnoreCase)
        || IsLocalHubMode()
        || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());

    /// <summary>True when this copy is only a Deck for the Hub on the same machine: started with --local-hub.</summary>
    private static bool IsLocalHubMode() =>
        Environment.GetCommandLineArgs().Contains("--local-hub", StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the Hub on this machine says how to reach it; the sample sessions get a file of their own.</summary>
    private static string LocalHubPath() => IsSampleMode() ? AppData.PathOf("sample-hub.json") : LocalHubInfo.DefaultPath;

    /// <summary>
    /// Reads the autopilot's saved settings. The sample host starts with two example rules, off, so the screen has
    /// something to show; nothing runs until you turn triggers on.
    /// </summary>
    private static async Task StartAutopilotAsync(Autopilot autopilot, FeedHub hub, bool isSample, CancellationToken ct)
    {
        try
        {
            await autopilot.LoadAsync(ct);
            if (isSample && autopilot.Triggers.Rules.IsEmpty)
            {
                await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveTriggersCommand(SampleRules.Triggers), ct);
                // The samples have six agents at work already; room for two more before work waits.
                await autopilot.ExecuteAsync(DeviceRef.ThisDesktop, new SaveLimitsCommand(new LimitSettings { MaxAgents = 8 }), ct);
            }

            await autopilot.RunAsync(hub.WatchAsync(ct), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} The autopilot couldn't start: {e.Message}");
        }
    }

    /// <summary>Lets a Deck on this machine connect without pairing. The app works without it, so a failure is only logged.</summary>
    private static void OpenLocalDoor(HostEngine engine)
    {
        try
        {
            new LocalHubEndpoint(engine, Environment.MachineName).Start(LocalHubPath());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} The local connection for a separate Deck couldn't open: {e.Message}");
        }
    }

    /// <summary>True when the companion has a host saved, so the board can open first.</summary>
    private static bool IsPairedCompanion()
    {
        var store = OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            ? null
            : new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath);
        return store?.LoadAsync(CompanionSettings.Section, new CompanionSettings(), CancellationToken.None).AsTask().GetAwaiter().GetResult().Host is not null;
    }

    /// <summary>The value after an argument, such as the folder after --data-dir.</summary>
    private static string? ArgumentAfter(string name)
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    /// <summary>True when the made-up sample data was asked for, or there is no desktop to read real sessions from.</summary>
    private static bool IsSampleMode() =>
        Environment.GetEnvironmentVariable("XTREMEAGENTDECK_SAMPLE_SESSIONS") == "1"
        || Environment.GetCommandLineArgs().Contains("--sample-sessions", StringComparer.OrdinalIgnoreCase)
        || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());

    /// <summary>
    /// The file with the board's scopes: the one given with --scopes &lt;file&gt; or
    /// XTREMEAGENTDECK_SCOPES, otherwise scopes.json in the app's data folder.
    /// </summary>
    private static string ScopesFilePath()
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.FindIndex(args, a => a.Equals("--scopes", StringComparison.OrdinalIgnoreCase));
        if (at >= 0 && at + 1 < args.Length)
        {
            return Path.GetFullPath(args[at + 1]);
        }

        return Environment.GetEnvironmentVariable("XTREMEAGENTDECK_SCOPES") is { Length: > 0 } fromEnvironment
            ? Path.GetFullPath(fromEnvironment)
            : JsonFileScopeStore.DefaultPath;
    }

    private static void RegisterRoutes(IViewRegistry views, IRouteRegistry routes)
    {
        views.Register(
            new ViewMap<BoardPage, BoardModel>(),
            new ViewMap<SettingsPage, SettingsModel>(),
            new ViewMap<DevicesPage, DevicesModel>(),
            new ViewMap<ConnectPage, ConnectModel>(),
            new ViewMap<AutopilotPage, AutopilotModel>()
        );

        routes.Register(
            new RouteMap("Board", View: views.FindByViewModel<BoardModel>(), IsDefault: true),
            new RouteMap("Settings", View: views.FindByViewModel<SettingsModel>()),
            new RouteMap("Devices", View: views.FindByViewModel<DevicesModel>()),
            new RouteMap("Connect", View: views.FindByViewModel<ConnectModel>()),
            new RouteMap("Autopilot", View: views.FindByViewModel<AutopilotModel>())
        );
    }
}
