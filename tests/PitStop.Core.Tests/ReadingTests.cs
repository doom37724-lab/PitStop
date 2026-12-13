using PitStop.Core;
using PitStop.Core.Native;

namespace PitStop.Core.Tests;

/// <summary>A memory reading that failed must be said as "not available", never shown as 0 or turned into a made-up share.</summary>
public class ReadingTests
{
    const long GB = 1024L * 1024 * 1024;
    static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0);

    static AppUsage App(string name, double cpu, long mem) => new(name, cpu, mem, 0, 0, 1);
    static Snapshot Known(params AppUsage[] apps) => new(10, 8 * GB, 16 * GB, 0, 0, apps, T0);
    static Snapshot Failed(params AppUsage[] apps) => new(10, null, null, 0, 0, apps, T0);

    [Fact]
    public void A_failed_windows_answer_is_no_reading_not_zero()
    {
        Assert.Null(SystemReader.Memory(ok: false, total: 0, free: 0));
        Assert.Null(SystemReader.Memory(ok: false, total: 16, free: 4));   // leftovers in the buffer don't count
        Assert.Null(SystemReader.Memory(ok: true, total: 0, free: 0));
        Assert.Null(SystemReader.Memory(ok: true, total: 16, free: 20));   // would give a negative number
        Assert.Equal((12L, 16L), SystemReader.Memory(ok: true, total: 16, free: 4));
    }

    [Fact]
    public void Share_and_text_say_not_available()
    {
        Assert.Null(Failed().MemPercent);
        Assert.Equal("Not available", Explain.MemoryInUse(Failed()));
        Assert.Equal(50, Known().MemPercent);
        Assert.Equal("8.0 GB of 16.0 GB", Explain.MemoryInUse(Known()));
    }

    [Fact]
    public void Headline_gives_the_size_but_no_made_up_share()
    {
        Assert.Equal("Chrome is using 3.0 GB of memory", Explain.MemoryLine(App("Chrome", 0, 3 * GB), null));
        Assert.Equal("Chrome is using 3.0 GB of memory", Explain.MemoryLine(App("Chrome", 0, 3 * GB), 0));
    }

    [Fact]
    public void Cpu_warnings_keep_working_when_memory_cannot_be_read()
    {
        var w = new HogWatch(new HogLimits(CpuPercent: 70, MemoryPercent: 40, Minutes: 3));
        var all = new List<HogWarning>();
        for (double m = 0; m <= 3; m += 0.5) all.AddRange(w.Feed(Failed(App("Game", 90, 12 * GB), App("Big", 1, 12 * GB)), T0.AddMinutes(m)));
        Assert.Equal("Game has been using 90% of your CPU for 3 minutes.", Assert.Single(all).Text);
    }

    [Fact]
    public void A_failed_memory_reading_starts_the_memory_clock_again_but_not_the_cpu_clock()
    {
        var w = new HogWatch(new HogLimits(CpuPercent: 70, MemoryPercent: 40, Minutes: 3));
        AppUsage big = App("Big", 1, 12 * GB), busy = App("Busy", 90, 0);
        var all = new List<(double at, HogWarning w)>();
        for (double m = 0; m <= 6; m += 0.5)
            all.AddRange(w.Feed(m == 2 ? Failed(big, busy) : Known(big, busy), T0.AddMinutes(m)).Select(x => (m, x)));
        Assert.Equal(3, all.Single(x => x.w.App == "Busy").at);
        Assert.Equal(5.5, all.Single(x => x.w.App == "Big").at);   // counted again from 2.5
    }
}
