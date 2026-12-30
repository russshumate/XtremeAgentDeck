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

    /// <summary>The main window, for the windows that views pop out into.</summary>
    internal static Window? Main { get; private set; }
    protected IHost? Host { get; private set; }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Uno.Extensions APIs are used in a way that is safe for trimming in this template context.")]
    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // A second copy of the app on this machine (a companion beside its host) keeps its own data folder.
        if (ArgumentAfter("--data-dir") is { } dataDir)
        {
            AppData.UseFolder(dataDir);
        }

        ChooseHostOrDeck();

        // High contrast and less motion, as the system asks (and Settings > Display adds); before the window is made.
        SystemDisplay.Apply(LoadDisplaySettings(), Environment.GetCommandLineArgs());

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
                            return HostRuntime.ForCompanion(IsLocalHubMode(), IsLocalHubMode() && IsSampleMode());
                        }

                        var settings = sp.GetRequiredService<ISettingsStore>();
                        var time = sp.GetRequiredService<TimeProvider>();
                        var agents = ChooseSessionSource(time, settings);

                        // The host reads the same feed, scopes and archive as this app's own board.
                        var sources = new HostSources(
                            sp.GetRequiredService<FeedHub>(),
                            agents is SampleSessionSource ? new SamplePullRequests(time) : new GitHubPullRequests(sp.GetRequiredService<GitHubConnection>(), sp.GetRequiredService<GitHubClient>()),
                            sp.GetRequiredService<IScopeStore>(),
                            sp.GetRequiredService<IArchiveStore>())
                        {
                            // Shelved sessions hold Long slots, so the host's limits read the same Shelf.
                            Shelf = sp.GetRequiredService<IShelfStore>(),
                        };
                        var hub = new HubHost(agents, sources, settings, sp.GetRequiredService<ISecretStore>(), time, Log);

                        // Another copy with the sample sessions may be the host for a separate Deck already.
                        hub.Start(_hubLock is not null ? LocalHubPath() : null);
                        return HostRuntime.ForHost(hub);
                    });
                    // Opening a session in Claude Desktop happens on the desktop that runs it.
                    services.AddSingleton<ISessionOpener>(_ => IsCompanionMode() && !IsLocalHubMode() ? new NoSessionOpener()
                        : IsSampleMode() ? new SampleSessionOpener()
                        : new ClaudeDesktopOpener(new TerminalProcessRunner(), new ClaudeCodeLauncher()));
                    services.AddSingleton(sp => sp.GetRequiredService<HostRuntime>().Hub?.Remote ?? new RemoteAccess(
                        engine: null, isSample: false, sp.GetRequiredService<ISettingsStore>(), sp.GetRequiredService<ISecretStore>(), sp.GetRequiredService<TimeProvider>()));
                    services.AddSingleton<DeckNotifications>();
                    services.AddSingleton<CompanionConnection>();
                    services.AddSingleton<ISessionSource>(sp => sp.GetRequiredService<HostRuntime>().Board);
                    services.AddSingleton<ISessionStarter>(sp => sp.GetRequiredService<HostRuntime>().Starter);
                    // The Shelf is kept by whoever shows the board.
                    services.AddSingleton<IShelfStore>(_ => IsSampleMode()
                        ? JsonFileShelfStore.ForSamples()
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
                    if (IsCompanionMode() && !IsLocalHubMode())
                    {
                        // The feed lives on the host's machine, with its tokens; a companion elsewhere has no sources of its own yet.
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

                    services.AddSingleton(sp => new AppUpdater(ChooseUpdateFeed(sp), sp.GetRequiredService<TimeProvider>(), Log));
                    services.AddSingleton<UpdateRestart>();

                    // Settings: one file, a section per feature. Tokens go to the operating system's secure store.
                    services.AddSingleton<ISettingsStore>(_ => IsSampleMode() && (!IsCompanionMode() || IsLocalHubMode())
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
        Main = MainWindow;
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

        _ = Host.Services.GetRequiredService<AppUpdater>().RunAsync(CancellationToken.None);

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
        if (IsSampleDemo())
        {
            StartFacts.AgentTool = "Claude Code"; // The sample sessions play Claude Code's, for demos and the UI checks.
        }

        var isDesktop = OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

        // The sample sessions chosen in the welcome (not for a demo): the welcome still says whether Claude Code is here.
        if ((!wantSample || (SamplesChosenInWelcome() && !IsSampleDemo())) && isDesktop)
        {
            // --claude-home <folder> reads another Claude Code data folder (CLAUDE_CONFIG_DIR does the same), for checks.
            var claude = HubHost.ClaudeSessions(settings, ArgumentAfter("--claude-home"), time);
            if (claude.IsAvailable)
            {
                StartFacts.AgentTool = "Claude Code";
                if (!wantSample)
                {
                    return claude;
                }
            }
        }

        return new SampleSessionSource(time);
    }

    /// <summary>
    /// Where this copy's new versions come from: the project's releases for an installed copy, made-up ones with the
    /// sample sessions, none anywhere else.
    /// </summary>
    private static IUpdateFeed ChooseUpdateFeed(IServiceProvider services)
    {
#if __DESKTOP__
        return IsSampleMode() ? new SampleUpdateFeed() : new InstalledApp(BuildInfo.UpdateFeed, () => CloseAsync(services));
#else
        return new NoUpdateFeed();
#endif
    }

    /// <summary>Closes the host's doors before the app ends, without waiting long for one that hangs.</summary>
    private static async Task CloseAsync(IServiceProvider services)
    {
        try
        {
            if (services.GetRequiredService<HostRuntime>().Hub is { } hub)
            {
                await hub.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            }

            _hubLock?.Dispose();
        }
        catch (Exception e)
        {
            Log($"Closing before the update failed: {e.Message}");
        }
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
        !IsWebDemo
        && (Environment.GetCommandLineArgs().Contains("--companion", StringComparer.OrdinalIgnoreCase)
        || IsLocalHubMode()
        || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()));

    /// <summary>
    /// The hosted web demo (built with -p:WebDemo=true): in a browser, this copy is a host of its own with the sample
    /// sessions, so a visitor sees the board at work without a desktop to pair with.
    /// </summary>
    internal static bool IsWebDemo =>
#if WEB_DEMO
        OperatingSystem.IsBrowser();
#else
        false;
#endif

    private static HubLock? _hubLock;
    private static bool _isHubRunning;

    /// <summary>
    /// The sessions of one machine have one host. When the Hub (or another copy of the app) is it already, this copy is
    /// a Deck for it; otherwise this copy is the host for as long as it runs.
    /// </summary>
    private static void ChooseHostOrDeck()
    {
        if (IsCompanionMode() || IsWebDemo)
        {
            return;
        }

        try
        {
            _hubLock = HubLock.TryTake(HubLock.PathFor(IsSampleMode()));

            // Any number of copies may show the sample sessions, each its own.
            _isHubRunning = _hubLock is null && !IsSampleMode();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"Couldn't check for a running Hub: {e.Message}");
        }
    }

    /// <summary>
    /// True when this copy is only a Deck for the Hub on the same machine: one is running, or it was started with
    /// --local-hub.
    /// </summary>
    private static bool IsLocalHubMode() =>
        _isHubRunning || Environment.GetCommandLineArgs().Contains("--local-hub", StringComparer.OrdinalIgnoreCase);

    /// <summary>Where the Hub on this machine says how to reach it; the sample sessions get a file of their own.</summary>
    private static string LocalHubPath() => LocalHubInfo.PathFor(IsSampleMode());

    private static void Log(string line) => RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} {line}");

    /// <summary>True when the companion has a host saved, so the board can open first.</summary>
    private static bool IsPairedCompanion()
    {
        var store = OperatingSystem.IsBrowser() || OperatingSystem.IsAndroid() || OperatingSystem.IsIOS()
            ? null
            : new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath);
        return store?.LoadAsync(CompanionSettings.Section, new CompanionSettings(), CancellationToken.None).AsTask().GetAwaiter().GetResult().Host is not null;
    }

    /// <summary>The saved Display settings; the sample sessions keep none, so they follow the system and the arguments.</summary>
    private static DisplaySettings LoadDisplaySettings()
    {
        if (IsSampleMode() || OperatingSystem.IsBrowser())
        {
            return new DisplaySettings();
        }

        try
        {
            // Off the UI thread: waiting there on the file's async read would wait for itself.
            return Task.Run(async () => await new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath)
                .LoadAsync(DisplaySettings.Section, new DisplaySettings(), CancellationToken.None)).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new DisplaySettings();
        }
    }

    /// <summary>The value after an argument, such as the folder after --data-dir.</summary>
    private static string? ArgumentAfter(string name)
    {
        var args = Environment.GetCommandLineArgs();
        var at = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    /// <summary>
    /// True when the made-up sample data was asked for (for a demo, or in the welcome), or there is no desktop to read
    /// real sessions from.
    /// </summary>
    private static bool IsSampleMode() =>
        IsSampleDemo()
        || !(OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        || SamplesChosenInWelcome();

    /// <summary>The sample sessions asked for at start, with XTREMEAGENTDECK_SAMPLE_SESSIONS=1 or --sample-sessions.</summary>
    internal static bool IsSampleDemo() =>
        IsWebDemo
        || Environment.GetEnvironmentVariable("XTREMEAGENTDECK_SAMPLE_SESSIONS") == "1"
        || Environment.GetCommandLineArgs().Contains("--sample-sessions", StringComparer.OrdinalIgnoreCase);

    private static bool? _samplesChosen;

    /// <summary>The welcome's "show sample sessions" box, read once from the settings file.</summary>
    private static bool SamplesChosenInWelcome() =>
        _samplesChosen ??= !IsCompanionMode() && WelcomeFile.Load().SampleSessions;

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
