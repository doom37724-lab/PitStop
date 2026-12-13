namespace PitStop.Core;

/// <summary>One process as Windows reported it at one moment. Times are in 100-nanosecond units.</summary>
public sealed record ProcSample(int Pid, string ExeName, long CreateTime, long CpuTime100ns, long PrivateWorkingSet, long IoBytes)
{
    public int ParentPid { get; init; }
    /// <summary>0 = Windows services (not something the owner can close), 1+ = signed-in user's apps.</summary>
    public int SessionId { get; init; }
}

/// <summary>One program (all of its processes added together) over the last sample period.</summary>
public sealed record AppUsage(string Name, double CpuPercent, long MemoryBytes, double IoBytesPerSec, double GpuPercent, int ProcessCount)
{
    /// <summary>Like GpuPercent, without the card's separate video parts (recording, streaming, playing video), which don't take time from a game. Null = not worked out.</summary>
    public double? GpuDrawPercent { get; init; }
}

/// <summary>Everything the screen shows for one tick. Null means "could not be measured".</summary>
public sealed record Snapshot(
    double? CpuPercent,
    long? MemUsed,
    long? MemTotal,
    double? DiskActivePercent,
    double? GpuPercent,
    IReadOnlyList<AppUsage> Apps,
    DateTime TakenAt)
{
    /// <summary>The processes read for this tick (for the after-game report: which games are still running).</summary>
    public IReadOnlyList<ProcSample>? Processes { get; init; }
    /// <summary>The busiest thread of the process asked for (Sampler.ThreadsOf), in percent of one core. Null when not asked or not known.</summary>
    public double? BusiestThread { get; init; }
    /// <summary>Like GpuPercent, without the card's separate video parts (recording, streaming, playing video). Null = not read.</summary>
    public double? GpuDrawPercent { get; init; }
    /// <summary>The fullest graphics card's own memory, in percent. Only read with the graphics card numbers.</summary>
    public double? VramPercent { get; init; }

    /// <summary>Share of the PC's memory in use, or null when the reading failed.</summary>
    public double? MemPercent => MemUsed is { } used && MemTotal is > 0 ? 100.0 * used / MemTotal.Value : null;
}
