using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Documents;

namespace XtremeAgentDeck.Controls;

/// <summary>
/// A message's markdown as text: paragraphs, headings, lists, quotes, code blocks, tables and rules, with bold, italic,
/// inline code and web links inside. Every piece's look comes from the app's styles, so it follows the theme.
/// </summary>
public sealed partial class MarkdownView : UserControl
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(
        nameof(Markdown), typeof(string), typeof(MarkdownView), new PropertyMetadata("", (d, _) => ((MarkdownView)d).Build()));

    public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(
        nameof(IsMuted), typeof(bool), typeof(MarkdownView), new PropertyMetadata(false, (d, _) => ((MarkdownView)d).Build()));

    private readonly StackPanel _blocks = new() { Spacing = 8 };

    public MarkdownView()
    {
        IsTabStop = false;
        Content = _blocks;
    }

    /// <summary>The text to show, in markdown.</summary>
    public string Markdown
    {
        get => (string)GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    /// <summary>True to show the text quieter: only its first line is known.</summary>
    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    private void Build()
    {
        _blocks.Children.Clear();
        foreach (var block in Core.Board.Markdown.Parse(Markdown))
        {
            _blocks.Children.Add(block.Kind switch
            {
                MarkdownBlockKind.Code => Boxed(Text(block.Text, "ChatCodeTextStyle"), "ChatCodeBlockStyle"),
                MarkdownBlockKind.Table => Table(block),
                MarkdownBlockKind.Rule => new Border { Style = StyleOf("ChatRuleStyle") },
                MarkdownBlockKind.Quote => Boxed(Runs(block, "ChatMutedTextStyle"), "ChatQuoteStyle"),
                MarkdownBlockKind.Heading => Heading(block),
                MarkdownBlockKind.ListItem => Item(block),
                _ => Runs(block, TextStyle),
            });
        }
    }

    private string TextStyle => IsMuted ? "ChatMutedTextStyle" : "ChatTextStyle";

    private TextBlock Heading(MarkdownBlock block)
    {
        var text = Runs(block, TextStyle);
        text.FontWeight = FontWeights.SemiBold;
        text.FontSize = block.Level switch { 1 => 20, 2 => 17, _ => 15 };
        return text;
    }

    private Grid Item(MarkdownBlock block)
    {
        var grid = new Grid { Margin = new Thickness(4 + (block.Level * 18), 0, 0, 0), ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(block.Marker.Length > 1 ? 24 : 14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var marker = Text(block.Marker, TextStyle);
        marker.IsTextSelectionEnabled = false;
        var body = Runs(block, TextStyle);
        Grid.SetColumn(body, 1);
        grid.Children.Add(marker);
        grid.Children.Add(body);
        return grid;
    }

    /// <summary>The widest a table's cell grows before its words wrap.</summary>
    public const double CellMaxWidth = 320;

    /// <summary>
    /// A table as a grid: the header row set apart, each column aligned as its separator row says, the cells' own
    /// markdown kept. A table wider than the message scrolls sideways inside its own box; its cells wrap at
    /// <see cref="CellMaxWidth"/>.
    /// </summary>
    private UIElement Table(MarkdownBlock block)
    {
        if (block.Table is not { } table)
        {
            return Boxed(Text(block.Text, "ChatCodeTextStyle"), "ChatCodeBlockStyle");
        }

        var grid = new Grid();
        AutomationProperties.SetAutomationId(grid, "MarkdownTableGrid");
        foreach (var _ in table.Alignments)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < table.Columns; c++)
            {
                var text = new TextBlock { Style = StyleOf(TextStyle), MaxWidth = CellMaxWidth };
                foreach (var run in table.Rows[r][c])
                {
                    text.Inlines.Add(Inline(run));
                }

                if (r == 0)
                {
                    text.FontWeight = FontWeights.SemiBold;
                }

                (text.TextAlignment, text.HorizontalAlignment) = table.Alignments[c] switch
                {
                    MarkdownAlignment.Center => (TextAlignment.Center, HorizontalAlignment.Center),
                    MarkdownAlignment.Right => (TextAlignment.Right, HorizontalAlignment.Right),
                    _ => (TextAlignment.Left, HorizontalAlignment.Left),
                };

                var cell = new Border
                {
                    Child = text,
                    Style = StyleOf(r == 0 ? "ChatTableHeaderCellStyle" : "ChatTableCellStyle"),
                    BorderThickness = new Thickness(0, 0, c < table.Columns - 1 ? 1 : 0, r < table.Rows.Count - 1 ? 1 : 0),
                };
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                grid.Children.Add(cell);
            }
        }

        var scroller = new ScrollViewer
        {
            Content = grid,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            IsTabStop = false,
        };
        AutomationProperties.SetAutomationId(scroller, "MarkdownTable");
        var rows = table.Rows.Count - 1;
        AutomationProperties.SetName(scroller, $"Table, {table.Columns} columns, {rows} {(rows == 1 ? "row" : "rows")}");

        // Only a table that doesn't fit takes the keyboard's focus, to be scrolled with the arrow keys.
        scroller.SizeChanged += (_, _) => scroller.IsTabStop = scroller.ScrollableWidth > 0;
        return Boxed(scroller, "ChatTableStyle");
    }

    private static Border Boxed(UIElement child, string style) => new() { Child = child, Style = StyleOf(style) };

    private static TextBlock Text(string text, string style) => new() { Text = text, Style = StyleOf(style) };

    private static TextBlock Runs(MarkdownBlock block, string style)
    {
        var text = new TextBlock { Style = StyleOf(style) };
        foreach (var run in block.Inlines)
        {
            text.Inlines.Add(Inline(run));
        }

        return text;
    }

    private static Inline Inline(MarkdownInline run)
    {
        switch (run.Kind)
        {
            case MarkdownInlineKind.Bold:
                return new Run { Text = run.Text, FontWeight = FontWeights.SemiBold };
            case MarkdownInlineKind.Italic:
                return new Run { Text = run.Text, FontStyle = Windows.UI.Text.FontStyle.Italic };
            case MarkdownInlineKind.Code:
                return new Run { Text = run.Text, FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace") };
            case MarkdownInlineKind.Link when Uri.TryCreate(run.Url, UriKind.Absolute, out var uri):
                var link = new Hyperlink { NavigateUri = uri };
                link.Inlines.Add(new Run { Text = run.Text });
                return link;
            default:
                return new Run { Text = run.Text };
        }
    }

    private static Style? StyleOf(string key) =>
        Application.Current.Resources.TryGetValue(key, out var style) ? style as Style : null;
}
