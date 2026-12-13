using System.Globalization;

namespace PitStop.Core;

/// <summary>Turns numbers into short plain-English sentences.</summary>
public static class Explain
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string Bytes(long b)
    {
        const double K = 1024, M = K * 1024, G = M * 1024;
        if (b < 0) b = 0;
        if (b < K) return $"{b} B";
        if (b < M) return $"{Math.Round(b / K, MidpointRounding.AwayFromZero).ToString(Inv)} KB";
        if (b < G) return $"{Math.Round(b / M, MidpointRounding.AwayFromZero).ToString(Inv)} MB";
        return $"{(b / G).ToString("0.0", Inv)} GB";
    }

    static string Pct(double p) => p < 1 ? "less than 1%" : $"{Math.Round(p, MidpointRounding.AwayFromZero).ToString(Inv)}%";

    /// <summary>The share is left out when PitStop doesn't know how much memory the PC has: no made-up percentages.</summary>
    public static string MemoryLine(AppUsage a, long? memTotal)
    {
        var line = $"{a.Name} is using {Bytes(a.MemoryBytes)} of memory";
        return memTotal is > 0 ? $"{line} ({Math.Round(100.0 * a.MemoryBytes / memTotal.Value, MidpointRounding.AwayFromZero).ToString(Inv)}%)" : line;
    }

    /// <summary>"9.8 GB of 16.0 GB", or "Not available" when the reading failed.</summary>
    public static string MemoryInUse(Snapshot s) =>
        s.MemUsed is { } used && s.MemTotal is > 0 ? $"{Bytes(used)} of {Bytes(s.MemTotal.Value)}" : "Not available";

    public static string CpuLine(AppUsage a) => $"{a.Name} is using {Pct(a.CpuPercent)} of your CPU";

    public static string DiskLine(AppUsage a) => $"{a.Name} is reading/writing {Bytes((long)a.IoBytesPerSec)}/s";

    public static string GpuLine(AppUsage a) => $"{a.Name} is using {Pct(a.GpuPercent)} of your graphics card";
}
