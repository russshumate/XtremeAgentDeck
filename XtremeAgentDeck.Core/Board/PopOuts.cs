using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace XtremeAgentDeck.Core.Board;

/// <summary>A rectangle on the desktop, in pixels: a window's place, or a screen's work area.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    [JsonIgnore]
    public int Right => X + Width;

    [JsonIgnore]
    public int Bottom => Y + Height;

    public bool Contains(int x, int y) => x >= X && x < Right && y >= Y && y < Bottom;
}

/// <summary>Where a popped-out view's window was: which view, and its place and size.</summary>
/// <param name="View">"board", "feed", "inbox", "details" or "dashboard".</param>
public sealed record PopOutPlacement(string View, ScreenRect Place);

/// <summary>The views popped out into windows of their own, kept for the next start.</summary>
public sealed record PopOutSettings
{
    public const string Section = "popOuts";

    public ImmutableList<PopOutPlacement> Windows { get; init; } = [];

    /// <summary>The views that can pop out, in the order they are restored.</summary>
    public static ImmutableList<string> Views { get; } = ["board", "feed", "inbox", "details", "dashboard"];

    public PopOutPlacement? For(string view) => Windows.FirstOrDefault(w => w.View == view);

    /// <summary>Keeps a view's place (adding it when new).</summary>
    public PopOutSettings With(PopOutPlacement placement) =>
        this with { Windows = Windows.RemoveAll(w => w.View == placement.View).Add(placement) };

    /// <summary>Forgets a view: its window was closed, so it is back in the main window.</summary>
    public PopOutSettings Without(string view) => this with { Windows = Windows.RemoveAll(w => w.View == view) };

    /// <summary>A view's name for its window title: "Feed".</summary>
    public static string TitleOf(string view) => view switch
    {
        "board" => "Board",
        "feed" => "Feed",
        "inbox" => "Approvals",
        "details" => "Session details",
        "dashboard" => "Dashboard",
        _ => view,
    };
}

/// <summary>Puts a window back where it was, or somewhere sensible when that screen is gone.</summary>
public static class PopOutLayout
{
    /// <summary>The smallest a restored window gets.</summary>
    public const int MinWidth = 360, MinHeight = 300;

    /// <summary>
    /// The place to open a window at. When its saved place is on a screen that is still there, it goes back there (made
    /// to fit that screen). When that screen is gone, it moves to the first screen, keeping its size if it fits. With no
    /// screens known (a system that doesn't say), the saved place is used as it is.
    /// </summary>
    public static ScreenRect Fit(ScreenRect saved, IReadOnlyList<ScreenRect> screens)
    {
        var width = Math.Max(saved.Width, MinWidth);
        var height = Math.Max(saved.Height, MinHeight);
        if (screens.Count == 0)
        {
            return saved with { Width = width, Height = height };
        }

        // The screen the window's top middle was on: where its title bar is, so it can be moved.
        var screen = screens.FirstOrDefault(s => s.Contains(saved.X + (saved.Width / 2), saved.Y + 10));
        if (screen == default)
        {
            screen = screens[0];
            saved = saved with { X = screen.X + 40, Y = screen.Y + 40 };
        }

        width = Math.Min(width, screen.Width);
        height = Math.Min(height, screen.Height);
        var x = Math.Clamp(saved.X, screen.X, screen.Right - width);
        var y = Math.Clamp(saved.Y, screen.Y, screen.Bottom - height);
        return new ScreenRect(x, y, width, height);
    }
}
