using PitStop.Core;

namespace PitStop.Core.Tests;

public class HogWatchTests
{
    const long GB = 1024L * 1024 * 1024;
    static readonly DateTime T0 = new(2026, 12, 10, 20, 0, 0);
    static readonly HogLimits Limits = new(CpuPercent: 70, MemoryPercent: 40, Minutes: 3, CooldownMinutes: 30);

    static Snapshot Snap(params AppUsage[] apps) => new(10, 8 * GB, 16 * GB, 0, 0, apps, T0);
    static AppUsage Chrome(long mem = 7 * GB, double cpu = 1) => new("Chrome", cpu, mem, 0, 0, 20);

    /// <summary>Feeds the same reading every 30 seconds from minute a to minute b (inclusive); returns all warnings.</summary>
    static List<HogWarning> Run(HogWatch w, Snapshot s, double fromMin, double toMin)
    {
        var all = new List<HogWarning>();
        for (double m = fromMin; m <= toMin + 1e-9; m += 0.5) all.AddRange(w.Feed(s, T0.AddMinutes(m)));
        return all;
    }

    [Fact]
    public void Warns_once_after_staying_over_the_limit_for_the_whole_time()
    {
        var w = new HogWatch(Limits);
        Assert.Empty(Run(w, Snap(Chrome()), 0, 2.5));
        var hit = Assert.Single(Run(w, Snap(Chrome()), 3, 10));
        Assert.Equal("Chrome", hit.App);
        Assert.Equal("Chrome has been using 7.0 GB of memory (44%) for 3 minutes.", hit.Text);
    }

    [Fact]
    public void Dipping_below_the_limit_starts_the_clock_again()
    {
        var w = new HogWatch(Limits);
        Run(w, Snap(Chrome()), 0, 2);
        Run(w, Snap(Chrome(mem: 2 * GB)), 2.5, 2.5);
        Assert.Empty(Run(w, Snap(Chrome()), 3, 5.5));   // clock restarted at 3
        Assert.Single(Run(w, Snap(Chrome()), 6, 6));
    }

    [Fact]
    public void At_most_one_warning_per_program_every_30_minutes()
    {
        var w = new HogWatch(Limits);
        Assert.Single(Run(w, Snap(Chrome()), 0, 32.5));    // warned at 3, quiet until 33
        Assert.Single(Run(w, Snap(Chrome()), 33, 34));
    }

    [Fact]
    public void Cpu_hog_is_worded_plainly()
    {
        var w = new HogWatch(Limits);
        var game = new AppUsage("Fortnite", 82.4, 1 * GB, 0, 0, 1);
        var hit = Assert.Single(Run(w, Snap(game), 0, 3));
        Assert.Equal("Fortnite has been using 82% of your CPU for 3 minutes.", hit.Text);
    }

    [Fact]
    public void PitStop_never_warns_about_itself()
    {
        var w = new HogWatch(Limits);
        Assert.Empty(Run(w, Snap(new AppUsage("PitStop", 90, 10 * GB, 0, 0, 1)), 0, 10));
    }

    [Fact]
    public void A_long_gap_between_readings_does_not_count_as_staying_over()
    {
        // e.g. the PC was asleep: two readings minutes apart with nothing in between prove nothing.
        var w = new HogWatch(Limits);
        w.Feed(Snap(Chrome()), T0);
        Assert.Empty(w.Feed(Snap(Chrome()), T0.AddMinutes(3)));
        Assert.Empty(Run(w, Snap(Chrome()), 3.5, 5.5));
        Assert.Single(Run(w, Snap(Chrome()), 6, 6));
    }

    [Fact]
    public void Turned_off_means_no_warnings()
    {
        var w = new HogWatch(Limits) { Enabled = false };
        Assert.Empty(Run(w, Snap(Chrome()), 0, 10));
    }

    [Fact]
    public void Short_times_are_said_in_seconds()
    {
        var w = new HogWatch(Limits with { Minutes = 0.5 });
        var hit = Assert.Single(Run(w, Snap(Chrome()), 0, 1));
        Assert.EndsWith("for 30 seconds.", hit.Text);
    }
}
