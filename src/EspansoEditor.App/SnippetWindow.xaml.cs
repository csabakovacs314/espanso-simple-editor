using System.Windows;
using System.Windows.Input;
using EspansoEditor.Core.Model;

namespace EspansoEditor.App;

/// <summary>One snippet in its own window. Edits go straight into the same snippet the main window shows.</summary>
public partial class SnippetWindow : Window
{
    private readonly IEditorHost _host;

    public SnippetWindow(Snippet snippet, IEditorHost host)
    {
        InitializeComponent();
        DarkTitleBar.Apply(this);
        ScreenFit.KeepOnScreen(this);
        _host = host;
        Editor = new SnippetEditor(snippet, host);
        Editor.SetPoppedOut(true);
        Host.Content = Editor;
        UpdateTitle();
    }

    public SnippetEditor Editor { get; }

    public void UpdateTitle()
    {
        var s = Editor.Snippet;
        var dirty = s.IsDirty || s.IsNew || s.IsMoved ? " •" : "";
        var where = s.Group.Length > 0 ? $"{s.File.DisplayName} › {s.Group}" : s.File.DisplayName;
        Title = $"{s.DisplayName}{dirty} · Espanso Simple Editor";
        HeaderText.Text = $"{s.DisplayName}{dirty}   ·   {where}";
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Save();
            e.Handled = true;
        }
    }

    /// <summary>Text still being typed (and a trigger not confirmed with Enter) is part of what is saved.</summary>
    private void Save()
    {
        Editor.CommitPending();
        _host.SaveAll();
    }

    /// <summary>Closing the window keeps what was typed in the snippet, including a trigger not confirmed with Enter.</summary>
    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => Editor.CommitPending();
}
