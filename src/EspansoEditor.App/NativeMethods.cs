using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using EspansoEditor.Core.Session;

namespace EspansoEditor.App;

/// <summary>The few Windows calls WPF has no wrapper for: monitor work areas and the "unsaved changes" shutdown message.</summary>
internal static class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hWnd, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hWnd);

    /// <summary>
    /// The work area (screen minus taskbar) of every monitor, in WPF units for this window. Falls back to the
    /// primary work area when Windows does not answer.
    /// </summary>
    public static IReadOnlyList<Box> WorkAreas(Window window)
    {
        var result = new List<Box>();
        try
        {
            var fromDevice = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (GetMonitorInfo(monitor, ref info))
                {
                    var topLeft = fromDevice.Transform(new Point(info.rcWork.Left, info.rcWork.Top));
                    var bottomRight = fromDevice.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom));
                    result.Add(new Box(topLeft.X, topLeft.Y, bottomRight.X - topLeft.X, bottomRight.Y - topLeft.Y));
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            result.Clear();
        }
        if (result.Count == 0) result.Add(PrimaryWorkArea());
        return result;
    }

    public static Box PrimaryWorkArea()
    {
        var a = SystemParameters.WorkArea;
        return new Box(a.Left, a.Top, a.Width, a.Height);
    }

    /// <summary>Tells Windows why this app holds up sign-out or shutdown; Windows shows it on its "apps are preventing" screen.</summary>
    public static void BlockShutdown(Window window, string reason)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero) ShutdownBlockReasonCreate(hwnd, reason);
        }
        catch
        {
            // Older Windows or no handle: Windows then shows its generic text.
        }
    }

    public static void AllowShutdown(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero) ShutdownBlockReasonDestroy(hwnd);
        }
        catch
        {
            // Nothing to undo.
        }
    }
}
