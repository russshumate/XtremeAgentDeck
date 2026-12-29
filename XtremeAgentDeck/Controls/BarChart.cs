using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using XtremeAgentDeck.Core.Dashboard;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// A bar chart of days, drawn with plain shapes so it looks the same on every platform: a bar per series each day, a
/// dashed reference line (the average, the daily limit), and a line over the bars (the backlog). The colours come from
/// the app's theme dictionaries, so it reads in light, dark and high contrast. A screen reader hears the chart's summary,
/// and each day's words; the arrow keys (or a tap) pick a day, whose words and list show under the chart.
/// </summary>
public sealed partial class BarChart : UserControl
{
    public static readonly DependencyProperty ChartProperty = DependencyProperty.Register(
        nameof(Chart), typeof(object), typeof(BarChart), new PropertyMetadata(null, (d, e) => ((BarChart)d).ChartChanged(e.OldValue, e.NewValue)));

    private const double PlotHeight = 170, AxisWidth = 44, LineAxisWidth = 40;
    private readonly Canvas _plot = new() { Height = PlotHeight };
    private readonly Canvas _days = new() { Height = 18 };
    private readonly StackPanel _legend = new() { Orientation = Orientation.Horizontal, Spacing = 14 };
    private readonly TextBlock _picked = new() { TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 8 };
    private int _selected = -1;

    public BarChart()
    {
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        var root = new StackPanel { Spacing = 6 };
        root.Children.Add(_legend);
        root.Children.Add(_plot);
        root.Children.Add(_days);
        root.Children.Add(_picked);
        Content = root;
        AutomationProperties.SetLiveSetting(_picked, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_picked, "ChartPickedDay");
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5)
            {
                Draw();
            }
        };
        ActualThemeChanged += (_, _) => Draw();
        KeyDown += OnKeyDown;
    }

    /// <summary>The chart to draw: a <see cref="Core.Dashboard.Chart"/>.</summary>
    public object? Chart
    {
        get => GetValue(ChartProperty);
        set => SetValue(ChartProperty, value);
    }

    private Chart? Data => Unwrap(Chart);

    /// <summary>
    /// A new chart to draw. Bound through the board's model, the value is MVUX's bindable copy of the record, which
    /// changes in place when the report does: the chart listens to it, so it redraws then too.
    /// </summary>
    private void ChartChanged(object? old, object? value)
    {
        if (old is System.ComponentModel.INotifyPropertyChanged was)
        {
            was.PropertyChanged -= OnWrapperChanged;
        }

        if (value is not Core.Dashboard.Chart && value is System.ComponentModel.INotifyPropertyChanged now)
        {
            now.PropertyChanged += OnWrapperChanged;
        }

        Draw();
    }

    private bool _redrawQueued;

    private void OnWrapperChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // One redraw for the many properties that change together.
        if (_redrawQueued)
        {
            return;
        }

        _redrawQueued = true;
        DispatcherQueue.TryEnqueue(() =>
        {
            _redrawQueued = false;
            Draw();
        });
    }

    /// <summary>
    /// The chart itself: bound through the board's model, a record arrives wrapped in the bindable copy MVUX makes of it,
    /// which hands back the record it holds.
    /// </summary>
    internal static Chart? Unwrap(object? value)
    {
        if (value is Chart chart || value is null)
        {
            return value as Chart;
        }

        var type = value.GetType();
        foreach (var method in type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
        {
            if (method.ReturnType == typeof(Chart) && method.GetParameters().Length == 0)
            {
                return method.Invoke(value, null) as Chart;
            }
        }

        RecentLog.Shared.Add($"{DateTimeOffset.Now:HH:mm:ss} A chart got a {type.FullName}, not a chart.");
        return null;
    }

    /// <summary>The day picked, for the UI checks: -1 when none.</summary>
    public int SelectedIndex => _selected;

    /// <summary>Picks a day: its words and what happened show under the chart.</summary>
    public void Select(int index)
    {
        if (Data is not { Bars.Count: > 0 } chart)
        {
            return;
        }

        _selected = Math.Clamp(index, 0, chart.Bars.Count - 1);
        Draw();
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (Data is not { Bars.Count: > 0 } chart)
        {
            return;
        }

        var next = e.Key switch
        {
            VirtualKey.Left => _selected < 0 ? chart.Bars.Count - 1 : _selected - 1,
            VirtualKey.Right => _selected + 1,
            VirtualKey.Home => 0,
            VirtualKey.End => chart.Bars.Count - 1,
            VirtualKey.Escape => -1,
            _ => int.MinValue,
        };
        if (next == int.MinValue)
        {
            return;
        }

        e.Handled = true;
        if (next < 0)
        {
            _selected = -1;
            Draw();
        }
        else
        {
            Select(next);
        }
    }

    private Brush BrushOf(string key)
    {
        var theme = SystemDisplay.Current.HighContrast ? "HighContrast" : ActualTheme == ElementTheme.Dark ? "Dark" : "Light";
        return Application.Current.Resources.ThemeDictionaries.TryGetValue(theme, out var found)
            && found is ResourceDictionary dictionary && dictionary.TryGetValue(key, out var brush) && brush is Brush b
            ? b
            : new SolidColorBrush(Microsoft.UI.Colors.Gray);
    }

    private Brush SeriesBrush(int index) => BrushOf($"ChartSeries{(index % 3) + 1}Brush");

    /// <summary>
    /// A bar, or a legend's swatch, for a series. High contrast leaves few colours, so there a series is told apart by its
    /// shape too: the first filled, the second outlined, the third outlined with dashes.
    /// </summary>
    private Rectangle SeriesMark(int index, double width, double height)
    {
        var mark = new Rectangle { Width = width, Height = height, RadiusX = 1.5, RadiusY = 1.5 };
        var brush = SeriesBrush(index);
        if (!SystemDisplay.Current.HighContrast || index % 3 == 0)
        {
            mark.Fill = brush;
            return mark;
        }

        mark.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        mark.Stroke = brush;
        mark.StrokeThickness = 2;
        if (index % 3 == 2)
        {
            mark.StrokeDashArray = [2, 1.5];
        }

        return mark;
    }

    private void Draw()
    {
        _plot.Children.Clear();
        _days.Children.Clear();
        _legend.Children.Clear();
        var chart = Data;
        AutomationProperties.SetName(this, chart is null ? "" : $"{chart.Title}. {chart.Summary}");
        if (chart is null || chart.IsEmpty || ActualWidth <= 0)
        {
            _picked.Text = "";
            return;
        }

        if (_selected >= chart.Bars.Count)
        {
            _selected = -1;
        }

        var text = BrushOf("ChartTextBrush");
        var grid = BrushOf("ChartGridBrush");
        DrawLegend(chart, text);

        var left = AxisWidth;
        var right = chart.HasLine ? LineAxisWidth : 8;
        var width = Math.Max(40, ActualWidth - left - right);
        _plot.Width = ActualWidth;
        _days.Width = ActualWidth;
        var max = ScaleTop(chart.Max, chart.Format);

        // The scale: zero, half and the top, written on the left.
        foreach (var part in new[] { 0.0, 0.5, 1.0 })
        {
            var y = PlotHeight - (part * PlotHeight);
            _plot.Children.Add(new Line { X1 = left, X2 = left + width, Y1 = y, Y2 = y, Stroke = grid, StrokeThickness = 1 });
            _plot.Children.Add(Label(AxisText(max * part, chart.Format), text, 0, y - 8, AxisWidth - 6, TextAlignment.Right));
        }

        var n = chart.Bars.Count;
        var slot = width / n;
        var groupWidth = Math.Max(2, slot * 0.72);
        var barWidth = groupWidth / Math.Max(1, chart.Series.Count);
        for (var i = 0; i < n; i++)
        {
            var bar = chart.Bars[i];
            var x0 = left + (i * slot) + ((slot - groupWidth) / 2);
            if (i == _selected)
            {
                _plot.Children.Add(Placed(new Rectangle { Width = slot, Height = PlotHeight, Fill = BrushOf("ChartPickedBrush") }, left + (i * slot), 0));
            }

            for (var s = 0; s < bar.Values.Count && s < chart.Series.Count; s++)
            {
                var height = max <= 0 ? 0 : bar.Values[s] / max * PlotHeight;
                if (height <= 0)
                {
                    continue;
                }

                _plot.Children.Add(Placed(SeriesMark(s, Math.Max(1, barWidth - 1), height), x0 + (s * barWidth), PlotHeight - height));
            }

            // The day under its bar: every one when they fit, else every few.
            var every = (int)Math.Ceiling(n / Math.Max(1, width / 52));
            if (i % Math.Max(1, every) == 0 || i == _selected)
            {
                _days.Children.Add(Label(bar.Label, i == _selected ? BrushOf("ChartSeries1Brush") : text, left + (i * slot) + (slot / 2) - 26, 0, 52, TextAlignment.Center));
            }
        }

        if (chart.Reference is { } reference && max > 0)
        {
            var y = PlotHeight - (reference / max * PlotHeight);
            _plot.Children.Add(new Line
            {
                X1 = left, X2 = left + width, Y1 = y, Y2 = y, Stroke = BrushOf("ChartReferenceBrush"), StrokeThickness = 2,
                StrokeDashArray = [4, 3],
            });
        }

        if (chart.HasLine)
        {
            var lineMax = ScaleTop(chart.Line.Max(), chart.LineFormat);
            var points = new PointCollection();
            for (var i = 0; i < n; i++)
            {
                points.Add(new Windows.Foundation.Point(left + (i * slot) + (slot / 2), PlotHeight - (lineMax <= 0 ? 0 : chart.Line[i] / lineMax * PlotHeight)));
            }

            var brush = BrushOf("ChartLineBrush");
            _plot.Children.Add(new Polyline { Points = points, Stroke = brush, StrokeThickness = 2.5, StrokeLineJoin = PenLineJoin.Round });
            foreach (var point in points)
            {
                _plot.Children.Add(Placed(new Ellipse { Width = 5, Height = 5, Fill = brush }, point.X - 2.5, point.Y - 2.5));
            }

            _plot.Children.Add(Label(AxisText(lineMax, chart.LineFormat), brush, left + width + 4, -8, LineAxisWidth - 4, TextAlignment.Left));
            _plot.Children.Add(Label("0", brush, left + width + 4, PlotHeight - 8, LineAxisWidth - 4, TextAlignment.Left));
        }

        // A target for each day, over everything: its words for a screen reader and a tooltip, a tap picks it.
        for (var i = 0; i < n; i++)
        {
            var bar = chart.Bars[i];
            var index = i;
            var target = new Rectangle { Width = slot, Height = PlotHeight, Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            AutomationProperties.SetName(target, bar.Text);
            AutomationProperties.SetAutomationId(target, "ChartDay");
            ToolTipService.SetToolTip(target, Words(chart, bar, 6));
            target.Tapped += (_, e) =>
            {
                e.Handled = true;
                Focus(FocusState.Pointer);
                Select(index);
            };
            _plot.Children.Add(Placed(target, left + (i * slot), 0));
        }

        _picked.Foreground = text;
        _picked.Text = _selected >= 0 ? Words(chart, chart.Bars[_selected], 8) : "Pick a day (tap it, or use the arrow keys) to list what happened.";
    }

    private void DrawLegend(Chart chart, Brush text)
    {
        for (var s = 0; s < chart.Series.Count; s++)
        {
            _legend.Children.Add(Key(SeriesMark(s, 12, 12), chart.Series[s].Name, text));
        }

        if (chart.Reference is { } reference)
        {
            _legend.Children.Add(Key(new Line { X1 = 0, X2 = 16, Y1 = 6, Y2 = 6, Stroke = BrushOf("ChartReferenceBrush"), StrokeThickness = 2, StrokeDashArray = [4, 3] },
                $"{chart.ReferenceName} {chart.Show(reference)}", text));
        }

        if (chart.HasLine)
        {
            _legend.Children.Add(Key(new Line { X1 = 0, X2 = 16, Y1 = 6, Y2 = 6, Stroke = BrushOf("ChartLineBrush"), StrokeThickness = 2.5 },
                $"{chart.LineName} (right scale)", text));
        }
    }

    private static StackPanel Key(Shape mark, string name, Brush text)
    {
        var key = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        mark.VerticalAlignment = VerticalAlignment.Center;
        key.Children.Add(mark);
        key.Children.Add(new TextBlock { Text = name, Foreground = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetAccessibilityView(key, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return key;
    }

    /// <summary>A day in words, with up to <paramref name="most"/> of its items.</summary>
    private static string Words(Chart chart, ChartBar bar, int most)
    {
        if (bar.Items.Count == 0)
        {
            return bar.Text;
        }

        var shown = bar.Items.Take(most).Select(i => "• " + i);
        var more = bar.Items.Count > most ? [$"and {bar.Items.Count - most} more"] : Array.Empty<string>();
        return string.Join("\n", new[] { bar.Text }.Concat(shown).Concat(more));
    }

    private static TextBlock Label(string text, Brush brush, double x, double y, double width, TextAlignment align)
    {
        var label = new TextBlock { Text = text, Foreground = brush, FontSize = 11, Width = width, TextAlignment = align, TextTrimming = TextTrimming.CharacterEllipsis };
        AutomationProperties.SetAccessibilityView(label, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return Placed(label, x, y);
    }

    private static T Placed<T>(T element, double x, double y) where T : UIElement
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        return element;
    }

    /// <summary>The top of a scale: minutes past the hour go up in whole hours, so the scale reads "4 h", "8 h".</summary>
    public static double ScaleTop(double max, ChartFormat format) => format switch
    {
        ChartFormat.Minutes when max > 60 => Nice(max / 60, whole: true) * 60,
        ChartFormat.Count or ChartFormat.Minutes => Nice(max, whole: true),
        _ => Nice(max),
    };

    /// <summary>A number on the scale, short enough for the axis: "8 h", "$25", "2.5 h".</summary>
    public static string AxisText(double value, ChartFormat format) => format switch
    {
        ChartFormat.Minutes when value >= 60 => $"{value / 60:0.#} h",
        ChartFormat.Minutes => $"{value:0} min",
        ChartFormat.Money => value == Math.Round(value) ? $"${value:0}" : $"${value:0.00}",
        _ => Core.Dashboard.Chart.Show(value, format),
    };

    /// <summary>
    /// A round top for the scale, at least the highest value: 1, 2, 2.5, 5 or 10 times a power of ten; for whole counts an
    /// even number, so the middle line is a whole number too.
    /// </summary>
    public static double Nice(double max, bool whole = false)
    {
        if (max <= 0)
        {
            return whole ? 2 : 1;
        }

        if (whole && max <= 10)
        {
            var even = Math.Ceiling(max);
            return even % 2 == 0 ? even : even + 1;
        }

        var power = Math.Pow(10, Math.Floor(Math.Log10(max)));
        foreach (var step in new[] { 1.0, 2.0, 2.5, 5.0, 10.0 })
        {
            if (step * power >= max)
            {
                return step * power;
            }
        }

        return 10 * power;
    }
}
