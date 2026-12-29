namespace XtremeAgentDeck.Core.Settings;

/// <summary>
/// What the operating system asks of apps for people who need it: high contrast colours, and less motion. Read once
/// at start; the app follows them, and Settings can turn either on even when the system's is off.
/// </summary>
/// <param name="HighContrast">The system's high contrast theme is on.</param>
/// <param name="ReduceMotion">The system asks for fewer animations.</param>
/// <param name="Known">False when this system has no way to say (or saying failed): both are then off.</param>
public sealed record DisplayPreferences(bool HighContrast, bool ReduceMotion, bool Known = true)
{
    /// <summary>Nothing known: no high contrast, animations on.</summary>
    public static DisplayPreferences Unknown { get; } = new(false, false, Known: false);

    /// <summary>What the app does: the system's preferences, plus whatever Settings turned on.</summary>
    public DisplayPreferences With(DisplaySettings settings) =>
        this with { HighContrast = HighContrast || settings.AlwaysHighContrast, ReduceMotion = ReduceMotion || settings.AlwaysReduceMotion };

    /// <summary>The system's preferences in a sentence, for Settings.</summary>
    public string SystemText => !Known
        ? "This system doesn't say whether it wants high contrast or less motion."
        : $"Your system: high contrast {(HighContrast ? "on" : "off")}, animations {(ReduceMotion ? "reduced" : "on")}.";

    // ── Reading what each system says ──────────────────────────────────────────

    /// <summary>
    /// GNOME's settings, from <c>gsettings get org.gnome.desktop.a11y.interface high-contrast</c> and
    /// <c>gsettings get org.gnome.desktop.interface enable-animations</c>: "true" or "false". Either may be missing
    /// (the key isn't there on every desktop), and then says nothing.
    /// </summary>
    public static DisplayPreferences FromGnome(string? highContrast, string? enableAnimations)
    {
        var contrast = Bool(highContrast);
        var animations = Bool(enableAnimations);
        return contrast is null && animations is null
            ? Unknown
            : new DisplayPreferences(contrast ?? false, animations is false);
    }

    /// <summary>
    /// macOS's accessibility settings, from <c>defaults read com.apple.universalaccess increaseContrast</c> and
    /// <c>... reduceMotion</c>: "1" or "0", or an error when never changed (which means off).
    /// </summary>
    public static DisplayPreferences FromMacDefaults(string? increaseContrast, string? reduceMotion) =>
        new(Bool(increaseContrast) ?? false, Bool(reduceMotion) ?? false);

    private static bool? Bool(string? text) => text?.Trim().Trim('\'', '"').ToLowerInvariant() switch
    {
        "true" or "1" or "yes" => true,
        "false" or "0" or "no" => false,
        _ => null,
    };
}

/// <summary>
/// The Display settings: high contrast and less motion, on top of what the system asks. Off by default, so the app
/// follows the system.
/// </summary>
public sealed record DisplaySettings(bool AlwaysHighContrast = false, bool AlwaysReduceMotion = false)
{
    public const string Section = "display";
}
