namespace EspansoEditor.Core.Session;

/// <summary>What to do about one unexpected error, besides logging it.</summary>
public enum ErrorResponse
{
    /// <summary>Only log it (a dialog is open, one was shown a moment ago, or the user asked for quiet).</summary>
    LogOnly,

    /// <summary>Show the normal error message.</summary>
    ShowDialog,

    /// <summary>Errors keep coming: offer to close the app.</summary>
    OfferClose,
}

/// <summary>
/// Keeps a run of errors from turning into an endless stack of message boxes: at most one dialog at a time and one
/// every few seconds, and after a few in a row an offer to close instead. Every error is still logged.
/// </summary>
public sealed class ErrorDialogPolicy
{
    private DateTime _lastClosed = DateTime.MinValue;
    private DateTime _quietUntil = DateTime.MinValue;
    private int _recent;
    private bool _showing;

    /// <summary>Shortest time between two dialogs.</summary>
    public TimeSpan MinGap { get; init; } = TimeSpan.FromSeconds(4);

    /// <summary>Dialogs closer together than this count as one run.</summary>
    public TimeSpan RunWindow { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>After this many dialogs in one run, offer to close.</summary>
    public int MaxDialogs { get; init; } = 3;

    /// <summary>After the user says "keep it open", errors are only logged for this long.</summary>
    public TimeSpan QuietAfterDecline { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Decides for an error at <paramref name="now"/>. Anything but LogOnly must be followed by <see cref="Closed"/>.</summary>
    public ErrorResponse Next(DateTime now)
    {
        if (_showing || now < _quietUntil || now - _lastClosed < MinGap) return ErrorResponse.LogOnly;
        if (now - _lastClosed > RunWindow) _recent = 0;
        _showing = true;
        return _recent >= MaxDialogs ? ErrorResponse.OfferClose : ErrorResponse.ShowDialog;
    }

    /// <summary>The dialog closed. <paramref name="keptOpen"/>: the user declined the offer to close.</summary>
    public void Closed(DateTime now, bool keptOpen = false)
    {
        _showing = false;
        _lastClosed = now;
        _recent++;
        if (keptOpen)
        {
            _recent = 0;
            _quietUntil = now + QuietAfterDecline;
        }
    }
}
