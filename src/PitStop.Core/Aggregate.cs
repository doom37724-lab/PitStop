namespace PitStop.Core;

/// <summary>Works out per-program usage from two process samples taken a moment apart.</summary>
public static class Aggregate
{
    public static IReadOnlyList<AppUsage> ByApp(
        IReadOnlyCollection<ProcSample> prev,
        IReadOnlyCollection<ProcSample> curr,
        long elapsed100ns,
        int cores,
        IReadOnlyDictionary<int, double> gpuByPid,
        Func<ProcSample, string> nameOf,
        IReadOnlyDictionary<int, double>? gpuDrawByPid = null)
    {
        var before = new Dictionary<(int, long), ProcSample>(prev.Count);
        foreach (var p in prev) before[(p.Pid, p.CreateTime)] = p;

        double seconds = elapsed100ns / 1e7;
        var groups = new Dictionary<string, (double cpu, long mem, double io, double gpu, double draw, int n)>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in curr)
        {
            double cpu = 0, io = 0;
            if (elapsed100ns > 0 && before.TryGetValue((c.Pid, c.CreateTime), out var b))
            {
                cpu = Math.Max(0, c.CpuTime100ns - b.CpuTime100ns) * 100.0 / (elapsed100ns * (double)Math.Max(1, cores));
                io = Math.Max(0, c.IoBytes - b.IoBytes) / seconds;
            }
            gpuByPid.TryGetValue(c.Pid, out var gpu);

            var name = nameOf(c);
            groups.TryGetValue(name, out var g);
            groups[name] = (g.cpu + cpu, g.mem + c.PrivateWorkingSet, g.io + io, g.gpu + gpu, g.draw + (gpuDrawByPid?.GetValueOrDefault(c.Pid) ?? 0), g.n + 1);
        }

        return groups
            .Select(kv => new AppUsage(kv.Key, Math.Min(100, kv.Value.cpu), kv.Value.mem, kv.Value.io, Math.Min(100, kv.Value.gpu), kv.Value.n)
            {
                GpuDrawPercent = gpuDrawByPid is null ? null : Math.Min(100, kv.Value.draw),
            })
            .ToList();
    }
}
