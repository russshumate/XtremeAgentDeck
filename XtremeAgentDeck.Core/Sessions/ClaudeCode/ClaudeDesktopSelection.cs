using System.Diagnostics;
using System.Runtime.CompilerServices;
using XtremeAgentDeck.Core.Board;

namespace XtremeAgentDeck.Core.Sessions.ClaudeCode;

/// <summary>
/// Which session Claude Desktop has selected, read from its window's title: Claude Desktop names its window
/// "&lt;the session's title&gt; - Claude" while a session is selected, and something else ("Claude", "Claude · a
/// project") when none is. Only the title is read, nothing Claude Desktop keeps; and only on Windows, the one place
/// it can be read cheaply. Elsewhere it reports nothing.
/// </summary>
/// <param name="windowTitles">The titles of Claude Desktop's windows now; empty when it isn't running. The system's by default.</param>
/// <param name="every">How often to look; 1.5 seconds by default.</param>
/// <param name="time">The clock the looks wait on.</param>
public sealed class ClaudeDesktopSelection(Func<IReadOnlyList<string>>? windowTitles = null, TimeSpan? every = null, TimeProvider? time = null)
    : ISelectedSessionSource
{
    /// <summary>The app, as a person says it.</summary>
    public const string AppName = "Claude Desktop";

    /// <summary>What Claude Desktop puts after the selected session's title.</summary>
    public const string TitleSuffix = " - Claude";

    /// <summary>The name of Claude Desktop's program ("claude.exe"); the Claude Code command shares it but has no window.</summary>
    public const string ProcessName = "claude";

    /// <summary>How often the title is looked at.</summary>
    public static TimeSpan DefaultEvery { get; } = TimeSpan.FromSeconds(1.5);

    private readonly TimeSpan _every = every ?? DefaultEvery;
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>True where the title can be read: Windows, or a test that gives the titles.</summary>
    public bool IsSupported => windowTitles is not null || OperatingSystem.IsWindows();

    /// <summary>The session a window title names; null when it names none.</summary>
    public static SelectedSession? FromTitle(string? windowTitle)
    {
        if (windowTitle is null || !windowTitle.EndsWith(TitleSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        var title = windowTitle[..^TitleSuffix.Length].Trim();
        return title.Length == 0 ? null : new SelectedSession(AppName, SessionRules.AgentName, title);
    }

    /// <summary>The selected session among Claude Desktop's windows: the first that names one.</summary>
    public static SelectedSession? FromTitles(IEnumerable<string> windowTitles) =>
        windowTitles.Select(FromTitle).FirstOrDefault(s => s is not null);

    /// <summary>Looks once.</summary>
    public SelectedSession? Now() => IsSupported ? FromTitles((windowTitles ?? SystemWindowTitles)()) : null;

    public async IAsyncEnumerable<SelectedSession?> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        if (!IsSupported)
        {
            yield break;
        }

        SelectedSession? last = null;
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            var now = Now();
            if (first || now != last)
            {
                first = false;
                last = now;
                yield return now;
            }

            try
            {
                await Task.Delay(_every, _time, ct);
            }
            catch (OperationCanceledException)
            {
                yield break;
            }
        }
    }

    /// <summary>The main window titles of the running Claude programs; the command-line ones have none.</summary>
    private static IReadOnlyList<string> SystemWindowTitles()
    {
        var titles = new List<string>();
        foreach (var process in Process.GetProcessesByName(ProcessName))
        {
            using (process)
            {
                try
                {
                    var title = process.MainWindowTitle;
                    if (title.Length > 0)
                    {
                        titles.Add(title);
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
                {
                    // It ended while we looked.
                }
            }
        }

        return titles;
    }
}
