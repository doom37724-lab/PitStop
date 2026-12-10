using System.Diagnostics;
using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>Takes one reading of the whole PC. Call about once a second. Changes nothing.</summary>
public sealed class Sampler : IDisposable
{
    readonly SystemReader _sys = new();
    readonly Pdh _pdh = new();
    readonly AppNames _names = new();
    List<ProcSample> _prev = new();
    long _prevTicks;

    /// <param name="full">false = cheap reading for the icon by the clock: programs, CPU and memory only (no disk/graphics card).</param>
    public Snapshot Sample(bool full = true)
    {
        long now = Stopwatch.GetTimestamp();
        var procs = ProcessReader.ReadAll();
        var cpu = _sys.CpuPercent();
        var (used, total) = SystemReader.Memory();
        var pdh = full ? _pdh.Collect() : Pdh.Skipped;

        long elapsed100ns = _prevTicks == 0 ? 0 : (long)((now - _prevTicks) * (1e7 / Stopwatch.Frequency));
        var apps = Aggregate.ByApp(_prev, procs, elapsed100ns, Environment.ProcessorCount, pdh.GpuByPid, _names.NameOf);

        _names.Prune(procs);
        _prev = procs;
        _prevTicks = now;
        return new Snapshot(cpu, used, total, pdh.DiskActive, pdh.GpuTotal, apps, DateTime.Now);
    }

    public void Dispose() => _pdh.Dispose();
}
