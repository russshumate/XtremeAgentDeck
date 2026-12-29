using System.Windows.Input;
using Microsoft.UI.Xaml.Markup;
using Windows.Graphics;

namespace XtremeAgentDeck.Services;

/// <summary>
/// The windows that views pop out into, on the desktop: each one shows a view of the board's own model (so it stays
/// live), remembers where it is and how big, and comes back there on the next start, on another screen if that one
/// is still there. Closing one gives its view back to the main window.
/// </summary>
public sealed class PopOutWindows
{
    private readonly Page _page;
    private readonly Window _main;
    private readonly Dictionary<string, Window> _open = [];
    private PopOutSettings _saved;
    private bool _exiting;
    private CancellationTokenSource? _saving;

    private PopOutWindows(Page page, Window main)
    {
        _page = page;
        _main = main;
        _saved = Load();
        main.Closed += (_, _) =>
        {
            // The app is closing: the pop-outs close with it but stay remembered for the next start.
            _exiting = true;
            foreach (var window in _open.Values.ToList())
            {
                window.Close();
            }
        };
        PopOutRequests.Asked += view => _page.DispatcherQueue.TryEnqueue(() => Show(view));
    }

    /// <summary>The pop-outs of the board's page, once made.</summary>
    public static PopOutWindows? Current { get; private set; }

    /// <summary>The views in windows of their own now, and their windows.</summary>
    public IReadOnlyDictionary<string, Window> Open => _open;

    /// <summary>Where each popped-out view was last, as kept in the settings file.</summary>
    public PopOutSettings Saved => _saved;

    /// <summary>Starts looking after the pop-outs for the board's page, and opens again those open at the last close.</summary>
    public static void StartFor(Page page)
    {
        if (Current is not null || !PopOutRequests.IsSupported || App.Main is not { } main)
        {
            return;
        }

        Current = new PopOutWindows(page, main);
        foreach (var view in PopOutSettings.Views.Where(v => Current._saved.For(v) is not null))
        {
            Current.Run("PopOut", view);
        }
    }

    private void Show(string view)
    {
        if (_open.TryGetValue(view, out var already))
        {
            already.Activate();
            return;
        }

        if (_page.Resources.TryGetValue(TemplateOf(view), out var found) is false || found is not DataTemplate template)
        {
            return;
        }

        var host = (Page)XamlReader.Load(
            """<Page xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Background="{ThemeResource ApplicationPageBackgroundThemeBrush}" />""");
        host.DataContext = _page.DataContext;
        host.Content = new ContentControl
        {
            Content = _page.DataContext,
            ContentTemplate = template,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            IsTabStop = false,
        };
        FollowTheme(host);

        var window = new Window { Content = host, Title = $"{PopOutSettings.TitleOf(view)} · XtremeAgentDeck" };
        var place = _saved.For(view) is { } saved ? PopOutLayout.Fit(saved.Place, Screens()) : NextToMain(view);
        window.AppWindow.Resize(new SizeInt32(place.Width, place.Height));
        window.AppWindow.Move(new PointInt32(place.X, place.Y));
        window.AppWindow.Changed += (_, e) =>
        {
            if (e.DidPositionChange || e.DidSizeChange)
            {
                Remember(view, window);
            }
        };
        window.Closed += (_, _) =>
        {
            _open.Remove(view);
            if (!_exiting)
            {
                _saved = _saved.Without(view);
                SaveSoon();
                Run("PopIn", view);
            }
        };

        _open[view] = window;
        window.Activate();
        Remember(view, window);
    }

    /// <summary>Closes a view's window: the view goes back to the main window.</summary>
    public void Close(string view)
    {
        if (_open.TryGetValue(view, out var window))
        {
            window.Close();
        }
    }

    private void FollowTheme(Page host)
    {
        if (_main.Content is FrameworkElement root)
        {
            host.RequestedTheme = root.ActualTheme;
            root.ActualThemeChanged += (sender, _) => host.RequestedTheme = sender.ActualTheme;
        }
    }

    private void Remember(string view, Window window)
    {
        var position = window.AppWindow.Position;
        var size = window.AppWindow.Size;
        if (size.Width <= 0 || size.Height <= 0)
        {
            return;
        }

        _saved = _saved.With(new PopOutPlacement(view, new ScreenRect(position.X, position.Y, size.Width, size.Height)));
        SaveSoon();
    }

    /// <summary>Saves a moment after the last move, so dragging a window doesn't write the file at every step.</summary>
    private void SaveSoon()
    {
        _saving?.Cancel();
        var saving = _saving = new CancellationTokenSource();
        var settings = _saved;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(400, saving.Token);
                await new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath).SaveAsync(PopOutSettings.Section, settings, CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                // A later move saves instead.
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} Couldn't keep where the pop-out windows are: {e.Message}");
            }
        });
    }

    private static PopOutSettings Load()
    {
        try
        {
            return Task.Run(async () => await new JsonFileSettingsStore(JsonFileSettingsStore.DefaultPath)
                .LoadAsync(PopOutSettings.Section, new PopOutSettings(), CancellationToken.None)).GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new PopOutSettings();
        }
    }

    /// <summary>A new pop-out opens beside the main window, a little lower for each.</summary>
    private ScreenRect NextToMain(string view)
    {
        var position = _main.AppWindow.Position;
        var size = _main.AppWindow.Size;
        var (width, height) = view switch
        {
            "board" => (1200, 850),
            "details" => (560, 900),
            "inbox" => (480, 800),
            "dashboard" => (1100, 900),
            _ => (440, 900),
        };
        var place = new ScreenRect(position.X + size.Width - (width / 2), position.Y + (40 * (_open.Count + 1)), width, height);
        return PopOutLayout.Fit(place, Screens());
    }

    /// <summary>
    /// The work areas of the screens, when this system says (Windows, for now); none otherwise, and then a window goes
    /// back to its saved place as it is. Uno Platform doesn't implement DisplayArea yet, so Windows is asked directly.
    /// </summary>
    private static IReadOnlyList<ScreenRect> Screens()
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var screens = new List<ScreenRect>();
        try
        {
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var work = new ScreenRect(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
                    // The primary screen first: a window whose screen is gone goes there.
                    if ((info.Flags & 1) != 0)
                    {
                        screens.Insert(0, work);
                    }
                    else
                    {
                        screens.Add(work);
                    }
                }

                return true;
            }, IntPtr.Zero);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return [];
        }

        return screens;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private static string TemplateOf(string view) => view switch
    {
        "board" => "PoppedBoardTemplate",
        "feed" => "PoppedFeedTemplate",
        "inbox" => "InboxListTemplate",
        "details" => "PoppedDetailsTemplate",
        "dashboard" => "PoppedDashboardTemplate",
        _ => "",
    };

    /// <summary>
    /// Runs one of the board model's commands, such as PopIn. A command runs one at a time, so one asked for while the
    /// last is still running waits its turn (up to a few seconds) rather than being lost.
    /// </summary>
    private async void Run(string command, string view)
    {
        if (_page.DataContext?.GetType().GetProperty(command)?.GetValue(_page.DataContext) is not ICommand run)
        {
            return;
        }

        for (var tries = 0; tries < 50; tries++)
        {
            if (run.CanExecute(view))
            {
                run.Execute(view);
                return;
            }

            await Task.Delay(100);
        }

        RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} {command} {view} didn't run: the board was busy.");
    }
}
