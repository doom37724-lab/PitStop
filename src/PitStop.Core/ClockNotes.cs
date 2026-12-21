namespace PitStop.Core;

/// <summary>
/// One note by the clock. View = the screen a click opens (null = Overview); Report = the after-game report to open with it.
/// WaitForQuiet = never while a game or anything full-screen is in front.
/// </summary>
public sealed record ClockNote(string Kind, string Title, string Text, string? View, string? Report = null, bool WaitForQuiet = true, int Seconds = 10)
{
    public const string Hog = "hog", Weekly = "weekly", Game = "game", Startup = "startup", Version = "version", Tip = "tip", Back = "back";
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
    /// <summary>
    /// Windows decides how long a note stays up (the owner's "show notifications for" setting, 5 seconds to 5 minutes), and says
    /// when it's gone. Without that word, the next note waits this long, so it never replaces one still on screen.
    /// </summary>
    public static readonly TimeSpan LongestShow = TimeSpan.FromSeconds(60);
    readonly List<ClockNote> _waiting = [];
    readonly object _lock = new();
    ClockNote? _showing;
    DateTime _shownAt, _freeAt;
    ClockNote? _lastShown;

    public void Add(ClockNote n)
    {
        lock (_lock)
        {
            _waiting.RemoveAll(w => w.Kind == n.Kind);
            _waiting.Add(n);
        }
    }

    /// <summary>A note of this kind is waiting, or still on screen.</summary>
    public bool IsWaiting(string kind) => IsWaiting(kind, DateTime.UtcNow);

    public bool IsWaiting(string kind, DateTime utcNow)
    {
        lock (_lock) return _waiting.Any(w => w.Kind == kind) || (_showing?.Kind == kind && utcNow < _freeAt);
    }

    /// <summary>A note of this kind is in the queue and hasn't been shown yet.</summary>
    public bool NotShownYet(string kind) { lock (_lock) return _waiting.Any(w => w.Kind == kind); }

    public void Drop(string kind) { lock (_lock) _waiting.RemoveAll(w => w.Kind == kind); }

    /// <summary>
    /// The note to show now, or null (one is still showing, none is waiting, or now isn't the time). <paramref name="stillWanted"/>
    /// brings a note up to date just before it shows, or drops it (null) when its news is no longer true, like a new startup
    /// entry the owner already saw on the Startup screen. It runs outside the queue's lock (it may read or save a file).
    /// </summary>
    public ClockNote? Next(DateTime utcNow, bool gameInFront, bool fullScreenBusy, Func<ClockNote, ClockNote?>? stillWanted = null)
    {
        bool quiet = !gameInFront && !fullScreenBusy;
        while (true)
        {
            ClockNote? n;
            lock (_lock)
            {
                if (_showing is not null && utcNow < _freeAt) return null;
                _showing = null;
                n = _waiting.OrderBy(w => w.Kind == ClockNote.Hog ? 0 : 1).FirstOrDefault(w => !w.WaitForQuiet || quiet);
                if (n is null) return null;
                _waiting.Remove(n);
            }
            var show = stillWanted is null ? n : stillWanted(n);
            if (show is null) continue;
            lock (_lock)
            {
                if (_showing is not null) { _waiting.Insert(0, show); return null; }   // another thread showed one meanwhile: wait its turn
                _showing = show; _shownAt = utcNow; _lastShown = show;
                var hold = TimeSpan.FromSeconds(show.Seconds) > LongestShow ? TimeSpan.FromSeconds(show.Seconds) : LongestShow;
                _freeAt = utcNow + hold + Gap;
                return show;
            }
        }
    }

    /// <summary>
    /// Windows closed the note (it timed out or the owner closed it): the next one may come after the gap. A click after this
    /// (from Windows' list of notes) opens just the window, never another note's screen.
    /// </summary>
    public void Closed(DateTime utcNow)
    {
        lock (_lock)
        {
            // a late "closed" from an older note must not end the one showing now
            if (_showing is not null && utcNow - _shownAt >= TimeSpan.FromSeconds(1))
            {
                _freeAt = utcNow + Gap;
                _lastShown = null;
            }
        }
    }

    /// <summary>The note that was clicked: always the last one shown, because a new note replaces the old one. Each counts once.</summary>
    public ClockNote? Clicked()
    {
        lock (_lock)
        {
            var n = _lastShown;
            _lastShown = null;
            // a click closes the note: the next one may come soon after
            if (n is not null && ReferenceEquals(n, _showing)) _freeAt = _shownAt + TimeSpan.FromSeconds(1) + Gap;
            return n;
        }
    }

    public int WaitingCount { get { lock (_lock) return _waiting.Count; } }
}
