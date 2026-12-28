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
    }

    protected Window? MainWindow { get; private set; }
    protected IHost? Host { get; private set; }

    [SuppressMessage("Trimming", "IL2026:Members annotated with 'RequiresUnreferencedCodeAttribute' require dynamic access otherwise can break functionality when trimming application code", Justification = "Uno.Extensions APIs are used in a way that is safe for trimming in this template context.")]
    protected async override void OnLaunched(LaunchActivatedEventArgs args)
    {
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
                    // like any other, reading the engine through the local link.
                    services.AddSingleton(sp =>
                    {
                        var agents = ChooseSessionSource(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<ISettingsStore>());
                        var starter = new SessionStarter(
                            new ClaudeCodeLauncher(),
                            isSupported: OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS());
                        return HostRuntime.ForHost(agents, starter, control: null, isSample: agents is SampleSessionSource);
                    });
                    services.AddSingleton<ISessionSource>(sp => sp.GetRequiredService<HostRuntime>().Board);
                    services.AddSingleton<ISessionStarter>(sp => sp.GetRequiredService<HostRuntime>().Starter);
                    services.AddSingleton<IScopeStore>(_ => IsSampleMode()
                        ? new NoScopeStore()
                        : new JsonFileScopeStore(ScopesFilePath()));

                    // Feed sources: every one plugs in as an IFeedSource; the hub polls each on its own schedule.
                    if (IsSampleMode())
                    {
                        services.AddSingleton<IFeedSource>(sp => new SampleFeedSource(sp.GetRequiredService<TimeProvider>()));
                    }
                    else
                    {
                        services.AddSingleton<IFeedSource>(sp => new JiraFeedSource(
                            sp.GetRequiredService<ConnectionService>(), sp.GetRequiredService<JiraClient>()));
                    }

                    services.AddSingleton<ScopeSelection>();

                    // Settings: one file, a section per feature. Tokens go to the operating system's secure store.
                    services.AddSingleton<ISettingsStore>(_ => IsSampleMode()
                        ? new InMemorySettingsStore()
                        : new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath));
                    services.AddSingleton<ISecretStore>(_ => IsSampleMode() ? new InMemorySecretStore() : SecretStores.ForThisMachine());
                    services.AddSingleton(_ => new JiraClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }));
                    services.AddSingleton<ConnectionService>();

                    services.AddSingleton(sp =>
                    {
                        var hub = new FeedHub(sp.GetServices<IFeedSource>(), sp.GetRequiredService<TimeProvider>());
                        // A connection that changed is read again at once.
                        sp.GetRequiredService<ConnectionService>().Changed += (_, _) => hub.RefreshSoon();
                        return hub;
                    });
                })
                .UseNavigation(ReactiveViewModelMappings.ViewModelMappings, RegisterRoutes)
            );
        MainWindow = builder.Window;

        #if DEBUG
        MainWindow.UseStudio();
#endif
                MainWindow.SetWindowIcon();

        Host = await MainWindow.InitializeNavigationAsync(
            () => Task.FromResult(builder.Build()),
            initialRoute: "Board"
        );
    }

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
            var claude = new ClaudeCodeSessionSource(new ClaudeCodeOptions { RecentWindow = board.HistoryWindow }, time);
            if (claude.IsAvailable)
            {
                return claude;
            }
        }

        return new SampleSessionSource(time);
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
            new ViewMap<SettingsPage, SettingsModel>()
        );

        routes.Register(
            new RouteMap("Board", View: views.FindByViewModel<BoardModel>(), IsDefault: true),
            new RouteMap("Settings", View: views.FindByViewModel<SettingsModel>())
        );
    }
}
