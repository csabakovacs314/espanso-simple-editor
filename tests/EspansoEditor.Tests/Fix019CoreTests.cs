using System.Diagnostics;
using System.Text;
using EspansoEditor.Core.Espanso;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Saving;
using EspansoEditor.Core.Validation;
using EspansoEditor.Core.Yaml;
using Xunit;

namespace EspansoEditor.Tests;

/// <summary>0.1.9 review findings in the core library (reading, writing, saving, backups, espanso calls).</summary>
public sealed class Fix019CoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ese-019-" + Guid.NewGuid().ToString("N"));
    private static readonly IReadOnlySet<string> NoGlobals = new HashSet<string>();

    public Fix019CoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp */ }
    }

    private static MatchFile Parse(string text) => MatchFileParser.ParseText("/x/base.yml", "base.yml", text, false);

    private string MatchDir => Path.Combine(_root, "espanso", "match");

    private EspansoConfig MakeConfig(params (string Name, string Text)[] files) => MakeConfigBytes(files.Select(f => (f.Name, Encoding.UTF8.GetBytes(f.Text))).ToArray());

    private EspansoConfig MakeConfigBytes(params (string Name, byte[] Bytes)[] files)
    {
        Directory.CreateDirectory(MatchDir);
        foreach (var (name, bytes) in files) File.WriteAllBytes(Path.Combine(MatchDir, name), bytes);
        return EspansoConfig.Load(Path.Combine(_root, "espanso"));
    }

    private SaveOptions Options(Action<string, string>? move = null, Func<string, byte[]>? read = null) => new()
    {
        BackupRoot = Path.Combine(_root, "backups"),
        MoveFile = move,
        ReadFile = read,
        MoveRetryDelaysMs = new[] { 1, 1, 1, 1 },
    };

    private static string Rewritten(MatchFile f)
    {
        var r = FileRewriter.RewriteWithInfo(f, NoGlobals);
        Assert.Null(Verifier.Verify(f, r.Text, r.Reemitted));
        return r.Text;
    }

    // ---------- 1. variable order ----------

    private const string VarOrderText =
        "matches:\n  - trigger: \":v\"\n    replace: \"{{out}} on {{d}}\"\n    vars:\n      - name: d\n        type: date\n        params:\n          format: \"%Y\"\n"
        + "      - name: out\n        type: shell\n        params:\n          cmd: \"echo year $ESPANSO_D\"\n";

    [Fact]
    public void Editing_a_snippet_keeps_the_declared_variable_order()
    {
        var f = Parse(VarOrderText);
        var s = f.Snippets[0];
        s.Label = "x";
        s.IsDirty = true;
        var text = Rewritten(f);
        Assert.True(text.IndexOf("name: d", StringComparison.Ordinal) < text.IndexOf("name: out", StringComparison.Ordinal), text);

        // A new chip is declared after the known ones.
        var f2 = Parse(VarOrderText);
        var s2 = f2.Snippets[0];
        s2.Body = new List<Run>(s2.Body) { Run.Literal(" "), Run.Clipboard() };
        s2.IsDirty = true;
        var text2 = Rewritten(f2);
        var d = text2.IndexOf("name: d\n", StringComparison.Ordinal);
        var o = text2.IndexOf("name: out", StringComparison.Ordinal);
        var c = text2.IndexOf("name: clipboard", StringComparison.Ordinal);
        Assert.True(d < o && o < c, text2);
    }

    [Fact]
    public void Verifier_notices_reordered_variables()
    {
        var f = Parse(VarOrderText);
        f.Snippets[0].IsDirty = true;
        var swapped =
            "matches:\n  - trigger: \":v\"\n    replace: \"{{out}} on {{d}}\"\n    vars:\n      - name: out\n        type: shell\n        params:\n          cmd: \"echo year $ESPANSO_D\"\n"
            + "      - name: d\n        type: date\n        params:\n          format: \"%Y\"\n";
        Assert.NotNull(Verifier.Verify(f, swapped));
        Assert.NotEqual(f.Snippets[0].SemanticSignature(), Parse(swapped).Snippets[0].SemanticSignature());
    }

    // ---------- 2. one odd file ----------

    [Theory]
    [InlineData("matches:\n  - trigger: a\n    form_fields:\n      c:\n        : choice\n")]
    [InlineData("matches:\n  - trigger: a\n    replace: b\n    x:\n      {    y: 1\n")]
    [InlineData(": x\n")]
    public void One_odd_file_never_stops_the_load(string odd)
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: ok\n    replace: fine\n"), ("broken.yml", odd));
        var good = cfg.Files.Single(f => f.RelativePath == "base.yml");
        Assert.False(good.IsReadOnly);
        var broken = cfg.Files.Single(f => f.RelativePath == "broken.yml");
        if (broken.IsReadOnly) Assert.False(string.IsNullOrWhiteSpace(broken.ReadOnlyReason));
        // Parsing directly never throws either.
        _ = Parse(odd);
    }

    [Fact]
    public void A_yaml_reader_crash_gives_a_read_only_file_with_the_reason()
    {
        var f = Parse("matches:\n  - trigger: a\n    form_fields:\n      c:\n        : choice\n");
        Assert.True(f.IsReadOnly);
        Assert.NotNull(f.LoadError);
        Assert.Contains("read-only", f.ReadOnlyReason);
    }

    // ---------- 3. HTML markup kept ----------

    [Fact]
    public void Html_markup_is_written_back_unchanged_when_another_field_is_edited()
    {
        var f = Parse("matches:\n  - trigger: \":h\"\n    html: \"<p>a</p><p>b</p>\"\n");
        var s = f.Snippets[0];
        Assert.False(s.IsAdvanced);
        s.Label = "x";
        s.Word = true;
        s.IsDirty = true;
        var text = Rewritten(f);
        Assert.Contains("html: \"<p>a</p><p>b</p>\"", text);

        // A changed body is built from the body again.
        var f2 = Parse("matches:\n  - trigger: \":h\"\n    html: \"<p>a</p><p>b</p>\"\n");
        f2.Snippets[0].Body = new List<Run> { Run.Literal("a\nc") };
        f2.Snippets[0].IsDirty = true;
        Assert.DoesNotContain("<p>a</p><p>b</p>", Rewritten(f2));
    }

    [Fact]
    public void Clipboard_in_an_html_snippet_gives_a_warning()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":h\"\n    html: \"<p>{{clipboard}}</p>\"\n    vars:\n      - name: clipboard\n        type: clipboard\n"));
        var s = cfg.Files[0].Snippets[0];
        Assert.False(s.IsAdvanced);
        Assert.Contains(EspansoEditor.Core.Validation.Validator.Check(s, cfg), i => i.Message.Contains("clipboard and PowerShell output"));
    }

    [Fact]
    public void Edited_html_keeps_the_files_p_paragraphs()
    {
        var f = Parse("matches:\n  - trigger: \":h\"\n    html: \"<p>a</p><p>b</p>\"\n");
        Assert.Equal("p", f.Snippets[0].HtmlParagraphTag);
        f.Snippets[0].Body = new List<Run> { Run.Literal("a\nc") };
        f.Snippets[0].IsDirty = true;
        var text = Rewritten(f);
        Assert.Contains("<p>c</p>", text);
        Assert.DoesNotContain("<div>", text);

        var g = Parse("matches:\n  - trigger: \":h\"\n    html: \"<div>a</div>\"\n");
        Assert.Equal("div", g.Snippets[0].HtmlParagraphTag);
    }

    [Fact]
    public void Html_original_text_survives_a_save_and_a_second_edit()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":h\"\n    html: \"<p>Hi <b>{{d}}</b></p>\"\n    vars:\n      - name: d\n        type: date\n        params:\n          format: \"%Y\"\n"));
        var s = cfg.Files[0].Snippets[0];
        Assert.False(s.IsAdvanced);
        s.Label = "one";
        s.IsDirty = true;
        Assert.True(SaveService.Save(cfg, Options()).Success);
        s.Label = "two";
        s.IsDirty = true;
        Assert.True(SaveService.Save(cfg, Options()).Success);
        Assert.Contains("html: \"<p>Hi <b>{{d}}</b></p>\"", File.ReadAllText(Path.Combine(MatchDir, "base.yml")));
    }

    // ---------- 4. durable writes ----------

    [Fact]
    public void Durable_write_writes_the_bytes_and_a_save_leaves_no_temp_file()
    {
        var p = Path.Combine(_root, "d.bin");
        SaveService.WriteDurably(p, new byte[] { 1, 2, 3 });
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(p));

        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        cfg.Files[0].Snippets[0].Label = "x";
        cfg.Files[0].Snippets[0].IsDirty = true;
        Assert.True(SaveService.Save(cfg, Options()).Success);
        Assert.Empty(Directory.GetFiles(MatchDir, "*.ese-tmp"));
    }

    // ---------- 5. backup pruning ----------

    [Fact]
    public void Pruning_never_touches_foreign_folders_or_the_new_backup()
    {
        var bk = Path.Combine(_root, "backups");
        Directory.CreateDirectory(Path.Combine(bk, "My Important Stuff"));
        Directory.CreateDirectory(Path.Combine(bk, "2019 photos"));
        // Old-style (local time) names far in the future sort above the new backup.
        for (var i = 0; i < 30; i++) Directory.CreateDirectory(Path.Combine(bk, $"20990101-000000-{i:000}"));
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        cfg.Files[0].Snippets[0].Label = "x";
        cfg.Files[0].Snippets[0].IsDirty = true;
        var r = SaveService.Save(cfg, Options());
        Assert.True(r.Success);
        Assert.True(Directory.Exists(r.BackupFolder));
        Assert.True(File.Exists(Path.Combine(r.BackupFolder!, "base.yml")));
        Assert.True(Directory.Exists(Path.Combine(bk, "My Important Stuff")));
        Assert.True(Directory.Exists(Path.Combine(bk, "2019 photos")));
        Assert.EndsWith("Z", Path.GetFileName(r.BackupFolder));
    }

    [Fact]
    public void Pruning_keeps_a_week_of_backups_the_newest_ones_and_the_oldest_copy_of_each_file()
    {
        var bk = Path.Combine(_root, "bk");
        var now = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        string Make(DateTime utc, string file, bool oldStyle = false)
        {
            var name = oldStyle ? utc.ToLocalTime().ToString("yyyyMMdd-HHmmss-fff") : utc.ToString("yyyyMMdd-HHmmss-fff") + "Z";
            var d = Path.Combine(bk, name);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, file), "x");
            return d;
        }
        var first = Make(now.AddDays(-90), "base.yml", oldStyle: true);   // the pre-editor original of base.yml
        var oldWork = Make(now.AddDays(-80), "work.yml", oldStyle: true); // the oldest copy of work.yml
        var old = Enumerable.Range(0, 20).Select(i => Make(now.AddDays(-60).AddMinutes(i), "base.yml")).ToList();
        var week = Enumerable.Range(0, 40).Select(i => Make(now.AddDays(-3).AddMinutes(i), "base.yml")).ToList();
        var foreign = Path.Combine(bk, "notes");
        Directory.CreateDirectory(foreign);

        SaveService.Prune(bk, keep: 30, TimeSpan.FromDays(7), current: week[^1], now);

        Assert.True(Directory.Exists(first));
        Assert.True(Directory.Exists(oldWork));
        Assert.All(week, d => Assert.True(Directory.Exists(d)));      // 40 saves in the last week: all kept
        Assert.All(old.Skip(1), d => Assert.False(Directory.Exists(d)));
        Assert.True(Directory.Exists(foreign));
    }

    [Theory]
    [InlineData("20261202-143824-102Z", true)]
    [InlineData("20261202-143824-102Z-2", true)]
    [InlineData("20261202-143824-102", true)]
    [InlineData("My Important Stuff", false)]
    [InlineData("2019 photos", false)]
    [InlineData("20261302-143824-102", false)]
    public void Only_our_own_backup_folder_names_are_recognised(string name, bool ours)
    {
        Assert.Equal(ours, SaveService.StampTime(name) != null);
    }

    // ---------- 6. snipconv resave ----------

    [Fact]
    public void Resave_refuses_to_write_over_its_input_and_keeps_the_bom()
    {
        var input = Path.Combine(_root, "in.yml");
        var bytes = new byte[] { 0xEF, 0xBB, 0xBF }.Concat(Encoding.UTF8.GetBytes("matches:\r\n  - trigger: \":a\"\r\n    replace: a\r\n")).ToArray();
        File.WriteAllBytes(input, bytes);
        var f = MatchFileParser.Load(input, "in.yml", false);
        foreach (var s in f.Snippets) s.IsDirty = true;
        var r = FileRewriter.RewriteWithInfo(f, NoGlobals);
        var problem = Verifier.Verify(f, r.Text, r.Reemitted);
        Assert.Null(problem);

        Assert.NotNull(Resave.CheckOutput(input, input));
        Assert.NotNull(Resave.CheckOutput(input, Path.Combine(_root, ".", "in.yml")));
        Assert.NotNull(Resave.Write(f, r, problem, input, input));
        Assert.Equal(bytes, File.ReadAllBytes(input));

        var output = Path.Combine(_root, "out.yml");
        Assert.NotNull(Resave.Write(f, r, "The re-save test failed", input, output));
        Assert.False(File.Exists(output));

        Assert.Null(Resave.Write(f, r, null, input, output));
        var written = File.ReadAllBytes(output);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, written.Take(3));
        Assert.Contains("\r\n", Encoding.UTF8.GetString(written));
        Assert.DoesNotContain("\n", Encoding.UTF8.GetString(written).Replace("\r\n", ""));
    }

    // ---------- 7. retry when a file is busy ----------

    [Fact]
    public void Replacing_a_busy_file_is_retried()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        cfg.Files[0].Snippets[0].Label = "x";
        cfg.Files[0].Snippets[0].IsDirty = true;
        var tries = 0;
        var r = SaveService.Save(cfg, Options(move: (a, b) =>
        {
            if (++tries < 3) throw new IOException("The process cannot access the file because it is being used by another process.");
            File.Move(a, b, true);
        }));
        Assert.True(r.Success, string.Join(" ", r.Errors));
        Assert.Equal(3, tries);
        Assert.Contains("label: \"x\"", File.ReadAllText(Path.Combine(MatchDir, "base.yml")));
    }

    [Fact]
    public void A_file_that_stays_busy_gives_an_honest_partial_or_nothing_result()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"), ("work.yml", "matches:\n  - trigger: \":w\"\n    replace: w\n"));
        foreach (var s in cfg.AllSnippets) { s.Label = "x"; s.IsDirty = true; }
        var r = SaveService.Save(cfg, Options(move: (a, b) =>
        {
            if (b.EndsWith("work.yml")) throw new IOException("locked");
            File.Move(a, b, true);
        }));
        Assert.False(r.Success);
        Assert.True(r.PartlyWritten);
        Assert.Contains("Only part of the save went through", r.Errors[0]);
        Assert.Empty(Directory.GetFiles(MatchDir, "*.ese-tmp"));

        var cfg2 = EspansoConfig.Load(Path.Combine(_root, "espanso"));
        foreach (var s in cfg2.AllSnippets) { s.Label = "y"; s.IsDirty = true; }
        var r2 = SaveService.Save(cfg2, Options(move: (_, _) => throw new UnauthorizedAccessException("denied")));
        Assert.False(r2.Success);
        Assert.False(r2.PartlyWritten);
        Assert.Contains("nothing was changed", r2.Errors[0]);
    }

    [Fact]
    public void A_new_snippet_can_follow_a_last_block_with_word_above_it_in_a_file_without_a_final_line_break()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    word: true\n    replace: |\n      one\n      two"));
        var f = cfg.Files[0];
        var s = cfg.NewSnippet(f, "");
        s.Triggers.Add(":new");
        s.Body = new List<Run> { Run.Literal("new text") };
        var r = SaveService.Save(cfg, Options());
        Assert.True(r.Success, string.Join(" ", r.Errors));
        var back = EspansoConfig.Load(Path.Combine(_root, "espanso"));
        Assert.Equal(2, back.AllSnippets.Count());
        // The block had no final line break in the file, so its value is "one\ntwo"; the rewrite keeps exactly that.
        Assert.Equal("one\ntwo", back.AllSnippets.Single(x => x.Triggers[0] == ":a").Body.Single().Text);
    }

    [Fact]
    public void After_a_partial_save_the_next_save_finishes_the_rest_without_a_conflict()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"), ("work.yml", "matches:\n  - trigger: \":w\"\n    replace: w\n"));
        foreach (var s in cfg.AllSnippets) { s.Label = "x"; s.IsDirty = true; }
        var r = SaveService.Save(cfg, Options(move: (a, b) =>
        {
            if (b.EndsWith("work.yml")) throw new IOException("locked");
            File.Move(a, b, true);
        }));
        Assert.True(r.PartlyWritten);
        Assert.Contains("save the rest", r.Errors[0]);
        var saved = r.WrittenFiles.Single();
        Assert.All(saved.Snippets, s => Assert.False(s.IsDirty));

        // Same session, no "save anyway": the file already written is not reported as changed on disk.
        var r2 = SaveService.Save(cfg, Options());
        Assert.True(r2.Success, string.Join(" ", r2.Errors));
        Assert.Contains("label: \"x\"", File.ReadAllText(Path.Combine(MatchDir, "base.yml")));
        Assert.Contains("label: \"x\"", File.ReadAllText(Path.Combine(MatchDir, "work.yml")));
    }

    // ---------- 8a. comment that looks like a group marker ----------

    [Fact]
    public void A_marker_like_comment_inside_a_snippet_stays_inside_it()
    {
        var f = Parse("matches:\n  - trigger: \":a\"\n    # --- old version below ---\n    replace: a\n  - trigger: \":b\"\n    replace: b\n");
        Assert.Empty(f.Groups);
        f.Snippets[0].Label = "x";
        f.Snippets[0].IsDirty = true;
        var text = Rewritten(f);
        var back = Parse(text);
        Assert.Empty(back.Groups);
        Assert.Contains("    # --- old version below ---\n    replace: \"a\"\n", text);

        // Stable: rewriting again changes nothing.
        back.Snippets[0].IsDirty = true;
        Assert.Equal(text, Rewritten(back));
    }

    [Fact]
    public void Comments_go_back_in_front_of_their_key_and_never_after_the_last_one()
    {
        var f = Parse("matches:\n  - trigger: \":a\"  # --- the trigger ---\n    replace: a # --- inline ---\n    word: true\n");
        f.Snippets[0].Word = false; // the word line goes away; nothing may end up trailing
        f.Snippets[0].Label = "x";
        f.Snippets[0].IsDirty = true;
        var text = Rewritten(f);
        Assert.Empty(Parse(text).Groups);
        Assert.EndsWith("replace: \"a\"\n", text);
    }

    // ---------- 8b. "|+" blocks ----------

    [Fact]
    public void A_new_snippet_after_a_keep_block_at_the_end_saves()
    {
        var f = Parse("matches:\n  - trigger: \":a\"\n    replace: |+\n      text\n\n\n");
        Assert.Equal("text\n\n\n", f.Snippets[0].Body[0].Text);
        var s = new EspansoConfigFree().Add(f, ":n", "new");
        var text = Rewritten(f);
        var back = Parse(text);
        Assert.Equal("text\n\n\n", back.Snippets[0].Body[0].Text);
        Assert.Equal(":n", back.Snippets[1].Triggers[0]);
        Assert.NotNull(s);
    }

    [Fact]
    public void Inserting_into_a_group_that_ends_with_a_keep_block_saves()
    {
        var f = Parse("matches:\n  # --- G ---\n  - trigger: \":a\"\n    replace: |+\n      text\n\n  # --- H ---\n  - trigger: \":b\"\n    replace: b\n");
        new EspansoConfigFree().Add(f, ":n", "new", "G");
        var back = Parse(Rewritten(f));
        Assert.Equal("text\n\n", back.Snippets[0].Body[0].Text);
        Assert.Equal("G", back.Snippets.Single(s => s.Triggers[0] == ":n").Group);
    }

    [Fact]
    public void Deleting_the_snippet_after_a_keep_block_leaves_its_text_alone()
    {
        var f = Parse("matches:\n  - trigger: \":a\"\n    replace: |+\n      text\n\n  - trigger: \":b\"\n    replace: b\n\n\n  - trigger: \":c\"\n    replace: c\n");
        var b = f.Snippets[1];
        f.Snippets.Remove(b);
        f.Removed.Add(b);
        var back = Parse(Rewritten(f));
        Assert.Equal("text\n\n", back.Snippets[0].Body[0].Text);
        Assert.Equal(2, back.Snippets.Count);
    }

    // ---------- 8c. escaped braces ----------

    [Fact]
    public void Literal_double_braces_round_trip_and_escaped_braces_are_refused_with_a_reason()
    {
        foreach (var literal in new[] { "a {{b}} c", "\\{{", "x \\{ y \\} z", "}} {{" })
        {
            var f = Parse("matches:\n  - trigger: \":a\"\n    replace: x\n");
            f.Snippets[0].Body = new List<Run> { Run.Literal(literal) };
            f.Snippets[0].IsDirty = true;
            var back = Parse(Rewritten(f));
            Assert.Equal(literal, Assert.Single(back.Snippets[0].Body).Text);
            Assert.Empty(Validator.Errors(f.Snippets[0]));
        }

        // "\{\{" in the file is what Espanso types as "{{"; the editor shows "{{".
        Assert.Equal("see {{ here", Parse("matches:\n  - trigger: \":a\"\n    replace: 'see \\{\\{ here'\n").Snippets[0].Body[0].Text);

        // Typing "\{\{" cannot be saved as shown: the check says so instead of a vague verify failure.
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: x\n"));
        var s = cfg.Files[0].Snippets[0];
        s.Body = new List<Run> { Run.Literal("see \\{\\{ here") };
        s.IsDirty = true;
        var r = SaveService.Save(cfg, Options());
        Assert.False(r.Success);
        Assert.Contains(r.BlockingIssues, i => i.Message.Contains("Espanso always types"));
        Assert.False(SnippetWriter.LiteralRoundTrips("\\}\\}"));
    }

    // ---------- 9a. mixed line endings ----------

    [Fact]
    public void Untouched_lines_keep_their_own_line_endings()
    {
        var orig = "matches:\n  - trigger: \":a\"\r\n    replace: \"a\"\n  - trigger: \":b\"\n    replace: \"b\"\n  - trigger: \":c\"\n    replace: \"c\"\n";
        var cfg = MakeConfig(("base.yml", orig));
        var s = cfg.Files[0].Snippets[2];
        s.Label = "x";
        s.IsDirty = true;
        var r = SaveService.Save(cfg, Options());
        Assert.True(r.Success, string.Join(" ", r.Errors));
        var now = File.ReadAllText(Path.Combine(MatchDir, "base.yml"));
        Assert.StartsWith("matches:\n  - trigger: \":a\"\r\n    replace: \"a\"\n  - trigger: \":b\"\n", now);
        Assert.Contains("label: \"x\"\n", now);

        // Mostly CRLF: new lines get CRLF, the single LF line stays LF.
        var crlf = "matches:\r\n  - trigger: \":a\"\n    replace: \"a\"\r\n  - trigger: \":b\"\r\n    replace: \"b\"\r\n";
        File.WriteAllText(Path.Combine(MatchDir, "base.yml"), crlf);
        cfg = EspansoConfig.Load(Path.Combine(_root, "espanso"));
        cfg.Files[0].Snippets[1].Label = "y";
        cfg.Files[0].Snippets[1].IsDirty = true;
        Assert.True(SaveService.Save(cfg, Options()).Success);
        now = File.ReadAllText(Path.Combine(MatchDir, "base.yml"));
        Assert.StartsWith("matches:\r\n  - trigger: \":a\"\n    replace: \"a\"\r\n", now);
        Assert.Contains("label: \"y\"\r\n", now);
    }

    // ---------- 9b. null replace ----------

    [Theory]
    [InlineData("null")]
    [InlineData("~")]
    [InlineData("")]
    public void A_null_replace_opens_as_empty_text_and_is_never_written_as_the_word(string value)
    {
        var f = Parse("matches:\n  - trigger: \":a\"\n    replace: " + value + "\n    label: q\n");
        var s = f.Snippets[0];
        Assert.False(s.IsAdvanced);
        Assert.Empty(s.Body);
        s.Label = "x";
        s.IsDirty = true;
        var text = Rewritten(f);
        Assert.Contains("replace: \"\"", text);
        Assert.DoesNotContain("\"null\"", text);
        Assert.DoesNotContain("\"~\"", text);
    }

    // ---------- 10. the save never throws for disk problems ----------

    [Fact]
    public void A_file_that_cannot_be_read_before_saving_gives_a_clean_failure()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        cfg.Files[0].Snippets[0].Label = "x";
        cfg.Files[0].Snippets[0].IsDirty = true;
        var r = SaveService.Save(cfg, Options(read: _ => throw new IOException("The cloud file provider is not running.")));
        Assert.False(r.Success);
        Assert.False(r.PartlyWritten);
        Assert.Contains("Nothing was written", r.Errors[0]);
        Assert.DoesNotContain("label", File.ReadAllText(Path.Combine(MatchDir, "base.yml")));
    }

    [Fact]
    public void A_backup_folder_that_cannot_be_made_gives_a_clean_failure()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        cfg.Files[0].Snippets[0].Label = "x";
        cfg.Files[0].Snippets[0].IsDirty = true;
        var blocker = Path.Combine(_root, "blocker");
        File.WriteAllText(blocker, "a file where the backup folder should go");
        var r = SaveService.Save(cfg, new SaveOptions { BackupRoot = Path.Combine(blocker, "sub") });
        Assert.False(r.Success);
        Assert.Contains("nothing was saved", r.Errors[0]);
    }

    // ---------- 11. espanso calls ----------

    [Fact]
    public void Espanso_is_started_through_the_real_cmd_exe_from_the_system_folder()
    {
        var psi = EspansoCli.StartInfo("status", windows: true, @"C:\Windows\system32");
        Assert.Equal(Path.Combine(@"C:\Windows\system32", "cmd.exe"), psi.FileName);
        Assert.Equal(@"C:\Windows\system32", psi.WorkingDirectory);
        Assert.Equal("1", psi.Environment["NoDefaultCurrentDirectoryInExePath"]);
        Assert.Equal("/d /c espanso status", psi.Arguments);
    }

    [Fact]
    public void Output_is_kept_when_a_child_holds_the_pipe_open()
    {
        if (OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("/bin/sh", "-c \"echo espanso is not running; (sleep 6) & exit 4\"") { UseShellExecute = false, CreateNoWindow = true };
        var sw = Stopwatch.StartNew();
        var r = EspansoCli.RunProcess(psi, 5000, capture: true, killTree: true);
        Assert.True(sw.ElapsedMilliseconds < 4500);
        Assert.Equal(4, r.ExitCode);
        Assert.Contains("not running", r.Output);
    }

    [Fact]
    public void A_timeout_stops_the_whole_tree_and_keeps_partial_output()
    {
        if (OperatingSystem.IsWindows()) return;
        var psi = new ProcessStartInfo("/bin/sh", "-c \"sleep 60 & echo $!; wait\"") { UseShellExecute = false, CreateNoWindow = true };
        var r = EspansoCli.RunProcess(psi, 1000, capture: true, killTree: true);
        Assert.Equal(-1, r.ExitCode);
        Assert.EndsWith("timed out", r.Output);
        var pid = int.Parse(r.Output.Split('\n')[0].Trim());
        Thread.Sleep(200);
        // Killed processes whose parent is gone can stay as zombies (state Z) until reaped; they no longer run.
        var stat = $"/proc/{pid}/stat";
        var alive = File.Exists(stat) && File.ReadAllText(stat).Split(')')[^1].Trim()[0] is not ('Z' or 'X');
        Assert.False(alive, "the grandchild was left running");
        Assert.Equal(EspansoState.Unknown, EspansoCli.Interpret(true, -1, r.Output).State);
    }

    // ---------- 12. files from another configuration ----------

    [Fact]
    public void Changes_to_a_file_of_another_configuration_are_refused()
    {
        var cfg = MakeConfig(("base.yml", "matches:\n  - trigger: \":a\"\n    replace: a\n"));
        var other = EspansoConfig.Load(Path.Combine(_root, "espanso"));
        var foreign = other.Files[0];
        Assert.Throws<ArgumentException>(() => cfg.NewSnippet(foreign, ""));
        Assert.Throws<ArgumentException>(() => cfg.AddGroup(foreign, "G"));
        Assert.Throws<ArgumentException>(() => cfg.Move(cfg.Files[0].Snippets[0], foreign, ""));
        Assert.Empty(foreign.NewGroups);
        Assert.Single(foreign.Snippets);
        Assert.NotNull(cfg.NewSnippet(cfg.Files[0], ""));
    }

    // ---------- 13. big libraries ----------

    [Fact]
    public void A_whole_word_change_on_ten_thousand_snippets_saves_quickly()
    {
        // 0.1.8 needed 6.7 s here (the save was quadratic). Timing on a busy PC is noisy, so the test passes when the
        // save is fast outright, or when 4x the snippets take clearly less than the 16x a quadratic save would need.
        long SaveWholeWord(int count)
        {
            var sb = new StringBuilder("matches:\n");
            for (var i = 0; i < count; i++)
            {
                if (i % 50 == 0) sb.Append($"  # --- Group {i / 50} ---\n");
                sb.Append($"  - trigger: \":t{i}\"\n    replace: |\n      Hello number {i}\n      second line with **bold** text\n\n");
            }
            var cfg = MakeConfig(("base.yml", sb.ToString()));
            Assert.Equal(count, cfg.AllSnippets.Count());
            cfg.SetWholeWord(cfg.AllSnippets.ToList(), true);
            var sw = Stopwatch.StartNew();
            var r = SaveService.Save(cfg, Options());
            sw.Stop();
            Assert.True(r.Success, string.Join(" ", r.Errors));
            Assert.All(cfg.AllSnippets, s => Assert.False(s.IsDirty));
            return Math.Max(1, sw.ElapsedMilliseconds);
        }

        var small = SaveWholeWord(2500);
        var big = SaveWholeWord(10000);
        Assert.True(big < 1500 || big < 8 * small + 300, $"10,000 snippets took {big} ms, 2,500 took {small} ms");
    }

    /// <summary>Adds a snippet to a parsed file the way the editor does, without a whole configuration.</summary>
    private sealed class EspansoConfigFree
    {
        public Snippet Add(MatchFile f, string trigger, string text, string group = "")
        {
            var s = new Snippet { File = f, Group = group, IsDirty = true };
            s.Triggers.Add(trigger);
            s.Body = new List<Run> { Run.Literal(text) };
            f.Snippets.Add(s);
            return s;
        }
    }
}
