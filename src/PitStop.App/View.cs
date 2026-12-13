using System.Text.Json;
using PitStop.Core;

namespace PitStop.App;

/// <summary>What the page receives each second: numbers already turned into plain words.</summary>
static class View
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record Item(string Name, double Share, string Value, string Line);

    public static object From(Snapshot s)
    {
        var apps = s.Apps;

        var cpu = apps.OrderByDescending(a => a.CpuPercent).Take(5)
            .Select(a => new Item(a.Name, a.CpuPercent, Pct(a.CpuPercent), Explain.CpuLine(a))).ToList();
        // the share only sets how long the bar is; without the PC's total the bars are compared with the biggest program instead
        double memWhole = s.MemTotal is > 0 ? s.MemTotal.Value : Math.Max(1, apps.Count == 0 ? 1 : apps.Max(a => a.MemoryBytes));
        var mem = apps.OrderByDescending(a => a.MemoryBytes).Take(5)
            .Select(a => new Item(a.Name, 100.0 * a.MemoryBytes / memWhole, Explain.Bytes(a.MemoryBytes), Explain.MemoryLine(a, s.MemTotal))).ToList();
        double topIo = Math.Max(1, apps.Count == 0 ? 1 : apps.Max(a => a.IoBytesPerSec));
        var disk = apps.OrderByDescending(a => a.IoBytesPerSec).Take(5)
            .Select(a => new Item(a.Name, 100.0 * a.IoBytesPerSec / topIo, Explain.Bytes((long)a.IoBytesPerSec) + "/s", Explain.DiskLine(a))).ToList();
        var gpu = s.GpuPercent is null ? new List<Item>() : apps.OrderByDescending(a => a.GpuPercent).Take(5)
            .Select(a => new Item(a.Name, a.GpuPercent, Pct(a.GpuPercent), Explain.GpuLine(a))).ToList();

        // One honest headline per resource; say "nothing much" rather than inflate small numbers.
        var head = new List<object>
        {
            Head("memory", mem.FirstOrDefault()?.Line ?? "No memory readings."),
            Head("cpu", cpu.Count > 0 && cpu[0].Share >= 1 ? cpu[0].Line : "Nothing is using much of your CPU right now."),
            Head("disk", disk.Count > 0 && apps.Max(a => a.IoBytesPerSec) >= 100 * 1024 ? disk[0].Line : "Nothing is reading or writing much right now."),
            Head("gpu", s.GpuPercent is null ? "PitStop can't read the graphics card on this PC."
                : gpu.Count > 0 && gpu[0].Share >= 1 ? gpu[0].Line : "Nothing is using much of your graphics card right now."),
        };

        return new
        {
            type = "snapshot",
            cpu = s.CpuPercent,
            mem = s.MemPercent,   // null = the reading failed; the page says "Not available"
            memText = Explain.MemoryInUse(s),
            disk = s.DiskActivePercent,
            gpu = s.GpuPercent,
            headlines = head,
            lists = new { cpu, memory = mem, disk, gpu },
            programs = apps.Count,
            processes = apps.Sum(a => a.ProcessCount),
        };
    }

    static object Head(string kind, string line) => new { kind, line };
    static string Pct(double p) => p < 1 ? "<1%" : $"{Math.Round(p):0}%";
}
