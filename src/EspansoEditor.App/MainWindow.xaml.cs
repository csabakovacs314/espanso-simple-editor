using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Ellipse = System.Windows.Shapes.Ellipse;
using Path = System.IO.Path;
using System.Windows.Threading;
using EspansoEditor.Core.Espanso;
using EspansoEditor.Core.Model;
using EspansoEditor.Core.Saving;
using EspansoEditor.Core.Session;

namespace EspansoEditor.App;

public partial class MainWindow : Window, IEditorHost
{
    private enum Kind { Ok, Info, Warn, Error }

    private const double DefaultWidth = 1360, DefaultHeight = 880, DefaultMinWidth = 960, DefaultMinHeight = 620;
    private const string ShutdownReason = "Espanso Simple Editor: unsaved changes";

    // Segoe Fluent Icons
    private const string IconOk = "", IconWarn = "", IconError = "", IconInfo = "", IconClose = "";

    /// <summary>Open set, selection, where new snippets go and which editors need a refresh. Plain C#, unit tested.</summary>
    private readonly EditorSession _session = new();
    private readonly Dictionary<Snippet, TabItem> _tabs = new();
    private readonly Dictionary<Snippet, SnippetWindow> _windows = new();
    private readonly Dictionary<Snippet, SnippetNode> _nodes = new();
    private readonly HashSet<string> _collapsed = new();
    private readonly ObservableCollection<TreeNode> _roots = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(7) };

    /// <summary>Typing changes are gathered for this long, then the clash check and other editors' checks run once.</summary>
    private readonly DispatcherTimer _changeTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    /// <summary>The busy overlay only appears when loading or saving takes longer than a blink.</summary>
    private readonly DispatcherTimer _busyTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private readonly AppSettings _settings;
    private string? _detected;
    private bool _building;
    private int _busy;
    private IInputElement? _focusBeforeBusy;
    private TreeViewItem? _pressedItem;
    private bool _closeConfirmed;
    private bool _closePromptOpen;
    private bool _sessionEndPromptOpen;

    public MainWindow()
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        _settings = AppSettings.Load(App.DataDir);
        SourceInitialized += (_, _) => PlaceOnScreen();
        Library.ItemsSource = _roots;
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            Toast.Visibility = Visibility.Collapsed;
        };
        _changeTimer.Tick += (_, _) => FlushChanges();
        _busyTimer.Tick += (_, _) =>
        {
            _busyTimer.Stop();
            if (_busy > 0) BusyOverlay.Visibility = Visibility.Visible;
        };
        TreeNode.ExpansionChanged += node =>
        {
            if (_building) return;
            if (node.IsExpanded) _collapsed.Remove(node.Key);
            else _collapsed.Add(node.Key);
        };
        if (Application.Current != null)
        {
            Application.Current.SessionEnding += OnSessionEnding;
            Closed += (_, _) => Application.Current.SessionEnding -= OnSessionEnding;
        }
    }

    public EspansoConfig Config => _session.Config ?? throw new InvalidOperationException("No Espanso configuration is loaded.");

    private Snippet? ActiveSnippet => (Tabs.SelectedItem as TabItem)?.Tag as Snippet;

    private bool IsBusy => _busy > 0;

    /// <summary>A save is running. Closing must wait for it; a load only reads, so closing during one is safe.</summary>
    private int _saving;

    // ---------- window size and position ----------

    /// <summary>
    /// Before the window shows: back where it was last time when that spot is still on a screen, else centred on the
    /// main screen; never larger than the screen (also the minimum size), and fully on it.
    /// </summary>
    private void PlaceOnScreen()
    {
        try
        {
            var saved = _settings.MainWindow;
            var fitted = WindowPlacement.Place(saved?.ToBox(), DefaultWidth, DefaultHeight, DefaultMinWidth, DefaultMinHeight,
                NativeMethods.WorkAreas(this), NativeMethods.PrimaryWorkArea());
            ApplyFitted(fitted);
            if (saved?.Maximized == true) WindowState = WindowState.Maximized;
        }
        catch (Exception ex)
        {
            App.WriteErrorLog("Could not place the window", ex);
            try
            {
                ApplyFitted(WindowPlacement.Centered(DefaultWidth, DefaultHeight, NativeMethods.PrimaryWorkArea(), DefaultMinWidth, DefaultMinHeight));
            }
            catch
            {
                // Windows picks a place.
            }
        }
    }

    private void ApplyFitted(WindowPlacement.Fitted fitted)
    {
        MinWidth = fitted.MinWidth;
        MinHeight = fitted.MinHeight;
        Width = fitted.Bounds.Width;
        Height = fitted.Bounds.Height;
        Left = fitted.Bounds.Left;
        Top = fitted.Bounds.Top;
    }

    /// <summary>Remembers the normal (not maximized) position and size, and whether the window was maximized.</summary>
    private void RememberPlacement()
    {
        try
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (r.IsEmpty || r.Width < 100 || r.Height < 100) return;
            _settings.MainWindow = new SavedPlacement
            {
                Left = r.Left,
                Top = r.Top,
                Width = r.Width,
                Height = r.Height,
                Maximized = WindowState == WindowState.Maximized,
            };
            _settings.Save();
        }
        catch
        {
            // Only a convenience.
        }
    }

    // ---------- start-up and loading ----------

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        AutoOpenBox.IsChecked = _settings.AutoOpen;
        if (!string.IsNullOrEmpty(_settings.LastFolder)) OtherPathBox.Text = _settings.LastFolder;

        if (_settings.AutoOpen && !string.IsNullOrEmpty(_settings.LastFolder) && Directory.Exists(_settings.LastFolder))
        {
            if (await TryLoadAsync(_settings.LastFolder)) return;
        }
        ShowLoadView();
        await DetectAsync();
    }

    private async Task DetectAsync()
    {
        AutoPathText.Text = "Looking for Espanso…";
        AutoHowText.Text = "";
        var located = await Task.Run(EspansoCli.Locate);
        _detected = located.Folder;
        if (_detected != null)
        {
            AutoRadio.IsEnabled = true;
            AutoPathText.Text = _detected;
            var match = Path.Combine(_detected, "match");
            var files = await Task.Run(() =>
            {
                try
                {
                    return Directory.Exists(match) ? Directory.EnumerateFiles(match, "*.y*ml", SearchOption.AllDirectories).Count() : 0;
                }
                catch
                {
                    return 0; // Only used for the label.
                }
            });
            AutoHowText.Text = $"{Capitalise(located.How)} · {files} snippet file(s)";
            if (!string.IsNullOrEmpty(_settings.LastFolder) && !SamePath(_settings.LastFolder, _detected))
                OtherRadio.IsChecked = true;
            else
                AutoRadio.IsChecked = true;
        }
        else
        {
            AutoRadio.IsEnabled = false;
            OtherRadio.IsChecked = true;
            AutoPathText.Text = "Not found on this computer";
            AutoHowText.Text = "The espanso command did not answer and there is no config folder in the usual places. Choose the folder below.";
        }
    }

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private void ShowLoadView()
    {
        EditorView.Visibility = Visibility.Collapsed;
        LoadView.Visibility = Visibility.Visible;
        Toast.Visibility = Visibility.Collapsed;
        Title = "Espanso Simple Editor";
    }

    private void ShowLoadError(string message)
    {
        LoadErrorText.Text = message;
        LoadErrorText.Visibility = Visibility.Visible;
    }

    private async void Load_Click(object sender, RoutedEventArgs e)
    {
        var folder = AutoRadio.IsChecked == true ? _detected : OtherPathBox.Text.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(folder))
        {
            ShowLoadError("Choose a folder first.");
            return;
        }
        await TryLoadAsync(folder);
    }

    /// <summary>
    /// Reads a configuration in the background. The current one (if any) stays open until the new one has loaded
    /// and its unsaved changes are saved or knowingly dropped; a failed load never closes it.
    /// </summary>
    /// <param name="dropConfirmed">The user already agreed to drop the unsaved changes (the "reload from disk" answer).</param>
    private async Task<bool> TryLoadAsync(string folder, bool dropConfirmed = false)
    {
        if (IsBusy) return false;
        var hadSession = _session.Config != null && EditorView.Visibility == Visibility.Visible;
        EspansoConfig cfg;
        try
        {
            cfg = await RunBusyAsync("Loading snippets…", () => EspansoConfig.Load(folder));
        }
        catch (Exception ex)
        {
            if (hadSession)
            {
                ShowToast(Kind.Error, "Could not load the folder", $"{ex.Message} The snippets you had open are still here, unchanged.");
            }
            else
            {
                ShowLoadView();
                ShowLoadError(ex.Message);
            }
            return false;
        }

        if (_session.Config != null && !dropConfirmed && !await ConfirmUnsavedAsync()) return false;

        CloseAllEditors();
        _session.Start(cfg); // also forgets the selection and open set of the previous folder
        _settings.LastFolder = folder;
        _settings.AutoOpen = AutoOpenBox.IsChecked == true;
        _settings.Save();

        LoadErrorText.Visibility = Visibility.Collapsed;
        LoadView.Visibility = Visibility.Collapsed;
        EditorView.Visibility = Visibility.Visible;

        _collapsed.Clear();
        foreach (var f in cfg.Files.Where(f => f.IsPackage)) _collapsed.Add("F|" + f.FullPath);
        SearchBox.Text = "";
        RebuildTree();
        UpdateStatus();
        _ = RefreshEspansoStatusAsync();

        var count = cfg.AllSnippets.Count();
        var unreadable = cfg.Files.Count(f => f.LoadError != null);
        var advanced = cfg.AllSnippets.Count(s => s.IsAdvanced);
        var note = unreadable > 0
            ? $" {unreadable} file(s) could not be read and are shown read-only."
            : advanced > 0 ? $" {advanced} snippet(s) use features this editor keeps read-only." : " Click one on the left to edit it.";
        ShowToast(unreadable > 0 ? Kind.Warn : Kind.Ok, $"Loaded {count} snippets", $"From {cfg.Files.Count} file(s) in {cfg.MatchDir}.{note}");
        return true;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Pick the Espanso folder (the one that contains 'match')",
        };
        var start = OtherPathBox.Text.Trim().Trim('"');
        if (Directory.Exists(start)) dlg.InitialDirectory = start;
        if (dlg.ShowDialog(this) == true)
        {
            OtherPathBox.Text = dlg.FolderName;
            OtherRadio.IsChecked = true;
        }
    }

    private void OtherPathBox_GotFocus(object sender, RoutedEventArgs e) => OtherRadio.IsChecked = true;

    private async void ChangeFolder_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy || !await ConfirmUnsavedAsync()) return;
        CloseAllEditors();
        _session.Clear(); // the selection must not point into the folder that is gone
        _roots.Clear();
        _nodes.Clear();
        ShowLoadView();
        await DetectAsync();
    }

    /// <summary>
    /// True when it is fine to drop the current state: nothing unsaved, the user saved it, or the user said to drop it.
    /// Pushes what is still being typed into the snippets first.
    /// </summary>
    private async Task<bool> ConfirmUnsavedAsync(string? why = null)
    {
        CommitAllEditors();
        if (!_session.HasUnsavedChanges) return true;
        var r = MessageBox.Show(this,
            (why ?? "") + "You have unsaved changes. Save them first?\n\n"
            + "Yes: save, then continue.\nNo: continue and drop the changes.\nCancel: go back to the editor.",
            "Unsaved changes", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (r == MessageBoxResult.Cancel) return false;
        if (r == MessageBoxResult.Yes)
        {
            await SaveAllAsync();
            return !_session.HasUnsavedChanges;
        }
        return true;
    }

    // ---------- busy: loading and saving in the background ----------

    /// <summary>Runs work off the UI thread with the windows disabled and, after a moment, a busy message.</summary>
    private async Task<T> RunBusyAsync<T>(string message, Func<T> work)
    {
        if (_busy++ == 0)
        {
            _focusBeforeBusy = Keyboard.FocusedElement;
            BusyText.Text = message;
            LoadView.IsEnabled = false;
            EditorView.IsEnabled = false;
            Toast.IsEnabled = false;
            foreach (var w in _windows.Values) w.IsEnabled = false;
            Mouse.OverrideCursor = Cursors.Wait;
            _busyTimer.Start();
        }
        else
        {
            BusyText.Text = message;
        }
        try
        {
            return await Task.Run(work);
        }
        finally
        {
            if (--_busy == 0)
            {
                _busyTimer.Stop();
                BusyOverlay.Visibility = Visibility.Collapsed;
                LoadView.IsEnabled = true;
                EditorView.IsEnabled = true;
                Toast.IsEnabled = true;
                foreach (var w in _windows.Values) w.IsEnabled = true;
                Mouse.OverrideCursor = null;
                if (_focusBeforeBusy is UIElement { IsVisible: true } el) el.Focus();
                _focusBeforeBusy = null;
            }
        }
    }

    // ---------- library tree ----------

    private void RebuildTree()
    {
        if (_session.Config is not { } cfg) return;
        var q = SearchBox.Text.Trim();
        var keep = ActiveSnippet; // only ever re-select an open tab, so a closed one cannot come back
        var warned = EditorSession.WarnedSnippets(cfg.AllSnippets);

        _building = true;
        try
        {
            _roots.Clear();
            _nodes.Clear();
            foreach (var file in cfg.Files)
            {
                var fn = new FileNode(file);
                var any = false;
                foreach (var g in new[] { "" }.Concat(file.GroupNames).Distinct())
                {
                    var items = file.Snippets.Where(s => s.Group == g && Matches(s, q)).ToList();
                    IList<TreeNode> target = fn.Children;
                    if (g.Length > 0)
                    {
                        if (items.Count == 0 && q.Length > 0) continue;
                        var gn = new GroupNode(file, g);
                        gn.IsExpanded = q.Length > 0 || !_collapsed.Contains(gn.Key);
                        fn.Children.Add(gn);
                        target = gn.Children;
                    }
                    foreach (var s in items)
                    {
                        var sn = new SnippetNode(s) { HasWarning = warned.Contains(s) };
                        _nodes[s] = sn;
                        target.Add(sn);
                        any = true;
                    }
                }
                if (q.Length > 0 && !any) continue;
                fn.IsExpanded = q.Length > 0 || !_collapsed.Contains(fn.Key);
                _roots.Add(fn);
            }

            if (keep != null && _nodes.TryGetValue(keep, out var node))
            {
                node.IsSelected = true;
                _session.SelectSnippet(keep);
            }
        }
        finally
        {
            _building = false;
        }
    }

    private static bool Matches(Snippet s, string q)
    {
        if (q.Length == 0) return true;
        bool Has(string? text) => text != null && text.Contains(q, StringComparison.OrdinalIgnoreCase);
        return Has(s.Label) || s.Triggers.Any(Has) || Has(BodyText.LiteralText(s.Body));
    }

    /// <summary>Selecting (also with the arrow keys) only selects. Opening is a click or Enter.</summary>
    private void Library_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_building) return;
        switch (e.NewValue)
        {
            case FileNode f:
                _session.SelectFile(f.File);
                break;
            case GroupNode g:
                _session.SelectGroup(g.File, g.Group);
                break;
            case SnippetNode sn:
                _session.SelectSnippet(sn.Snippet);
                break;
            // null: the tree was rebuilt; keep the last selection as the place for new snippets.
        }
    }

    private void Library_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) => _pressedItem = ItemUnder(e.OriginalSource);

    /// <summary>A click on a snippet opens it, also when it is already selected (for example after its tab was closed).</summary>
    private void Library_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var item = ItemUnder(e.OriginalSource);
        var pressed = _pressedItem;
        _pressedItem = null;
        if (item == null || !ReferenceEquals(item, pressed) || IsBusy) return;
        if (item.DataContext is SnippetNode sn) OpenSnippet(sn.Snippet);
    }

    private void Library_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || IsBusy) return;
        if (Library.SelectedItem is SnippetNode sn)
        {
            OpenSnippet(sn.Snippet, focusEditor: true);
            e.Handled = true;
        }
    }

    /// <summary>The innermost tree item under a mouse event's source, or null (scroll bar, empty space).</summary>
    private static TreeViewItem? ItemUnder(object? source)
    {
        var d = source as DependencyObject;
        while (d != null && d is not TreeView)
        {
            if (d is TreeViewItem item) return item;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void Search_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildTree();
    }

    // ---------- tabs and windows ----------

    private void OpenSnippet(Snippet s, bool focusEditor = false)
    {
        if (!_session.Owns(s)) return; // left over from a folder loaded before
        if (_windows.TryGetValue(s, out var w))
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return;
        }
        if (!_tabs.TryGetValue(s, out var tab))
        {
            tab = new TabItem { Content = new SnippetEditor(s, this), Tag = s };
            UpdateHeader(s, tab);
            _tabs[s] = tab;
            _session.Opened(s, EditorPlace.Tab);
            Tabs.Items.Add(tab);
        }
        Tabs.SelectedItem = tab;
        EmptyHint.Visibility = Visibility.Collapsed;
        if (focusEditor && tab.Content is SnippetEditor editor)
            Dispatcher.BeginInvoke(editor.FocusTrigger, DispatcherPriority.Input);
    }

    /// <summary>Rebuilds a tab header only when what it shows (name, unsaved dot) changed, not on every keystroke.</summary>
    private void UpdateHeader(Snippet s, TabItem tab)
    {
        var dirty = EditorSession.IsDirty(s);
        var key = (dirty ? "*" : "") + s.DisplayName;
        if (tab.Header is FrameworkElement { Tag: string old } && old == key) return;
        tab.Header = MakeHeader(s, dirty, key);
        AutomationProperties.SetName(tab, s.DisplayName + (dirty ? ", unsaved changes" : ""));
    }

    private StackPanel MakeHeader(Snippet s, bool dirty, string key)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Tag = key };
        panel.Children.Add(new TextBlock
        {
            Text = s.DisplayName,
            MaxWidth = 220,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (dirty)
            panel.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = (Brush)FindResource("InkBrush"), Margin = new Thickness(6, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var close = new Button
        {
            Content = new TextBlock { Text = IconClose, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9 },
            Style = (Style)FindResource("QuietButton"),
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Close (Ctrl+W)",
        };
        AutomationProperties.SetName(close, "Close " + s.DisplayName);
        close.Click += (_, _) => CloseTab(s);
        panel.Children.Add(close);
        return panel;
    }

    private void CloseTab(Snippet s)
    {
        if (!_tabs.Remove(s, out var tab)) return;
        if (tab.Content is SnippetEditor editor) Commit(editor);
        _session.Closed(s);
        Tabs.Items.Remove(tab);
        EmptyHint.Visibility = Tabs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private void CloseAllEditors()
    {
        CommitAllEditors();
        foreach (var s in _tabs.Keys.ToList()) CloseTab(s);
        foreach (var w in _windows.Values.ToList()) w.Close();
        _windows.Clear();
        _changeTimer.Stop();
    }

    private IEnumerable<SnippetEditor> AllEditors() =>
        _tabs.Values.Select(t => t.Content).OfType<SnippetEditor>().Concat(_windows.Values.Select(w => w.Editor));

    private SnippetEditor? EditorFor(Snippet s) =>
        _tabs.TryGetValue(s, out var tab) ? tab.Content as SnippetEditor
        : _windows.TryGetValue(s, out var w) ? w.Editor
        : null;

    /// <summary>
    /// Pushes text still being typed (and a trigger typed but not confirmed) from every open editor into the
    /// snippets. Called before saving, closing, loading another folder and every unsaved-changes check.
    /// </summary>
    private void CommitAllEditors()
    {
        foreach (var editor in AllEditors().ToList()) Commit(editor);
        FlushChanges();
    }

    private static void Commit(SnippetEditor editor)
    {
        try
        {
            editor.CommitPending();
        }
        catch (Exception ex)
        {
            App.WriteErrorLog("Could not take over what was typed in an editor", ex);
        }
    }

    private void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // SelectionChanged also bubbles up from combo boxes inside the editors.
        if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
        var active = ActiveSnippet;
        if (_session.TabShown(active) && active != null) EditorFor(active)?.RefreshChecks();
        if (active != null && _nodes.TryGetValue(active, out var node))
        {
            _building = true;
            try
            {
                node.IsSelected = true;
            }
            finally
            {
                _building = false;
            }
            _session.SelectSnippet(active);
        }
    }

    // ---------- IEditorHost ----------

    /// <summary>
    /// Called by an editor when its snippet changed. Only the cheap part runs now (this tab's header, this tree
    /// item); the clash check and the other editors' checks run once, 200 ms after the typing stops.
    /// </summary>
    public void SnippetChanged(Snippet s)
    {
        if (_tabs.TryGetValue(s, out var tab)) UpdateHeader(s, tab);
        if (_windows.TryGetValue(s, out var w)) w.UpdateTitle();
        if (_nodes.TryGetValue(s, out var node)) node.Refresh();
        _session.NoteChanged(s);
        _changeTimer.Stop();
        _changeTimer.Start();
    }

    /// <summary>Runs the debounced work: one clash check, then the visible editors re-check; hidden tabs do it when shown.</summary>
    private void FlushChanges()
    {
        _changeTimer.Stop();
        if (IsBusy)
        {
            // A save is reading the snippets in the background: check again when it is done.
            _changeTimer.Start();
            return;
        }
        var r = _session.FlushChanges();
        foreach (var s in r.RefreshNow) EditorFor(s)?.RefreshChecks();
        if (r.Changed.Count > 0)
        {
            foreach (var node in _nodes.Values)
            {
                var warn = r.Warned.Contains(node.Snippet);
                if (warn == node.HasWarning) continue;
                node.HasWarning = warn;
                node.Refresh();
            }
        }
        UpdateStatus();
    }

    public void TriggersChanged(Snippet s)
    {
        if (_session.Config is not { } cfg || _settings.WholeWordMode != WholeWord.Needed) return;
        var fix = Core.Validation.TriggerClashes.FixableBlockersFor(s, cfg.AllSnippets);
        if (fix.Count == 0) return;
        cfg.SetWholeWord(fix, true);
        AfterBulkChange();
        var names = string.Join(", ", fix.Select(f => f.DisplayName));
        ShowToast(Kind.Info, "Whole word switched on: " + names,
            "Its trigger would have fired before a longer one could be typed. Press Ctrl+S to save, or untick it in the snippet.");
    }

    public void MoveSnippet(Snippet s, MatchFile file, string group)
    {
        try
        {
            Config.Move(s, file, group);
        }
        catch (Exception ex)
        {
            ShowToast(Kind.Error, "Could not move the snippet", ex.Message);
            return;
        }
        RebuildTree();
        SnippetChanged(s);
    }

    public void PopOut(Snippet s)
    {
        if (!_session.Owns(s) || IsBusy) return;
        CloseTab(s);
        var w = new SnippetWindow(s, this);
        _windows[s] = w;
        _session.Opened(s, EditorPlace.Window);
        w.Closing += (_, e) =>
        {
            if (IsBusy && !_closeConfirmed)
            {
                e.Cancel = true; // a save is reading this snippet right now
                return;
            }
            Commit(w.Editor);
        };
        w.Closed += (_, _) =>
        {
            if (_windows.TryGetValue(s, out var current) && ReferenceEquals(current, w))
            {
                _windows.Remove(s);
                _session.Closed(s);
                UpdateStatus();
            }
        };
        w.Show();
    }

    public void DeleteSnippet(Snippet s)
    {
        if (IsBusy) return;
        Window owner = _windows.TryGetValue(s, out var win) ? win : this;
        var answer = MessageBox.Show(owner,
            $"Delete \"{s.DisplayName}\"?\n\nIt is removed from {s.File.RelativePath} when you save. A backup of the file is kept.",
            "Delete snippet", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK) return;
        try
        {
            Config.Delete(s);
        }
        catch (Exception ex)
        {
            ShowToast(Kind.Error, "Could not delete", ex.Message);
            return;
        }
        CloseTab(s);
        win?.Close();
        RebuildTree();
        _session.NoteChanged(s);
        FlushChanges();
        ShowToast(Kind.Info, "Snippet deleted", "Press Ctrl+S to save the change.");
    }

    public void SaveAll() => _ = SaveAllAsync();

    /// <summary>Saves in the background. True when everything is on disk afterwards.</summary>
    private async Task<bool> SaveAllAsync()
    {
        if (_session.Config is not { } cfg) return false;
        if (IsBusy)
        {
            ShowToast(Kind.Info, "Still working", "Wait a moment for the current load or save to finish.");
            return false;
        }
        CommitAllEditors();
        var backupRoot = SaveService.DefaultBackupRoot;

        var result = await TrySaveAsync(cfg, new SaveOptions { BackupRoot = backupRoot });
        if (result == null) return false;

        if (result.Conflicts.Count > 0)
        {
            var names = string.Join(", ", result.Conflicts.Select(f => f.RelativePath));
            var answer = MessageBox.Show(this,
                $"{names} changed on disk after you opened it, for example in another editor.\n\n"
                + "Yes: save your version anyway. The version on disk is backed up first.\n"
                + "No: reload everything from disk and drop your unsaved changes.\n"
                + "Cancel: do nothing for now.",
                "File changed on disk", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer == MessageBoxResult.Yes)
            {
                result = await TrySaveAsync(cfg, new SaveOptions { BackupRoot = backupRoot, OverwriteChangedFiles = true });
                if (result == null) return false;
            }
            else
            {
                if (answer == MessageBoxResult.No && await TryLoadAsync(_settings.LastFolder ?? cfg.ConfigDir, dropConfirmed: true))
                    ShowToast(Kind.Info, "Reloaded from disk", "Your unsaved changes were dropped.");
                return false;
            }
        }

        if (result.BlockingIssues.Count > 0)
        {
            var issue = result.BlockingIssues[0];
            OpenSnippet(issue.Snippet);
            ShowToast(Kind.Error, "Not saved", $"\"{issue.Snippet.DisplayName}\": {issue.Message} Nothing on disk changed.");
            UpdateStatus();
            return false;
        }
        if (result.Errors.Count > 0)
        {
            // The save service says in each message what did or did not reach the disk; repeat it as it is.
            ShowToast(Kind.Error, result.SavedFiles.Count > 0 ? "Only partly saved" : "Not saved", string.Join(" ", result.Errors));
            AfterSaveRefresh();
            return false;
        }
        if (result.SavedFiles.Count == 0)
        {
            UpdateStatus();
            if (_session.HasUnsavedChanges) return false;
            ShowToast(Kind.Info, "Nothing to save", "Every snippet already matches what is on disk.");
            return true;
        }

        AfterSaveRefresh();
        ShowToast(Kind.Ok, "Saved " + string.Join(" and ", result.SavedFiles.Select(f => f.RelativePath)),
            $"{result.SavedSnippets} snippet change(s) written, backup kept. Espanso reloads by itself.");
        return !_session.HasUnsavedChanges;
    }

    /// <summary>One save attempt in the background. Null when it failed with an exception (already reported).</summary>
    private async Task<SaveResult?> TrySaveAsync(EspansoConfig cfg, SaveOptions options)
    {
        try
        {
            _saving++;
            try
            {
                return await RunBusyAsync("Saving…", () => SaveService.Save(cfg, options));
            }
            finally
            {
                _saving--;
            }
        }
        catch (Exception ex)
        {
            App.WriteErrorLog("Save failed", ex);
            ShowToast(Kind.Error, "The save stopped with an error",
                $"{ex.Message} Some files may already be written. Your changes are still here: press Ctrl+S to try again. "
                + $"Copies of the files from before this save are in {options.BackupRoot}. Details: {App.ErrorLogPath}");
            AfterSaveRefresh();
            return null;
        }
    }

    private void AfterSaveRefresh()
    {
        RebuildTree();
        foreach (var editor in AllEditors()) editor.RefreshFromOutside();
        foreach (var (s, tab) in _tabs) UpdateHeader(s, tab);
        foreach (var w in _windows.Values) w.UpdateTitle();
        UpdateStatus();
    }

    // ---------- toolbar ----------

    private void NewSnippet_Click(object sender, RoutedEventArgs e) => NewSnippet();

    private void NewSnippet()
    {
        if (_session.Config is not { } cfg || IsBusy) return;
        if (_session.Target() is not { } target)
        {
            ShowToast(Kind.Warn, "No editable file", "Every file in this configuration is read-only.");
            return;
        }
        Snippet s;
        try
        {
            s = cfg.NewSnippet(target.File, target.Group, _settings.WholeWordMode == WholeWord.Always);
        }
        catch (Exception ex)
        {
            ShowToast(Kind.Error, "Could not add a snippet", ex.Message);
            return;
        }
        SearchBox.Text = "";
        RebuildTree();
        OpenSnippet(s, focusEditor: true);
        _session.NoteChanged(s);
        FlushChanges();
    }

    private void NewGroup_Click(object sender, RoutedEventArgs e)
    {
        if (_session.Config is not { } cfg || IsBusy) return;
        if (_session.Target() is not { } target)
        {
            ShowToast(Kind.Warn, "No editable file", "Every file in this configuration is read-only.");
            return;
        }
        var file = target.File;
        var d = cfg.GroupDelimiter;
        var name = InputDialog.Ask(this, "New group", $"Name of the new group in {file.DisplayName}", "",
            hint: $"Groups are saved as comment lines like  # {d} Name {d}  above their snippets, the same style your files use.",
            validate: n => n.Trim().Length == 0 ? "Enter a name."
                : file.GroupNames.Contains(n.Trim()) ? "That group already exists."
                : n.Contains('#') ? "A group name cannot contain #." : null);
        if (name == null) return;
        Snippet s;
        try
        {
            cfg.AddGroup(file, name.Trim());
            s = cfg.NewSnippet(file, name.Trim(), _settings.WholeWordMode == WholeWord.Always);
        }
        catch (Exception ex)
        {
            ShowToast(Kind.Error, "Could not add the group", ex.Message);
            return;
        }
        SearchBox.Text = "";
        RebuildTree();
        OpenSnippet(s, focusEditor: true);
        _session.NoteChanged(s);
        FlushChanges();
        ShowToast(Kind.Info, "Group added", "It is written to the file together with its first snippet when you save.");
    }

    private void Save_Click(object sender, RoutedEventArgs e) => SaveAll();

    private void TriggerSettings_Click(object sender, RoutedEventArgs e) => OpenTriggerSettings(this);

    public void OpenTriggerSettings(Window? owner)
    {
        if (_session.Config is not { } cfg || IsBusy) return;
        CommitAllEditors();
        new TriggerSettingsWindow(owner ?? this, cfg, _settings, AfterBulkChange).ShowDialog();
    }

    /// <summary>Many snippets changed at once (the trigger box): refresh the library, open editors and the status bar.</summary>
    private void AfterBulkChange()
    {
        RebuildTree();
        foreach (var editor in AllEditors()) editor.RefreshOptions();
        foreach (var (s, tab) in _tabs) UpdateHeader(s, tab);
        foreach (var w in _windows.Values) w.UpdateTitle();
        UpdateStatus();
    }

    private async void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (!ReloadButton.IsEnabled) return;
        ReloadButton.IsEnabled = false; // one restart at a time
        try
        {
            ShowToast(Kind.Info, "Restarting Espanso…", "Running espanso restart.");
            var r = await Task.Run(EspansoCli.Restart);
            if (r.Started && r.ExitCode == 0) ShowToast(Kind.Ok, "Espanso restarted", "It now uses the files as saved.");
            else if (r.ExitCode == EspansoCli.CmdNotRecognized) ShowToast(Kind.Warn, "Could not restart Espanso", "Windows does not know the espanso command. Restart Espanso from its tray icon instead.");
            else ShowToast(Kind.Warn, "Could not restart Espanso", r.Output.Length > 0 ? r.Output : $"espanso restart ended with code {r.ExitCode}.");
            await Task.Delay(2000); // give the new Espanso a moment to start before checking
            await RefreshEspansoStatusAsync();
        }
        finally
        {
            ReloadButton.IsEnabled = true;
        }
    }

    private async Task RefreshEspansoStatusAsync()
    {
        EspansoStatusText.Text = "Checking Espanso…";
        EspansoPill.ToolTip = null;
        var status = await Task.Run(EspansoCli.GetStatus);
        EspansoPill.ToolTip = status.Detail + "\nDetails of every espanso call: " + Path.Combine(App.DataDir, "espanso-cli.log");
        switch (status.State)
        {
            case EspansoState.Running:
                EspansoStatusText.Text = "Espanso running · reloads after each save";
                EspansoPill.Background = (Brush)FindResource("AccentSoftBrush");
                EspansoStatusText.Foreground = (Brush)FindResource("AccentDarkBrush");
                break;
            case EspansoState.NotRunning:
                EspansoStatusText.Text = "Espanso is not running";
                EspansoPill.Background = (Brush)FindResource("WarnSoftBrush");
                EspansoStatusText.Foreground = (Brush)FindResource("WarnBrush");
                break;
            case EspansoState.NotInstalled:
                EspansoStatusText.Text = "espanso command not found";
                EspansoPill.Background = (Brush)FindResource("TagBrush");
                EspansoStatusText.Foreground = (Brush)FindResource("MutedBrush");
                break;
            default:
                EspansoStatusText.Text = "Espanso status unknown";
                EspansoPill.Background = (Brush)FindResource("TagBrush");
                EspansoStatusText.Foreground = (Brush)FindResource("MutedBrush");
                break;
        }
    }

    private void UpdateStatus()
    {
        if (_session.Config is not { } cfg) return;
        var pending = _session.PendingCount;
        StatusLeft.Text = $"{cfg.AllSnippets.Count()} snippets in {cfg.Files.Count} file(s)  ·  {cfg.MatchDir}";
        StatusRight.Text = pending > 0 ? $"Unsaved changes: {pending}   ·   Ctrl+S to save" : "All changes saved";
        Title = (pending > 0 ? "• " : "") + "Espanso Simple Editor";
    }

    // ---------- keyboard, closing, toast ----------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (IsBusy)
        {
            e.Handled = true; // the window is read-only while loading or saving
            return;
        }
        if (EditorView.Visibility != Visibility.Visible || Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.S:
                SaveAll();
                e.Handled = true;
                break;
            case Key.N:
                NewSnippet();
                e.Handled = true;
                break;
            case Key.F:
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
                break;
            case Key.W:
                if (ActiveSnippet is { } s) CloseTab(s);
                e.Handled = true;
                break;
        }
    }

    /// <summary>The app is closing because of a fatal error: no more questions.</summary>
    public void CloseWithoutSaving() => _closeConfirmed = true;

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_closeConfirmed)
        {
            if (_saving > 0)
            {
                e.Cancel = true;
                ShowToast(Kind.Info, "Still saving", "Wait for the save to finish, then close again.");
                return;
            }
            if (IsBusy)
            {
                // Only loading, which reads and writes nothing: closing now is safe, and the load finishes in the background.
                _closeConfirmed = true;
                return;
            }
            CommitAllEditors();
            if (_session.HasUnsavedChanges)
            {
                // Ask after this event returns: saving runs in the background and cannot be awaited here.
                e.Cancel = true;
                if (!_closePromptOpen)
                {
                    _closePromptOpen = true;
                    Dispatcher.BeginInvoke(async () =>
                    {
                        try
                        {
                            if (await ConfirmUnsavedAsync())
                            {
                                _closeConfirmed = true;
                                Close();
                            }
                        }
                        finally
                        {
                            _closePromptOpen = false;
                        }
                    });
                }
                return;
            }
        }
        RememberPlacement();
        foreach (var w in _windows.Values.ToList()) w.Close();
    }

    /// <summary>
    /// Windows is signing out, restarting (also for updates) or shutting down. With unsaved changes the app holds it
    /// up where Windows allows that, names the reason on Windows' "apps are preventing" screen, and asks as on a
    /// normal close. Saving or dropping then closes the app, so the next sign-out goes through.
    /// </summary>
    private void OnSessionEnding(object? sender, SessionEndingCancelEventArgs e)
    {
        try
        {
            CommitAllEditors();
        }
        catch (Exception ex)
        {
            App.WriteErrorLog("Could not take over typing before sign-out", ex);
        }
        RememberPlacement();
        if (!_session.HasUnsavedChanges && !IsBusy)
        {
            _closeConfirmed = true;
            return;
        }

        e.Cancel = true;
        NativeMethods.BlockShutdown(this, ShutdownReason);
        if (_sessionEndPromptOpen) return;
        _sessionEndPromptOpen = true;
        var what = e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "Windows wants to sign you out" : "Windows wants to shut down or restart";
        Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                while (IsBusy) await Task.Delay(100);
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
                if (await ConfirmUnsavedAsync($"{what}.\n\n"))
                {
                    _closeConfirmed = true;
                    NativeMethods.AllowShutdown(this);
                    Application.Current.Shutdown();
                }
            }
            finally
            {
                _sessionEndPromptOpen = false;
                NativeMethods.AllowShutdown(this);
            }
        });
    }

    private void ShowToast(Kind kind, string title, string body)
    {
        ToastTitle.Text = title;
        ToastBody.Text = body;
        (ToastIcon.Text, ToastIcon.Foreground, ToastTitle.Foreground) = kind switch
        {
            Kind.Ok => (IconOk, (Brush)FindResource("AccentBrush"), (Brush)FindResource("AccentDarkBrush")),
            Kind.Warn => (IconWarn, (Brush)FindResource("WarnBrush"), (Brush)FindResource("WarnBrush")),
            Kind.Error => (IconError, (Brush)FindResource("ErrorBrush"), (Brush)FindResource("ErrorBrush")),
            _ => (IconInfo, (Brush)FindResource("InfoBrush"), (Brush)FindResource("InkBrush")),
        };
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Interval = TimeSpan.FromSeconds(kind is Kind.Error or Kind.Warn ? 14 : 7);
        _toastTimer.Start();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e)
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }
}
