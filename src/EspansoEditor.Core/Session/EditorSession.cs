using EspansoEditor.Core.Model;
using EspansoEditor.Core.Validation;

namespace EspansoEditor.Core.Session;

/// <summary>Where an open snippet is shown.</summary>
public enum EditorPlace
{
    Tab,
    Window,
}

/// <summary>A file and group that a new snippet or group goes into.</summary>
public readonly record struct TargetLocation(MatchFile File, string Group);

/// <summary>What the main window has to do after one or more snippets changed (run once per debounce).</summary>
public sealed class ChangeRefresh
{
    public static readonly ChangeRefresh None = new([], new HashSet<Snippet>(), []);

    public ChangeRefresh(IReadOnlyCollection<Snippet> changed, IReadOnlySet<Snippet> warned, IReadOnlyList<Snippet> refreshNow)
    {
        Changed = changed;
        Warned = warned;
        RefreshNow = refreshNow;
    }

    /// <summary>The snippets that changed since the last refresh.</summary>
    public IReadOnlyCollection<Snippet> Changed { get; }

    /// <summary>Snippets whose trigger clashes with another one (computed once for the whole change).</summary>
    public IReadOnlySet<Snippet> Warned { get; }

    /// <summary>Open editors that are visible now and must re-run their checks. Hidden ones are refreshed when shown.</summary>
    public IReadOnlyList<Snippet> RefreshNow { get; }
}

/// <summary>
/// The main window's state without any WPF: the loaded configuration, which snippets are open and where, what is
/// selected in the library, where a new snippet goes, and which open editors need their checks refreshed.
/// </summary>
public sealed class EditorSession
{
    private readonly Dictionary<Snippet, EditorPlace> _open = new();
    private readonly List<Snippet> _openOrder = new();
    private readonly HashSet<Snippet> _stale = new();
    private readonly HashSet<Snippet> _changed = new();

    public EspansoConfig? Config { get; private set; }

    // ---------- configuration ----------

    /// <summary>A configuration was loaded: everything from the previous one (open set, selection, pending refreshes) is dropped.</summary>
    public void Start(EspansoConfig cfg)
    {
        ArgumentNullException.ThrowIfNull(cfg);
        Reset();
        Config = cfg;
    }

    /// <summary>Back to "nothing loaded" (Change folder).</summary>
    public void Clear()
    {
        Reset();
        Config = null;
    }

    private void Reset()
    {
        _open.Clear();
        _openOrder.Clear();
        _stale.Clear();
        _changed.Clear();
        ClearSelection();
        ActiveTab = null;
    }

    /// <summary>True when the file belongs to the loaded configuration (not to one loaded before it).</summary>
    public bool Owns(MatchFile? file) => file != null && Config != null && Config.Files.Contains(file);

    /// <summary>True when the snippet is in a file of the loaded configuration and was not deleted.</summary>
    public bool Owns(Snippet? s) => s != null && Owns(s.File) && s.File.Snippets.Contains(s);

    public bool HasUnsavedChanges => Config?.HasUnsavedChanges == true;

    public static bool IsDirty(Snippet s) => s.IsDirty || s.IsNew || s.IsMoved;

    /// <summary>How many changes a save would write: changed, new and moved snippets plus deleted ones.</summary>
    public int PendingCount
    {
        get
        {
            if (Config == null) return 0;
            var all = Config.AllSnippets.ToHashSet();
            var deleted = Config.Files.SelectMany(f => f.Removed).Distinct().Count(r => !all.Contains(r));
            return all.Count(IsDirty) + deleted;
        }
    }

    // ---------- open editors ----------

    public IReadOnlyList<Snippet> OpenSnippets => _openOrder;

    public bool IsOpen(Snippet s) => _open.ContainsKey(s);

    public EditorPlace? PlaceOf(Snippet s) => _open.TryGetValue(s, out var p) ? p : null;

    /// <summary>The snippet in the selected tab, or null.</summary>
    public Snippet? ActiveTab { get; private set; }

    /// <summary>An editor was opened (or moved from a tab to its own window).</summary>
    public void Opened(Snippet s, EditorPlace place)
    {
        if (!_open.ContainsKey(s)) _openOrder.Add(s);
        _open[s] = place;
        if (place == EditorPlace.Window && ReferenceEquals(ActiveTab, s)) ActiveTab = null;
    }

    public void Closed(Snippet s)
    {
        if (!_open.Remove(s)) return;
        _openOrder.Remove(s);
        _stale.Remove(s);
        _changed.Remove(s);
        if (ReferenceEquals(ActiveTab, s)) ActiveTab = null;
    }

    /// <summary>
    /// The selected tab changed. Returns true when that editor missed a refresh while it was hidden and must
    /// re-run its checks now.
    /// </summary>
    public bool TabShown(Snippet? s)
    {
        ActiveTab = s != null && PlaceOf(s) == EditorPlace.Tab ? s : null;
        return ActiveTab != null && _stale.Remove(ActiveTab);
    }

    /// <summary>Visible editors: the selected tab and every own window.</summary>
    public bool IsVisible(Snippet s) =>
        PlaceOf(s) switch
        {
            EditorPlace.Window => true,
            EditorPlace.Tab => ReferenceEquals(ActiveTab, s),
            _ => false,
        };

    public bool IsStale(Snippet s) => _stale.Contains(s);

    // ---------- changes (debounced by the window) ----------

    /// <summary>A snippet changed. Cheap: the expensive work waits for <see cref="FlushChanges"/>.</summary>
    public void NoteChanged(Snippet s) => _changed.Add(s);

    public bool HasPendingRefresh => _changed.Count > 0;

    /// <summary>
    /// Works out, once, what the changes since the last call mean: the clash warnings, and which open editors must
    /// re-check now (visible ones) or later (hidden tabs, marked stale).
    /// </summary>
    public ChangeRefresh FlushChanges()
    {
        if (_changed.Count == 0 || Config == null)
        {
            _changed.Clear();
            return ChangeRefresh.None;
        }
        var changed = _changed.ToList();
        _changed.Clear();

        // An editor refreshes itself when its own snippet changes; only skip it when it was the only change.
        var onlySelf = changed.Count == 1 ? changed[0] : null;
        var now = new List<Snippet>();
        foreach (var s in _openOrder)
        {
            if (ReferenceEquals(s, onlySelf)) continue;
            if (IsVisible(s))
            {
                now.Add(s);
                _stale.Remove(s);
            }
            else
            {
                _stale.Add(s);
            }
        }
        return new ChangeRefresh(changed, WarnedSnippets(Config.AllSnippets), now);
    }

    /// <summary>Snippets with a trigger another snippet also uses, or a trigger that blocks or is blocked by another.</summary>
    public static HashSet<Snippet> WarnedSnippets(IEnumerable<Snippet> snippets)
    {
        var all = snippets.ToList();
        var result = new HashSet<Snippet>();
        var duplicates = all.SelectMany(s => s.Triggers.Distinct()).GroupBy(t => t).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        foreach (var s in all.Where(s => s.Triggers.Any(duplicates.Contains))) result.Add(s);
        foreach (var c in TriggerClashes.Find(all))
        {
            result.Add(c.Blocker);
            result.Add(c.Blocked);
        }
        return result;
    }

    // ---------- library selection and where new snippets go ----------

    public MatchFile? SelectedFile { get; private set; }
    public string? SelectedGroup { get; private set; }
    public Snippet? SelectedSnippet { get; private set; }

    public void SelectFile(MatchFile file)
    {
        ClearSelection();
        SelectedFile = file;
    }

    public void SelectGroup(MatchFile file, string group)
    {
        ClearSelection();
        SelectedFile = file;
        SelectedGroup = group;
    }

    public void SelectSnippet(Snippet s)
    {
        ClearSelection();
        SelectedSnippet = s;
    }

    public void ClearSelection()
    {
        SelectedFile = null;
        SelectedGroup = null;
        SelectedSnippet = null;
    }

    /// <summary>
    /// Where "New snippet" and "New group" go: the selected snippet's file and group, the selected file or group,
    /// else the open tab's. Anything that does not belong to the loaded configuration (left over from a folder
    /// loaded before) or is read-only falls back to <see cref="DefaultFile"/>. Null when every file is read-only.
    /// </summary>
    public TargetLocation? Target()
    {
        if (Config == null) return null;
        (MatchFile? File, string Group) pick =
            SelectedSnippet != null ? (SelectedSnippet.File, SelectedSnippet.Group)
            : SelectedFile != null ? (SelectedFile, SelectedGroup ?? "")
            : ActiveTab != null ? (ActiveTab.File, ActiveTab.Group)
            : (null, "");

        var file = pick.File;
        if (file != null && !Owns(file)) file = SameFileInConfig(file);
        if (file == null || file.IsReadOnly)
        {
            var fallback = DefaultFile();
            return fallback == null ? null : new TargetLocation(fallback, "");
        }
        var group = file.GroupNames.Contains(pick.Group, StringComparer.Ordinal) ? pick.Group : "";
        return new TargetLocation(file, group);
    }

    /// <summary>The file in the loaded configuration with the same path, if any.</summary>
    private MatchFile? SameFileInConfig(MatchFile stale) =>
        Config?.Files.FirstOrDefault(f => string.Equals(f.FullPath, stale.FullPath, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The file new snippets go to when nothing usable is selected: base.yml when it is editable, else the first
    /// editable file Espanso loads by itself (not a _ file), else the first editable file.
    /// </summary>
    public MatchFile? DefaultFile()
    {
        if (Config == null) return null;
        var writable = Config.Files.Where(f => !f.IsReadOnly).ToList();
        return writable.FirstOrDefault(f => string.Equals(Path.GetFileName(f.FullPath), "base.yml", StringComparison.OrdinalIgnoreCase)
                                            && !f.IsPackage && !f.IsUnderscore)
               ?? writable.FirstOrDefault(f => !f.IsPackage && !f.IsUnderscore)
               ?? writable.FirstOrDefault();
    }
}
