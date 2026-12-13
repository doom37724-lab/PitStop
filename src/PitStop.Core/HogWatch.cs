using System.Globalization;

namespace PitStop.Core;

/// <summary>When to warn: one program over these limits for this many minutes, at most once per cooldown.</summary>
public sealed record HogLimits(double CpuPercent = 70, double MemoryPercent = 40, double Minutes = 3, double CooldownMinutes = 30);

public sealed record HogWarning(string App, string Text);

/// <summary>
/// Watches readings over time and says when one program has hogged the CPU or memory for a while.
/// Pure logic: it only reads snapshots and never changes anything.
/// </summary>
public sealed class HogWatch(HogLimits limits)
{
    /// <summary>Readings further apart than this (e.g. the PC slept) don't count as "still over".</summary>
    static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(60);
    static readonly string[] NeverWarnAbout = ["PitStop"];

    public HogLimits Limits { get; set; } = limits;
    public bool Enabled { get; set; } = true;

    readonly Dictionary<string, DateTime> _cpuSince = new(), _memSince = new(), _lastWarned = new();
    DateTime _lastFeed = DateTime.MinValue;

    public List<HogWarning> Feed(Snapshot s, DateTime now)
    {
        var gap = now - _lastFeed;
        // a long gap (the PC slept) or the clock going backwards: start counting again
        if (gap > MaxGap || gap < TimeSpan.Zero) { _cpuSince.Clear(); _memSince.Clear(); }
        _lastFeed = now;
        bool memKnown = s.MemTotal is > 0;
        if (!memKnown) _memSince.Clear();   // the memory reading failed: it proves nothing, so memory starts counting again. CPU carries on.
        var result = new List<HogWarning>();
        var seen = new HashSet<string>();

        foreach (var a in s.Apps)
        {
            if (NeverWarnAbout.Contains(a.Name, StringComparer.OrdinalIgnoreCase)) continue;
            seen.Add(a.Name);
            double memPct = memKnown ? 100.0 * a.MemoryBytes / s.MemTotal!.Value : 0;
            bool cpuOver = Track(_cpuSince, a.Name, a.CpuPercent >= Limits.CpuPercent, now);
            bool memOver = memKnown && Track(_memSince, a.Name, memPct >= Limits.MemoryPercent, now);
            if (!Enabled || !(cpuOver || memOver)) continue;
            if (_lastWarned.TryGetValue(a.Name, out var last) && now >= last && now - last < TimeSpan.FromMinutes(Limits.CooldownMinutes)) continue;

            _lastWarned[a.Name] = now;
            string mins = Limits.Minutes < 1 ? $"{Math.Round(Limits.Minutes * 60).ToString(CultureInfo.InvariantCulture)} seconds"
                : Limits.Minutes == 1 ? "1 minute" : $"{Limits.Minutes.ToString(CultureInfo.InvariantCulture)} minutes";
            string what = memOver
                ? $"{Explain.Bytes(a.MemoryBytes)} of memory ({Math.Round(memPct, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)}%)"
                : $"{Math.Round(a.CpuPercent, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture)}% of your CPU";
            result.Add(new HogWarning(a.Name, $"{a.Name} has been using {what} for {mins}."));
        }

        // programs that closed stop being tracked
        foreach (var gone in _cpuSince.Keys.Where(k => !seen.Contains(k)).ToList()) _cpuSince.Remove(gone);
        foreach (var gone in _memSince.Keys.Where(k => !seen.Contains(k)).ToList()) _memSince.Remove(gone);
        return result;
    }

    /// <summary>True when the program has been over the limit for the full time.</summary>
    bool Track(Dictionary<string, DateTime> since, string app, bool over, DateTime now)
    {
        if (!over) { since.Remove(app); return false; }
        if (!since.TryGetValue(app, out var start)) { since[app] = now; return false; }
        return now - start >= TimeSpan.FromMinutes(Limits.Minutes) - TimeSpan.FromSeconds(0.5);
    }
}
