using XtremeAgentDeck.Core.Settings;

namespace XtremeAgentDeck.Tests;

/// <summary>Side panels you resize by dragging their edges: limits, sharing the window, and kept sizes.</summary>
public class PanelSizeTests
{
    private static Dictionary<ResizablePanel, double> Wanted(params (ResizablePanel Panel, double Size)[] sizes) =>
        sizes.ToDictionary(s => s.Panel, s => s.Size);

    [Test]
    public void A_panel_with_no_size_kept_has_its_default()
    {
        var settings = new PanelSizeSettings();

        settings.SizeOf(ResizablePanel.Details).Should().Be(440);
        settings.SizeOf(ResizablePanel.Feed).Should().Be(320);
        settings.SizeOf(ResizablePanel.NotificationsRight).Should().Be(340);
        settings.SizeOf(ResizablePanel.NotificationsBottom).Should().Be(220);
    }

    [Test]
    public void A_kept_size_stays_within_the_panels_limits()
    {
        var settings = new PanelSizeSettings().With(ResizablePanel.Details, 5000).With(ResizablePanel.Feed, 10);

        settings.Details.Should().Be(PanelSizes.Limits(ResizablePanel.Details).Maximum);
        settings.Feed.Should().Be(PanelSizes.Limits(ResizablePanel.Feed).Minimum);
        (settings with { Details = double.NaN }).SizeOf(ResizablePanel.Details).Should().Be(440);
    }

    [Test]
    public void Putting_a_panel_back_forgets_its_size()
    {
        var settings = new PanelSizeSettings().With(ResizablePanel.Details, 600).With(ResizablePanel.Details, null);

        settings.Details.Should().BeNull();
        settings.SizeOf(ResizablePanel.Details).Should().Be(440);
    }

    [Test]
    public async Task Sizes_are_kept_in_the_settings_across_a_restart()
    {
        var store = new InMemorySettingsStore();
        await store.SaveAsync(PanelSizeSettings.Section, new PanelSizeSettings().With(ResizablePanel.Feed, 400.4), CancellationToken.None);

        var again = await store.LoadAsync(PanelSizeSettings.Section, new PanelSizeSettings(), CancellationToken.None);

        again.Feed.Should().Be(400);
        again.Details.Should().BeNull();
    }

    [Test]
    public void Panels_that_fit_keep_the_sizes_you_chose()
    {
        var fit = PanelSizes.Fit(1600, 0, Wanted((ResizablePanel.Details, 600), (ResizablePanel.NotificationsRight, 400)));

        fit[ResizablePanel.Details].Should().Be(600);
        fit[ResizablePanel.NotificationsRight].Should().Be(400);
    }

    [Test]
    public void In_a_narrower_window_the_panels_give_way_and_the_board_keeps_a_column()
    {
        var fit = PanelSizes.Fit(1200, 48, Wanted((ResizablePanel.Details, 900), (ResizablePanel.NotificationsRight, 600)));

        (fit.Values.Sum() + 48 + PanelSizes.BoardMinimum).Should().BeLessThanOrEqualTo(1200);
        fit[ResizablePanel.Details].Should().BeGreaterThanOrEqualTo(PanelSizes.Limits(ResizablePanel.Details).Minimum);
        fit[ResizablePanel.NotificationsRight].Should().BeGreaterThanOrEqualTo(PanelSizes.Limits(ResizablePanel.NotificationsRight).Minimum);
    }

    [Test]
    public void When_even_the_minimums_do_not_fit_nothing_runs_off_the_window()
    {
        var fit = PanelSizes.Fit(720, 0, Wanted((ResizablePanel.Feed, 320), (ResizablePanel.NotificationsRight, 340)));

        (fit.Values.Sum() + PanelSizes.BoardMinimum).Should().BeLessThanOrEqualTo(720);
        fit.Values.Should().OnlyContain(v => v > 0);
    }

    [Test]
    public void A_drag_stops_where_the_board_would_lose_its_last_column()
    {
        PanelSizes.DragMaximum(ResizablePanel.Details, 1400, 0, 340).Should().Be(1400 - 340 - PanelSizes.BoardMinimum);
        PanelSizes.DragMaximum(ResizablePanel.Details, 3000, 0, 0).Should().Be(PanelSizes.Limits(ResizablePanel.Details).Maximum);
        PanelSizes.DragMaximum(ResizablePanel.Details, 500, 0, 0).Should().Be(PanelSizes.Limits(ResizablePanel.Details).Minimum);
    }

    [Test]
    public void The_bottom_dock_never_pushes_the_board_off()
    {
        PanelSizes.BottomMaximum(700).Should().Be(700 - PanelSizes.BoardMinimumHeight);
        PanelSizes.FitBottom(500, 400).Should().Be(500 - PanelSizes.BoardMinimumHeight);
        PanelSizes.FitBottom(1200, 400).Should().Be(400);
    }

    [Test]
    public void Each_handle_has_a_name_for_screen_readers()
    {
        PanelSizes.NameOf(ResizablePanel.Details).Should().Be("details panel");
        PanelSizes.NameOf(ResizablePanel.Feed).Should().Be("feed column");
        PanelSizes.NameOf(ResizablePanel.NotificationsBottom).Should().Be("notifications panel");
    }
}
