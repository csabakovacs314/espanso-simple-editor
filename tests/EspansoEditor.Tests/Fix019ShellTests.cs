using System.Text;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Session;
using Xunit;

namespace EspansoEditor.Tests;

/// <summary>
/// 0.1.9 review, application shell: the session state behind the main window (selection, open editors, where new
/// snippets go, which editors refresh), settings, window placement and the error dialog limit.
/// </summary>
public sealed class Fix019ShellTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ese-shell-" + Guid.NewGuid().ToString("N"));

    public Fix019ShellTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp */ }
    }

    private const string TwoGroups =
        "matches:\n" +
        "  - trigger: \":a\"\n" +
        "    replace: \"a\"\n" +
        "  # --- Tickets ---\n" +
        "  - trigger: \"/ack\"\n" +
        "    replace: \"Thanks\"\n";

    private const string One = "matches:\n  - trigger: \":one\"\n    replace: \"one\"\n";

    private EspansoConfig MakeConfig(string name, params (string Rel, string Text)[] files)
    {
        var match = Path.Combine(_root, name, "match");
        Directory.CreateDirectory(match);
        foreach (var (rel, text) in files)
        {
            var path = Path.Combine(match, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        return EspansoConfig.Load(Path.Combine(_root, name));
    }

    private static MatchFile FileNamed(EspansoConfig cfg, string fileName) =>
        cfg.Files.Single(f => Path.GetFileName(f.FullPath) == fileName);

    // ---------- item 1: a new snippet after "Change folder" or a reload ----------

    [Fact]
    public void New_snippet_after_a_folder_change_lands_in_the_current_config()
    {
        var first = MakeConfig("first", ("base.yml", TwoGroups), ("work.yml", One));
        var second = MakeConfig("second", ("base.yml", One), ("other.yml", One));
        var session = new EditorSession();
        session.Start(first);
        session.SelectGroup(FileNamed(first, "work.yml"), "");
        session.Opened(first.AllSnippets.First(), EditorPlace.Tab);
        session.TabShown(first.AllSnippets.First());

        session.Start(second);

        Assert.Null(session.SelectedFile);
        Assert.Null(session.SelectedSnippet);
        Assert.Null(session.ActiveTab);
        Assert.Empty(session.OpenSnippets);
        var target = session.Target();
        Assert.NotNull(target);
        Assert.Contains(target.Value.File, second.Files);
        var s = second.NewSnippet(target.Value.File, target.Value.Group);
        Assert.Contains(s, second.AllSnippets);
        Assert.True(second.HasUnsavedChanges);
        Assert.False(first.HasUnsavedChanges);
    }

    [Fact]
    public void A_selection_left_over_from_another_folder_is_never_used()
    {
        var first = MakeConfig("first", ("work.yml", TwoGroups));
        var second = MakeConfig("second", ("base.yml", One), ("work.yml", One));
        var session = new EditorSession();
        session.Start(second);

        // Even if the window hands over a node of the old folder after the switch, the target stays in the new one.
        session.SelectSnippet(first.AllSnippets.Last());
        var target = session.Target();
        Assert.NotNull(target);
        Assert.Contains(target.Value.File, second.Files);
        Assert.Equal("base.yml", Path.GetFileName(target.Value.File.FullPath));
        Assert.Equal("", target.Value.Group);
    }

    [Fact]
    public void A_reload_of_the_same_folder_maps_the_old_selection_to_the_new_file_and_group()
    {
        var before = MakeConfig("cfg", ("base.yml", One), ("work.yml", TwoGroups));
        var after = EspansoConfig.Load(Path.Combine(_root, "cfg"));
        var session = new EditorSession();
        session.Start(after);
        session.SelectGroup(FileNamed(before, "work.yml"), "Tickets");

        var target = session.Target();
        Assert.NotNull(target);
        Assert.Same(FileNamed(after, "work.yml"), target.Value.File);
        Assert.Equal("Tickets", target.Value.Group);
    }

    [Fact]
    public void Clear_forgets_everything_and_gives_no_target()
    {
        var cfg = MakeConfig("cfg", ("base.yml", One));
        var session = new EditorSession();
        session.Start(cfg);
        session.SelectFile(cfg.Files[0]);
        session.Clear();
        Assert.Null(session.Config);
        Assert.Null(session.SelectedFile);
        Assert.Null(session.Target());
        Assert.False(session.HasUnsavedChanges);
    }

    [Fact]
    public void Target_follows_the_selected_snippet_then_file_then_open_tab()
    {
        var cfg = MakeConfig("cfg", ("base.yml", One), ("work.yml", TwoGroups));
        var work = FileNamed(cfg, "work.yml");
        var ack = work.Snippets.Single(s => s.Triggers.Contains("/ack"));
        var session = new EditorSession();
        session.Start(cfg);

        session.SelectSnippet(ack);
        Assert.Equal(new TargetLocation(work, "Tickets"), session.Target());

        session.SelectFile(work);
        Assert.Equal(new TargetLocation(work, ""), session.Target());

        session.ClearSelection();
        session.Opened(ack, EditorPlace.Tab);
        session.TabShown(ack);
        Assert.Equal(new TargetLocation(work, "Tickets"), session.Target());

        session.Closed(ack);
        Assert.Equal("base.yml", Path.GetFileName(session.Target()!.Value.File.FullPath));
    }

    [Fact]
    public void Read_only_selection_falls_back_to_an_editable_file_espanso_loads()
    {
        var cfg = MakeConfig("cfg", ("_private.yml", One), ("aaa.yml", One), ("packages/pkg/package.yml", One));
        var package = cfg.Files.Single(f => f.IsPackage);
        Assert.True(package.IsReadOnly);
        var session = new EditorSession();
        session.Start(cfg);
        session.SelectFile(package);

        var target = session.Target();
        Assert.NotNull(target);
        Assert.Equal("aaa.yml", Path.GetFileName(target.Value.File.FullPath)); // not the _ file, not the package
    }

    [Fact]
    public void A_group_that_does_not_exist_in_the_file_becomes_no_group()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups));
        var session = new EditorSession();
        session.Start(cfg);
        session.SelectGroup(cfg.Files[0], "Gone");
        Assert.Equal("", session.Target()!.Value.Group);
    }

    [Fact]
    public void No_editable_file_gives_no_target()
    {
        var cfg = MakeConfig("cfg", ("packages/pkg/package.yml", One));
        var session = new EditorSession();
        session.Start(cfg);
        Assert.Null(session.Target());
    }

    // ---------- open set, dirty state, refreshes (items 4, 5) ----------

    [Fact]
    public void Open_set_tracks_tabs_and_windows()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups));
        var (a, b) = (cfg.AllSnippets.First(), cfg.AllSnippets.Last());
        var session = new EditorSession();
        session.Start(cfg);

        session.Opened(a, EditorPlace.Tab);
        session.Opened(b, EditorPlace.Tab);
        Assert.Equal(new[] { a, b }, session.OpenSnippets);
        Assert.False(session.TabShown(a));
        Assert.Equal(a, session.ActiveTab);

        session.Opened(a, EditorPlace.Window); // popped out
        Assert.Equal(EditorPlace.Window, session.PlaceOf(a));
        Assert.Null(session.ActiveTab);

        session.Closed(a);
        Assert.False(session.IsOpen(a));
        Assert.Null(session.PlaceOf(a));
        Assert.Single(session.OpenSnippets);
    }

    [Fact]
    public void A_change_refreshes_visible_editors_now_and_hidden_tabs_when_shown()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups), ("work.yml", One));
        var snippets = cfg.AllSnippets.ToList();
        var (typing, hiddenTab, window) = (snippets[0], snippets[1], snippets[2]);
        var session = new EditorSession();
        session.Start(cfg);
        session.Opened(hiddenTab, EditorPlace.Tab);
        session.Opened(typing, EditorPlace.Tab);
        session.TabShown(typing);
        session.Opened(window, EditorPlace.Window);

        // Many keystrokes, one flush.
        for (var i = 0; i < 50; i++) session.NoteChanged(typing);
        Assert.True(session.HasPendingRefresh);
        var r = session.FlushChanges();

        Assert.Equal(new[] { typing }, r.Changed);
        Assert.Equal(new[] { window }, r.RefreshNow); // the typing editor refreshes itself; the hidden tab waits
        Assert.True(session.IsStale(hiddenTab));
        Assert.False(session.HasPendingRefresh);

        Assert.True(session.TabShown(hiddenTab)); // shown: refresh now
        Assert.False(session.TabShown(hiddenTab)); // and only once
        Assert.Same(ChangeRefresh.None, session.FlushChanges());
    }

    [Fact]
    public void Changes_to_two_snippets_refresh_both_visible_editors()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups));
        var (a, b) = (cfg.AllSnippets.First(), cfg.AllSnippets.Last());
        var session = new EditorSession();
        session.Start(cfg);
        session.Opened(a, EditorPlace.Window);
        session.Opened(b, EditorPlace.Window);
        session.NoteChanged(a);
        session.NoteChanged(b);
        Assert.Equal(2, session.FlushChanges().RefreshNow.Count);
    }

    [Fact]
    public void Clash_warnings_are_computed_once_per_flush()
    {
        var cfg = MakeConfig("cfg", ("base.yml",
            "matches:\n  - trigger: \"/jira\"\n    replace: \"a\"\n  - trigger: \"/jirauao\"\n    replace: \"b\"\n  - trigger: \":x\"\n    replace: \"x\"\n"));
        var session = new EditorSession();
        session.Start(cfg);
        session.NoteChanged(cfg.AllSnippets.First());
        var r = session.FlushChanges();
        Assert.Equal(2, r.Warned.Count);
        Assert.DoesNotContain(cfg.AllSnippets.Single(s => s.Triggers.Contains(":x")), r.Warned);
    }

    [Fact]
    public void Pending_count_includes_new_and_deleted_snippets()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups));
        var session = new EditorSession();
        session.Start(cfg);
        Assert.Equal(0, session.PendingCount);
        Assert.False(session.HasUnsavedChanges);

        cfg.NewSnippet(cfg.Files[0], "");
        cfg.Delete(cfg.AllSnippets.First());
        Assert.Equal(2, session.PendingCount);
        Assert.True(session.HasUnsavedChanges);
    }

    [Fact]
    public void A_deleted_snippet_is_no_longer_owned()
    {
        var cfg = MakeConfig("cfg", ("base.yml", TwoGroups));
        var s = cfg.AllSnippets.First();
        var session = new EditorSession();
        session.Start(cfg);
        Assert.True(session.Owns(s));
        cfg.Delete(s);
        Assert.False(session.Owns(s));
    }

    // ---------- settings (item 11) ----------

    [Fact]
    public void Missing_settings_give_the_defaults()
    {
        var dir = Path.Combine(_root, "nothing-here");
        var s = AppSettings.Load(dir);
        Assert.Null(s.LastFolder);
        Assert.True(s.AutoOpen);
        Assert.Equal(WholeWord.Needed, s.WholeWordMode);
        Assert.Null(s.MainWindow);
        Assert.Equal(dir, s.DataDir);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("{\"AutoOpen\": \"yes please\"}")]
    [InlineData("null")]
    public void Corrupt_settings_give_the_defaults(string content)
    {
        File.WriteAllText(AppSettings.PathIn(_root), content);
        var s = AppSettings.Load(_root);
        Assert.Null(s.LastFolder);
        Assert.True(s.AutoOpen);
        Assert.Equal(WholeWord.Needed, s.WholeWordMode);
    }

    [Fact]
    public void Unknown_whole_word_mode_and_impossible_window_size_are_ignored()
    {
        File.WriteAllText(AppSettings.PathIn(_root),
            "{\"WholeWordMode\": \" ALWAYS \", \"MainWindow\": {\"Left\": 0, \"Top\": 0, \"Width\": -5, \"Height\": 1e308}}");
        var s = AppSettings.Load(_root);
        Assert.Equal(WholeWord.Always, s.WholeWordMode);
        Assert.Null(s.MainWindow);

        File.WriteAllText(AppSettings.PathIn(_root), "{\"WholeWordMode\": \"sometimes\"}");
        Assert.Equal(WholeWord.Needed, AppSettings.Load(_root).WholeWordMode);
    }

    [Fact]
    public void Settings_round_trip_into_a_new_folder()
    {
        var dir = Path.Combine(_root, "a", "b");
        var s = AppSettings.Load(dir);
        s.LastFolder = @"C:\Users\x\AppData\Roaming\espanso";
        s.AutoOpen = false;
        s.WholeWordMode = WholeWord.Never;
        s.MainWindow = new SavedPlacement { Left = -1500, Top = 40, Width = 1200, Height = 800, Maximized = true };
        Assert.True(s.Save());
        Assert.False(File.Exists(AppSettings.PathIn(dir) + ".tmp"));

        var back = AppSettings.Load(dir);
        Assert.Equal(s.LastFolder, back.LastFolder);
        Assert.False(back.AutoOpen);
        Assert.Equal(WholeWord.Never, back.WholeWordMode);
        Assert.NotNull(back.MainWindow);
        Assert.Equal(-1500, back.MainWindow!.Left);
        Assert.True(back.MainWindow.Maximized);
        Assert.DoesNotContain("DataDir", File.ReadAllText(AppSettings.PathIn(dir)));
    }

    [Fact]
    public void Saving_where_it_cannot_write_reports_false_instead_of_throwing()
    {
        var blocker = Path.Combine(_root, "a-file");
        File.WriteAllText(blocker, "x");
        var s = AppSettings.Load(Path.Combine(blocker, "sub")); // a folder below a file cannot exist
        Assert.False(s.Save());
    }

    // ---------- window placement (item 3) ----------

    private static readonly Box Laptop = new(0, 0, 1280, 672); // 1280x720 minus the taskbar

    [Fact]
    public void A_window_larger_than_the_screen_is_shrunk_with_its_minimum_size()
    {
        var f = WindowPlacement.Place(null, 1360, 880, 960, 620, [Laptop], Laptop);
        Assert.Equal(1280, f.Bounds.Width);
        Assert.Equal(672, f.Bounds.Height);
        Assert.Equal(0, f.Bounds.Left);
        Assert.Equal(0, f.Bounds.Top); // the title bar is on screen
        Assert.Equal(960, f.MinWidth);
        Assert.Equal(620, f.MinHeight);

        var tiny = new Box(0, 0, 800, 560);
        f = WindowPlacement.Place(null, 1360, 880, 960, 620, [tiny], tiny);
        Assert.Equal(800, f.MinWidth);
        Assert.Equal(560, f.MinHeight);
        Assert.Equal(new Box(0, 0, 800, 560), f.Bounds);
    }

    [Fact]
    public void A_saved_position_on_a_monitor_that_is_gone_opens_centred_on_the_main_screen()
    {
        var big = new Box(0, 0, 1920, 1040);
        var saved = new Box(2200, 100, 1200, 800); // was on a second monitor to the right
        var f = WindowPlacement.Place(saved, 1360, 880, 960, 620, [big], big);
        Assert.Equal(new Box(280, 80, 1360, 880), f.Bounds);
    }

    [Fact]
    public void A_saved_position_on_a_second_monitor_is_kept_and_kept_inside_it()
    {
        var main = new Box(0, 0, 1920, 1040);
        var left = new Box(-1280, 0, 1280, 984);
        var f = WindowPlacement.Place(new Box(-1250, 30, 1200, 800), 1360, 880, 960, 620, [main, left], main);
        Assert.Equal(new Box(-1250, 30, 1200, 800), f.Bounds);

        // Hanging off the bottom and the left: moved fully onto that monitor.
        f = WindowPlacement.Place(new Box(-1400, 500, 1200, 800), 1360, 880, 960, 620, [main, left], main);
        Assert.Equal(new Box(-1280, 184, 1200, 800), f.Bounds);
    }

    [Fact]
    public void A_title_bar_above_the_screen_is_not_visible()
    {
        var main = new Box(0, 0, 1920, 1040);
        Assert.Null(WindowPlacement.AreaShowingTitleBar(new Box(100, -200, 1200, 800), [main]));
        Assert.Null(WindowPlacement.AreaShowingTitleBar(new Box(1880, 100, 1200, 800), [main])); // only 40 wide on screen
        Assert.Equal(main, WindowPlacement.AreaShowingTitleBar(new Box(1700, 100, 1200, 800), [main]));
    }

    [Fact]
    public void A_too_tall_centred_window_is_pulled_down_so_its_title_bar_shows()
    {
        // A pop-out window 840 high centred on a 1366x768 laptop starts with its top above the screen.
        var laptop = new Box(0, 0, 1366, 728);
        var wanted = new Box(243, -56, 880, 840);
        var area = WindowPlacement.AreaWithMostOf(wanted, [laptop]);
        Assert.Equal(laptop, area);
        var f = WindowPlacement.FitInto(wanted, area!.Value, 640, 520);
        Assert.Equal(new Box(243, 0, 880, 728), f.Bounds);
        Assert.Null(WindowPlacement.AreaWithMostOf(new Box(5000, 5000, 100, 100), [laptop]));
    }

    // ---------- error dialogs (item 7) ----------

    [Fact]
    public void Error_dialogs_never_stack_and_stop_after_a_few()
    {
        var p = new ErrorDialogPolicy { MinGap = TimeSpan.FromSeconds(4), MaxDialogs = 3, QuietAfterDecline = TimeSpan.FromMinutes(2) };
        var t = new DateTime(2026, 12, 2, 10, 0, 0);

        Assert.Equal(ErrorResponse.ShowDialog, p.Next(t));
        Assert.Equal(ErrorResponse.LogOnly, p.Next(t.AddSeconds(1))); // a dialog is open
        p.Closed(t.AddSeconds(2));
        Assert.Equal(ErrorResponse.LogOnly, p.Next(t.AddSeconds(3))); // too soon after it

        Assert.Equal(ErrorResponse.ShowDialog, p.Next(t.AddSeconds(10)));
        p.Closed(t.AddSeconds(11));
        Assert.Equal(ErrorResponse.ShowDialog, p.Next(t.AddSeconds(20)));
        p.Closed(t.AddSeconds(21));
        Assert.Equal(ErrorResponse.OfferClose, p.Next(t.AddSeconds(30)));
        p.Closed(t.AddSeconds(31), keptOpen: true);

        Assert.Equal(ErrorResponse.LogOnly, p.Next(t.AddSeconds(60))); // quiet after "keep it open"
        Assert.Equal(ErrorResponse.ShowDialog, p.Next(t.AddMinutes(3)));
    }

    [Fact]
    public void Errors_far_apart_never_lead_to_the_offer_to_close()
    {
        var p = new ErrorDialogPolicy();
        var t = new DateTime(2026, 12, 2, 10, 0, 0);
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(ErrorResponse.ShowDialog, p.Next(t));
            p.Closed(t);
            t = t.AddMinutes(5);
        }
    }
}
