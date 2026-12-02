using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using EspansoEditor.Core.Model;

namespace EspansoEditor.Core.Text;

/// <summary>How a snippet's text is saved and what Espanso does with it.</summary>
public enum SnippetFormat
{
    /// <summary>Plain text, typed as it is (Espanso replace:).</summary>
    Plain,

    /// <summary>Markdown text (**bold**, * bullets, ### headings, `code`), typed as text; Jira Cloud turns it into formatting.</summary>
    Jira,

    /// <summary>Formatted text pasted as rich text (Espanso html:).</summary>
    Html,
}

public enum BlockKind { Line, Heading1, Heading2, Heading3, Bullet, Numbered }

/// <summary>A piece of a line: text with its style, or a chip (date, clipboard, field...).</summary>
public sealed record RichInline(string Text, bool Bold = false, bool Italic = false, bool Code = false, Run? Chip = null)
{
    public bool IsChip => Chip != null;
    public bool SameStyle(RichInline o) => Bold == o.Bold && Italic == o.Italic && Code == o.Code;
}

/// <summary>One line of formatted text: a normal line, a heading or a list item.</summary>
public sealed class RichBlock
{
    public BlockKind Kind { get; set; }

    /// <summary>Leading spaces of a list item (list nesting). Kept so Markdown reads back exactly.</summary>
    public string Indent { get; set; } = "";

    /// <summary>"*", "-" or "+" for bullets, "1." style for numbered items.</summary>
    public string Marker { get; set; } = "";

    public List<RichInline> Inlines { get; } = new();

    public bool IsList => Kind is BlockKind.Bullet or BlockKind.Numbered;

    public int HeadingLevel => Kind switch { BlockKind.Heading1 => 1, BlockKind.Heading2 => 2, BlockKind.Heading3 => 3, _ => 0 };
}

/// <summary>
/// Formatted text for Jira Cloud (Markdown) and HTML snippets. Inside the editor a formatted snippet's body is kept
/// as Markdown text with chips; this class turns it into lines with styles and back, and into HTML and back.
/// Only a small, predictable subset is used: bold, italic, inline code, three heading levels, bullet and numbered lists.
/// </summary>
public static partial class RichText
{
    [GeneratedRegex(@"^(?<n>\d{1,9})\. ")]
    private static partial Regex NumberedRegex();

    /// <summary>Lines longer than this are not searched for bold and italic (the search would get slow).</summary>
    private const int MaxStyledLine = 4000;

    /// <summary>Spaces a tab becomes in HTML, which cannot show tabs.</summary>
    private const int TabSpaces = 4;

    /// <summary>
    /// Stand-in characters used while parsing (chips, escaped characters, code spans, HTML spaces). They are picked
    /// for each call from characters the text does not contain, so nothing a user types can be taken for one.
    /// </summary>
    private sealed class Marks
    {
        public char Chip, EscStar, EscTick, EscSlash, Code, Nbsp, Space;

        public static Marks? For(string text)
        {
            var c = FreeChars(text, 7);
            if (c == null) return null;
            return new Marks { Chip = c[0], EscStar = c[1], EscTick = c[2], EscSlash = c[3], Code = c[4], Nbsp = c[5], Space = c[6] };
        }

        private static char[]? FreeChars(string text, int count)
        {
            static bool Candidate(char ch) => ch is >= '' and <= '' or >= '﷐' and <= '﷯';
            HashSet<char>? present = null;
            foreach (var ch in text)
                if (Candidate(ch)) (present ??= new HashSet<char>()).Add(ch);
            var result = new char[count];
            var n = 0;
            for (var c = 0xE000; c <= 0xF8FF && n < count; c++)
                if (present == null || !present.Contains((char)c)) result[n++] = (char)c;
            for (var c = 0xFDD0; c <= 0xFDEF && n < count; c++)
                if (present == null || !present.Contains((char)c)) result[n++] = (char)c;
            return n == count ? result : null;
        }
    }

    private static string AllText(IEnumerable<Run> runs) => string.Concat(runs.Where(r => r.Kind == RunKind.Text).Select(r => r.Text));

    // ---------- Markdown ----------

    /// <param name="escaped">
    /// The body uses backslash escapes (\*, \`, \\, and \ before a line that would otherwise be a heading or list).
    /// HTML snippets are kept this way so literal characters never turn into formatting; Jira text is not, because
    /// it is typed into Jira exactly as written.
    /// </param>
    public static List<RichBlock> ParseMarkdown(IReadOnlyList<Run> body, bool escaped = false) => Parse(body, escaped, strict: false);

    /// <param name="strict">Bold and italic only at word edges (used to decide whether plain text "looks like" Markdown).</param>
    private static List<RichBlock> Parse(IReadOnlyList<Run> body, bool escaped, bool strict)
    {
        var runs = BodyText.Normalize(body);
        var marks = Marks.For(AllText(runs));
        if (marks == null) return PlainBlocks(runs);
        var (text, chips) = Flatten(runs, marks.Chip);
        var queue = new Queue<Run>(chips);
        var blocks = new List<RichBlock>();
        foreach (var line in text.Split('\n')) blocks.Add(ParseLine(line, queue, escaped, strict, marks));
        return blocks;
    }

    /// <summary>Last resort when no stand-in characters are free: every line as unstyled text.</summary>
    private static List<RichBlock> PlainBlocks(List<Run> runs)
    {
        var blocks = new List<RichBlock> { new() };
        foreach (var r in runs)
        {
            if (r.Kind != RunKind.Text)
            {
                blocks[^1].Inlines.Add(new RichInline("", Chip: r));
                continue;
            }
            var parts = r.Text.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0) blocks.Add(new RichBlock());
                if (parts[i].Length > 0) blocks[^1].Inlines.Add(new RichInline(parts[i]));
            }
        }
        return blocks;
    }

    private static RichBlock ParseLine(string line, Queue<Run> chips, bool escaped, bool strict, Marks marks)
    {
        var block = new RichBlock();
        var indentLength = line.Length - line.TrimStart(' ').Length;
        var rest = line[indentLength..];
        string content;

        if (escaped && rest.Length >= 2 && rest[0] == '\\' && (rest[1] is '#' or '-' or '+' || char.IsAsciiDigit(rest[1])))
        {
            content = line[..indentLength] + rest[1..]; // an escaped line start: plain text, not a heading or list
        }
        else if (indentLength == 0 && rest.StartsWith("### "))
        {
            block.Kind = BlockKind.Heading3; block.Marker = "###"; content = rest[4..];
        }
        else if (indentLength == 0 && rest.StartsWith("## "))
        {
            block.Kind = BlockKind.Heading2; block.Marker = "##"; content = rest[3..];
        }
        else if (indentLength == 0 && rest.StartsWith("# "))
        {
            block.Kind = BlockKind.Heading1; block.Marker = "#"; content = rest[2..];
        }
        else if (rest.Length >= 2 && rest[0] is '*' or '-' or '+' && rest[1] == ' ')
        {
            block.Kind = BlockKind.Bullet; block.Marker = rest[0].ToString(); block.Indent = line[..indentLength]; content = rest[2..];
        }
        else if (NumberedRegex().Match(rest) is { Success: true } m)
        {
            block.Kind = BlockKind.Numbered; block.Marker = m.Groups["n"].Value + "."; block.Indent = line[..indentLength]; content = rest[m.Length..];
        }
        else
        {
            content = line; // a normal line keeps its leading spaces as text
        }
        block.Inlines.AddRange(ParseInlines(content, chips, escaped, strict, marks));
        return block;
    }

    private static List<RichInline> ParseInlines(string s, Queue<Run> chips, bool escaped, bool strict, Marks marks)
    {
        if (escaped) s = Unescape(s, marks);

        // Inline code spans become one stand-in character each, so bold and italic can wrap them.
        var codes = new Queue<string>();
        var sb = new StringBuilder();
        var pos = 0;
        while (pos < s.Length)
        {
            var open = s.IndexOf('`', pos);
            var close = open < 0 ? -1 : s.IndexOf('`', open + 1);
            if (open < 0 || close < 0)
            {
                sb.Append(s, pos, s.Length - pos);
                break;
            }
            if (close == open + 1)
            {
                sb.Append("``");
                pos = close + 1;
                continue;
            }
            sb.Append(s, pos, open - pos).Append(marks.Code);
            codes.Enqueue(s[(open + 1)..close]);
            pos = close + 1;
        }
        s = sb.ToString();

        List<RichInline> styled;
        if (!s.Contains('*') || (!escaped && s.Length > MaxStyledLine)) styled = s.Length == 0 ? new() : new() { new RichInline(s) };
        else if (escaped) styled = ToggleEmphasis(s);
        else styled = MarkdownEmphasis(s, strict);

        // Put code spans and chips back in their places.
        var result = new List<RichInline>();
        foreach (var piece in styled)
        {
            var parts = piece.Text.Split(marks.Code);
            for (var p = 0; p < parts.Length; p++)
            {
                if (p > 0 && codes.Count > 0) AddWithChips(result, piece with { Text = codes.Dequeue(), Code = true }, chips, marks.Chip);
                if (parts[p].Length > 0) AddWithChips(result, piece with { Text = parts[p] }, chips, marks.Chip);
            }
        }
        return result.Select(i => i with { Text = Restore(i.Text, marks) }).ToList();
    }

    private static void AddWithChips(List<RichInline> result, RichInline piece, Queue<Run> chips, char chipMark)
    {
        var parts = piece.Text.Split(chipMark);
        for (var p = 0; p < parts.Length; p++)
        {
            if (p > 0 && chips.Count > 0) result.Add(piece with { Text = "", Chip = chips.Dequeue() });
            if (parts[p].Length > 0) result.Add(piece with { Text = parts[p] });
        }
    }

    private static string Unescape(string s, Marks marks)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length && s[i + 1] is '*' or '`' or '\\')
            {
                sb.Append(s[i + 1] switch { '*' => marks.EscStar, '`' => marks.EscTick, _ => marks.EscSlash });
                i++;
            }
            else
            {
                sb.Append(s[i]);
            }
        }
        return sb.ToString();
    }

    private static string Restore(string s, Marks marks) =>
        s.IndexOfAny([marks.EscStar, marks.EscTick, marks.EscSlash]) < 0
            ? s
            : s.Replace(marks.EscStar, '*').Replace(marks.EscTick, '`').Replace(marks.EscSlash, '\\');

    /// <summary>
    /// HTML bodies: every star the writer did not escape is a marker, so a run of stars simply switches styles:
    /// one star italic, two bold, three both.
    /// </summary>
    private static List<RichInline> ToggleEmphasis(string s)
    {
        var output = new List<RichInline>();
        var buf = new StringBuilder();
        bool bold = false, italic = false;
        var i = 0;
        while (i < s.Length)
        {
            if (s[i] != '*')
            {
                buf.Append(s[i++]);
                continue;
            }
            var j = i;
            while (j < s.Length && s[j] == '*') j++;
            var n = j - i;
            if (buf.Length > 0) output.Add(new RichInline(buf.ToString(), bold, italic));
            buf.Clear();
            if (n % 2 == 1) italic = !italic;
            if (n / 2 % 2 == 1) bold = !bold;
            i = j;
        }
        if (buf.Length > 0) output.Add(new RichInline(buf.ToString(), bold, italic));
        return output;
    }

    private sealed class Delimiter(int start, int length, bool canOpen, bool canClose)
    {
        public int Start { get; } = start;
        public int Length { get; } = length;
        public bool CanOpen { get; } = canOpen;
        public bool CanClose { get; } = canClose;

        /// <summary>Stars still free to pair up.</summary>
        public int Left => Length - UsedFront - UsedBack;

        /// <summary>Stars used at the front by closing, and at the back by opening.</summary>
        public int UsedFront { get; set; }
        public int UsedBack { get; set; }
    }

    /// <summary>
    /// Jira text: runs of stars are matched like CommonMark does it. A run can open when text follows it and close
    /// when text comes before it; an opener and a closer pair up from the inside out, two stars for bold and one for
    /// italic. Stars that find no partner stay text, so "2 * 3" or "**unclosed" are left alone.
    /// </summary>
    /// <param name="strict">Also require a word edge outside the markers ("2*3*4" stays text).</param>
    private static List<RichInline> MarkdownEmphasis(string s, bool strict)
    {
        var delimiters = new List<Delimiter>();
        for (var i = 0; i < s.Length;)
        {
            if (s[i] != '*')
            {
                i++;
                continue;
            }
            var j = i;
            while (j < s.Length && s[j] == '*') j++;
            var before = i > 0 ? s[i - 1] : ' ';
            var after = j < s.Length ? s[j] : ' ';
            var canOpen = !char.IsWhiteSpace(after) && !(strict && char.IsLetterOrDigit(before));
            var canClose = !char.IsWhiteSpace(before) && !(strict && char.IsLetterOrDigit(after));
            delimiters.Add(new Delimiter(i, j - i, canOpen, canClose));
            i = j;
        }

        var used = new bool[s.Length];
        var bold = new int[s.Length + 1];
        var italic = new int[s.Length + 1];
        var openers = new List<Delimiter>();
        foreach (var closer in delimiters)
        {
            if (closer.CanClose)
            {
                var k = openers.Count - 1;
                while (closer.Left > 0 && k >= 0)
                {
                    var opener = openers[k];
                    // CommonMark's "rule of three": a run that could do both does not pair up when the two runs
                    // together are a multiple of three ("*a**b***" is italic a, then bold-italic b).
                    var sum = opener.Left + closer.Left;
                    if ((opener.CanClose || closer.CanOpen) && sum % 3 == 0 && !(opener.Left % 3 == 0 && closer.Left % 3 == 0))
                    {
                        k--;
                        continue;
                    }
                    var use = opener.Left >= 2 && closer.Left >= 2 ? 2 : 1;
                    // An opener gives its innermost (last) free stars, a closer its first free ones.
                    var from = opener.Start + opener.Length - opener.UsedBack;   // first character inside
                    var to = closer.Start + closer.UsedFront;                    // first closing star
                    for (var x = from - use; x < from; x++) used[x] = true;
                    for (var x = to; x < to + use; x++) used[x] = true;
                    var depth = use == 2 ? bold : italic;
                    depth[from - use]++;
                    depth[to + use]--;
                    opener.UsedBack += use;
                    closer.UsedFront += use;
                    openers.RemoveRange(k + 1, openers.Count - k - 1); // runs in between can no longer pair up
                    if (opener.Left == 0) openers.RemoveAt(k);
                    k = openers.Count - 1;
                }
            }
            if (closer.Left > 0 && closer.CanOpen) openers.Add(closer);
        }

        var output = new List<RichInline>();
        var buf = new StringBuilder();
        int b = 0, it = 0;
        bool curBold = false, curItalic = false;
        for (var i = 0; i < s.Length; i++)
        {
            b += bold[i];
            it += italic[i];
            if (used[i]) continue;
            var nb = b > 0;
            var ni = it > 0;
            if (buf.Length > 0 && (nb != curBold || ni != curItalic))
            {
                output.Add(new RichInline(buf.ToString(), curBold, curItalic));
                buf.Clear();
            }
            curBold = nb;
            curItalic = ni;
            buf.Append(s[i]);
        }
        if (buf.Length > 0) output.Add(new RichInline(buf.ToString(), curBold, curItalic));
        return output;
    }

    /// <param name="escape">Write backslash escapes (HTML bodies); see <see cref="ParseMarkdown"/>.</param>
    public static List<Run> ToMarkdown(IReadOnlyList<RichBlock> blocks, bool escape = false)
    {
        var runs = new List<Run>();
        for (var b = 0; b < blocks.Count; b++)
        {
            if (b > 0) runs.Add(Run.Literal("\n"));
            runs.AddRange(escape ? WriteLine(blocks[b], escape: true) : WriteJiraLine(blocks[b]));
        }
        return BodyText.Normalize(runs);
    }

    private static List<Run> WriteLine(RichBlock block, bool escape, List<RichInline>? restyled = null)
    {
        var runs = new List<Run>();
        // HTML bodies keep every style exactly (a run of stars is always a marker there); Jira text needs white
        // space outside its markers.
        var inlines = escape ? block.Inlines.Where(i => i.IsChip || i.Text.Length > 0).ToList() : MoveEdgeSpacesOut(restyled ?? block.Inlines);
        var prefix = block.Kind switch
        {
            BlockKind.Heading1 => "# ",
            BlockKind.Heading2 => "## ",
            BlockKind.Heading3 => "### ",
            BlockKind.Bullet => (block.Marker is "*" or "-" or "+" ? block.Marker : "*") + " ",
            BlockKind.Numbered => (block.Marker.Length > 0 ? block.Marker : "1.") + " ",
            _ => "",
        };
        var indent = block.Kind is BlockKind.Heading1 or BlockKind.Heading2 or BlockKind.Heading3 ? "" : block.Indent;
        runs.Add(Run.Literal(indent + prefix));
        var groups = Groups(inlines);
        if (escape) WriteToggles(groups, runs, block.Kind == BlockKind.Line, block.Kind == BlockKind.Line && NeedsLineEscape(indent, inlines), indent.Trim(' ').Length == 0);
        else WriteNested(groups, runs);
        return BodyText.Normalize(runs);
    }

    /// <summary>
    /// Jira text has no escapes. A line is written, read back and checked; when bold and italic overlap in a way
    /// the plain writing does not read back, the style of white space (which nobody can see) is simplified until it
    /// does. A literal star next to a marker can still read differently: then the line is written again from how it
    /// reads, until it reads back exactly as written, so saving twice never changes it.
    /// </summary>
    private static List<Run> WriteJiraLine(RichBlock block)
    {
        var line = WriteLine(block, escape: false);
        if (!line.Any(r => r.Kind == RunKind.Text && r.Text.IndexOfAny(['*', '`']) >= 0)) return line;
        var want = LineKey(block);
        if (LineKey(ReadLine(line)) == want) return line;
        foreach (var unstyleAll in new[] { false, true })
        {
            var other = WriteLine(block, escape: false, RestyleWhiteSpace(block.Inlines, unstyleAll));
            if (LineKey(ReadLine(other)) == want) return other;
        }

        var signature = BodyText.Signature(line);
        for (var i = 0; i < 8; i++)
        {
            var again = WriteLine(ReadLine(line), escape: false);
            var againSignature = BodyText.Signature(again);
            if (againSignature == signature) break;
            line = again;
            signature = againSignature;
        }
        return line;
    }

    private static RichBlock ReadLine(List<Run> line)
    {
        var parsed = Parse(line, escaped: false, strict: false);
        return parsed.Count == 1 ? parsed[0] : new RichBlock();
    }

    /// <summary>What a line shows: kind, list marker and each character with its style (white space unstyled).</summary>
    private static string LineKey(RichBlock b)
    {
        var sb = new StringBuilder().Append(b.Kind).Append('|').Append(b.IsList ? b.Indent + b.Marker : "").Append('|');
        if (!b.IsList) sb.Append(b.Indent);
        foreach (var i in b.Inlines)
        {
            var style = (i.Bold ? "B" : "") + (i.Italic ? "I" : "") + (i.Code ? "C" : "") + "\u0001";
            if (i.Chip != null) sb.Append('\u0002').Append(i.Chip.Signature()).Append(style);
            else foreach (var c in i.Text) sb.Append(c).Append(char.IsWhiteSpace(c) && !i.Code ? "\u0001" : style);
        }
        return sb.ToString();
    }

    /// <summary>
    /// White space takes the styles its two neighbours share (or none at all), which splits overlapping bold and
    /// italic at a space instead of in a place Markdown cannot mark.
    /// </summary>
    private static List<RichInline> RestyleWhiteSpace(List<RichInline> inlines, bool none)
    {
        var chars = new List<RichInline>();
        foreach (var i in inlines)
        {
            if (i.IsChip || i.Code) chars.Add(i);
            else chars.AddRange(i.Text.Select(c => i with { Text = c.ToString() }));
        }
        static bool Ws(RichInline i) => !i.IsChip && !i.Code && i.Text.Length == 1 && char.IsWhiteSpace(i.Text[0]);
        for (var k = 0; k < chars.Count; k++)
        {
            if (!Ws(chars[k])) continue;
            if (none)
            {
                chars[k] = chars[k] with { Bold = false, Italic = false };
                continue;
            }
            var l = k - 1;
            while (l >= 0 && Ws(chars[l])) l--;
            var r = k + 1;
            while (r < chars.Count && Ws(chars[r])) r++;
            var bold = l >= 0 && r < chars.Count && chars[l].Bold && chars[r].Bold;
            var italic = l >= 0 && r < chars.Count && chars[l].Italic && chars[r].Italic;
            chars[k] = chars[k] with { Bold = bold, Italic = italic };
        }
        return chars;
    }

    /// <summary>HTML bodies: each change of style is one run of stars (see <see cref="ToggleEmphasis"/>).</summary>
    /// <param name="line">A normal line, which must not read back as a list item.</param>
    /// <param name="lineEscape">Write "\" before the text that would start a heading or list.</param>
    /// <param name="atStart">Nothing but spaces written on the line so far.</param>
    private static void WriteToggles(List<List<RichInline>> groups, List<Run> runs, bool line, bool lineEscape, bool atStart)
    {
        bool bold = false, italic = false;
        foreach (var group in groups)
        {
            var first = group[0];
            var flips = (first.Bold != bold ? 2 : 0) + (first.Italic != italic ? 1 : 0);
            // "* " at the start of a line would be a bullet; five stars switch italic just the same.
            if (flips == 1 && line && atStart && first is { IsChip: false, Text: [' ', ..] }) flips = 5;
            if (flips > 0) runs.Add(Run.Literal(new string('*', flips)));
            if (first.Code || group.Any(p => p.IsChip || p.Text.Trim(' ').Length > 0)) atStart = false;
            bold = first.Bold;
            italic = first.Italic;
            if (first.Code) runs.Add(Run.Literal("`"));
            foreach (var piece in group)
            {
                if (piece.Chip != null)
                {
                    runs.Add(piece.Chip);
                    lineEscape = false;
                    continue;
                }
                var text = Escape(piece.Text);
                if (lineEscape)
                {
                    // "\" goes right before the first character that would start a heading or list.
                    var at = text.Length - text.TrimStart(' ').Length;
                    if (at < text.Length)
                    {
                        text = text[..at] + "\\" + text[at..];
                        lineEscape = false;
                    }
                }
                runs.Add(Run.Literal(text));
            }
            if (first.Code) runs.Add(Run.Literal("`"));
        }
        var close = (bold ? 2 : 0) + (italic ? 1 : 0);
        if (close > 0) runs.Add(Run.Literal(new string('*', close)));
    }

    /// <summary>
    /// Jira text: markers open and close only where the style changes. The marker that lasts longer is the outer
    /// one; one already open stays open unless a longer-lasting one has to open around it. So "*a **b** c*" and
    /// "**a *b* c**" stay nested, and bold "Note:" followed by italic text reads back as it was.
    /// </summary>
    private static void WriteNested(List<List<RichInline>> groups, List<Run> runs)
    {
        static bool Has(RichInline i, string m) => m == "**" ? i.Bold : i.Italic;
        var open = new List<string>();
        for (var g = 0; g < groups.Count; g++)
        {
            var first = groups[g][0];
            var lasts = new Dictionary<string, int>();
            foreach (var m in new[] { "**", "*" })
            {
                if (!Has(first, m)) continue;
                var h = g;
                while (h < groups.Count && Has(groups[h][0], m)) h++;
                lasts[m] = h;
            }

            // Keep an open marker only while it lasts at least as long as everything that would be inside it.
            var keep = 0;
            while (keep < open.Count && lasts.TryGetValue(open[keep], out var end)
                   && lasts.Where(kv => !open.Take(keep + 1).Contains(kv.Key)).All(kv => kv.Value <= end))
                keep++;
            for (var i = open.Count - 1; i >= keep; i--) runs.Add(Run.Literal(open[i]));
            open.RemoveRange(keep, open.Count - keep);

            foreach (var m in lasts.Where(kv => !open.Contains(kv.Key)).OrderByDescending(kv => kv.Value).Select(kv => kv.Key))
            {
                runs.Add(Run.Literal(m)); // stable order: bold before italic when both last as long
                open.Add(m);
            }

            if (first.Code) runs.Add(Run.Literal("`"));
            foreach (var piece in groups[g]) runs.Add(piece.Chip ?? Run.Literal(piece.Text));
            if (first.Code) runs.Add(Run.Literal("`"));
        }
        for (var i = open.Count - 1; i >= 0; i--) runs.Add(Run.Literal(open[i]));
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("*", "\\*").Replace("`", "\\`");

    /// <summary>Would this plain line read back as a heading or list item? Only unstyled text at its start can.</summary>
    private static bool NeedsLineEscape(string indent, List<RichInline> inlines)
    {
        var sb = new StringBuilder(indent);
        foreach (var i in inlines)
        {
            if (i.IsChip || i.Bold || i.Italic || i.Code) break;
            sb.Append(i.Text);
        }
        var t = sb.ToString().TrimStart(' ');
        if (t.Length == 0) return false;
        if (t[0] is '#' or '-' or '+') return true;
        return char.IsAsciiDigit(t[0]) && NumberedRegex().IsMatch(t);
    }

    /// <summary>
    /// White space at the start or end of a bold or italic stretch goes outside its markers ("**word** "), which
    /// Markdown needs. Only the edges of the whole stretch move, so nested styles stay nested.
    /// </summary>
    private static List<RichInline> MoveEdgeSpacesOut(IEnumerable<RichInline> inlines)
    {
        var list = inlines.Where(i => i.IsChip || i.Text.Length > 0).ToList();
        list = MoveEdges(list, i => i.Bold, i => i with { Bold = false });
        list = MoveEdges(list, i => i.Italic, i => i with { Italic = false });
        return list;
    }

    private static bool Movable(RichInline i) => !i.IsChip && !i.Code;

    private static List<RichInline> MoveEdges(List<RichInline> pieces, Func<RichInline, bool> has, Func<RichInline, RichInline> without)
    {
        var result = new List<RichInline>();
        var i = 0;
        while (i < pieces.Count)
        {
            if (!has(pieces[i]))
            {
                result.Add(pieces[i++]);
                continue;
            }
            var j = i;
            while (j < pieces.Count && has(pieces[j])) j++;
            var stretch = pieces.GetRange(i, j - i);
            i = j;

            while (stretch.Count > 0 && Movable(stretch[0]) && stretch[0].Text.Length > 0 && char.IsWhiteSpace(stretch[0].Text[0]))
            {
                var first = stretch[0];
                var core = first.Text.TrimStart();
                result.Add(without(first) with { Text = first.Text[..(first.Text.Length - core.Length)] });
                if (core.Length > 0) stretch[0] = first with { Text = core };
                else stretch.RemoveAt(0);
            }
            var tail = new List<RichInline>();
            while (stretch.Count > 0 && Movable(stretch[^1]) && stretch[^1].Text.Length > 0 && char.IsWhiteSpace(stretch[^1].Text[^1]))
            {
                var last = stretch[^1];
                var core = last.Text.TrimEnd();
                tail.Insert(0, without(last) with { Text = last.Text[core.Length..] });
                if (core.Length > 0) stretch[^1] = last with { Text = core };
                else stretch.RemoveAt(stretch.Count - 1);
            }
            result.AddRange(stretch);
            result.AddRange(tail);
        }
        return result;
    }

    /// <summary>Neighbouring pieces with the same style, so "**a**" is written once, not as "**a****b**".</summary>
    private static List<List<RichInline>> Groups(IEnumerable<RichInline> inlines)
    {
        var groups = new List<List<RichInline>>();
        foreach (var piece in inlines)
        {
            if (!piece.IsChip && piece.Text.Length == 0) continue;
            if (groups.Count > 0 && groups[^1][0].SameStyle(piece)) groups[^1].Add(piece);
            else groups.Add(new List<RichInline> { piece });
        }
        return groups;
    }

    /// <summary>True when the text uses any formatting this editor shows (bold, italic, code, headings, lists).</summary>
    public static bool HasFormatting(IReadOnlyList<RichBlock> blocks) =>
        blocks.Any(b => b.Kind != BlockKind.Line || b.Inlines.Any(i => i.Bold || i.Italic || i.Code));

    /// <summary>True when reading the text as Markdown and writing it back gives exactly the same text.</summary>
    public static bool RoundTrips(IReadOnlyList<Run> body) =>
        BodyText.Signature(ToMarkdown(ParseMarkdown(body))) == BodyText.Signature(body);

    /// <summary>
    /// Should a plain-text snippet open as Jira Cloud (Markdown) formatted text? Only when it reads back exactly and
    /// clearly uses Markdown: bold, italic or code at word edges, or at least two headings or list items. A lone
    /// "- John", "# comment" or "2*3*4" stays plain text.
    /// </summary>
    public static bool LooksLikeMarkdown(IReadOnlyList<Run> body)
    {
        if (!RoundTrips(body)) return false;
        var blocks = Parse(body, escaped: false, strict: true);
        if (blocks.Any(b => b.Inlines.Any(i => i.Bold || i.Italic || i.Code))) return true;
        return blocks.Count(b => b.Kind != BlockKind.Line) >= 2;
    }

    /// <summary>The text with formatting dropped: bullets become "• ", headings plain lines.</summary>
    public static List<Run> ToPlain(IReadOnlyList<RichBlock> blocks)
    {
        var runs = new List<Run>();
        for (var b = 0; b < blocks.Count; b++)
        {
            if (b > 0) runs.Add(Run.Literal("\n"));
            var block = blocks[b];
            runs.Add(Run.Literal(block.Indent + block.Kind switch
            {
                BlockKind.Bullet => "• ",
                BlockKind.Numbered => (block.Marker.Length > 0 ? block.Marker : "1.") + " ",
                _ => "",
            }));
            foreach (var piece in block.Inlines) runs.Add(piece.Chip ?? Run.Literal(piece.Text));
        }
        return BodyText.Normalize(runs);
    }

    /// <summary>
    /// The form HTML snippets are kept in: list nesting dropped, numbers counted from 1, tabs turned into spaces.
    /// The editor shows this form after switching to HTML, so it shows what will be pasted.
    /// </summary>
    public static List<Run> CanonicalForHtml(IReadOnlyList<Run> body) => ToMarkdown(ToHtmlShape(ParseMarkdown(body, escaped: true)), escape: true);

    /// <summary>True when HTML would change this formatted body (nested lists, numbering, tabs).</summary>
    public static bool HtmlChanges(IReadOnlyList<Run> escapedBody)
    {
        var blocks = ParseMarkdown(escapedBody, escaped: true);
        foreach (var b in blocks) MoveEdgeSpacesOut(b);
        return BodyText.Signature(CanonicalForHtml(escapedBody)) != BodyText.Signature(ToMarkdown(blocks, escape: true));
    }

    private static void MoveEdgeSpacesOut(RichBlock b)
    {
        var moved = MoveEdgeSpacesOut(b.Inlines);
        b.Inlines.Clear();
        b.Inlines.AddRange(moved);
    }

    private static List<RichBlock> ToHtmlShape(List<RichBlock> blocks)
    {
        var n = 0;
        RichBlock? previous = null;
        foreach (var b in blocks)
        {
            if (b.Indent.Length > 0 && !b.IsList) b.Inlines.Insert(0, new RichInline(b.Indent));
            b.Indent = "";
            if (b.Kind == BlockKind.Bullet) b.Marker = "*";
            if (b.Kind == BlockKind.Numbered)
            {
                n = previous?.Kind == BlockKind.Numbered ? n + 1 : 1;
                b.Marker = n + ".";
            }
            for (var i = 0; i < b.Inlines.Count; i++)
            {
                if (b.Inlines[i].Text.Contains('\t'))
                    b.Inlines[i] = b.Inlines[i] with { Text = b.Inlines[i].Text.Replace("\t", new string(' ', TabSpaces)) };
            }
            MoveEdgeSpacesOut(b); // HTML writes spaces at the edge of bold or italic outside the tags
            previous = b;
        }
        return blocks;
    }

    // ---------- HTML ----------

    /// <summary>HTML for a formatted body. Chips stay chips, so variables still work.</summary>
    /// <param name="paragraphTag">"div" (default) or "p": the tag normal lines are written in.</param>
    public static List<Run> ToHtml(IReadOnlyList<Run> markdownBody, string paragraphTag = "div")
    {
        if (paragraphTag != "p") paragraphTag = "div";
        var blocks = ToHtmlShape(ParseMarkdown(markdownBody, escaped: true));
        var runs = new List<Run>();
        string? openList = null;
        void Text(string t) => runs.Add(Run.Literal(t));

        foreach (var b in blocks)
        {
            var listTag = b.Kind switch { BlockKind.Bullet => "ul", BlockKind.Numbered => "ol", _ => null };
            if (openList != null && openList != listTag)
            {
                Text($"</{openList}>\n");
                openList = null;
            }
            if (listTag != null && openList == null)
            {
                Text($"<{listTag}>\n");
                openList = listTag;
            }

            var (open, close) = b.Kind switch
            {
                BlockKind.Heading1 => ("<h1>", "</h1>"),
                BlockKind.Heading2 => ("<h2>", "</h2>"),
                BlockKind.Heading3 => ("<h3>", "</h3>"),
                BlockKind.Bullet or BlockKind.Numbered => ("<li>", "</li>"),
                _ => ($"<{paragraphTag}>", $"</{paragraphTag}>"),
            };
            Text(open);
            if (b.Kind == BlockKind.Line && b.Inlines.All(i => !i.IsChip && i.Text.Length == 0)) Text("<br>");

            // Spaces HTML would fold away (at the line's edges or several in a row) are written as &nbsp;.
            var flat = string.Concat(b.Inlines.Select(i => i.IsChip ? "x" : i.Text));
            var at = 0;
            foreach (var group in Groups(b.Inlines))
            {
                var first = group[0];
                Text((first.Bold ? "<strong>" : "") + (first.Italic ? "<em>" : "") + (first.Code ? "<code>" : ""));
                foreach (var piece in group)
                {
                    if (piece.Chip != null)
                    {
                        runs.Add(piece.Chip);
                        at++;
                        continue;
                    }
                    Text(HtmlText(piece.Text, flat, at));
                    at += piece.Text.Length;
                }
                Text((first.Code ? "</code>" : "") + (first.Italic ? "</em>" : "") + (first.Bold ? "</strong>" : ""));
            }
            Text(close + "\n");
        }
        if (openList != null) Text($"</{openList}>\n");
        return BodyText.Normalize(runs);
    }

    /// <summary>A space HTML would fold away: at the start or end of the line, or next to another space.</summary>
    private static bool KeptSpace(string flat, int p) =>
        p == 0 || p == flat.Length - 1 || flat[p - 1] == ' ' || flat[p + 1] == ' ';

    private static string HtmlText(string s, string flat, int offset)
    {
        var sb = new StringBuilder(s.Length + 8);
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\r': sb.Append("&#13;"); break;
                case '\f': sb.Append("&#12;"); break;
                case ' ': sb.Append(KeptSpace(flat, offset + i) ? "&nbsp;" : " "); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"<(?<close>/?)(?<tag>[a-zA-Z][a-zA-Z0-9]*)\s*/?>")]
    private static partial Regex TagRegex();

    /// <summary>"p" when the HTML writes its lines as &lt;p&gt; paragraphs (and never as &lt;div&gt;), else "div".</summary>
    public static string HtmlParagraphTag(IReadOnlyList<Run> htmlBody)
    {
        bool p = false, div = false;
        foreach (Match m in TagRegex().Matches(AllText(htmlBody)))
        {
            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            if (tag == "p") p = true;
            else if (tag == "div") div = true;
        }
        return p && !div ? "p" : "div";
    }

    /// <summary>
    /// Reads HTML made of the simple tags this editor writes (div, p, br, h1-h3, ul, ol, li, strong/b, em/i, code)
    /// into Markdown, the way a browser shows it: folded spaces, &lt;br&gt; line breaks, &lt;p&gt; inside list items.
    /// Returns null for anything else (attributes, tables, links, nested lists, several lines in one list item...),
    /// so such snippets stay read-only instead of being changed.
    /// </summary>
    public static List<Run>? FromHtml(IReadOnlyList<Run> htmlBody)
    {
        var runs = BodyText.Normalize(htmlBody);
        var marks = Marks.For(AllText(runs));
        if (marks == null) return null;
        var (html, chips) = Flatten(runs, marks.Chip);
        var queue = new Queue<Run>(chips);
        var blocks = new List<RichBlock>();
        var stack = new List<(string Tag, int BlocksAtOpen)>();
        RichBlock? line = null;
        int bold = 0, italic = 0, code = 0, number = 0;
        var itemDone = false; // the open list item already has its line

        bool Inside(params string[] tags) => stack.Any(e => tags.Contains(e.Tag));
        string? Innermost(params string[] tags) => stack.LastOrDefault(e => tags.Contains(e.Tag)).Tag;

        RichBlock NewBlock()
        {
            if (Inside("li"))
            {
                var ol = Innermost("ul", "ol") == "ol";
                return new RichBlock { Kind = ol ? BlockKind.Numbered : BlockKind.Bullet, Marker = ol ? number + "." : "*" };
            }
            return new RichBlock
            {
                Kind = Innermost("h1", "h2", "h3") switch
                {
                    "h1" => BlockKind.Heading1,
                    "h2" => BlockKind.Heading2,
                    "h3" => BlockKind.Heading3,
                    _ => BlockKind.Line,
                },
            };
        }

        // A new line may start here: not loose inside a list, not a second line in a list item.
        bool CanStart() => !(Inside("ul", "ol") && !Inside("li")) && !(Inside("li") && itemDone);

        void Finish(RichBlock? block)
        {
            if (block == null) return;
            blocks.Add(FinishLine(block, marks));
            if (Inside("li")) itemDone = true;
        }

        bool AddText(string raw)
        {
            if (raw.Length == 0) return true;
            var i = 0;
            while (i < raw.Length)
            {
                var j = i;
                if (IsHtmlSpace(raw[i]))
                {
                    while (j < raw.Length && IsHtmlSpace(raw[j])) j++;
                    // Folded to one space; dropped at the start of a line.
                    if (line != null && line.Inlines.Count > 0 && !EndsWith(line, marks.Space))
                        line.Inlines.Add(new RichInline(marks.Space.ToString(), bold > 0, italic > 0, code > 0));
                }
                else
                {
                    while (j < raw.Length && !IsHtmlSpace(raw[j])) j++;
                    var text = raw[i..j].Replace("&nbsp;", marks.Nbsp.ToString(), StringComparison.OrdinalIgnoreCase);
                    text = WebUtility.HtmlDecode(text);
                    if (line == null)
                    {
                        if (!CanStart()) return false;
                        line = NewBlock();
                    }
                    var pieces = text.Split(marks.Chip);
                    for (var p = 0; p < pieces.Length; p++)
                    {
                        if (p > 0 && queue.Count > 0) line.Inlines.Add(new RichInline("", bold > 0, italic > 0, code > 0, queue.Dequeue()));
                        if (pieces[p].Length > 0) line.Inlines.Add(new RichInline(pieces[p], bold > 0, italic > 0, code > 0));
                    }
                }
                i = j;
            }
            return true;
        }

        bool Close(string tag)
        {
            if (stack.Count == 0 || stack[^1].Tag != tag) return false;
            stack.RemoveAt(stack.Count - 1);
            return true;
        }

        var pos = 0;
        foreach (Match m in TagRegex().Matches(html))
        {
            var between = html[pos..m.Index];
            if (between.Contains('<') || between.Contains('>')) return null;
            if (!AddText(between)) return null;
            pos = m.Index + m.Length;

            var tag = m.Groups["tag"].Value.ToLowerInvariant();
            var closing = m.Groups["close"].Value == "/";
            switch (tag)
            {
                case "div" or "p":
                    if (Inside("li"))
                    {
                        // A paragraph inside a list item is its text; a second line in an item cannot be shown.
                        if (!closing && (line != null || itemDone)) return null;
                        if (closing)
                        {
                            if (!Close(tag)) return null;
                            Finish(line);
                            line = null;
                        }
                        else stack.Add((tag, blocks.Count));
                        break;
                    }
                    if (Inside("ul", "ol")) return null;
                    Finish(line);
                    line = null;
                    if (closing) { if (!Close(tag)) return null; }
                    else stack.Add((tag, blocks.Count));
                    break;
                case "h1" or "h2" or "h3":
                    if (Inside("ul", "ol", "h1", "h2", "h3") && !closing) return null;
                    Finish(line);
                    line = null;
                    if (closing)
                    {
                        var at = stack.Count > 0 ? stack[^1].BlocksAtOpen : -1;
                        if (!Close(tag)) return null;
                        if (blocks.Count == at) blocks.Add(new RichBlock { Kind = tag == "h1" ? BlockKind.Heading1 : tag == "h2" ? BlockKind.Heading2 : BlockKind.Heading3 });
                    }
                    else stack.Add((tag, blocks.Count));
                    break;
                case "ul" or "ol":
                    if (!closing && Inside("ul", "ol", "h1", "h2", "h3")) return null; // nested lists: kept read-only
                    Finish(line);
                    line = null;
                    if (closing && stack.Count > 0 && stack[^1].Tag == "li")
                    {
                        // The last <li> without </li> ends with its list.
                        if (blocks.Count == stack[^1].BlocksAtOpen) blocks.Add(NewBlock());
                        stack.RemoveAt(stack.Count - 1);
                    }
                    if (closing) { if (!Close(tag)) return null; }
                    else
                    {
                        stack.Add((tag, blocks.Count));
                        number = 0;
                    }
                    break;
                case "li":
                    if (!Inside("ul", "ol")) return null;
                    if (!closing && stack[^1].Tag == "li")
                    {
                        // <li> without </li>: the previous item ends here.
                        Finish(line);
                        line = null;
                        if (blocks.Count == stack[^1].BlocksAtOpen) blocks.Add(NewBlock());
                        stack.RemoveAt(stack.Count - 1);
                    }
                    if (closing)
                    {
                        Finish(line);
                        line = null;
                        var at = stack.Count > 0 ? stack[^1].BlocksAtOpen : -1;
                        if (blocks.Count == at && stack[^1].Tag == "li") blocks.Add(NewBlock()); // an empty item
                        if (!Close(tag)) return null;
                    }
                    else
                    {
                        if (stack[^1].Tag is not ("ul" or "ol")) return null;
                        number++;
                        stack.Add((tag, blocks.Count));
                        itemDone = false;
                    }
                    break;
                case "br":
                    if (Inside("li")) return null; // a line break inside a list item: kept read-only
                    // Ends the line, even an empty one; "a<br></div>" stays one line, "a<br><br>b" keeps the empty one.
                    Finish(line ?? NewBlock());
                    line = null;
                    break;
                case "strong" or "b":
                    bold = Math.Max(0, bold + (closing ? -1 : 1));
                    break;
                case "em" or "i":
                    italic = Math.Max(0, italic + (closing ? -1 : 1));
                    break;
                case "code":
                    code = Math.Max(0, code + (closing ? -1 : 1));
                    break;
                default:
                    return null;
            }
        }
        var tail = html[pos..];
        if (tail.Contains('<') || tail.Contains('>')) return null;
        if (!AddText(tail)) return null;
        Finish(line);
        if (blocks.Count == 0) blocks.Add(new RichBlock());
        return ToMarkdown(blocks, escape: true);
    }

    private static bool IsHtmlSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f';

    private static bool EndsWith(RichBlock line, char c) =>
        line.Inlines.Count > 0 && line.Inlines[^1] is { IsChip: false } last && last.Text.Length > 0 && last.Text[^1] == c;

    /// <summary>
    /// Ends an HTML line: a folded space at the end is dropped (as a browser does), folded spaces become spaces, and
    /// each &amp;nbsp; becomes a space where a plain space would have been folded away (the editor's own way of
    /// writing kept spaces) and stays a no-break space elsewhere ("10&amp;nbsp;kg").
    /// </summary>
    private static RichBlock FinishLine(RichBlock block, Marks marks)
    {
        while (block.Inlines.Count > 0 && block.Inlines[^1] is { IsChip: false } last && last.Text.EndsWith(marks.Space))
        {
            var t = last.Text.TrimEnd(marks.Space);
            if (t.Length > 0) block.Inlines[^1] = last with { Text = t };
            else block.Inlines.RemoveAt(block.Inlines.Count - 1);
        }
        var flat = string.Concat(block.Inlines.Select(i => i.IsChip ? "x" : i.Text));
        bool SpaceLike(int p) => flat[p] == ' ' || flat[p] == marks.Space || flat[p] == marks.Nbsp;
        var at = 0;
        for (var k = 0; k < block.Inlines.Count; k++)
        {
            var piece = block.Inlines[k];
            if (piece.IsChip)
            {
                at++;
                continue;
            }
            var sb = new StringBuilder(piece.Text.Length);
            for (var i = 0; i < piece.Text.Length; i++)
            {
                var p = at + i;
                var c = piece.Text[i];
                if (c == marks.Space) sb.Append(' ');
                else if (c == marks.Nbsp)
                    sb.Append(p == 0 || p == flat.Length - 1 || SpaceLike(p - 1) || SpaceLike(p + 1) ? ' ' : ' ');
                else sb.Append(c);
            }
            at += piece.Text.Length;
            block.Inlines[k] = piece with { Text = sb.ToString() };
        }
        return block;
    }

    // ---------- helpers ----------

    private static (string Text, List<Run> Chips) Flatten(IEnumerable<Run> runs, char chipMark)
    {
        var sb = new StringBuilder();
        var chips = new List<Run>();
        foreach (var r in runs)
        {
            if (r.Kind == RunKind.Text)
            {
                sb.Append(r.Text);
            }
            else
            {
                sb.Append(chipMark);
                chips.Add(r);
            }
        }
        return (sb.ToString(), chips);
    }
}
