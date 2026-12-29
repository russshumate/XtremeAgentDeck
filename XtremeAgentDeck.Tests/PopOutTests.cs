namespace XtremeAgentDeck.Tests;

/// <summary>Popped-out views: what is kept, and where a window goes back to.</summary>
public class PopOutTests
{
    private static readonly ScreenRect Left = new(0, 0, 1920, 1040);
    private static readonly ScreenRect Right = new(1920, 0, 2560, 1400);

    [Test]
    public void A_window_goes_back_where_it_was()
    {
        var saved = new ScreenRect(2100, 100, 800, 900);
        PopOutLayout.Fit(saved, [Left, Right]).Should().Be(saved);
    }

    [Test]
    public void A_window_on_a_screen_that_is_gone_moves_to_the_first_one()
    {
        var saved = new ScreenRect(5000, 200, 800, 600);
        PopOutLayout.Fit(saved, [Left]).Should().Be(new ScreenRect(40, 40, 800, 600));
    }

    [Test]
    public void A_window_too_big_for_its_screen_is_made_to_fit()
    {
        PopOutLayout.Fit(new ScreenRect(100, 100, 3000, 2000), [Left]).Should().Be(new ScreenRect(0, 0, 1920, 1040));
    }

    [Test]
    public void A_window_partly_off_its_screen_is_moved_onto_it()
    {
        PopOutLayout.Fit(new ScreenRect(1500, 600, 800, 600), [Left, Right]).Should().Be(new ScreenRect(1120, 440, 800, 600));
    }

    [Test]
    public void With_no_screens_known_the_saved_place_is_used_but_never_tiny()
    {
        PopOutLayout.Fit(new ScreenRect(10, 10, 50, 50), []).Should().Be(new ScreenRect(10, 10, PopOutLayout.MinWidth, PopOutLayout.MinHeight));
    }

    [Test]
    public void Views_are_kept_once_each_and_forgotten_when_closed()
    {
        var settings = new PopOutSettings()
            .With(new("feed", new(0, 0, 400, 800)))
            .With(new("details", new(10, 10, 500, 700)))
            .With(new("feed", new(1920, 0, 400, 800)));
        settings.Windows.Should().HaveCount(2);
        settings.For("feed")!.Place.X.Should().Be(1920);
        settings.Without("feed").Windows.Select(w => w.View).Should().Equal("details");
        PopOutSettings.TitleOf("inbox").Should().Be("Approvals");
    }

    [Test]
    public void Placements_survive_the_settings_file()
    {
        var path = Path.Combine(Path.GetTempPath(), $"popouts-{Guid.NewGuid():N}.json");
        try
        {
            var settings = new PopOutSettings().With(new("board", new(1920, 0, 1200, 900)));
            new XtremeAgentDeck.Core.Settings.JsonFileSettingsStore(path).SaveAsync(PopOutSettings.Section, settings, CancellationToken.None).AsTask().Wait();
            var read = new XtremeAgentDeck.Core.Settings.JsonFileSettingsStore(path).LoadAsync(PopOutSettings.Section, new PopOutSettings(), CancellationToken.None).AsTask().Result;
            read.Windows.Should().Equal(settings.Windows);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
