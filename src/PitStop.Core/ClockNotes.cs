namespace PitStop.Core;

/// <summary>
/// One note by the clock. View = the screen a click opens (null = Overview); Report = the after-game report to open with it.
/// WaitForQuiet = never while a game or anything full-screen is in front.
/// </summary>
public sealed record ClockNote(string Kind, string Title, string Text, string? View, string? Report = null, bool WaitForQuiet = true, int Seconds = 10)
{
    public const string Hog = "hog", Weekly = "weekly", Game = "game", Startup = "startup", Version = "version", Tip = "tip";
    public IReadOnlyList<string> Ids { get; init; } = [];
}

/// <summary>
/// The notes by the clock wait their turn here, so they come one at a time and none pushes another away (Windows shows only one
/// at a time and a new one replaces the one showing). Too-much-use warnings go first; the rest in the order they came.
/// One waiting note per kind: a newer one of the same kind takes its place (each kind's note already counts what's waiting).
/// A click opens the screen of the note that was clicked.
/// </summary>
public sealed class ClockNotes
{
    /// <summary>A short gap between two notes, so the second isn't missed.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);
    readonly List<ClockNote> _waiting = [];
    readonly object _lock = new();
    ClockNote? _showing;
    DateTime _shownAt;
    ClockNote? _lastShown;

    public void Add(ClockNote n)
    {
        lock (_lock)
        {
            _waiting.RemoveAll(w => w.Kind == n.Kind);
            _waiting.Add(n);
        }
    }

    public bool IsWaiting(string kind) { lock (_lock) return _waiting.Any(w => w.Kind == kind) || _showing?.Kind == kind; }

    public void Drop(string kind) { lock (_lock) _waiting.RemoveAll(w => w.Kind == kind); }

    /// <summary>
    /// The note to show now, or null (one is still showing, none is waiting, or now isn't the time). <paramref name="stillWanted"/>
    /// brings a note up to date just before it shows, or drops it (null) when its news is no longer true, like a new startup
    /// entry the owner already saw on the Startup screen.
    /// </summary>
    public ClockNote? Next(DateTime utcNow, bool gameInFront, bool fullScreenBusy, Func<ClockNote, ClockNote?>? stillWanted = null)
    {
        lock (_lock)
        {
            if (_showing is { } s && utcNow - _shownAt < TimeSpan.FromSeconds(s.Seconds) + Gap) return null;
            _showing = null;
            bool quiet = !gameInFront && !fullScreenBusy;
            foreach (var n in _waiting.OrderBy(w => w.Kind == ClockNote.Hog ? 0 : 1).ToList())
            {
                if (n.WaitForQuiet && !quiet) continue;
                _waiting.Remove(n);
                var show = stillWanted is null ? n : stillWanted(n);
                if (show is null) continue;
                _showing = show; _shownAt = utcNow; _lastShown = show;
                return show;
            }
            return null;
        }
    }

    /// <summary>Windows closed the note (it timed out or the owner closed it): the next one may come after the gap.</summary>
    public void Closed(DateTime utcNow)
    {
        lock (_lock)
        {
            // a late "closed" from an older note must not cut the gap after the one showing now
            if (_showing is not null && utcNow - _shownAt >= TimeSpan.FromSeconds(1)) _shownAt = utcNow - TimeSpan.FromSeconds(_showing.Seconds);
        }
    }

    /// <summary>The note that was clicked: always the last one shown, because a new note replaces the old one. Each counts once.</summary>
    public ClockNote? Clicked()
    {
        lock (_lock)
        {
            var n = _lastShown;
            _lastShown = null;
            return n;
        }
    }

    public int WaitingCount { get { lock (_lock) return _waiting.Count; } }
}
