using XtremeAgentDeck.Controls;

namespace XtremeAgentDeck.Presentation;

/// <summary>
/// The side panels' sizes: the feed column, the details beside the board and the notification dock each have a handle
/// on their inside edge. The sizes you drag them to are kept in the settings; the window shares its width between the
/// shown panels so the board always keeps room for a column. Pop-out windows keep sizes of their own, and on a phone the
/// panels are pages with no handles.
/// </summary>
public sealed partial class BoardPage
{
    private PanelSizeSettings _panelSizes = new();
    private ISettingsStore? _panelStore;
    private bool _panelsWatched;

    /// <summary>The handle of each panel, for the checks.</summary>
    internal PanelSplitter SplitterOf(ResizablePanel panel) => panel switch
    {
        ResizablePanel.Feed => FeedSplitter,
        ResizablePanel.Details => DetailsSplitter,
        ResizablePanel.NotificationsRight => RightDockSplitter,
        _ => BottomDockSplitter,
    };

    /// <summary>The sizes as kept now.</summary>
    internal PanelSizeSettings PanelSizes => _panelSizes;

    private void WatchPanelSizes()
    {
        if (_panelsWatched)
        {
            return;
        }

        _panelsWatched = true;
        foreach (var panel in Enum.GetValues<ResizablePanel>())
        {
            var splitter = SplitterOf(panel);
            var limits = Core.Board.PanelSizes.Limits(panel);
            splitter.Minimum = limits.Minimum;
            splitter.Maximum = limits.Maximum;
            splitter.DefaultValue = limits.Default;
            splitter.SmallStep = Core.Board.PanelSizes.KeyStep;
            splitter.LargeStep = Core.Board.PanelSizes.BigKeyStep;
            splitter.Value = limits.Default;
            splitter.Starting += (_, _) => SetDragLimits(panel);
            splitter.ValueChanged += (_, size) => ApplyPanelSizes(panel, size);
            splitter.Committed += (_, size) => KeepPanelSize(panel, size);
        }

        foreach (var element in new FrameworkElement[]
                 {
                     WideFeedHost, WideFeedPanel, SidePanel, RightDockHost, RightDock, RightDockPanel, RightDockStrip,
                     BottomDockHost, BottomDock, BottomDockPanel,
                 })
        {
            element.RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => ApplyPanelSizes());
        }

        LayoutStates.CurrentStateChanged += (_, _) => ApplyPanelSizes();
        DetailsLayoutStates.CurrentStateChanged += (_, _) => ApplyPanelSizes();
        SizeChanged += (_, _) => ApplyPanelSizes();
        Loaded += (_, _) => ApplyPanelSizes();
        DataContextChanged += (_, e) =>
        {
            if ((e.NewValue as BoardViewModel)?.Model.Settings is { } store && !ReferenceEquals(store, _panelStore))
            {
                _panelStore = store;
                var loading = LoadPanelSizesAsync(store);
            }
        };
    }

    /// <summary>Reads the kept sizes again, as a new start would, and lays the panels out with them.</summary>
    internal Task ReloadPanelSizesAsync() => _panelStore is { } store ? LoadPanelSizesAsync(store) : Task.CompletedTask;

    private async Task LoadPanelSizesAsync(ISettingsStore store)
    {
        try
        {
            _panelSizes = await store.LoadAsync(PanelSizeSettings.Section, new PanelSizeSettings(), CancellationToken.None);
        }
        catch (Exception)
        {
            _panelSizes = new PanelSizeSettings(); // Unreadable: the defaults.
        }

        DispatcherQueue.TryEnqueue(() => ApplyPanelSizes());
    }

    private void KeepPanelSize(ResizablePanel panel, double? size)
    {
        _panelSizes = _panelSizes.With(panel, size);
        ApplyPanelSizes();
        if (_panelStore is { } store)
        {
            var kept = _panelSizes;
            _ = Task.Run(async () =>
            {
                try
                {
                    await store.SaveAsync(PanelSizeSettings.Section, kept, CancellationToken.None);
                }
                catch (Exception)
                {
                    // Not kept this time; the panel keeps its size until the window closes.
                }
            });
        }
    }

    private static bool Showing(UIElement element) => element.Visibility == Visibility.Visible;

    private bool IsPhone => LayoutStates.CurrentState?.Name == "Narrow";

    private bool DetailsArePage => DetailsLayoutStates.CurrentState?.Name == "DetailsAsPage";

    /// <summary>The width panels can't give back: the feed's margins and a folded dock's strip.</summary>
    private double FixedWidth(bool feedShown, bool stripShown) =>
        (feedShown ? WideFeedPanel.Margin.Left + WideFeedPanel.Margin.Right : 0) + (stripShown ? (RightDockStrip.ActualWidth > 0 ? RightDockStrip.ActualWidth : 48) : 0);

    /// <summary>The panels shown beside the board now, with the sizes they want.</summary>
    private Dictionary<ResizablePanel, double> ShownPanels(ResizablePanel? dragged, double draggedSize, out double fixedWidth)
    {
        var wide = !IsPhone;
        var feed = wide && Showing(WideFeedHost) && Showing(WideFeedPanel);
        var details = wide && !DetailsArePage && Showing(SidePanel);
        var dock = wide && Showing(RightDockHost) && Showing(RightDock);
        var right = dock && Showing(RightDockPanel);
        var strip = dock && Showing(RightDockStrip);
        fixedWidth = FixedWidth(feed, strip);

        var wanted = new Dictionary<ResizablePanel, double>();
        void Add(bool shown, ResizablePanel panel)
        {
            if (shown)
            {
                wanted[panel] = panel == dragged ? draggedSize : _panelSizes.SizeOf(panel);
            }
        }

        Add(feed, ResizablePanel.Feed);
        Add(details, ResizablePanel.Details);
        Add(right, ResizablePanel.NotificationsRight);
        return wanted;
    }

    /// <summary>A drag or a key may take a panel as far as its maximum, while the board keeps a column.</summary>
    private void SetDragLimits(ResizablePanel panel)
    {
        var splitter = SplitterOf(panel);
        if (panel == ResizablePanel.NotificationsBottom)
        {
            splitter.Maximum = Core.Board.PanelSizes.BottomMaximum(ActualHeight);
            return;
        }

        // The others keep the sizes you gave them; a panel already wider than that never jumps when you take its handle.
        var shown = ShownPanels(null, 0, out var fixedWidth);
        var others = shown.Where(p => p.Key != panel).Sum(p => p.Value);
        var current = CurrentWidth(panel);
        splitter.Maximum = Math.Max(Core.Board.PanelSizes.DragMaximum(panel, ActualWidth, fixedWidth, others),
            double.IsFinite(current) ? current : 0);
    }

    private double CurrentWidth(ResizablePanel panel) => panel switch
    {
        ResizablePanel.Feed => WideFeedPanel.Width,
        ResizablePanel.Details => SidePanel.Width,
        _ => RightDockPanel.Width,
    };

    /// <summary>Gives each shown panel its size: the one being dragged its new size, the others what fits beside it.</summary>
    private void ApplyPanelSizes(ResizablePanel? dragged = null, double draggedSize = 0)
    {
        if (!_panelsWatched || ActualWidth <= 0)
        {
            return;
        }

        var wanted = ShownPanels(dragged, draggedSize, out var fixedWidth);
        var fit = Core.Board.PanelSizes.Fit(ActualWidth, fixedWidth, wanted);

        void Size(ResizablePanel panel, FrameworkElement target)
        {
            var splitter = SplitterOf(panel);
            if (fit.TryGetValue(panel, out var width))
            {
                Set(target, width);
                if (!splitter.IsDragging)
                {
                    splitter.Value = width;
                }

                splitter.Visibility = Visibility.Visible;
            }
            else
            {
                splitter.Visibility = Visibility.Collapsed;
            }
        }

        Size(ResizablePanel.Feed, WideFeedPanel);
        Size(ResizablePanel.Details, SidePanel);
        Size(ResizablePanel.NotificationsRight, RightDockPanel);

        // A page of its own on a narrower window: as wide as the window lets it be.
        if (DetailsArePage || IsPhone)
        {
            Set(SidePanel, double.NaN);
        }

        // The bottom dock: a height, never pushing the board off. On a phone the notifications are a sheet instead.
        var bottom = !IsPhone && Showing(BottomDockHost) && Showing(BottomDock) && Showing(BottomDockPanel);
        var height = Core.Board.PanelSizes.FitBottom(ActualHeight,
            dragged == ResizablePanel.NotificationsBottom ? draggedSize : _panelSizes.SizeOf(ResizablePanel.NotificationsBottom));
        if (ActualHeight > 0)
        {
            if (BottomDockPanel.Height != height)
            {
                BottomDockPanel.Height = height;
            }

            if (!BottomDockSplitter.IsDragging)
            {
                BottomDockSplitter.Value = height;
            }
        }

        BottomDockSplitter.Visibility = bottom ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void Set(FrameworkElement target, double width)
    {
        if (!(double.IsNaN(width) && double.IsNaN(target.Width)) && target.Width != width)
        {
            target.Width = width;
        }
    }
}
