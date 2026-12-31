using System.Collections.Immutable;
using System.Text;

namespace XtremeAgentDeck.Core.Board;

/// <summary>What one block of a message is.</summary>
public enum MarkdownBlockKind
{
    Paragraph,
    Heading,
    ListItem,
    Quote,
    Code,

    /// <summary>A table: its rows and cells in <see cref="MarkdownBlock.Table"/>, its lines as written in <see cref="MarkdownBlock.Text"/>.</summary>
    Table,
    Rule,
}

/// <summary>What one run of text inside a block is.</summary>
public enum MarkdownInlineKind
{
    Text,
    Bold,
    Italic,
    Code,
    Link,
}

/// <summary>A run of text: plain, bold, italic, code, or a link.</summary>
/// <param name="Url">For a link, where it goes: only http, https and mailto links are kept as links.</param>
public sealed record MarkdownInline(MarkdownInlineKind Kind, string Text, string Url = "");

/// <summary>How a table's column lines up, from the colons in its separator row.</summary>
public enum MarkdownAlignment
{
    None,
    Left,
    Center,
    Right,
}

/// <summary>A table's cells: the header row first, every row as wide as the header.</summary>
/// <param name="Alignments">One per column.</param>
/// <param name="Rows">The header, then the body rows; each cell is its runs of text.</param>
public sealed record MarkdownTable(ImmutableList<MarkdownAlignment> Alignments, ImmutableList<ImmutableList<ImmutableList<MarkdownInline>>> Rows)
{
    public int Columns => Alignments.Count;
}

/// <summary>One block of a message.</summary>
/// <param name="Kind">What the block is.</param>
/// <param name="Inlines">The text of a paragraph, heading, list item or quote.</param>
/// <param name="Text">The text of a code block or table, as written.</param>
/// <param name="Level">A heading's level, or a list item's depth (0 at the left).</param>
/// <param name="Marker">A list item's bullet or number: "•", "1.".</param>
/// <param name="Table">A table's cells.</param>
public sealed record MarkdownBlock(MarkdownBlockKind Kind, ImmutableList<MarkdownInline> Inlines, string Text = "", int Level = 0, string Marker = "", MarkdownTable? Table = null);

/// <summary>
/// Reads the bit of markdown agents write: paragraphs, headings, lists, quotes, code blocks, tables, rules,
/// and inside them bold, italic, inline code and links. Anything else stays as written.
/// </summary>
public static class Markdown
{
    public static ImmutableList<MarkdownBlock> Parse(string? text)
    {
        var blocks = ImmutableList.CreateBuilder<MarkdownBlock>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return blocks.ToImmutable();
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var paragraph = new List<string>();

        void EndParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new(MarkdownBlockKind.Paragraph, Inlines(string.Join(" ", paragraph))));
                paragraph.Clear();
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                EndParagraph();
                var fence = trimmed[..3];
                var code = new List<string>();
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith(fence, StringComparison.Ordinal); i++)
                {
                    code.Add(lines[i]);
                }

                blocks.Add(new(MarkdownBlockKind.Code, [], string.Join("\n", code).TrimEnd()));
                continue;
            }

            if (trimmed.Length == 0)
            {
                EndParagraph();
                continue;
            }

            if (TableAt(lines, i) is { } table)
            {
                EndParagraph();
                blocks.Add(table.Block);
                i = table.End - 1;
                continue;
            }

            // Pipes that don't make a table show as written, in a code block, never as a paragraph of pipes.
            if (trimmed.StartsWith('|'))
            {
                EndParagraph();
                var rows = new List<string>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('|'); i++)
                {
                    rows.Add(lines[i].Trim());
                }

                i--;
                blocks.Add(new(MarkdownBlockKind.Code, [], string.Join("\n", rows)));
                continue;
            }

            if (trimmed.Length >= 3 && trimmed.All(c => c is '-' or '*' or '_' or ' ') && trimmed.Distinct().Count(c => c != ' ') == 1)
            {
                EndParagraph();
                blocks.Add(new(MarkdownBlockKind.Rule, []));
                continue;
            }

            if (trimmed[0] == '#')
            {
                var level = trimmed.TakeWhile(c => c == '#').Count();
                if (level <= 6 && trimmed.Length > level && trimmed[level] == ' ')
                {
                    EndParagraph();
                    blocks.Add(new(MarkdownBlockKind.Heading, Inlines(trimmed[level..].Trim().TrimEnd('#').TrimEnd()), Level: level));
                    continue;
                }
            }

            if (trimmed[0] == '>')
            {
                EndParagraph();
                var quote = new List<string>();
                for (; i < lines.Length && lines[i].TrimStart().StartsWith('>'); i++)
                {
                    quote.Add(lines[i].TrimStart()[1..].Trim());
                }

                i--;
                blocks.Add(new(MarkdownBlockKind.Quote, Inlines(string.Join(" ", quote.Where(q => q.Length > 0)))));
                continue;
            }

            if (ListItem(line) is { } item)
            {
                EndParagraph();
                var body = new StringBuilder(item.Body);

                // Lines that carry on the item, indented under it.
                while (i + 1 < lines.Length && lines[i + 1].Length > 0 && char.IsWhiteSpace(lines[i + 1][0])
                       && lines[i + 1].Trim().Length > 0 && ListItem(lines[i + 1]) is null && !StartsBlock(lines, i + 1))
                {
                    body.Append(' ').Append(lines[++i].Trim());
                }

                blocks.Add(new(MarkdownBlockKind.ListItem, Inlines(body.ToString()), Level: item.Depth, Marker: item.Marker));
                continue;
            }

            paragraph.Add(trimmed);
        }

        EndParagraph();
        return blocks.ToImmutable();
    }

    /// <summary>The runs of one block's text.</summary>
    public static ImmutableList<MarkdownInline> Inlines(string text)
    {
        var runs = ImmutableList.CreateBuilder<MarkdownInline>();
        var plain = new StringBuilder();

        void Add(MarkdownInlineKind kind, string value, string url = "")
        {
            if (plain.Length > 0)
            {
                runs.Add(new(MarkdownInlineKind.Text, plain.ToString()));
                plain.Clear();
            }

            if (value.Length > 0)
            {
                runs.Add(new(kind, value, url));
            }
        }

        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && "\\`*_[]()#>|-".Contains(text[i + 1]))
            {
                plain.Append(text[i + 1]);
                i += 2;
                continue;
            }

            if (c == '`' && Close(text, "`", i + 1) is var code && code > i + 1)
            {
                Add(MarkdownInlineKind.Code, text[(i + 1)..code]);
                i = code + 1;
                continue;
            }

            if ((Starts(text, i, "**") || (Starts(text, i, "__") && (i == 0 || !char.IsLetterOrDigit(text[i - 1])))) && Close(text, text.Substring(i, 2), i + 2) is var bold && bold > i + 2)
            {
                Add(MarkdownInlineKind.Bold, Plain(text[(i + 2)..bold]));
                i = bold + 2;
                continue;
            }

            if (c == '*' && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]) && Close(text, "*", i + 1) is var italic && italic > i + 1)
            {
                Add(MarkdownInlineKind.Italic, Plain(text[(i + 1)..italic]));
                i = italic + 1;
                continue;
            }

            if (c == '[' && Close(text, "](", i + 1) is var label && label > i + 1 && Close(text, ")", label + 2) is var end && end > label + 2)
            {
                var url = text[(label + 2)..end].Trim();
                var words = Plain(text[(i + 1)..label]);
                if (IsSafeLink(url))
                {
                    Add(MarkdownInlineKind.Link, words, url);
                }
                else
                {
                    plain.Append(words);
                }

                i = end + 1;
                continue;
            }

            if (c == '<' && Close(text, ">", i + 1) is var angle && angle > i + 1 && IsSafeLink(text[(i + 1)..angle]))
            {
                var url = text[(i + 1)..angle];
                Add(MarkdownInlineKind.Link, url, url);
                i = angle + 1;
                continue;
            }

            if ((Starts(text, i, "https://") || Starts(text, i, "http://")) && (i == 0 || char.IsWhiteSpace(text[i - 1]) || text[i - 1] == '('))
            {
                var stop = i;
                while (stop < text.Length && !char.IsWhiteSpace(text[stop]) && text[stop] is not ')' and not '<')
                {
                    stop++;
                }

                var url = text[i..stop].TrimEnd('.', ',', ';', ':', '!', '?');
                Add(MarkdownInlineKind.Link, url, url);
                i += url.Length;
                continue;
            }

            plain.Append(c);
            i++;
        }

        Add(MarkdownInlineKind.Text, "");
        return runs.ToImmutable();
    }

    /// <summary>The text as plain words: the marks taken out, for a screen reader or a single line.</summary>
    public static string PlainText(string? text) =>
        string.Join("\n", Parse(text).Select(b => b.Kind switch
        {
            MarkdownBlockKind.Table when b.Table is { } table =>
                string.Join("\n", table.Rows.Select(row => string.Join("\t", row.Select(cell => string.Concat(cell.Select(r => r.Text)))))),
            MarkdownBlockKind.Code or MarkdownBlockKind.Table => b.Text,
            MarkdownBlockKind.Rule => "",
            MarkdownBlockKind.ListItem => $"{b.Marker} {string.Concat(b.Inlines.Select(r => r.Text))}",
            _ => string.Concat(b.Inlines.Select(r => r.Text)),
        }));

    /// <summary>Only web and mail links open from a message: never a file, a script or an app's own scheme.</summary>
    public static bool IsSafeLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

    /// <summary>
    /// The GitHub-style table that starts at a line: a header row, a separator row of dashes with the same number of
    /// cells (colons set the alignment), then every row up to a blank line or a line with no pipe. The outer pipes are
    /// optional; a pipe inside inline code or after a backslash stays in its cell.
    /// </summary>
    private static (MarkdownBlock Block, int End)? TableAt(string[] lines, int at)
    {
        if (at + 1 >= lines.Length || !lines[at].Contains('|') || !lines[at + 1].Contains('|'))
        {
            return null;
        }

        var header = Cells(lines[at]);
        var separator = Cells(lines[at + 1]);
        if (header.Count == 0 || separator.Count != header.Count || !separator.All(IsSeparatorCell))
        {
            return null;
        }

        var alignments = separator.Select(c => (c.StartsWith(':'), c.EndsWith(':')) switch
        {
            (true, true) => MarkdownAlignment.Center,
            (true, false) => MarkdownAlignment.Left,
            (false, true) => MarkdownAlignment.Right,
            _ => MarkdownAlignment.None,
        }).ToImmutableList();

        var rows = ImmutableList.CreateBuilder<ImmutableList<ImmutableList<MarkdownInline>>>();
        var written = new List<string> { lines[at].Trim(), lines[at + 1].Trim() };
        rows.Add(Row(header));
        var end = at + 2;
        for (; end < lines.Length && lines[end].Trim() is { Length: > 0 } line && line.Contains('|') && !IsFenceOrHeading(line); end++)
        {
            written.Add(line);
            rows.Add(Row(Cells(line)));
        }

        var table = new MarkdownTable(alignments, rows.ToImmutable());
        return (new(MarkdownBlockKind.Table, [], string.Join("\n", written), Table: table), end);

        // Every row as wide as the header: short rows filled with empty cells, long ones cut.
        ImmutableList<ImmutableList<MarkdownInline>> Row(List<string> cells) =>
            [.. Enumerable.Range(0, header.Count).Select(c => c < cells.Count ? Inlines(LineBreaks(cells[c])) : [])];
    }

    /// <summary>A row's cells, trimmed: split at each pipe that isn't escaped or inside inline code.</summary>
    private static List<string> Cells(string line)
    {
        var row = line.Trim();
        if (row.StartsWith('|'))
        {
            row = row[1..];
        }

        if (row.EndsWith('|') && !row.EndsWith("\\|", StringComparison.Ordinal))
        {
            row = row[..^1];
        }

        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var i = 0; i < row.Length; i++)
        {
            var c = row[i];
            if (c == '\\' && i + 1 < row.Length)
            {
                // An escaped pipe is a pipe; any other escape is left for the cell's own markdown.
                if (row[i + 1] != '|')
                {
                    cell.Append(c);
                }

                cell.Append(row[++i]);
            }
            else if (c == '`' && row.IndexOf('`', i + 1) is var close and > 0)
            {
                cell.Append(row.AsSpan(i, close - i + 1).ToString().Replace("\\|", "|", StringComparison.Ordinal));
                i = close;
            }
            else if (c == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        cells.Add(cell.ToString().Trim());
        return cells;
    }

    private static bool IsSeparatorCell(string cell)
    {
        var dashes = cell.Trim(':');
        return dashes.Length > 0 && dashes.All(c => c == '-') && cell.Length - dashes.Length <= 2;
    }

    /// <summary>A cell's line breaks, written as a &lt;br&gt; tag since a row has to stay on one line.</summary>
    private static string LineBreaks(string cell) =>
        cell.Contains("<br", StringComparison.OrdinalIgnoreCase)
            ? System.Text.RegularExpressions.Regex.Replace(cell, @"\s*<br\s*/?>\s*", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            : cell;

    /// <summary>True when a line opens a block of its own: a fence, a heading, a table or a line of pipes.</summary>
    private static bool StartsBlock(string[] lines, int at) =>
        IsFenceOrHeading(lines[at].Trim()) || lines[at].TrimStart().StartsWith('|') || TableAt(lines, at) is not null;

    private static bool IsFenceOrHeading(string line) =>
        line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal)
        || (line.StartsWith('#') && line.TrimStart('#') is var rest && line.Length - rest.Length <= 6 && rest.StartsWith(' '));

    private static (int Depth, string Marker, string Body)? ListItem(string line)
    {
        var indent = line.TakeWhile(c => c == ' ' || c == '\t').Sum(c => c == '\t' ? 4 : 1);
        var rest = line.TrimStart();
        if (rest.Length >= 2 && rest[0] is '-' or '*' or '+' && rest[1] == ' ')
        {
            var body = rest[2..].Trim();
            if (body.StartsWith("[ ] ", StringComparison.Ordinal))
            {
                return (indent / 2, "☐", body[4..]);
            }

            if (body.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase))
            {
                return (indent / 2, "☑", body[4..]);
            }

            return (indent / 2, "•", body);
        }

        var digits = rest.TakeWhile(char.IsAsciiDigit).Count();
        if (digits is > 0 and <= 4 && rest.Length > digits + 1 && rest[digits] is '.' or ')' && rest[digits + 1] == ' ')
        {
            return ((indent + 1) / 3, rest[..digits] + ".", rest[(digits + 2)..].Trim());
        }

        return null;
    }

    private static string Plain(string text) => string.Concat(Inlines(text).Select(r => r.Text));

    private static bool Starts(string text, int at, string what) => string.CompareOrdinal(text, at, what, 0, what.Length) == 0;

    private static int Close(string text, string what, int from) =>
        from >= text.Length ? -1 : text.IndexOf(what, from, StringComparison.Ordinal);
}
