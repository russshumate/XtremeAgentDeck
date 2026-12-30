namespace XtremeAgentDeck.Tests;

/// <summary>The bit of markdown the conversation shows: blocks, and the runs inside them.</summary>
public class MarkdownTests
{
    [Test]
    public void Blocks_are_paragraphs_headings_lists_quotes_code_tables_and_rules()
    {
        var blocks = Markdown.Parse("""
            ## Plan
            First line
            carries on.

            - one
              more of one
            - [x] done
              1. nested
            > quoted

            ```csharp
            var x = 1;

            var y = 2;
            ```
            | a | b |
            |---|---|
            ---
            """);

        blocks.Select(b => b.Kind).Should().Equal(
            MarkdownBlockKind.Heading, MarkdownBlockKind.Paragraph, MarkdownBlockKind.ListItem, MarkdownBlockKind.ListItem,
            MarkdownBlockKind.ListItem, MarkdownBlockKind.Quote, MarkdownBlockKind.Code, MarkdownBlockKind.Table, MarkdownBlockKind.Rule);
        blocks[0].Level.Should().Be(2);
        Words(blocks[1]).Should().Be("First line carries on.");
        Words(blocks[2]).Should().Be("one more of one");
        (blocks[2].Marker, blocks[3].Marker, blocks[4].Marker).Should().Be(("•", "☑", "1."));
        blocks[4].Level.Should().Be(1);
        Words(blocks[5]).Should().Be("quoted");
        blocks[6].Text.Should().Be("var x = 1;\n\nvar y = 2;");
        blocks[7].Text.Should().Be("| a | b |\n|---|---|");
    }

    [Test]
    public void Runs_are_bold_italic_code_and_links()
    {
        var runs = Markdown.Inlines("Run **dotnet test** in `src`, see [the docs](https://example.com/docs) or *later* <https://example.com>.");

        runs.Select(r => (r.Kind, r.Text)).Should().Equal(
            (MarkdownInlineKind.Text, "Run "),
            (MarkdownInlineKind.Bold, "dotnet test"),
            (MarkdownInlineKind.Text, " in "),
            (MarkdownInlineKind.Code, "src"),
            (MarkdownInlineKind.Text, ", see "),
            (MarkdownInlineKind.Link, "the docs"),
            (MarkdownInlineKind.Text, " or "),
            (MarkdownInlineKind.Italic, "later"),
            (MarkdownInlineKind.Text, " "),
            (MarkdownInlineKind.Link, "https://example.com"),
            (MarkdownInlineKind.Text, "."));
        runs[5].Url.Should().Be("https://example.com/docs");
    }

    [Test]
    public void Bare_web_addresses_become_links_without_their_trailing_punctuation()
    {
        var runs = Markdown.Inlines("Opened https://example.com/pr/26.");

        runs.Select(r => (r.Kind, r.Text)).Should().Equal(
            (MarkdownInlineKind.Text, "Opened "), (MarkdownInlineKind.Link, "https://example.com/pr/26"), (MarkdownInlineKind.Text, "."));
    }

    [Test]
    public void Only_web_and_mail_links_open()
    {
        var runs = Markdown.Inlines("[run me](file:///C:/evil.exe) and [mail](mailto:someone@example.com)");

        runs.Select(r => r.Kind).Should().Equal(MarkdownInlineKind.Text, MarkdownInlineKind.Link);
        runs[0].Text.Should().Be("run me and ");
    }

    [Test]
    public void Marks_that_are_not_markdown_stay_as_written()
    {
        Words(Markdown.Parse("2 * 3 * 4 and snake__case__name, an unclosed `tick").Single())
            .Should().Be("2 * 3 * 4 and snake__case__name, an unclosed `tick");
        Markdown.Inlines(@"a \*star\*").Single().Text.Should().Be("a *star*");
        Markdown.Parse("").Should().BeEmpty();
        Markdown.Parse(null).Should().BeEmpty();
    }

    [Test]
    public void Plain_text_drops_the_marks()
    {
        Markdown.PlainText("**Done.** See `x`\n\n- one").Should().Be("Done. See x\n• one");
    }

    private static string Words(MarkdownBlock block) => string.Concat(block.Inlines.Select(r => r.Text));
}
