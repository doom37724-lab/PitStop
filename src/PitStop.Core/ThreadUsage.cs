namespace PitStop.Core;

/// <summary>
/// The busiest thread of one process between two readings, in percent of one processor core. Pure arithmetic on numbers
/// Windows already gave in the process list, so it can be tested with made-up threads.
/// </summary>
public sealed class ThreadUsage
{
    (int pid, long created) _who;
    Dictionary<long, long> _before = [];
    long _beforeAt;
    static readonly long MaxGap100ns = GameWatch.MaxStep.Ticks;

    /// <param name="at100ns">When the reading was taken, in 100-nanosecond units (any steady clock).</param>
    public double? Busiest(int pid, long created, IReadOnlyList<(long id, long cpu)>? threads, long at100ns)
    {
        if (threads is null) { _before = []; _who = default; return null; }
        var now = new Dictionary<long, long>(threads.Count);
        foreach (var (id, cpu) in threads) now[id] = cpu;
        double? result = null;
        long elapsed = at100ns - _beforeAt;
        // a long gap (the PC slept, or the game was in the background) would spread the busy time out: start over instead
        if (_who == (pid, created) && elapsed > 0 && elapsed <= MaxGap100ns && _before.Count > 0)
        {
            double best = 0; bool matched = false;
            foreach (var (id, cpu) in now)
                if (_before.TryGetValue(id, out var old) && cpu >= old) { matched = true; best = Math.Max(best, (cpu - old) * 100.0 / elapsed); }
            result = matched ? Math.Min(100, best) : null;   // no thread seen both times: can't tell, not 0
        }
        _who = (pid, created); _before = now; _beforeAt = at100ns;
        return result;
    }
}
