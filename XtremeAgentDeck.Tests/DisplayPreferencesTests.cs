using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>High contrast and less motion: what each system says, and what Settings adds.</summary>
public class DisplayPreferencesTests
{
    [Test]
    public void Gnome_high_contrast_and_animations_off_are_read()
    {
        var read = DisplayPreferences.FromGnome("true\n", "false");
        read.Should().Be(new DisplayPreferences(true, true));
    }

    [Test]
    public void Gnome_without_the_keys_says_nothing()
    {
        DisplayPreferences.FromGnome(null, null).Should().Be(DisplayPreferences.Unknown);
        DisplayPreferences.FromGnome(null, "true").Should().Be(new DisplayPreferences(false, false));
    }

    [Test]
    public void Mac_defaults_never_changed_mean_off()
    {
        DisplayPreferences.FromMacDefaults(null, "1").Should().Be(new DisplayPreferences(false, true));
        DisplayPreferences.FromMacDefaults("1", "0").Should().Be(new DisplayPreferences(true, false));
    }

    [Test]
    public void Settings_turn_either_on_but_never_off()
    {
        var system = new DisplayPreferences(true, false);
        system.With(new DisplaySettings(AlwaysReduceMotion: true)).Should().Be(new DisplayPreferences(true, true));
        system.With(new DisplaySettings()).Should().Be(system);
        DisplayPreferences.Unknown.With(new DisplaySettings(true, false)).HighContrast.Should().BeTrue();
    }

    [Test]
    public void The_system_is_described_in_a_sentence()
    {
        new DisplayPreferences(false, true).SystemText.Should().Be("Your system: high contrast off, animations reduced.");
        DisplayPreferences.Unknown.SystemText.Should().StartWith("This system doesn't say");
    }

    [Test]
    public void Display_settings_are_kept_in_the_settings_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"display-{Guid.NewGuid():N}.json");
        try
        {
            var store = new JsonFileSettingsStore(path);
            store.SaveAsync(DisplaySettings.Section, new DisplaySettings(true, false), CancellationToken.None).AsTask().Wait();
            new JsonFileSettingsStore(path).LoadAsync(DisplaySettings.Section, new DisplaySettings(), CancellationToken.None).AsTask().Result
                .Should().Be(new DisplaySettings(true, false));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
