using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using EspansoEditor.Core.Session;

namespace EspansoEditor.App;

public partial class App : Application
{
    public static string DataDir => AppSettings.DefaultDataDir;

    public static string ErrorLogPath => Path.Combine(DataDir, "error.log");

    private static readonly object LogLock = new();
    private readonly ErrorDialogPolicy _errors = new();

    private const string DarkControls = "pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Dark.xaml";

    /// <summary>True when Windows runs a high contrast theme: the app then uses the system colours, not its dark palette.</summary>
    public static bool HighContrast { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandled;
        AppDomain.CurrentDomain.UnhandledException += OnBackgroundUnhandled;
        TaskScheduler.UnobservedTaskException += OnUnobservedTask;
        Core.Espanso.EspansoCli.Log = WriteCliLog;

        HighContrast = SystemParameters.HighContrast;
        if (HighContrast) UseSystemColours();
        else LoadDarkControls();
        base.OnStartup(e);
    }

    /// <summary>
    /// Dark Windows 11 style for the standard controls. Added before the main window opens; the app's own styles
    /// (buttons, colours) still win because they sit in the application dictionary itself.
    /// </summary>
    private void LoadDarkControls()
    {
        try
        {
            Resources.MergedDictionaries.Insert(0, new ResourceDictionary { Source = new Uri(DarkControls, UriKind.Absolute) });
        }
        catch (Exception ex)
        {
            WriteErrorLog("Dark control theme could not be loaded", ex);
        }
    }

    /// <summary>
    /// High contrast: the standard controls keep Windows' own look, and every colour the app draws itself comes from
    /// the high contrast theme instead of the fixed dark palette. Runs before any window is created.
    /// </summary>
    private void UseSystemColours()
    {
        var window = SystemColors.WindowColor;
        var text = SystemColors.WindowTextColor;
        var grey = SystemColors.GrayTextColor;
        var highlight = SystemColors.HighlightColor;
        var hover = Color.FromArgb(0x50, highlight.R, highlight.G, highlight.B);

        string[] backgrounds =
        [
            "GroundBrush", "SideBrush", "PanelBrush", "CardBrush", "TagBrush", "ButtonBrush", "CodeBrush", "StatusBrush",
            "AccentSoftBrush", "WarnSoftBrush", "ErrorSoftBrush", "InfoSoftBrush",
            "ChipFieldBrush", "ChipCursorBrush", "ChipVarBrush", "TriggerChipBrush",
        ];
        string[] lines =
        [
            "LineBrush", "SoftLineBrush", "ButtonLineBrush", "WarnLineBrush", "InfoLineBrush",
            "ChipFieldLineBrush", "ChipCursorLineBrush", "ChipVarLineBrush", "TriggerChipLineBrush",
        ];
        string[] inks =
        [
            "InkBrush", "LabelBrush", "MutedBrush", "StatusInkBrush", "AccentDarkBrush", "WarnBrush", "ErrorBrush",
            "InfoBrush", "CursorInkBrush", "ChipFieldInkBrush", "ChipCursorInkBrush", "ChipVarInkBrush",
        ];
        foreach (var key in backgrounds) SetBrush(key, window);
        foreach (var key in lines) SetBrush(key, text);
        foreach (var key in inks) SetBrush(key, text);
        SetBrush("HintBrush", grey);
        SetBrush("AccentBrush", highlight);
        SetBrush("PrimaryBrush", highlight);
        SetBrush("HoverBrush", hover);

        // The primary button draws white text on its own colour; in high contrast use the theme's pair instead.
        if (Resources["BaseButton"] is Style baseButton)
        {
            var primary = new Style(typeof(System.Windows.Controls.Button), baseButton);
            primary.Setters.Add(new Setter(System.Windows.Controls.Control.BackgroundProperty, SystemColors.HighlightBrush));
            primary.Setters.Add(new Setter(System.Windows.Controls.Control.BorderBrushProperty, SystemColors.HighlightTextBrush));
            primary.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, SystemColors.HighlightTextBrush));
            primary.Setters.Add(new Setter(System.Windows.Controls.Control.FontWeightProperty, FontWeights.SemiBold));
            Resources["PrimaryButton"] = primary;
        }
    }

    private void SetBrush(string key, Color colour)
    {
        if (Resources[key] is SolidColorBrush { IsFrozen: false } brush) brush.Color = colour;
        else Resources[key] = new SolidColorBrush(colour);
    }

    /// <summary>Keeps a small log of every espanso command call, for troubleshooting detection.</summary>
    private static void WriteCliLog(string line)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(DataDir);
                var path = Path.Combine(DataDir, "espanso-cli.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024) File.Delete(path);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}\n");
            }
        }
        catch
        {
            // Logging is best effort.
        }
    }

    /// <summary>Adds an entry to error.log (kept below 1 MB). Safe from any thread; never throws.</summary>
    public static void WriteErrorLog(string what, Exception? ex)
    {
        try
        {
            lock (LogLock)
            {
                Directory.CreateDirectory(DataDir);
                var path = ErrorLogPath;
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                    File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:O}  {what}\n{ex}\n\n");
            }
        }
        catch
        {
            // Logging must never cause a second failure.
        }
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        WriteErrorLog("Unexpected error", e.Exception);

        var response = _errors.Next(DateTime.Now);
        if (response == ErrorResponse.LogOnly) return;
        var keptOpen = false;
        try
        {
            if (response == ErrorResponse.ShowDialog)
            {
                MessageBox.Show(
                    $"Something went wrong:\n\n{e.Exception.Message}\n\n"
                    + "The editor is still open and your unsaved changes are still in it. If this happened while saving, "
                    + $"some files may already be written; a backup of each file from before the save is in:\n{Core.Saving.SaveService.DefaultBackupRoot}\n\n"
                    + $"Details are in:\n{ErrorLogPath}",
                    "Espanso Simple Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                var answer = MessageBox.Show(
                    $"The editor keeps running into errors. The last one:\n\n{e.Exception.Message}\n\n"
                    + "Close it now? Nothing more is saved, so changes you have not saved yet are lost.\n\n"
                    + "Yes: close the editor.\nNo: keep it open (further errors are only written to the log for a while).\n\n"
                    + $"Details are in:\n{ErrorLogPath}",
                    "Espanso Simple Editor", MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.No);
                if (answer == MessageBoxResult.Yes)
                {
                    if (MainWindow is MainWindow main) main.CloseWithoutSaving();
                    Shutdown(1);
                    return;
                }
                keptOpen = true;
            }
        }
        finally
        {
            _errors.Closed(DateTime.Now, keptOpen);
        }
    }

    /// <summary>An exception on a background thread. The process is usually ending; log it so there is a trace.</summary>
    private static void OnBackgroundUnhandled(object sender, UnhandledExceptionEventArgs e) =>
        WriteErrorLog(e.IsTerminating ? "Unexpected error on a background thread (the app had to close)" : "Unexpected error on a background thread",
            e.ExceptionObject as Exception);

    private static void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteErrorLog("Unobserved error in a background task", e.Exception);
        e.SetObserved();
    }
}
