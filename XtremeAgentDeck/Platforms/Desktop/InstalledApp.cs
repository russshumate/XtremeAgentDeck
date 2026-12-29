using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;
using XtremeAgentDeck.Core.Updates;

namespace XtremeAgentDeck;

/// <summary>
/// The copy the installer put on this computer: it takes its new versions from the project's releases, and cleans up
/// after itself when it is uninstalled.
/// </summary>
internal sealed class InstalledApp : IUpdateFeed
{
    private readonly UpdateManager? _manager;
    private readonly Func<Task> _close;
    private UpdateInfo? _found;

    /// <param name="feed">The project's address on GitHub, or a folder with releases, to try an update before publishing it.</param>
    /// <param name="close">Closes what the app has open, before it ends.</param>
    public InstalledApp(string feed, Func<Task> close)
    {
        _close = close;
        try
        {
            // Drafts and pre-releases are not offered.
            _manager = feed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? new UpdateManager(new GithubSource(feed, accessToken: null, prerelease: false))
                : new UpdateManager(new SimpleFileSource(new DirectoryInfo(feed)));
        }
        catch (Exception e) when (e is NotInstalledException or InvalidOperationException or PlatformNotSupportedException or IOException)
        {
            // Built from source: nothing to update.
        }
    }

    /// <summary>True on the launch that follows an update.</summary>
    public static bool WasJustUpdated { get; private set; }

    public bool CanUpdate => _manager is { IsInstalled: true };

    public string? Downloaded => CanUpdate ? _manager!.UpdatePendingRestart?.Version.ToString() : null;

    /// <summary>
    /// Answers the installer when it runs this program while it installs, updates or uninstalls (and ends it then).
    /// Call first of all.
    /// </summary>
    public static void AnswerInstaller()
    {
        var app = VelopackApp.Build()
            // A download waits for your click: putting it in place at start would close any other copy that is open.
            .SetAutoApplyOnStartup(false)
            .OnRestarted(_ => WasJustUpdated = true);
        if (OperatingSystem.IsWindows())
        {
            app.OnBeforeUninstallFastCallback(_ => RemoveHooks());
        }

        app.Run();
    }

    public async Task<string?> FindNewerAsync(CancellationToken ct)
    {
        _found = await _manager!.CheckForUpdatesAsync().WaitAsync(ct);
        return _found?.TargetFullRelease.Version.ToString();
    }

    public Task DownloadAsync(CancellationToken ct) => _manager!.DownloadUpdatesAsync(_found!, cancelToken: ct);

    public async Task RestartAsync()
    {
        // The updater waits for this program to end, puts the new version in place, and starts it as this one was started.
        var version = _found?.TargetFullRelease ?? _manager!.UpdatePendingRestart;
        _manager!.WaitExitThenApplyUpdates(version, silent: false, restart: true, ArgumentsToKeep(Environment.GetCommandLineArgs()[1..]));
        await _close();
        Environment.Exit(0);
    }

    /// <summary>Everything the app was started with, but a pairing link, which works once.</summary>
    private static string[] ArgumentsToKeep(string[] args)
    {
        var at = Array.FindIndex(args, a => a.Equals("--pair", StringComparison.OrdinalIgnoreCase));
        return at < 0 ? args : [.. args[..at], .. args.Skip(at + 2)];
    }

    /// <summary>
    /// Takes this program's hooks out of Claude Code's settings, or its sessions would go on calling a program that is
    /// gone. Settings, history and keys stay.
    /// </summary>
    private static void RemoveHooks()
    {
        try
        {
            HookInstaller.UninstallProgram(HookInstaller.UserSettingsPath(), Environment.ProcessPath ?? "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The uninstall goes on; Claude Code says which command it can't find.
        }
    }
}
