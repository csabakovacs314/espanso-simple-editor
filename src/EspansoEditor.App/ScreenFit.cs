using System.Windows;
using EspansoEditor.Core.Session;

namespace EspansoEditor.App;

/// <summary>
/// Keeps a window with a fixed Width and Height fully on its screen: on a small screen (a 1366x768 laptop, or large
/// text scaling) its size and minimum size shrink to the work area and it moves so the title bar can be reached.
/// </summary>
internal static class ScreenFit
{
    /// <summary>Call from the window's constructor. Works with any WindowStartupLocation.</summary>
    public static void KeepOnScreen(Window window)
    {
        window.SourceInitialized += (_, _) =>
        {
            try
            {
                if (double.IsNaN(window.Width) || double.IsNaN(window.Height))
                {
                    // Sized to its content: only cap it.
                    var primary = NativeMethods.PrimaryWorkArea();
                    window.MaxWidth = Math.Min(window.MaxWidth, primary.Width);
                    window.MaxHeight = Math.Min(window.MaxHeight, primary.Height);
                    return;
                }
                var areas = NativeMethods.WorkAreas(window);
                var left = double.IsNaN(window.Left) ? 0 : window.Left;
                var top = double.IsNaN(window.Top) ? 0 : window.Top;
                var wanted = new Box(left, top, window.Width, window.Height);
                var area = WindowPlacement.AreaWithMostOf(wanted, areas) ?? NativeMethods.PrimaryWorkArea();
                var fitted = WindowPlacement.FitInto(wanted, area, window.MinWidth, window.MinHeight);
                window.MinWidth = fitted.MinWidth;
                window.MinHeight = fitted.MinHeight;
                window.Width = fitted.Bounds.Width;
                window.Height = fitted.Bounds.Height;
                window.Left = fitted.Bounds.Left;
                window.Top = fitted.Bounds.Top;
            }
            catch (Exception ex)
            {
                App.WriteErrorLog("Could not fit a window on the screen", ex);
            }
        };
    }
}
