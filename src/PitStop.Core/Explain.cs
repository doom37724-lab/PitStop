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

    public static string MemoryLine(AppUsage a, long memTotal)
    {
        var share = memTotal > 0 ? Math.Round(100.0 * a.MemoryBytes / memTotal, MidpointRounding.AwayFromZero) : 0;
        return $"{a.Name} is using {Bytes(a.MemoryBytes)} of memory ({share.ToString(Inv)}%)";
    }

    public static string CpuLine(AppUsage a) => $"{a.Name} is using {Pct(a.CpuPercent)} of your CPU";

    public static string DiskLine(AppUsage a) => $"{a.Name} is reading/writing {Bytes((long)a.IoBytesPerSec)}/s";

    public static string GpuLine(AppUsage a) => $"{a.Name} is using {Pct(a.GpuPercent)} of your graphics card";
}
