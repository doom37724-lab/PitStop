using System.Diagnostics;

namespace PitStop.Core;

/// <summary>One error, as it happened. The text is raw: <see cref="TestReport"/> hides anything personal before it's shown.</summary>
public sealed record ErrorEntry(DateTime When, string Where, string What, int Times);

/// <summary>The last 20 errors, in memory only: never saved, never sent, and gone when PitStop closes.</summary>
public sealed class ErrorLog
{
    public const int Max = 20;
    const int MaxText = 2000;
    public static readonly ErrorLog Shared = new();

    readonly List<ErrorEntry> _items = [];
    readonly object _lock = new();

    /// <summary>Newest last.</summary>
    public IReadOnlyList<ErrorEntry> Recent { get { lock (_lock) return _items.ToList(); } }

    public void Add(string where, Exception ex)
    {
        string what;
        try { what = Describe(ex); } catch { what = ex.GetType().Name; } // noting an error must never cause another one
        if (what.Length > MaxText) what = what[..MaxText];
        lock (_lock)
        {
            // the same error again (like one that comes back every second) is counted, so it can't push the others out
            int i = _items.FindIndex(e => e.Where == where && e.What == what);
            int times = 1;
            if (i >= 0) { times += _items[i].Times; _items.RemoveAt(i); }
            _items.Add(new(DateTime.Now, where, what, times));
            if (_items.Count > Max) _items.RemoveAt(0);
        }
    }

    /// <summary>Which parts of PitStop it passed through (no file names or line numbers), then what kind of error, its code and message.</summary>
    static string Describe(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null && parts.Count < 3; e = e.InnerException) parts.Add($"{e.GetType().Name} (0x{e.HResult:X8}): {e.Message}");
        var at = string.Join(" < ", new StackTrace(ex, false).GetFrames().Take(6).Select(f => f.GetMethod()).Where(m => m is not null).Select(m => $"{m!.DeclaringType?.Name}.{m.Name}"));
        return (at == "" ? "" : "at " + at + "\n") + string.Join("\n", parts); // a long message can be cut short, so it goes last
    }
}
