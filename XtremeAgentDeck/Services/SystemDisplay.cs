using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Services;

/// <summary>
/// Reads the system's high contrast and reduce-motion settings on each desktop, and keeps what the app follows. Uno
/// Platform's Skia targets don't pick up the system's high contrast theme on their own, so the app asks the system at
/// start and switches Uno's high contrast on itself.
/// </summary>
public static class SystemDisplay
{
    /// <summary>What the system asked for, read at start.</summary>
    public static DisplayPreferences System { get; private set; } = DisplayPreferences.Unknown;

    /// <summary>What the app does: the system's preferences plus Settings (and --high-contrast, --reduce-motion).</summary>
    public static DisplayPreferences Current { get; private set; } = DisplayPreferences.Unknown;

    /// <summary>True when animations should be left out: scrolling jumps rather than glides.</summary>
    public static bool ReduceMotion => Current.ReduceMotion;

    /// <summary>
    /// Reads the system and the saved Display settings, and turns on Uno's high contrast theme when either asks for it.
    /// Called once, before the window is made.
    /// </summary>
    public static void Apply(DisplaySettings settings, IReadOnlyList<string> args)
    {
        System = Read();
        _fromArgs = new DisplaySettings(
            args.Contains("--high-contrast", StringComparer.OrdinalIgnoreCase),
            args.Contains("--reduce-motion", StringComparer.OrdinalIgnoreCase));
        Current = WouldBe(settings);
        if (Current.HighContrast)
        {
            Uno.WinRTFeatureConfiguration.Accessibility.HighContrast = true;
        }
    }

    /// <summary>
    /// Takes new Display settings while the app runs. Less motion applies at once; the high contrast theme is chosen
    /// when the window is made, so a change to it applies the next time the app starts.
    /// </summary>
    public static void Update(DisplaySettings settings) =>
        Current = Current with { ReduceMotion = WouldBe(settings).ReduceMotion };

    /// <summary>What the app would do with these settings: the system's, the settings', and the arguments'.</summary>
    public static DisplayPreferences WouldBe(DisplaySettings settings) => System.With(settings).With(_fromArgs);

    private static DisplaySettings _fromArgs = new();

    private static DisplayPreferences Read()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return ReadWindows();
            }

            if (OperatingSystem.IsMacOS())
            {
                return DisplayPreferences.FromMacDefaults(
                    Run("defaults", "read com.apple.universalaccess increaseContrast"),
                    Run("defaults", "read com.apple.universalaccess reduceMotion"));
            }

            if (OperatingSystem.IsLinux())
            {
                return DisplayPreferences.FromGnome(
                    Run("gsettings", "get org.gnome.desktop.a11y.interface high-contrast"),
                    Run("gsettings", "get org.gnome.desktop.interface enable-animations"));
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or DllNotFoundException or EntryPointNotFoundException)
        {
            RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} Couldn't read the system's display settings: {e.Message}");
        }

        // Browsers and phones: not read yet, so the app's own Display settings are the way to ask.
        return DisplayPreferences.Unknown;
    }

    // ── Windows ──────────────────────────────────────────────────────────────

    private const uint SpiGetHighContrast = 0x0042;
    private const uint SpiGetClientAreaAnimation = 0x1042;
    private const uint HcfHighContrastOn = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct HighContrastInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr DefaultScheme;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, ref HighContrastInfo info, uint winIni);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    private static DisplayPreferences ReadWindows()
    {
        var info = new HighContrastInfo { Size = (uint)Marshal.SizeOf<HighContrastInfo>() };
        var contrast = SystemParametersInfo(SpiGetHighContrast, info.Size, ref info, 0) && (info.Flags & HcfHighContrastOn) != 0;

        // "Animation effects" in Windows' accessibility settings.
        var animations = !SystemParametersInfo(SpiGetClientAreaAnimation, 0, out var on, 0) || on != 0;
        return new DisplayPreferences(contrast, !animations);
    }

    // ── macOS and Linux: ask the system's own command ─────────────────────────

    private static string? Run(string command, string arguments)
    {
        var start = new ProcessStartInfo(command, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        try
        {
            using var process = Process.Start(start);
            if (process is null)
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(2000))
            {
                process.Kill();
                return null;
            }

            return process.ExitCode == 0 ? output.Result.Trim() : null;
        }
        catch (Win32Exception)
        {
            return null; // Not on this system.
        }
    }
}
