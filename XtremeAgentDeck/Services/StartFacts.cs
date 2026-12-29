namespace XtremeAgentDeck.Services;

/// <summary>What the app found when it started, for the first-run welcome.</summary>
public static class StartFacts
{
    /// <summary>The agent tool found on this desktop, such as "Claude Code"; blank when none was.</summary>
    public static string AgentTool { get; internal set; } = "";

    /// <summary>The welcome was asked for with --first-run, even on the sample sessions or after it was closed.</summary>
    public static bool FirstRunForced =>
        Environment.GetCommandLineArgs().Contains("--first-run", StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// The welcome's settings, kept in the settings file itself even while the sample sessions show (they keep the rest
/// of their settings in memory), so the sample sessions can be turned off again from the app.
/// </summary>
public static class WelcomeFile
{
    private static bool CanUseFile => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public static WelcomeSettings Load()
    {
        if (!CanUseFile)
        {
            return new WelcomeSettings();
        }

        try
        {
            // Off the UI thread: waiting there on the file's async read would wait for itself.
            return Task.Run(async () => await new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath)
                .LoadAsync(WelcomeSettings.Section, new WelcomeSettings(), CancellationToken.None)).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new WelcomeSettings();
        }
    }

    public static async ValueTask SaveAsync(WelcomeSettings settings, CancellationToken ct)
    {
        if (CanUseFile)
        {
            await new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath).SaveAsync(WelcomeSettings.Section, settings, ct);
        }
    }
}

/// <summary>A request from Settings to show the welcome again, taken by the board when it shows.</summary>
public static class WelcomeRequest
{
    private static int _pending;

    public static void Ask() => Interlocked.Exchange(ref _pending, 1);

    /// <summary>True once per request.</summary>
    public static bool Take() => Interlocked.Exchange(ref _pending, 0) == 1;
}

/// <summary>A view asked to pop out into a window of its own; the board's page makes the window.</summary>
public static class PopOutRequests
{
    /// <summary>Views open in windows of their own on the desktop; browsers and phones keep one window.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public static event Action<string>? Asked;

    public static void Ask(string view) => Asked?.Invoke(view);
}
