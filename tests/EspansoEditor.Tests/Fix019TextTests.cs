using System.Text.RegularExpressions;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Text;
using EspansoEditor.Core.Yaml;
using Xunit;

namespace EspansoEditor.Tests;

/// <summary>0.1.9: formatted text (Jira Markdown, HTML bodies, HTML in and out) from the review.</summary>
public sealed class Fix019TextTests
{
    private static List<Run> Text(string s) => new() { Run.Literal(s) };

    private static string Str(IEnumerable<Run> runs) =>
        string.Concat(runs.Select(r => r.Kind == RunKind.Text ? r.Text : "{" + r.Kind + ":" + r.Format + "}"));

    private static RichBlock Line(params RichInline[] inlines)
    {
        var b = new RichBlock();
        b.Inlines.AddRange(inlines);
        return b;
    }

    /// <summary>Each character with its style; white space outside code may lose bold or italic (nobody sees it).</summary>
    private static string Key(IEnumerable<RichBlock> blocks, bool html, bool ignoreWhiteSpaceStyle) => string.Join("\n", blocks.Select(b =>
    {
        var inlines = new List<RichInline>();
        if (!b.IsList && b.Indent.Length > 0) inlines.Add(new RichInline(b.Indent));
        inlines.AddRange(b.Inlines);
        var marker = b.Kind == BlockKind.Numbered && html ? "" : b.Kind == BlockKind.Bullet && html ? "*" : b.Marker;
        return $"{b.Kind}|{(b.IsList && !html ? b.Indent : "")}|{marker}|" + string.Concat(inlines.SelectMany(i => i.IsChip
            ? new[] { $"[{i.Chip!.Kind}{i.Chip.Format}{(i.Bold ? "B" : "")}{(i.Italic ? "I" : "")}{(i.Code ? "c" : "")}]" }
            : i.Text.Select(c => ignoreWhiteSpaceStyle && char.IsWhiteSpace(c) && !i.Code
                ? c.ToString()
                : $"{c}{(i.Bold ? "B" : "")}{(i.Italic ? "I" : "")}{(i.Code ? "c" : "")}")));
    }));

    private static void AssertHtmlBodyRoundTrips(params RichBlock[] blocks)
    {
        var md = RichText.ToMarkdown(blocks, escape: true);
        Assert.Equal(Key(blocks, true, false), Key(RichText.ParseMarkdown(md, escaped: true), true, false));
        // ...and what is saved as HTML reads back the same.
        var from = RichText.FromHtml(RichText.ToHtml(md));
        Assert.NotNull(from);
        Assert.Equal(Str(RichText.CanonicalForHtml(md)), Str(RichText.CanonicalForHtml(from!)));
    }

    private static void AssertJiraRoundTrips(params RichBlock[] blocks)
    {
        var md = RichText.ToMarkdown(blocks);
        Assert.Equal(Key(blocks, false, true), Key(RichText.ParseMarkdown(md), false, true));
        Assert.True(RichText.RoundTrips(md), Str(md));
    }

    // ---------- 1. italic around bold ----------

    [Fact]
    public void Italic_around_bold_is_written_nested_and_stays_the_same()
    {
        var block = Line(new RichInline("Please ", Italic: true), new RichInline("do not", Bold: true, Italic: true), new RichInline(" reply", Italic: true));
        Assert.Equal("*Please **do not** reply*", Str(RichText.ToMarkdown(new[] { block })));
        AssertJiraRoundTrips(block);
        AssertHtmlBodyRoundTrips(block);
        Assert.Equal("<div><em>Please </em><strong><em>do not</em></strong><em> reply</em></div>\n", Str(RichText.ToHtml(RichText.ToMarkdown(new[] { block }, escape: true))));
    }

    [Fact]
    public void Jira_text_damaged_by_the_old_writer_heals_instead_of_growing()
    {
        var once = RichText.ToMarkdown(RichText.ParseMarkdown(Text("*Please ****do not**** reply*")));
        Assert.Equal("*Please **do not** reply*", Str(once));
        Assert.Equal(Str(once), Str(RichText.ToMarkdown(RichText.ParseMarkdown(once))));
    }

    [Fact]
    public void Html_snippet_with_italic_around_bold_saves()
    {
        var f = MatchFileParser.ParseText("/x/base.yml", "base.yml", "matches:\n  - trigger: \":t\"\n    html: \"<div>x</div>\"\n", false);
        var s = f.Snippets[0];
        var block = Line(new RichInline("Please ", Italic: true), new RichInline("do not", Bold: true, Italic: true), new RichInline(" reply", Italic: true));
        s.Body = RichText.ToMarkdown(new[] { block }, escape: true);
        var item = SnippetWriter.EmitItem(s, 2, new HashSet<string>());
        var back = MatchFileParser.ParseText("/x/base.yml", "base.yml", "matches:\n" + item, false).Snippets[0];
        Assert.False(back.IsAdvanced);
        Assert.Equal(s.SemanticSignature(), back.SemanticSignature());
    }

    // ---------- 2. emphasis the parser has to read back ----------

    public static TheoryData<string> Item2Cases => new() { "status", "inword", "chip", "nbsp", "tab", "note", "boldThenItalicWord", "overlap" };

    private static RichBlock Item2(string name) => name switch
    {
        "status" => Line(new RichInline("Status:", Bold: true), new RichInline("OK")),
        "inword" => Line(new RichInline("un"), new RichInline("believ", Bold: true), new RichInline("able")),
        "chip" => Line(new RichInline("word"), new RichInline("", Bold: true, Chip: Run.Date("%d/%m/%Y"))),
        "nbsp" => Line(new RichInline("x ", Bold: true), new RichInline("y")),
        "tab" => Line(new RichInline("x\t", Bold: true), new RichInline("y")),
        "note" => Line(new RichInline("Note:", Bold: true), new RichInline("see below", Italic: true)),
        "boldThenItalicWord" => Line(new RichInline("a", Bold: true), new RichInline("b", Bold: true, Italic: true), new RichInline("c", Italic: true)),
        _ => Line(new RichInline("able", Bold: true), new RichInline("Please ", Bold: true, Italic: true), new RichInline("able", Italic: true)),
    };

    [Theory]
    [MemberData(nameof(Item2Cases))]
    public void Emphasis_the_writer_writes_reads_back_in_Jira(string name) => AssertJiraRoundTrips(Item2(name));

    [Theory]
    [MemberData(nameof(Item2Cases))]
    public void Emphasis_the_writer_writes_reads_back_in_html_bodies(string name) => AssertHtmlBodyRoundTrips(Item2(name));

    [Fact]
    public void Jira_markers_keep_white_space_outside()
    {
        Assert.Equal("**x** y", Str(RichText.ToMarkdown(new[] { Item2("nbsp") })));
        Assert.Equal("**x**\ty", Str(RichText.ToMarkdown(new[] { Item2("tab") })));
        Assert.Equal("**Status:**OK", Str(RichText.ToMarkdown(new[] { Item2("status") })));
    }

    [Theory]
    [InlineData("2*3*4")]
    [InlineData("un**believ**able")]
    [InlineData("a*b")]
    public void Markers_inside_words_do_not_make_plain_text_Jira(string text)
    {
        Assert.True(RichText.RoundTrips(Text(text)));
        Assert.False(RichText.LooksLikeMarkdown(Text(text)));
    }

    // ---------- 3 and 4. line starts in HTML bodies ----------

    [Fact]
    public void Styled_first_word_is_not_escaped()
    {
        var block = Line(new RichInline("1. Install", Bold: true), new RichInline(" now"));
        Assert.Equal("**1. Install** now", Str(RichText.ToMarkdown(new[] { block }, escape: true)));
        AssertHtmlBodyRoundTrips(block);
        Assert.Equal("<div><strong>1. Install</strong> now</div>\n", Str(RichText.ToHtml(RichText.ToMarkdown(new[] { block }, escape: true))));
    }

    [Theory]
    [InlineData(" - not a list")]
    [InlineData("  1. y")]
    [InlineData("   # z")]
    [InlineData("  + w")]
    public void Plain_line_with_leading_spaces_stays_a_line(string text)
    {
        var block = Line(new RichInline(text));
        var md = RichText.ToMarkdown(new[] { block }, escape: true);
        var back = Assert.Single(RichText.ParseMarkdown(md, escaped: true));
        Assert.Equal(BlockKind.Line, back.Kind);
        Assert.Equal(text, Assert.Single(back.Inlines).Text);
        AssertHtmlBodyRoundTrips(block);
        Assert.StartsWith("<div>&nbsp;", Str(RichText.ToHtml(md)));
    }

    [Fact]
    public void Italic_starting_with_a_space_at_line_start_is_not_a_bullet()
    {
        AssertHtmlBodyRoundTrips(Line(new RichInline(" x", Italic: true)));
        AssertHtmlBodyRoundTrips(Line(new RichInline("  "), new RichInline(" x", Italic: true)));
    }

    // ---------- 5. stand-in characters typed by the user ----------

    [Theory]
    [InlineData("￼")]
    [InlineData("")]
    [InlineData("")]
    [InlineData("")]
    [InlineData("")]
    public void Characters_the_parser_used_internally_do_not_move_chips(string c)
    {
        var body = new List<Run> { Run.Literal($"a{c}b **"), Run.Date("%d"), Run.Literal($"** {c}`x{c}` *i{c}*\n* {c}"), Run.Clipboard() };
        Assert.True(RichText.RoundTrips(body));
        var blocks = RichText.ParseMarkdown(body);
        Assert.Equal($"a{c}b ", blocks[0].Inlines[0].Text);
        Assert.True(blocks[0].Inlines[1].IsChip && blocks[0].Inlines[1].Bold);
        Assert.Equal(RunKind.Clipboard, blocks[1].Inlines[^1].Chip!.Kind);
        Assert.Equal($"{c}", blocks[1].Inlines[0].Text);

        var html = RichText.ToHtml(RichText.CanonicalForHtml(body));
        Assert.Equal(new[] { RunKind.Date, RunKind.Clipboard }, html.Where(r => r.IsChip).Select(r => r.Kind));
        var from = RichText.FromHtml(html);
        Assert.NotNull(from);
        Assert.Equal(Str(RichText.CanonicalForHtml(body)), Str(RichText.CanonicalForHtml(from!)));
        Assert.Contains(c, Str(from!));
    }

    // ---------- 7. Jira to HTML ----------

    [Fact]
    public void Html_form_flattens_nested_lists_and_says_so()
    {
        var body = Text("1. a\n  - b\n2. c");
        Assert.True(RichText.HtmlChanges(body));
        Assert.Equal("1. a\n* b\n1. c", Str(RichText.CanonicalForHtml(body)));
        Assert.False(RichText.HtmlChanges(Text("1. a\n2. b\n* c")));
        Assert.False(RichText.HtmlChanges(new List<Run> { Run.Literal("**a ** b") })); // only edge spaces moved: nothing visible
        Assert.True(RichText.HtmlChanges(Text("a\tb")));
    }

    // ---------- 8. hand-written HTML ----------

    [Theory]
    [InlineData("<ul><li><p>a</p></li><li><p>b</p></li></ul>", "* a\n* b")]
    [InlineData("a<br><br>b", "a\n\nb")]
    [InlineData("a<br>b", "a\nb")]
    [InlineData("<div>a<br></div><div>b</div>", "a\nb")]
    [InlineData("<div>a</div><div><br></div><div>b</div>", "a\n\nb")]
    [InlineData("<strong>a <b>b</b> c</strong>", "**a b c**")]
    [InlineData("<b>x <i>y</b> z</i>", "**x *y** z*")]
    [InlineData("<p>Hello <b>you</b></p><p>Bye</p>", "Hello **you**\nBye")]
    [InlineData("<p>Hi&nbsp;&nbsp;there</p>", "Hi  there")]
    [InlineData("<p>10&nbsp;kg</p>", "10 kg")]
    [InlineData("<p>&nbsp;</p><p>x</p>", " \nx")]
    [InlineData("<div>  a \n   b  </div>", "a b")]
    [InlineData("<div></div><div>x</div>", "x")]
    [InlineData("<ul><li>a<li>b</ul>", "* a\n* b")]
    [InlineData("<ol><li></li><li>b</li></ol>", "1. \n2. b")]
    [InlineData("<h1></h1><p>x</p>", "# \nx")]
    public void Hand_written_html_reads_as_a_browser_shows_it(string html, string markdown)
    {
        var md = RichText.FromHtml(Text(html));
        Assert.NotNull(md);
        Assert.Equal(markdown, Str(md!));
    }

    [Theory]
    [InlineData("<ul><li><p>a</p><p>b</p></li></ul>")]
    [InlineData("<ul><li>a<p>b</p></li></ul>")]
    [InlineData("<ul>x<li>a</li></ul>")]
    [InlineData("<div>a</p>")]
    [InlineData("<ul><li><h1>a</h1></li></ul>")]
    public void Html_the_editor_cannot_show_faithfully_stays_read_only(string html) => Assert.Null(RichText.FromHtml(Text(html)));

    [Fact]
    public void Paragraph_html_can_be_written_back_as_paragraphs()
    {
        var html = Text("<p>Hello <b>you</b></p><p>Bye</p>");
        Assert.Equal("p", RichText.HtmlParagraphTag(html));
        Assert.Equal("div", RichText.HtmlParagraphTag(Text("<div>a</div><p>b</p>")));
        var md = RichText.FromHtml(html)!;
        Assert.Equal("<p>Hello <strong>you</strong></p>\n<p>Bye</p>\n", Str(RichText.ToHtml(md, "p")));
        Assert.Equal("<p><br></p>\n", Str(RichText.ToHtml(Text(""), "p")));
    }

    // ---------- 11. spaces in HTML ----------

    [Theory]
    [InlineData("a    b", "<div>a&nbsp;&nbsp;&nbsp;&nbsp;b</div>\n")]
    [InlineData(" x", "<div>&nbsp;x</div>\n")]
    [InlineData("x ", "<div>x&nbsp;</div>\n")]
    [InlineData("a b", "<div>a b</div>\n")]
    [InlineData("a\tb", "<div>a&nbsp;&nbsp;&nbsp;&nbsp;b</div>\n")]
    [InlineData("a b", "<div>a b</div>\n")]
    public void Html_keeps_the_spaces_the_editor_shows(string text, string html)
    {
        var md = RichText.ToMarkdown(new[] { Line(new RichInline(text)) }, escape: true);
        Assert.Equal(html, Str(RichText.ToHtml(md)));
        var back = RichText.FromHtml(RichText.ToHtml(md))!;
        Assert.Equal(Str(RichText.CanonicalForHtml(md)), Str(RichText.CanonicalForHtml(back)));
    }

    [Fact]
    public void Spaces_across_styles_and_chips_are_kept()
    {
        var block = Line(new RichInline("a "), new RichInline(" b", Bold: true), new RichInline(" "), new RichInline("", Chip: Run.Date("%d")), new RichInline("  "));
        var md = RichText.ToMarkdown(new[] { block }, escape: true);
        var html = RichText.ToHtml(md);
        Assert.Equal("<div>a&nbsp;&nbsp;<strong>b</strong> {Date:%d}&nbsp;&nbsp;</div>\n", Str(html));
        Assert.Equal(Str(RichText.CanonicalForHtml(md)), Str(RichText.CanonicalForHtml(RichText.FromHtml(html)!)));
    }

    // ---------- the random round trip (the reviewer's property test, 2,000 cases) ----------

    [Fact]
    public void Random_documents_round_trip()
    {
        var rnd = new Random(20261202);
        string[] words = { "a", "b", "un", "believ", "able", "Status:", "OK", "Note:", "see below", "1. Install", "- x", "# h", "+ y", " ", "  ",
            " ", "\t", "x ", "y\t", "2", ".", "￼", "", "", "", "&", "<b>", "\\", "_", "do not", "Please " };
        string[] starWords = { "*", "**", "`", "a*b", "2*3*4", "\\*" };
        var failures = new List<string>();
        for (var iter = 0; iter < 2000; iter++)
        {
            var literalStars = rnd.Next(4) == 0;
            var blocks = new List<RichBlock>();
            var count = rnd.Next(1, 4);
            for (var bi = 0; bi < count; bi++)
            {
                var kind = (BlockKind)rnd.Next(0, 6);
                var block = new RichBlock
                {
                    Kind = kind,
                    Marker = kind switch
                    {
                        BlockKind.Bullet => "*", BlockKind.Numbered => "1.", BlockKind.Heading1 => "#", BlockKind.Heading2 => "##", BlockKind.Heading3 => "###", _ => "",
                    },
                };
                var pieces = rnd.Next(0, 5);
                for (var i = 0; i < pieces; i++)
                {
                    bool bold = rnd.Next(2) == 0, italic = rnd.Next(3) == 0, code = rnd.Next(7) == 0;
                    if (rnd.Next(7) == 0)
                    {
                        block.Inlines.Add(new RichInline("", bold, italic, code, Run.Date("%d" + i)));
                        continue;
                    }
                    var t = "";
                    for (var w = rnd.Next(1, 3); w > 0; w--)
                        t += literalStars && rnd.Next(3) == 0 ? starWords[rnd.Next(starWords.Length)] : words[rnd.Next(words.Length)];
                    block.Inlines.Add(new RichInline(t, bold, italic, code));
                }
                blocks.Add(block);
            }

            // HTML bodies: exactly the same document back, every character kept, and the saved HTML reads back.
            var md = RichText.ToMarkdown(blocks, escape: true);
            var back = RichText.ParseMarkdown(md, escaped: true);
            if (Key(back, true, false) != Key(blocks, true, false)) failures.Add("html body: " + Str(md));
            if (Str(RichText.ToPlain(back)) != Str(RichText.ToPlain(blocks))) failures.Add("plain: " + Str(md));
            foreach (var tag in new[] { "div", "p" })
            {
                var from = RichText.FromHtml(RichText.ToHtml(md, tag));
                if (from == null || Str(RichText.CanonicalForHtml(from)) != Str(RichText.CanonicalForHtml(md))) failures.Add($"html {tag}: " + Str(md));
            }

            // Jira: written text reads back as written (saving twice changes nothing), and without literal stars
            // or backticks the same document comes back.
            var j1 = RichText.ToMarkdown(blocks);
            var parsed = RichText.ParseMarkdown(j1);
            if (Str(RichText.ToMarkdown(parsed)) != Str(j1)) failures.Add("jira not stable: " + Str(j1));
            var all = string.Concat(blocks.SelectMany(b => b.Inlines).Select(i => i.Text));
            var ambiguousStart = blocks.Any(b => b.Kind == BlockKind.Line && Regex.IsMatch(
                string.Concat(b.Inlines.TakeWhile(i => !i.IsChip).Select(i => i.Text)).TrimStart(' '), @"^(#{1,3} |[*+-] |\d{1,9}\. )"));
            if (!literalStars && !all.Contains('*') && !all.Contains('`') && !ambiguousStart && Key(parsed, false, true) != Key(blocks, false, true))
                failures.Add("jira: " + Str(j1));
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(10)));
    }
}

