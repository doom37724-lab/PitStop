using PitStop.Core;

namespace PitStop.Core.Tests;

public class AggregateTests
{
    // 1 second in 100 ns units
    const long Sec = 10_000_000;
    static string Name(ProcSample p) => p.ExeName.Replace(".exe", "");
    static readonly Dictionary<int, double> NoGpu = new();

    [Fact]
    public void Processes_of_one_program_are_added_together()
    {
        var prev = new[] { new ProcSample(1, "chrome.exe", 100, 0, 100, 0), new ProcSample(2, "chrome.exe", 100, 0, 200, 0) };
        var curr = new[] { new ProcSample(1, "chrome.exe", 100, Sec / 4, 100, 0), new ProcSample(2, "chrome.exe", 100, Sec / 4, 200, 0) };
        var apps = Aggregate.ByApp(prev, curr, Sec, 4, NoGpu, Name);
        var chrome = Assert.Single(apps);
        Assert.Equal(2, chrome.ProcessCount);
        Assert.Equal(300, chrome.MemoryBytes);
        // 0.5 s of CPU over 1 s on 4 cores = 12.5%
        Assert.Equal(12.5, chrome.CpuPercent, 3);
    }

    [Fact]
    public void New_process_gets_no_cpu_value_yet()
    {
        var curr = new[] { new ProcSample(7, "game.exe", 500, 50 * Sec, 10, 999) };
        var app = Assert.Single(Aggregate.ByApp([], curr, Sec, 8, NoGpu, Name));
        Assert.Equal(0, app.CpuPercent);
        Assert.Equal(0, app.IoBytesPerSec);
        Assert.Equal(10, app.MemoryBytes);
    }

    [Fact]
    public void Reused_pid_with_new_create_time_is_treated_as_new()
    {
        var prev = new[] { new ProcSample(7, "a.exe", 100, 90 * Sec, 1, 0) };
        var curr = new[] { new ProcSample(7, "b.exe", 200, 1 * Sec, 1, 0) };
        var app = Assert.Single(Aggregate.ByApp(prev, curr, Sec, 1, NoGpu, Name));
        Assert.Equal(0, app.CpuPercent);   // never negative
    }

    [Fact]
    public void Cpu_is_clamped_to_100()
    {
        var prev = new[] { new ProcSample(1, "x.exe", 1, 0, 0, 0) };
        var curr = new[] { new ProcSample(1, "x.exe", 1, 5 * Sec, 0, 0) };
        Assert.Equal(100, Assert.Single(Aggregate.ByApp(prev, curr, Sec, 1, NoGpu, Name)).CpuPercent);
    }

    [Fact]
    public void Io_rate_and_gpu_are_per_program()
    {
        var prev = new[] { new ProcSample(1, "d.exe", 1, 0, 0, 1000), new ProcSample(2, "d.exe", 1, 0, 0, 0) };
        var curr = new[] { new ProcSample(1, "d.exe", 1, 0, 0, 3000), new ProcSample(2, "d.exe", 1, 0, 0, 1000) };
        var gpu = new Dictionary<int, double> { [1] = 4, [2] = 3 };
        var app = Assert.Single(Aggregate.ByApp(prev, curr, 2 * Sec, 1, gpu, Name));
        Assert.Equal(1500, app.IoBytesPerSec, 3); // 3000 bytes over 2 s
        Assert.Equal(7, app.GpuPercent, 3);
    }
}
