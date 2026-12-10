namespace PitStop.Core;

/// <summary>One process as Windows reported it at one moment. Times are in 100-nanosecond units.</summary>
public sealed record ProcSample(int Pid, string ExeName, long CreateTime, long CpuTime100ns, long PrivateWorkingSet, long IoBytes)
{
    public int ParentPid { get; init; }
    /// <summary>0 = Windows services (not something the owner can close), 1+ = signed-in user's apps.</summary>
    public int SessionId { get; init; }
}

/// <summary>One program (all of its processes added together) over the last sample period.</summary>
public sealed record AppUsage(string Name, double CpuPercent, long MemoryBytes, double IoBytesPerSec, double GpuPercent, int ProcessCount);

/// <summary>Everything the screen shows for one tick. Null means "could not be measured".</summary>
public sealed record Snapshot(
    double? CpuPercent,
    long MemUsed,
    long MemTotal,
    double? DiskActivePercent,
    double? GpuPercent,
    IReadOnlyList<AppUsage> Apps,
    DateTime TakenAt);
