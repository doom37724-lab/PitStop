using System.Diagnostics;
using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>Takes one reading of the whole PC. Call about once a second. Changes nothing.</summary>
public sealed class Sampler : IDisposable
{
    readonly SystemReader _sys = new();
    readonly Pdh _pdh = new();
    readonly AppNames _names = new();
    readonly ThreadUsage _threads = new();
    List<ProcSample> _prev = new();
    long _prevTicks;

    /// <summary>A process whose busiest thread should be measured (the game in front), as pid and start time; default = none.</summary>
    public (int pid, long created) ThreadsOf { get; set; }
    /// <summary>Read each graphics card's memory total (once) so graphics memory can be shown in percent. Only while a game is followed.</summary>
    public bool WantVram { get; set; }

    /// <param name="full">false = cheap reading for the icon by the clock: programs, CPU and memory only (no disk/graphics card).</param>
    public Snapshot Sample(bool full = true)
    {
        long now = Stopwatch.GetTimestamp();
        var who = ThreadsOf;
        var procs = ProcessReader.ReadAll(who.pid, out var threads);
        // the pid could belong to a new process by now: only measure the one that started at that moment
        if (threads is not null && !procs.Any(p => p.Pid == who.pid && p.CreateTime == who.created)) threads = null;
        // with no game in front the old thread times are forgotten, so a game coming back starts fresh
        double? busiest = _threads.Busiest(who.pid, who.created, who.pid == 0 ? null : threads, (long)(now * (1e7 / Stopwatch.Frequency)));
        var cpu = _sys.CpuPercent();
        var mem = SystemReader.Memory();
        var pdh = full ? _pdh.Collect() : Pdh.Skipped;

        long elapsed100ns = _prevTicks == 0 ? 0 : (long)((now - _prevTicks) * (1e7 / Stopwatch.Frequency));
        var apps = Aggregate.ByApp(_prev, procs, elapsed100ns, Environment.ProcessorCount, pdh.GpuByPid, _names.NameOf, pdh.GpuDrawByPid);

        _names.Prune(procs);
        _prev = procs;
        _prevTicks = now;
        double? vram = full && WantVram ? VideoMemory.FullestPercent(pdh.VramUsed, VideoMemory.Totals(pdh.VramUsed?.Keys)) : null;
        return new Snapshot(cpu, mem?.used, mem?.total, pdh.DiskActive, pdh.GpuTotal, apps, DateTime.Now)
        {
            Processes = procs, BusiestThread = busiest, VramPercent = vram, GpuDrawPercent = pdh.GpuDrawTotal,
        };
    }

    /// <summary>The friendly name PitStop shows for a process (the same one the screens use).</summary>
    public string NameOf(ProcSample p) => _names.NameOf(p);

    public void Dispose() => _pdh.Dispose();
}
