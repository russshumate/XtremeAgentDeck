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

    /// <summary>A table, kept as its lines and shown in a fixed-width font.</summary>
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

/// <summary>One block of a message.</summary>
/// <param name="Kind">What the block is.</param>
/// <param name="Inlines">The text of a paragraph, heading, list item or quote.</param>
/// <param name="Text">The text of a code block or table, as written.</param>
/// <param name="Level">A heading's level, or a list item's depth (0 at the left).</param>
/// <param name="Marker">A list item's bullet or number: "•", "1.".</param>
public sealed record MarkdownBlock(MarkdownBlockKind Kind, ImmutableList<MarkdownInline> Inlines, string Text = "", int Level = 0, string Marker = "");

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

            if (trimmed.StartsWith('|'))
            {
                EndParagraph();
                var rows = new List<string>();
                for (; i < lines.Length && lines[i].Trim().StartsWith('|'); i++)
                {
                    rows.Add(lines[i].Trim());
                }

                i--;
                blocks.Add(new(MarkdownBlockKind.Table, [], string.Join("\n", rows)));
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
                       && lines[i + 1].Trim().Length > 0 && ListItem(lines[i + 1]) is null)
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
            MarkdownBlockKind.Code or MarkdownBlockKind.Table => b.Text,
            MarkdownBlockKind.Rule => "",
            MarkdownBlockKind.ListItem => $"{b.Marker} {string.Concat(b.Inlines.Select(r => r.Text))}",
            _ => string.Concat(b.Inlines.Select(r => r.Text)),
        }));

    /// <summary>Only web and mail links open from a message: never a file, a script or an app's own scheme.</summary>
    public static bool IsSafeLink(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto";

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
