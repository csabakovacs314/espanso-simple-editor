using System.Text.Json;
using System.Text.Json.Serialization;

namespace EspansoEditor.Core.Session;

/// <summary>
/// Small per-user settings, kept in settings.json in the app's data folder (by default
/// %LOCALAPPDATA%\EspansoSimpleEditor). The folder is passed in, so tests can use a temporary one.
/// </summary>
public sealed class AppSettings
{
    public const string FileName = "settings.json";

    public string? LastFolder { get; set; }
    public bool AutoOpen { get; set; } = true;

    /// <summary>
    /// When "Only as a whole word" is switched on by itself: "needed" (when a trigger would block a longer one),
    /// "always" (every new snippet) or "never".
    /// </summary>
    public string WholeWordMode { get; set; } = WholeWord.Needed;

    /// <summary>The main window's last normal (not maximized) position and size, in WPF units. Null until first closed.</summary>
    public SavedPlacement? MainWindow { get; set; }

    /// <summary>The folder this was loaded from and is saved to.</summary>
    [JsonIgnore]
    public string DataDir { get; private set; } = DefaultDataDir;

    public static string DefaultDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "EspansoSimpleEditor");

    public static string PathIn(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>Reads the settings. A missing, empty or broken file gives the defaults; this never throws.</summary>
    public static AppSettings Load(string? dataDir = null)
    {
        dataDir ??= DefaultDataDir;
        AppSettings? s = null;
        try
        {
            var path = PathIn(dataDir);
            if (File.Exists(path)) s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path));
        }
        catch
        {
            // A broken settings file just means defaults.
            s = null;
        }
        s ??= new AppSettings();
        s.DataDir = dataDir;
        s.WholeWordMode = WholeWord.Normalize(s.WholeWordMode);
        if (s.MainWindow != null && !s.MainWindow.IsUsable) s.MainWindow = null;
        return s;
    }

    /// <summary>Writes the settings (through a temporary file, so a crash never leaves half a file). False when it failed.</summary>
    public bool Save()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var path = PathIn(DataDir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch
        {
            // Not worth interrupting the user over.
            return false;
        }
    }
}

/// <summary>A window's remembered position and size.</summary>
public sealed class SavedPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    [JsonIgnore]
    public bool IsUsable =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
        && Width >= 100 && Height >= 100 && Width < 100_000 && Height < 100_000
        && Math.Abs(Left) < 1_000_000 && Math.Abs(Top) < 1_000_000;

    public Box ToBox() => new(Left, Top, Width, Height);
}

/// <summary>The choices for <see cref="AppSettings.WholeWordMode"/>.</summary>
public static class WholeWord
{
    public const string Needed = "needed";
    public const string Always = "always";
    public const string Never = "never";

    public static string Normalize(string? mode) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        Always => Always,
        Never => Never,
        _ => Needed,
    };
}
