using System.Text;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Text;

namespace EspansoEditor.Core.Yaml;

/// <summary>Writes one snippet as an Espanso YAML list item, in the same layout Espanso's own files use.</summary>
public static class SnippetWriter
{
    private sealed record VarSpec(string Name, string Type, List<(string Key, object Value)> Params);

    /// <param name="dashColumn">Column of the "- " that starts the item.</param>
    /// <param name="globalNames">Global variable names, so new local variables never shadow them.</param>
    /// <param name="forceQuoted">Write all text as double-quoted strings, never as | blocks.</param>
    public static string EmitItem(Snippet s, int dashColumn, IReadOnlySet<string> globalNames, bool forceQuoted = false)
    {
        if (s.Triggers.Count == 0) throw new InvalidOperationException("A snippet needs at least one trigger.");

        var pad = new string(' ', dashColumn);
        var k = pad + "  ";
        // Each key is written as its own block, so kept comments can go back in front of the key they belonged to.
        var blocks = new List<(string Key, string Text)>();
        var sb = new StringBuilder();
        void Close(string key)
        {
            blocks.Add((key, sb.ToString()));
            sb.Clear();
        }

        if (s.Triggers.Count == 1) sb.Append(pad).Append("- trigger: ").Append(Quote(s.Triggers[0])).Append('\n');
        else sb.Append(pad).Append("- triggers: [").Append(string.Join(", ", s.Triggers.Select(Quote))).Append("]\n");
        Close("trigger");

        if (!string.IsNullOrEmpty(s.Label))
        {
            sb.Append(k).Append("label: ").Append(Quote(s.Label)).Append('\n');
            Close("label");
        }

        var html = s.Format == SnippetFormat.Html && !s.UsesForm;
        var (text, vars) = BuildText(s, html ? RichText.ToHtml(s.Body, s.HtmlParagraphTag) : s.Body, globalNames);
        // An HTML body that has not changed in meaning is written back exactly as it was, so the user's own markup
        // (for example <p> paragraphs) is never rewritten just because another field was edited.
        if (html && s.OriginalHtml != null && s.OriginalHtmlKey == s.HtmlKey()) text = s.OriginalHtml;
        AppendScalar(sb, k, s.UsesForm ? "form" : html ? "html" : "replace", text, forceQuoted);
        Close("body");

        if (s.Word)
        {
            sb.Append(k).Append("word: true\n");
            Close("word");
        }
        if (s.PropagateCase)
        {
            sb.Append(k).Append("propagate_case: true\n");
            Close("propagate_case");
        }
        if (s.ForceMode is "clipboard" or "keys")
        {
            sb.Append(k).Append("force_mode: ").Append(s.ForceMode).Append('\n');
            Close("force_mode");
        }

        if (vars.Count > 0)
        {
            sb.Append(k).Append("vars:\n");
            foreach (var v in vars)
            {
                sb.Append(k).Append("  - name: ").Append(v.Name).Append('\n');
                sb.Append(k).Append("    type: ").Append(v.Type).Append('\n');
                if (v.Params.Count == 0) continue;
                sb.Append(k).Append("    params:\n");
                foreach (var (key, value) in v.Params)
                {
                    if (value is string str)
                    {
                        sb.Append(k).Append("      ").Append(key).Append(": ").Append(Quote(str)).Append('\n');
                    }
                    else if (value is IEnumerable<string> list)
                    {
                        sb.Append(k).Append("      ").Append(key).Append(":\n");
                        foreach (var item in list) sb.Append(k).Append("        - ").Append(Quote(item)).Append('\n');
                    }
                }
            }
            Close("vars");
        }

        return Assemble(blocks, s.Comments, k);
    }

    /// <summary>The order keys are written in; used to place a comment whose key is no longer written.</summary>
    private static readonly string[] KeyOrder = { "trigger", "label", "body", "word", "propagate_case", "force_mode", "vars" };

    private static string SlotOf(string key) => key switch
    {
        "trigger" or "triggers" => "trigger",
        "replace" or "html" or "form" => "body",
        _ => key,
    };

    /// <summary>
    /// Joins the key blocks and puts each kept comment (at key indentation, so it can never become text) in front of
    /// the key it was in front of in the file. A comment never goes after the last key: a comment line there would
    /// fall outside the snippet when the file is read again, and could then read as a group marker. A comment that
    /// belonged to the first line goes right after it, never above the "- ".
    /// </summary>
    private static string Assemble(List<(string Key, string Text)> blocks, IReadOnlyList<KeptComment> comments, string keyPad)
    {
        var sb = new StringBuilder();
        if (comments.Count == 0)
        {
            foreach (var b in blocks) sb.Append(b.Text);
            return sb.ToString();
        }

        var emitted = blocks.Select(b => b.Key).ToList();
        var before = new Dictionary<int, List<string>>(); // block index -> comments written in front of it
        foreach (var c in comments)
        {
            var slot = c.BeforeKey == null ? "body" : SlotOf(c.BeforeKey);
            var at = emitted.IndexOf(slot);
            if (at < 0)
            {
                // That key is not written any more: the next key that is, else the text key.
                var order = Array.IndexOf(KeyOrder, slot);
                at = order < 0 ? -1 : emitted.FindIndex(e => Array.IndexOf(KeyOrder, e) > order);
                if (at < 0) at = emitted.IndexOf("body");
            }
            if (at <= 0) at = 1; // the first line: after it
            if (!before.TryGetValue(at, out var list)) before[at] = list = new List<string>();
            list.Add(c.Text);
        }
        for (var i = 0; i < blocks.Count; i++)
        {
            if (before.TryGetValue(i, out var list))
                foreach (var c in list) sb.Append(keyPad).Append(c).Append('\n');
            sb.Append(blocks[i].Text);
        }
        return sb.ToString();
    }

    /// <summary>One local variable to be written: the chip, and its name when it keeps the one it was read with.</summary>
    private sealed class VarSlot(Run run, string? keptName)
    {
        public Run Run { get; } = run;
        public string? KeptName { get; } = keptName;
        public string? Name { get; set; } = keptName;
    }

    /// <summary>
    /// Works out the local variables a body needs and the order they are declared in. A chip that keeps its original
    /// name and was declared in the file keeps its declared position (VarOrder); new chips follow in text order.
    /// </summary>
    private static (List<VarSlot> Ordered, Dictionary<Run, VarSlot> ByChip) PlanVars(IReadOnlyList<Run> body, IReadOnlyList<string> varOrder)
    {
        var slots = new List<VarSlot>();
        var byName = new Dictionary<string, VarSlot>();
        var byChip = new Dictionary<Run, VarSlot>(ReferenceEqualityComparer.Instance);
        foreach (var r in body)
        {
            if (r.Kind is RunKind.Text or RunKind.Cursor or RunKind.Field or RunKind.GlobalVar) continue;
            VarSlot slot;
            if (r.VarName != null && byName.TryGetValue(r.VarName, out var existing) && existing.Run.SameContent(r))
            {
                slot = existing;
            }
            else if (r.VarName != null && !byName.ContainsKey(r.VarName))
            {
                slot = new VarSlot(r, r.VarName);
                byName[r.VarName] = slot;
                slots.Add(slot);
            }
            else
            {
                slot = new VarSlot(r, null); // same name but changed, or a new chip: it gets a new name
                slots.Add(slot);
            }
            byChip[r] = slot;
        }

        var position = new Dictionary<string, int>();
        for (var i = 0; i < varOrder.Count; i++) position.TryAdd(varOrder[i], i);
        var known = slots.Where(v => v.KeptName != null && position.ContainsKey(v.KeptName)).OrderBy(v => position[v.KeptName!]);
        var added = slots.Where(v => v.KeptName == null || !position.ContainsKey(v.KeptName));
        return (known.Concat(added).ToList(), byChip);
    }

    /// <summary>The variable chips in the order they will be declared. Part of a snippet's signature.</summary>
    internal static List<Run> OrderedVarRuns(IReadOnlyList<Run> body, IReadOnlyList<string> varOrder) =>
        PlanVars(BodyText.Normalize(body), varOrder).Ordered.Select(v => v.Run).ToList();

    /// <summary>Builds the replace/form text and the variable list from the body.</summary>
    private static (string Text, List<VarSpec> Vars) BuildText(Snippet s, IReadOnlyList<Run> source, IReadOnlySet<string> globalNames)
    {
        var body = BodyText.Normalize(source);
        var form = s.UsesForm;
        var sb = new StringBuilder();
        var (ordered, byChip) = PlanVars(body, s.VarOrder);

        // Names that must not be used for new local variables.
        var taken = new HashSet<string>(globalNames);
        foreach (var r in body.Where(r => r.Kind == RunKind.GlobalVar)) taken.Add(r.Text);
        foreach (var r in body.Where(r => r.VarName != null)) taken.Add(r.VarName!);

        foreach (var r in body)
        {
            switch (r.Kind)
            {
                case RunKind.Text:
                    sb.Append(EscapeLiteral(r.Text));
                    break;
                case RunKind.Cursor:
                    sb.Append("$|$");
                    break;
                case RunKind.Field:
                    sb.Append("[[").Append(r.Text).Append("]]");
                    break;
                case RunKind.GlobalVar:
                    sb.Append("{{").Append(r.Text).Append("}}");
                    break;
                default:
                    var slot = byChip[r];
                    if (slot.Name == null)
                    {
                        slot.Name = Unique(BaseName(r), taken);
                        taken.Add(slot.Name);
                    }
                    sb.Append("{{").Append(slot.Name).Append("}}");
                    break;
            }
        }
        var vars = ordered.Select(v => Spec(v.Name!, v.Run)).ToList();
        if (form && vars.Count > 0) throw new InvalidOperationException("A snippet with 'ask when typing' fields cannot also use variables.");
        return (sb.ToString(), vars);
    }

    /// <summary>Literal "{{" is written as "\{\{", which Espanso types as "{{".</summary>
    internal static string EscapeLiteral(string text) => text.Replace("{{", "\\{\\{");

    /// <summary>What Espanso does to the text after filling in variables (espanso-render: unescape_variable_inections).</summary>
    internal static string EspansoUnescape(string text) => text.Replace("\\{\\{", "{{").Replace("\\}\\}", "}}");

    /// <summary>
    /// True when Espanso would type this literal text exactly as it is. Text such as "\{\{" cannot be written: Espanso
    /// always turns it into "{{".
    /// </summary>
    internal static bool LiteralRoundTrips(string text) => EspansoUnescape(EscapeLiteral(text)) == text;

    private static string BaseName(Run r) => r.Kind switch
    {
        RunKind.Date => r.Format is "%H:%M" or "%H:%M:%S" or "%I:%M %p" ? "time" : "date",
        RunKind.Clipboard => "clipboard",
        RunKind.Shell => "output",
        RunKind.Random => "choice",
        _ => "value",
    };

    private static string Unique(string baseName, HashSet<string> taken)
    {
        if (!taken.Contains(baseName)) return baseName;
        for (var i = 2; ; i++)
            if (!taken.Contains(baseName + i)) return baseName + i;
    }

    private static VarSpec Spec(string name, Run r) => r.Kind switch
    {
        RunKind.Date => new VarSpec(name, "date", new() { ("format", r.Format ?? "%d/%m/%Y") }),
        RunKind.Clipboard => new VarSpec(name, "clipboard", new()),
        RunKind.Shell => new VarSpec(name, "shell", r.ShellName is { Length: > 0 }
            ? new() { ("cmd", r.Command ?? ""), ("shell", r.ShellName) }
            : new() { ("cmd", r.Command ?? "") }),
        RunKind.Random => new VarSpec(name, "random", new() { ("choices", r.Choices.ToList()) }),
        _ => throw new InvalidOperationException($"Unexpected chip {r.Kind}"),
    };

    /// <summary>Writes "key: value" choosing a literal block (|) for multi-line text when that is safe.</summary>
    internal static void AppendScalar(StringBuilder sb, string keyPad, string key, string value, bool forceQuoted = false)
    {
        if (!forceQuoted && TryLiteralBlock(value, out var header, out var lines))
        {
            sb.Append(keyPad).Append(key).Append(": ").Append(header).Append('\n');
            foreach (var line in lines)
            {
                if (line.Length == 0) sb.Append('\n');
                else sb.Append(keyPad).Append("  ").Append(line).Append('\n');
            }
        }
        else
        {
            sb.Append(keyPad).Append(key).Append(": ").Append(Quote(value)).Append('\n');
        }
    }

    internal static bool TryLiteralBlock(string value, out string header, out string[] lines)
    {
        header = "";
        lines = Array.Empty<string>();
        var trailing = value.EndsWith('\n');
        var body = trailing ? value[..^1] : value;
        if (!trailing && !body.Contains('\n')) return false;  // one line: quoted is clearer
        if (body.Length == 0 || body.EndsWith('\n')) return false;   // several trailing newlines need |+ ; use quotes instead
        foreach (var ch in body)
        {
            if (ch == '\n' || ch == '\t') continue;
            if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F) || ch == (char)0xFEFF || ch == (char)0x2028 || ch == (char)0x2029) return false;
        }
        var parts = body.Split('\n');
        // YAML works out the indentation from the first non-empty line: it must not start with blanks,
        // and no whitespace-only line may come before it.
        foreach (var line in parts)
        {
            if (line.Length == 0) continue;
            if (line.Trim().Length == 0) return false;
            if (line[0] == ' ' || line[0] == '\t') return false;
            break;
        }
        if (parts.Any(l => l.Length > 0 && l[0] == '\t')) return false;
        header = trailing ? "|" : "|-";
        lines = parts;
        return true;
    }

    /// <summary>YAML double-quoted string; safe for any text.</summary>
    public static string Quote(string s)
    {
        var sb = new StringBuilder(s.Length + 2);
        sb.Append('"');
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                case '\0': sb.Append("\\0"); break;
                default:
                    if (ch < 0x20 || ch == 0x7F || (ch >= 0x80 && ch <= 0x9F) || ch == (char)0xFEFF || ch == (char)0x2028 || ch == (char)0x2029)
                        sb.Append("\\u").Append(((int)ch).ToString("X4"));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }
}
