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

    // ── Tables, in the shapes agents write them ──

    [Test]
    public void A_table_with_the_compact_separator_has_a_header_and_rows()
    {
        var table = TableIn("""
            | Check | Result |
            |---|---|
            | Sign in as an admin | Created a team, added a member |
            | Unit tests | 1,204 passed, 3 skipped |
            """);

        Cells(table).Should().BeEquivalentTo(new[]
        {
            new[] { "Check", "Result" },
            new[] { "Sign in as an admin", "Created a team, added a member" },
            new[] { "Unit tests", "1,204 passed, 3 skipped" },
        }, o => o.WithStrictOrdering());
        table.Alignments.Should().Equal(MarkdownAlignment.None, MarkdownAlignment.None);
    }

    [Test]
    public void The_separator_row_sets_each_column_alignment()
    {
        var table = TableIn("""
            | Name | Size | Share | Note |
            | :--- | ---: | :---: | ---- |
            | a.txt | 12 KB | 40% | small |
            """);

        table.Alignments.Should().Equal(MarkdownAlignment.Left, MarkdownAlignment.Right, MarkdownAlignment.Center, MarkdownAlignment.None);
    }

    [TestCase("## Results\n| a | b |\n|---|---|\n| 1 | 2 |", MarkdownBlockKind.Heading)]
    [TestCase("**What changed**\n| a | b |\n|---|---|\n| 1 | 2 |", MarkdownBlockKind.Paragraph)]
    [TestCase("Here is what I found:\n| a | b |\n|---|---|\n| 1 | 2 |", MarkdownBlockKind.Paragraph)]
    public void A_table_right_under_a_line_with_no_blank_line_between_is_still_a_table(string text, MarkdownBlockKind before)
    {
        var blocks = Markdown.Parse(text);

        blocks.Select(b => b.Kind).Should().Equal(before, MarkdownBlockKind.Table);
        Cells(blocks[1].Table!).Should().HaveCount(2);
    }

    [Test]
    public void Cells_keep_their_inline_markdown()
    {
        var table = TableIn("""
            | File | Change |
            |---|---|
            | `Board.cs` | **Fixed** the [lane count](https://example.com/pr/7) |
            """);

        table.Rows[1][0].Should().Equal(new MarkdownInline(MarkdownInlineKind.Code, "Board.cs"));
        table.Rows[1][1].Select(r => r.Kind).Should().Equal(MarkdownInlineKind.Bold, MarkdownInlineKind.Text, MarkdownInlineKind.Link);
        table.Rows[1][1][2].Url.Should().Be("https://example.com/pr/7");
    }

    [Test]
    public void A_pipe_inside_inline_code_or_escaped_stays_in_its_cell()
    {
        var table = TableIn("""
            | Command | What it does |
            |---|---|
            | `ls \| sort` | lists, then sorts |
            | `a || b` | runs b when a fails |
            | either a \| b | one or the other |
            """);

        Cells(table).Skip(1).Should().BeEquivalentTo(new[]
        {
            new[] { "ls | sort", "lists, then sorts" },
            new[] { "a || b", "runs b when a fails" },
            new[] { "either a | b", "one or the other" },
        }, o => o.WithStrictOrdering());
    }

    [Test]
    public void Rows_without_their_outer_pipes_are_still_rows()
    {
        var table = TableIn("""
            Step | Result
            --- | ---
            Build | passed
            | Test | passed |
            Lint | passed |
            """);

        Cells(table).Select(r => r[0]).Should().Equal("Step", "Build", "Test", "Lint");
        Cells(table).Select(r => r[1]).Should().Equal("Result", "passed", "passed", "passed");
    }

    [Test]
    public void Windows_line_endings_do_not_break_a_table()
    {
        var blocks = Markdown.Parse("Done.\r\n\r\n| a | b |\r\n|---|---|\r\n| 1 | 2 |\r\n\r\nNext.");

        blocks.Select(b => b.Kind).Should().Equal(MarkdownBlockKind.Paragraph, MarkdownBlockKind.Table, MarkdownBlockKind.Paragraph);
        Cells(blocks[1].Table!)[1].Should().Equal("1", "2");
    }

    [Test]
    public void A_table_inside_a_list_is_a_table_not_part_of_the_item()
    {
        var blocks = Markdown.Parse("""
            1. Ran the checks:

               | Check | Result |
               |---|---|
               | Build | passed |
            2. Opened the pull request
               | Branch | State |
               |---|---|
               | feature/x | open |
            """);

        blocks.Select(b => b.Kind).Should().Equal(
            MarkdownBlockKind.ListItem, MarkdownBlockKind.Table, MarkdownBlockKind.ListItem, MarkdownBlockKind.Table);
        Words(blocks[2]).Should().Be("Opened the pull request");
        Cells(blocks[3].Table!)[1].Should().Equal("feature/x", "open");
    }

    [Test]
    public void A_wide_table_keeps_every_column_and_every_word()
    {
        var header = string.Join(" | ", Enumerable.Range(1, 12).Select(i => $"Column {i}"));
        var row = string.Join(" | ", Enumerable.Range(1, 12).Select(i => $"value {i} " + new string('x', 60)));
        var table = TableIn($"| {header} |\n|{string.Concat(Enumerable.Repeat("---|", 12))}\n| {row} |");

        table.Columns.Should().Be(12);
        Cells(table)[1][11].Should().Be("value 12 " + new string('x', 60));
    }

    [Test]
    public void Short_rows_are_filled_and_long_rows_cut_to_the_header()
    {
        var table = TableIn("""
            | a | b | c |
            |---|---|---|
            | 1 |
            | 1 | 2 | 3 | 4 |
            """);

        Cells(table)[1].Should().Equal("1", "", "");
        Cells(table)[2].Should().Equal("1", "2", "3");
    }

    [Test]
    public void A_line_break_tag_in_a_cell_breaks_the_line()
    {
        Cells(TableIn("| a |\n|---|\n| one<br>two<br/>three |"))[1].Should().Equal("one\ntwo\nthree");
    }

    [TestCase("| a | b |\n| 1 | 2 |")]
    [TestCase("| a | b |\n|---|---|---|\n| 1 | 2 |")]
    [TestCase("| just one line of pipes |")]
    public void Pipes_that_are_not_a_table_show_as_code(string text)
    {
        var block = Markdown.Parse(text).Single();

        block.Kind.Should().Be(MarkdownBlockKind.Code);
        block.Text.Should().Be(text);
    }

    [Test]
    public void Plain_text_reads_a_table_row_by_row()
    {
        Markdown.PlainText("| a | **b** |\n|---|---|\n| `1` | 2 |").Should().Be("a\tb\n1\t2");
    }

    private static MarkdownTable TableIn(string text)
    {
        var block = Markdown.Parse(text).Single();
        block.Kind.Should().Be(MarkdownBlockKind.Table);
        block.Table.Should().NotBeNull();
        return block.Table!;
    }

    private static List<List<string>> Cells(MarkdownTable table) =>
        [.. table.Rows.Select(r => r.Select(c => string.Concat(c.Select(x => x.Text))).ToList())];

    private static string Words(MarkdownBlock block) => string.Concat(block.Inlines.Select(r => r.Text));
}
