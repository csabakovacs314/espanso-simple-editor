namespace EspansoEditor.Core.Session;

/// <summary>A rectangle in screen units (WPF device-independent pixels).</summary>
public readonly record struct Box(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    /// <summary>Width and height of the overlap with another box (0 when they do not overlap).</summary>
    public (double Width, double Height) Overlap(Box other) =>
        (Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left)),
         Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top)));
}

/// <summary>Where a window opens: fully on a screen, never larger than it, and back where it was when that is still visible.</summary>
public static class WindowPlacement
{
    /// <summary>Height of the strip at the top of a window that has to be on a screen so it can be dragged.</summary>
    public const double TitleBarHeight = 32;

    public readonly record struct Fitted(Box Bounds, double MinWidth, double MinHeight);

    /// <summary>
    /// Shrinks the window (and its minimum size) to the work area if needed, then moves it so it lies fully inside.
    /// </summary>
    public static Fitted FitInto(Box wanted, Box area, double minWidth, double minHeight)
    {
        var minW = Math.Min(minWidth, area.Width);
        var minH = Math.Min(minHeight, area.Height);
        var w = Math.Clamp(wanted.Width, minW, area.Width);
        var h = Math.Clamp(wanted.Height, minH, area.Height);
        var left = Math.Clamp(wanted.Left, area.Left, area.Right - w);
        var top = Math.Clamp(wanted.Top, area.Top, area.Bottom - h);
        return new Fitted(new Box(left, top, w, h), minW, minH);
    }

    /// <summary>A window of this size in the middle of the work area (shrunk to fit).</summary>
    public static Fitted Centered(double width, double height, Box area, double minWidth, double minHeight)
    {
        var w = Math.Min(width, area.Width);
        var h = Math.Min(height, area.Height);
        var wanted = new Box(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
        return FitInto(wanted, area, minWidth, minHeight);
    }

    /// <summary>
    /// The work area that shows the most of the window's title bar, or null when too little of it is on any screen
    /// (for example the monitor it was on is gone). "Enough" is 120 units wide (or half the window) and half the bar high.
    /// </summary>
    public static Box? AreaShowingTitleBar(Box window, IEnumerable<Box> workAreas)
    {
        var bar = new Box(window.Left, window.Top, window.Width, TitleBarHeight);
        var needWidth = Math.Min(120, window.Width / 2);
        Box? best = null;
        var bestArea = 0.0;
        foreach (var area in workAreas)
        {
            var (w, h) = bar.Overlap(area);
            if (w < needWidth || h < TitleBarHeight / 2) continue;
            if (w * h > bestArea)
            {
                bestArea = w * h;
                best = area;
            }
        }
        return best;
    }

    /// <summary>The work area that holds the largest part of the window, or null when it is on none of them.</summary>
    public static Box? AreaWithMostOf(Box window, IEnumerable<Box> workAreas)
    {
        Box? best = null;
        var bestArea = 0.0;
        foreach (var area in workAreas)
        {
            var (w, h) = window.Overlap(area);
            if (w * h > bestArea)
            {
                bestArea = w * h;
                best = area;
            }
        }
        return best;
    }

    /// <summary>
    /// The whole decision: the saved position when its title bar is still on a screen (fitted into that screen),
    /// else the default size centred on the primary work area.
    /// </summary>
    public static Fitted Place(Box? saved, double defaultWidth, double defaultHeight, double minWidth, double minHeight,
        IReadOnlyList<Box> workAreas, Box primaryWorkArea)
    {
        if (saved is { } s && s.Width > 0 && s.Height > 0 && AreaShowingTitleBar(s, workAreas) is { } area)
            return FitInto(s, area, minWidth, minHeight);
        return Centered(defaultWidth, defaultHeight, primaryWorkArea, minWidth, minHeight);
    }
}
