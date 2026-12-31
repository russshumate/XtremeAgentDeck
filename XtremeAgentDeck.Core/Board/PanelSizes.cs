namespace XtremeAgentDeck.Core.Board;

/// <summary>One of the board's side panels you can resize by dragging its edge.</summary>
public enum ResizablePanel
{
    /// <summary>The feed column, left of the board.</summary>
    Feed,

    /// <summary>The side panel: an open card's details, or a new session.</summary>
    Details,

    /// <summary>The notification dock at the right edge.</summary>
    NotificationsRight,

    /// <summary>The notification dock at the bottom edge (a height, not a width).</summary>
    NotificationsBottom,
}

/// <summary>The smallest, default and largest size of a panel, in pixels.</summary>
public readonly record struct PanelLimits(double Minimum, double Default, double Maximum)
{
    /// <summary>The size kept within the limits.</summary>
    public double Clamp(double size) => double.IsFinite(size) ? Math.Clamp(size, Minimum, Maximum) : Default;
}

/// <summary>
/// The sizes you gave the side panels by dragging their edges, kept for the next start. A missing size means the
/// panel's default. Pop-out windows have sizes of their own, and on a phone the panels are pages with no sizes at all.
/// </summary>
public sealed record PanelSizeSettings
{
    public const string Section = "panelSizes";

    public double? Feed { get; init; }

    public double? Details { get; init; }

    public double? NotificationsRight { get; init; }

    public double? NotificationsBottom { get; init; }

    /// <summary>The size you chose, kept within the limits, or the default.</summary>
    public double SizeOf(ResizablePanel panel) => PanelSizes.Limits(panel).Clamp(Stored(panel) ?? PanelSizes.Limits(panel).Default);

    /// <summary>The size you chose, as kept, or null for the default.</summary>
    public double? Stored(ResizablePanel panel) => panel switch
    {
        ResizablePanel.Feed => Feed,
        ResizablePanel.Details => Details,
        ResizablePanel.NotificationsRight => NotificationsRight,
        _ => NotificationsBottom,
    };

    /// <summary>The same settings with one panel's size changed; null puts it back to its default.</summary>
    public PanelSizeSettings With(ResizablePanel panel, double? size)
    {
        var kept = size is { } s ? PanelSizes.Limits(panel).Clamp(Math.Round(s)) : (double?)null;
        return panel switch
        {
            ResizablePanel.Feed => this with { Feed = kept },
            ResizablePanel.Details => this with { Details = kept },
            ResizablePanel.NotificationsRight => this with { NotificationsRight = kept },
            _ => this with { NotificationsBottom = kept },
        };
    }
}

/// <summary>
/// The limits of each panel, and how the panels share a window's width so the board always keeps room for a column
/// and nothing runs off the screen.
/// </summary>
public static class PanelSizes
{
    /// <summary>The room the board keeps for itself: one column with its padding.</summary>
    public const double BoardMinimum = 240;

    /// <summary>The height the board keeps above a bottom notification dock (header included).</summary>
    public const double BoardMinimumHeight = 260;

    /// <summary>How far one arrow key press moves a handle.</summary>
    public const double KeyStep = 16;

    /// <summary>How far one arrow key press with Shift (or Page Up/Down) moves a handle.</summary>
    public const double BigKeyStep = 64;

    public static PanelLimits Limits(ResizablePanel panel) => panel switch
    {
        ResizablePanel.Feed => new(240, 320, 640),
        ResizablePanel.Details => new(340, 440, 1000),
        ResizablePanel.NotificationsRight => new(260, 340, 640),
        _ => new(120, 220, 600),
    };

    /// <summary>What a screen reader calls the panel: "details panel".</summary>
    public static string NameOf(ResizablePanel panel) => panel switch
    {
        ResizablePanel.Feed => "feed column",
        ResizablePanel.Details => "details panel",
        _ => "notifications panel",
    };

    /// <summary>
    /// The widths the shown panels take in a window <paramref name="width"/> wide, with <paramref name="fixedWidth"/>
    /// already taken (a folded dock's strip, say). Each panel starts at the size you chose; when they don't all fit
    /// beside the board's minimum, they give back what they have above their minimum, each in proportion, and when
    /// even that is not enough, they shrink in proportion, so nothing runs off the window.
    /// </summary>
    public static IReadOnlyDictionary<ResizablePanel, double> Fit(
        double width, double fixedWidth, IReadOnlyDictionary<ResizablePanel, double> wanted)
    {
        var sizes = wanted.ToDictionary(p => p.Key, p => Limits(p.Key).Clamp(p.Value));
        var room = Math.Max(0, width - fixedWidth - BoardMinimum);
        var excess = sizes.Values.Sum() - room;
        if (excess <= 0.5)
        {
            return sizes;
        }

        var spare = sizes.Sum(p => p.Value - Limits(p.Key).Minimum);
        if (spare >= excess)
        {
            foreach (var key in sizes.Keys.ToList())
            {
                var above = sizes[key] - Limits(key).Minimum;
                sizes[key] = Math.Floor(sizes[key] - (excess * above / spare));
            }

            return sizes;
        }

        // Even at their minimums they don't fit: they share what room there is.
        var minimums = sizes.Keys.Sum(k => Limits(k).Minimum);
        foreach (var key in sizes.Keys.ToList())
        {
            sizes[key] = minimums <= 0 ? 0 : Math.Floor(room * Limits(key).Minimum / minimums);
        }

        return sizes;
    }

    /// <summary>
    /// How wide a panel may be dragged in a window <paramref name="width"/> wide, beside the other shown panels' widths
    /// and <paramref name="fixedWidth"/>: up to its own maximum, while the board keeps its minimum.
    /// </summary>
    public static double DragMaximum(ResizablePanel panel, double width, double fixedWidth, double othersWidth)
    {
        var limits = Limits(panel);
        var room = width - fixedWidth - othersWidth - BoardMinimum;
        return Math.Max(limits.Minimum, Math.Min(limits.Maximum, Math.Floor(room)));
    }

    /// <summary>How tall the bottom dock may be in a window <paramref name="height"/> tall.</summary>
    public static double BottomMaximum(double height)
    {
        var limits = Limits(ResizablePanel.NotificationsBottom);
        return Math.Max(limits.Minimum, Math.Min(limits.Maximum, Math.Floor(height - BoardMinimumHeight)));
    }

    /// <summary>The bottom dock's height in a window <paramref name="height"/> tall: never pushing the board off.</summary>
    public static double FitBottom(double height, double wanted)
    {
        var size = Limits(ResizablePanel.NotificationsBottom).Clamp(wanted);
        var room = Math.Max(0, Math.Floor(height - BoardMinimumHeight));
        return Math.Min(size, Math.Max(room, Math.Min(size, 80)));
    }
}
