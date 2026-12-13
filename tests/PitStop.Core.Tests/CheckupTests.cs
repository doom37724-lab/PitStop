using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>
/// The PC checkup, judged on made-up PCs. Nothing real is read: every reading here is invented, including the raw bytes
/// Windows would hand over, so these run on any OS. Many of them feed in no answer, zeros and nonsense, because PitStop must
/// say "Can't tell" then, never guess and never show a 0.
/// </summary>
public class CheckupTests
{
    static readonly long GB = 1L << 30;
    static MonitorReading Screen(string? name, double? cur, double? best, bool builtIn = false, int w = 2560, int h = 1440) => new(name, builtIn, w, h, cur, best);
    static PowerReading Plugged(PowerPlan plan = PowerPlan.Balanced, bool laptop = false, bool saver = false, PowerMode mode = PowerMode.None) =>
        new(laptop ? false : null, laptop, saver, plan, null, mode);
    static PowerReading OnBattery(PowerPlan plan = PowerPlan.Balanced, bool saver = false) => new(true, true, saver, plan, null, PowerMode.None);

    /// <summary>Whatever the answer, it never scares and never invents numbers.</summary>
    static void Calm(CheckResult r)
    {
        foreach (var text in new[] { r.Title, r.Found, r.Why, r.WhatToDo }.Concat(r.Details))
        {
            Assert.False(string.IsNullOrWhiteSpace(text), r.Id);
            foreach (var bad in new[] { "at risk", "danger", "critical", "score", "infected", "urgent", "!", " 0 Hz", " 0 MT/s", "NaN", "Infinity", "-1" })
                Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- screens ----------

    [Fact]
    public void Two_screens_where_one_runs_below_its_best_is_worth_a_look_and_names_that_one()
    {
        var r = Checkup.Refresh([Screen("Big screen", 144, 144), Screen("Side screen", 60, 165)], null);
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("Side screen", r.Found);
        Assert.DoesNotContain("Big screen", r.Found);
        Assert.Contains(r.Details, d => d.Contains("60 Hz") && d.Contains("165 Hz"));
        Assert.Equal("Open display settings", r.Settings);
    }

    [Theory]
    [InlineData(59.94, 60)]
    [InlineData(59, 60)]
    [InlineData(143.856, 144)]
    [InlineData(119.88, 120)]
    [InlineData(60, 60)]
    public void Rates_that_are_the_same_thing_count_as_the_best(double cur, double best)
    {
        var r = Checkup.Refresh([Screen("Screen", cur, best)], null);
        Assert.Equal(Verdict.Good, r.Verdict);
        Calm(r);
    }

    [Fact]
    public void A_laptop_screen_turned_down_on_battery_is_normal()
    {
        var r = Checkup.Refresh([Screen(null, 60, 120, builtIn: true)], OnBattery());
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains(r.Details, d => d.Contains("battery"));
        Assert.Contains(r.Details, d => d.StartsWith("Built-in screen"));
        // plugged in, it's worth a look, with a word about laptops doing it on purpose
        var plugged = Checkup.Refresh([Screen(null, 60, 120, builtIn: true)], Plugged(laptop: true));
        Assert.Equal(Verdict.WorthALook, plugged.Verdict);
        Assert.Contains("on purpose", plugged.Details[0]);
    }

    [Fact]
    public void No_answer_zero_and_nonsense_rates_are_cant_tell_never_zero()
    {
        foreach (var screens in new IReadOnlyList<MonitorReading>?[]
        {
            null, [],
            [Screen("A", null, null)], [Screen("A", 0, 0)], [Screen("A", 1, 60)], [Screen("A", 60, 1)], [Screen("A", double.NaN, 60)],
            [Screen("A", 60, double.PositiveInfinity)], [Screen("A", -60, 144)], [Screen("A", 99999, 144)], [Screen("A", 60, 144, w: 0, h: 0)],
        })
        {
            var r = Checkup.Refresh(screens, null);
            Assert.Equal(Verdict.CantTell, r.Verdict);
            Calm(r);
        }
    }

    [Fact]
    public void One_clear_screen_and_one_unclear_is_good_and_says_what_it_couldnt_tell()
    {
        var r = Checkup.Refresh([Screen("A", 144, 144), Screen(null, null, 60)], null);
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("couldn't tell", r.Found);
        Assert.Contains(r.Details, d => d.StartsWith("Screen 2"));
    }

    [Fact]
    public void A_current_rate_above_the_listed_best_is_not_a_problem() =>
        Assert.Equal(Verdict.Good, Checkup.Refresh([Screen("A", 75, 60)], null).Verdict);

    // ---------- memory ----------

    [Fact]
    public void Memory_below_its_rated_speed_is_worth_a_look_and_never_pushes_overclocking()
    {
        var r = Checkup.Memory([new("DIMM A1", 3200, 2133), new("DIMM B1", 3200, 2133)], laptop: false);
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("2133 MT/s", r.Found);
        Assert.Contains("3200 MT/s", r.Found);
        Assert.Contains("XMP", r.WhatToDo);
        Assert.Contains("never changes it", r.WhatToDo);
        Assert.Null(r.Settings);   // there's no Windows page for this, and PitStop never touches the BIOS
    }

    [Fact]
    public void Memory_at_its_standard_speed_is_cant_tell_because_the_box_speed_is_unknown()
    {
        var r = Checkup.Memory([new(null, 4800, 4800)], laptop: true);
        Calm(r);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("box", r.Found);
        Assert.Contains("laptops", r.WhatToDo);
        Assert.Contains(r.Details, d => d.StartsWith("Memory 1"));
    }

    [Fact]
    public void Memory_above_its_standard_speed_means_xmp_is_already_on() =>
        Assert.Equal(Verdict.Good, Checkup.Memory([new("A", 2133, 3600), new("B", 2133, 3600)], null).Verdict);

    [Fact]
    public void Memory_with_no_answer_zero_or_nonsense_is_cant_tell()
    {
        foreach (var mods in new IReadOnlyList<MemoryModule>?[]
        {
            null, [], [new(null, null, null)], [new("A", 0, 0)], [new("A", 65535, 3200)], [new("A", 3200, 7)], [new("A", -1, 3200)], [new("A", int.MaxValue, 3200)],
        })
        {
            var r = Checkup.Memory(mods, null);
            Assert.Equal(Verdict.CantTell, r.Verdict);
            Calm(r);
        }
    }

    [Fact]
    public void Memory_reported_at_half_its_speed_is_cant_tell_not_slow()
    {
        // older PCs report the clock (half the speed); that's very likely the same speed written two ways
        var r = Checkup.Memory([new("A", 3200, 1600), new("B", 3200, 1600)], laptop: false);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains(r.Details, d => d.Contains("two ways"));
        Calm(r);
    }

    [Fact]
    public void Slow_memory_on_a_laptop_is_cant_tell_because_it_usually_cant_be_changed()
    {
        var r = Checkup.Memory([new("A", 5600, 4800)], laptop: true);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("laptops", r.Why);
        Assert.DoesNotContain("XMP", r.WhatToDo);
        Calm(r);
        Assert.Contains("processors and motherboards", Checkup.Memory([new("A", 5600, 4800)], laptop: false).Why);
    }

    [Fact]
    public void One_slow_stick_among_fine_ones_is_still_worth_a_look() =>
        Assert.Equal(Verdict.WorthALook, Checkup.Memory([new("A", 3200, 3200), new("B", 3200, 2400), new("C", null, null)], null).Verdict);

    // ---------- games on a hard disk ----------

    static InstalledApp App(string name, string? location) => new($@"HKLM\X\{name}", name, null, null, null, null, null, false, "x") { Location = location };
    static DiskReading Disk(int n, string letter, StorageBus bus, bool? seek, bool? resting = false, bool? predict = false) =>
        new(n, "Made-up disk " + n, [letter], bus, bus == StorageBus.Usb, resting, seek, predict);

    [Fact]
    public void Games_are_found_in_steam_libraries_and_games_folders_but_launchers_and_pitstop_are_not()
    {
        var games = Checkup.Games([
            App("Space Trucks", @"D:\SteamLibrary\steamapps\common\Space Trucks"),
            App("Cave Story Remix", @"C:\Program Files\Epic Games\CaveStory"),
            App("Kart Racer", @"E:\XboxGames\Kart Racer"),
            App("Puzzle Box", @"F:\Games\Puzzle Box"),
            App("Epic Games Launcher", @"C:\Program Files (x86)\Epic Games\Launcher"),
            App("Steam", @"C:\Program Files (x86)\Steam"),
            App("Word Thing", @"C:\Program Files\Word Thing"),
            App("PitStop", @"C:\Games\PitStop"),
            App("No Folder", null),
            App("Games", @"C:\Games"),   // the Games folder itself isn't a game
            App("Epic Online Services", @"C:\Program Files (x86)\Epic Games\Epic Online Services"),
            App("Rockstar Games Social Club", @"C:\Program Files\Rockstar Games\Social Club"),
            App("Wallpaper Engine", @"D:\SteamLibrary\steamapps\common\wallpaper_engine"),
            App("SteamVR", @"D:\SteamLibrary\steamapps\common\SteamVR"),
            App("Microsoft Visual C++ 2015 Redistributable", @"D:\Games\Redist"),
            App("EasyAntiCheat", @"D:\Games\EasyAntiCheat"),
        ])!;
        Assert.Equal(["Space Trucks", "Cave Story Remix", "Kart Racer", "Puzzle Box"], games.Select(g => g.Name));
        Assert.Null(Checkup.Games((IEnumerable<InstalledApp>?)null));
        // games with "java", "python" or "runtime" in their name are still games
        Assert.Single(Checkup.Games([App("Python Runtime Racer", @"D:\Games\PRR")])!);
    }

    [Fact]
    public void A_game_on_a_clear_hard_disk_is_worth_a_look()
    {
        var games = new List<Checkup.Game> { new("Space Trucks", @"D:\SteamLibrary\steamapps\common\Space Trucks"), new("Kart Racer", @"C:\Games\Kart Racer") };
        var disks = new[] { Disk(0, "C:", StorageBus.Nvme, false), Disk(1, "D:", StorageBus.Sata, true) };
        var r = Checkup.Games(games, disks);
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("Space Trucks", r.Found);
        Assert.Contains("D:", r.Found);
        Assert.Contains("doesn't move games", r.WhatToDo);
    }

    [Fact]
    public void Usb_pools_virtual_resting_and_untyped_drives_are_never_called_hard_disks()
    {
        var game = new List<Checkup.Game> { new("Space Trucks", @"D:\Games\Space Trucks") };
        foreach (var disks in new DiskReading[][]
        {
            [Disk(1, "D:", StorageBus.Usb, true)],
            [Disk(1, "D:", StorageBus.Spaces, true)],
            [Disk(1, "D:", StorageBus.Raid, true)],
            [Disk(1, "D:", StorageBus.Virtual, true)],
            [Disk(1, "D:", StorageBus.Unknown, true)],
            [Disk(1, "D:", StorageBus.IScsi, true)],          // over the network
            [Disk(1, "D:", StorageBus.Ieee1394, true)],
            [Disk(1, "D:", StorageBus.Sd, true)],
            [Disk(1, "D:", StorageBus.Sata, null)],
            [Disk(1, "D:", StorageBus.Sata, null, resting: true)],
            [Disk(1, "D:", StorageBus.Sata, true), Disk(2, "D:", StorageBus.Sata, true)],   // one letter over two disks
            [Disk(1, "E:", StorageBus.Sata, true)],                                         // its disk isn't listed
            [],
        })
        {
            var r = Checkup.Games(game, disks);
            Assert.Equal(Verdict.CantTell, r.Verdict);
            Calm(r);
        }
        Assert.Equal(Verdict.CantTell, Checkup.Games(game, null).Verdict);
        Assert.Contains("doesn't wake", Checkup.Games(game, [Disk(1, "D:", StorageBus.Sata, null, resting: true)]).Details[0]);
    }

    [Fact]
    public void Games_on_a_network_share_are_cant_tell() =>
        Assert.Equal(Verdict.CantTell, Checkup.Games([new("Kart Racer", @"\\nas\Games\Kart Racer")], [Disk(0, "C:", StorageBus.Sata, true)]).Verdict);

    [Fact]
    public void Games_on_ssds_are_good_and_no_games_is_cant_tell()
    {
        var games = new List<Checkup.Game> { new("Kart Racer", @"c:\Games\Kart Racer"), new("Puzzle Box", @"Z:\Games\Puzzle Box") };
        var r = Checkup.Games(games, [Disk(0, "C:", StorageBus.Nvme, false)]);
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("couldn't tell", r.Found);   // Z: isn't on a listed disk
        Assert.Equal(Verdict.CantTell, Checkup.Games([], [Disk(0, "C:", StorageBus.Nvme, false)]).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Games((List<Checkup.Game>?)null, null).Verdict);
    }

    // ---------- drive space ----------

    [Fact]
    public void A_nearly_full_drive_shows_the_numbers_and_offers_storage_and_cleanup()
    {
        var r = Checkup.Space([new(@"C:\", null, 500 * GB, 12 * GB, true), new(@"D:\", "Games", 2000 * GB, 900 * GB, false)]);
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("C:", r.Found);
        Assert.Contains("12.0 GB", r.Found);
        Assert.Equal(["storage", "cleanup"], r.Screens);
        Assert.Contains(r.Details, d => d.StartsWith(@"C: (Windows)"));
        Assert.Contains(r.Details, d => d.StartsWith(@"D: (Games)"));
    }

    [Theory]
    [InlineData(4000L, 300L, false, false)]   // 7.5% free, but 300 GB is plenty
    [InlineData(4000L, 40L, false, true)]
    [InlineData(100L, 9L, false, true)]
    [InlineData(100L, 11L, false, false)]
    [InlineData(32L, 4L, true, true)]         // under 5 GB on the Windows drive is tight whatever the size
    [InlineData(4L, 3L, false, false)]        // a small partition that's mostly empty isn't full
    [InlineData(16L, 3L, false, true)]        // under 5 GB and under a quarter free
    public void Nearly_full_means_tight_in_both_share_and_size(long totalGb, long freeGb, bool system, bool full) =>
        Assert.Equal(full, Checkup.NearlyFull(totalGb * GB, freeGb * GB, system));

    [Fact]
    public void A_drive_with_a_little_free_says_under_1_percent_not_0()
    {
        var r = Checkup.Space([new(@"C:", null, 1000 * GB, 2 * GB, true)]);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains(r.Details, d => d.Contains("under 1% free"));
        Assert.DoesNotContain(r.Details, d => d.Contains("(0% free)"));
        Calm(r);
    }

    [Fact]
    public void Drives_with_no_answer_or_nonsense_numbers_are_cant_tell()
    {
        foreach (var d in new IReadOnlyList<DriveSpace>?[]
        {
            null, [], [new(@"C:\", null, 0, 0, true)], [new(@"C:\", null, 100 * GB, 200 * GB, true)], [new(@"C:\", null, 100 * GB, -1, true)],
        })
        {
            var r = Checkup.Space(d);
            Assert.Equal(Verdict.CantTell, r.Verdict);
            Calm(r);
        }
        Assert.Equal(Verdict.Good, Checkup.Space([new(@"C:\", null, 500 * GB, 300 * GB, true)]).Verdict);
    }

    // ---------- drive health ----------

    [Fact]
    public void A_drive_that_warns_is_worth_a_look_and_says_back_up_first()
    {
        var r = Checkup.Health([Disk(0, "C:", StorageBus.Nvme, false), Disk(1, "D:", StorageBus.Sata, true, predict: true)]);
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("Made-up disk 1", r.Found);
        Assert.StartsWith("Back up", r.WhatToDo);
        Assert.Equal("Open backup settings", r.Settings);
    }

    [Fact]
    public void Good_health_says_it_doesnt_promise_the_drive_is_fine()
    {
        var r = Checkup.Health([Disk(0, "C:", StorageBus.Nvme, false)]);
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("doesn't promise", r.Why);
        Calm(r);
    }

    [Fact]
    public void Resting_usb_and_silent_drives_are_cant_tell()
    {
        var resting = Disk(1, "D:", StorageBus.Sata, null, resting: true, predict: null) with { HealthNote = "it was resting, and PitStop doesn't wake drives to ask" };
        var r = Checkup.Health([resting, Disk(2, "E:", StorageBus.Usb, null, predict: null)]);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains(r.Details, d => d.Contains("resting"));
        Calm(r);
        var none = Checkup.Health([]);
        Assert.Equal(Verdict.CantTell, none.Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Health(null).Verdict);
        Assert.DoesNotContain("doesn't promise", none.Why);   // it isn't the good answer's wording
        Assert.Contains("resting", none.Why);
        Calm(none);
        // one known good and one unknown: good, and it says what it couldn't tell
        var mixed = Checkup.Health([Disk(0, "C:", StorageBus.Nvme, false), resting]);
        Assert.Equal(Verdict.Good, mixed.Verdict);
        Assert.Contains("couldn't tell", mixed.Found);
    }

    // ---------- power ----------

    [Fact]
    public void Power_saving_on_battery_is_normal()
    {
        var r = Checkup.Power(OnBattery(PowerPlan.PowerSaver, saver: true));
        Calm(r);
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("normal", r.Found);
    }

    [Fact]
    public void Power_saving_while_plugged_in_or_on_a_desktop_is_worth_a_look()
    {
        foreach (var p in new[]
        {
            Plugged(PowerPlan.PowerSaver), Plugged(PowerPlan.PowerSaver, laptop: true), Plugged(laptop: true, saver: true),
            Plugged(laptop: true, mode: PowerMode.BestEfficiency), Plugged(PowerPlan.PowerSaver, saver: true, mode: PowerMode.BestEfficiency),
        })
        {
            var r = Checkup.Power(p);
            Calm(r);
            Assert.Equal(Verdict.WorthALook, r.Verdict);
            Assert.Equal("Open power settings", r.Settings);
        }
        Assert.Contains("plugged in", Checkup.Power(Plugged(PowerPlan.PowerSaver, laptop: true)).Found);
    }

    [Fact]
    public void Power_answers_that_arent_clear_are_cant_tell()
    {
        Assert.Equal(Verdict.CantTell, Checkup.Power(null).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Power(Plugged(PowerPlan.Custom) with { PlanName = "My <b>plan</b>" }).Verdict);
        // its name proves nothing, but the limit it puts on the processor does
        Assert.Equal(Verdict.Good, Checkup.Power(Plugged(PowerPlan.Custom) with { MaxProcessor = 100 }).Verdict);
        var slow = Checkup.Power(Plugged(PowerPlan.Custom) with { PlanName = "Ultimate Performance", MaxProcessor = 60 });
        Assert.Equal(Verdict.WorthALook, slow.Verdict); Assert.Contains("60%", slow.Found);
        Assert.Equal(Verdict.CantTell, Checkup.Power(Plugged(PowerPlan.Custom) with { MaxProcessor = 0 }).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Power(Plugged(PowerPlan.Unknown)).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Power(new(null, null, null, PowerPlan.Balanced, null, PowerMode.Unknown)).Verdict);
        // a laptop with saving on that didn't say whether it's plugged in: could be on battery, so no "worth a look"
        Assert.Equal(Verdict.CantTell, Checkup.Power(new(null, true, true, PowerPlan.Balanced, null, PowerMode.None)).Verdict);
        Assert.Equal(Verdict.Good, Checkup.Power(Plugged(PowerPlan.HighPerformance)).Verdict);
        Assert.Equal(Verdict.Good, Checkup.Power(Plugged(PowerPlan.Balanced, laptop: true, mode: PowerMode.BestPerformance)).Verdict);
    }

    [Fact]
    public void Plans_and_modes_are_known_by_their_fixed_ids()
    {
        Assert.Equal(PowerPlan.PowerSaver, Checkup.PlanOf(Guid.Parse("a1841308-3541-4fab-bc81-f71556f20b4a")));
        Assert.Equal(PowerPlan.Balanced, Checkup.PlanOf(Guid.Parse("381B4222-F694-41F0-9685-FF5BB260DF2E")));
        Assert.Equal(PowerPlan.Custom, Checkup.PlanOf(Guid.NewGuid()));
        Assert.Equal(PowerMode.None, Checkup.ModeOf(Guid.Empty));
        Assert.Equal(PowerMode.BestEfficiency, Checkup.ModeOf(Guid.Parse("961cc777-2547-4f9d-8174-7d86181b8a7a")));
        Assert.Equal(PowerMode.Unknown, Checkup.ModeOf(Guid.NewGuid()));
    }

    // ---------- last restart ----------

    [Fact]
    public void A_long_time_without_a_restart_is_worth_a_look_and_explains_fast_startup()
    {
        var r = Checkup.Restart(new(TimeSpan.FromDays(12.5), true));
        Calm(r);
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("12 days", r.Found);
        Assert.Contains("Fast Startup is on", r.Why);
        Assert.Contains("Restart", r.WhatToDo);
        // Fast Startup unknown still mentions it, because it's on by default
        Assert.Contains("Fast Startup", Checkup.Restart(new(TimeSpan.FromDays(9), null)).Why);
        Assert.DoesNotContain("Fast Startup", Checkup.Restart(new(TimeSpan.FromDays(9), false)).Why);
    }

    [Fact]
    public void A_recent_restart_is_good_and_no_answer_is_cant_tell()
    {
        Assert.Equal(Verdict.Good, Checkup.Restart(new(TimeSpan.FromHours(30), false)).Verdict);
        Assert.Contains("1 day", Checkup.Restart(new(TimeSpan.FromHours(30), false)).Found);
        Assert.Contains("less than an hour", Checkup.Restart(new(TimeSpan.FromMinutes(5), false)).Found);
        foreach (var r in new RestartReading?[] { null, new(null, true), new(TimeSpan.Zero, true), new(TimeSpan.FromDays(-3), null), new(TimeSpan.FromDays(9000), null) })
        {
            var c = Checkup.Restart(r);
            Assert.Equal(Verdict.CantTell, c.Verdict);
            Calm(c);
        }
    }

    // ---------- running them all ----------

    sealed class MadeUpPc : ICheckupReader
    {
        public Func<IReadOnlyList<MonitorReading>?> OnMonitors = () => [Screen("Screen", 60, 60)];
        public Func<IReadOnlyList<DiskReading>?> OnDisks = () => [Disk(0, "C:", StorageBus.Nvme, false)];
        public Func<PowerReading?> OnPower = () => Plugged();
        public int DiskReads, MonitorReads;
        public IReadOnlyList<MonitorReading>? Monitors() { Interlocked.Increment(ref MonitorReads); return OnMonitors(); }
        public IReadOnlyList<MemoryModule>? Memory() => [new("A", 3200, 3200)];
        public IReadOnlyList<DriveSpace>? Drives() => [new(@"C:\", null, 500 * GB, 300 * GB, true)];
        public IReadOnlyList<DiskReading>? Disks() { Interlocked.Increment(ref DiskReads); return OnDisks(); }
        public PowerReading? Power() => OnPower();
        public RestartReading? Restart() => new(TimeSpan.FromDays(1), true);
    }

    [Fact]
    public void All_seven_checks_come_back_in_order_and_disks_are_read_once()
    {
        var pc = new MadeUpPc();
        var r = Checkup.Run(pc, () => [App("Kart Racer", @"C:\Games\Kart Racer")], TimeSpan.FromSeconds(10));
        Assert.Equal(["refresh", "memory", "games", "space", "health", "power", "restart"], r.Select(x => x.Id));
        Assert.Equal(1, pc.DiskReads);
        foreach (var c in r) Calm(c);
    }

    [Fact]
    public void A_slow_answer_is_cant_tell_and_doesnt_hold_up_the_rest()
    {
        var pc = new MadeUpPc { OnMonitors = () => { Thread.Sleep(5000); return []; } };
        var watch = Stopwatch.StartNew();
        var r = Checkup.Run(pc, () => [], TimeSpan.FromMilliseconds(400));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), watch.Elapsed.ToString());
        var refresh = r.Single(x => x.Id == "refresh");
        Assert.Equal(Verdict.CantTell, refresh.Verdict);
        Assert.Contains("too long", refresh.Found);
        Assert.Equal(Verdict.Good, r.Single(x => x.Id == "space").Verdict);
    }

    [Fact]
    public void A_reading_still_stuck_from_before_is_not_asked_again()
    {
        using var release = new ManualResetEventSlim();
        var pc = new MadeUpPc { OnMonitors = () => { release.Wait(TimeSpan.FromSeconds(20)); return []; } };
        try
        {
            var first = Checkup.Run(pc, () => [], TimeSpan.FromMilliseconds(300)).Single(x => x.Id == "refresh");
            Assert.Contains("too long", first.Found);
            var second = Checkup.Run(pc, () => [], TimeSpan.FromMilliseconds(300)).Single(x => x.Id == "refresh");
            Assert.Equal(Verdict.CantTell, second.Verdict);
            Assert.Contains("didn't ask again", second.Found);
            Assert.Equal(1, pc.MonitorReads);   // no second stuck thread
            Calm(second);
        }
        finally { release.Set(); }
        // once Windows answers, the next run asks afresh
        Thread.Sleep(300);
        Checkup.Run(pc, () => [], TimeSpan.FromSeconds(5));
        Assert.Equal(2, pc.MonitorReads);
    }

    [Fact]
    public void A_reading_that_fails_is_cant_tell_and_logged()
    {
        var logged = new List<string>();
        var pc = new MadeUpPc { OnDisks = () => throw new IOException("made up"), OnPower = () => throw new InvalidOperationException("made up") };
        var r = Checkup.Run(pc, () => throw new UnauthorizedAccessException("made up"), TimeSpan.FromSeconds(10), (w, _) => { lock (logged) logged.Add(w); });
        foreach (var id in new[] { "games", "health", "power" }) Assert.Equal(Verdict.CantTell, r.Single(x => x.Id == id).Verdict);
        // the screens check only uses power for a note, so it still answers
        Assert.Equal(Verdict.Good, r.Single(x => x.Id == "refresh").Verdict);
        Assert.Contains(logged, l => l.Contains("health"));
        Assert.Contains(logged, l => l.Contains("power"));
    }

    // ---------- the fixed list of settings pages ----------

    [Fact]
    public void Only_checks_in_the_fixed_list_open_a_page_and_only_settings_pages()
    {
        Assert.Equal("ms-settings:display-advanced", Checkup.SettingsPageFor("refresh"));
        Assert.Equal("ms-settings:powersleep", Checkup.SettingsPageFor("power"));
        Assert.Equal("ms-settings:backup", Checkup.SettingsPageFor("health"));
        foreach (var nasty in new[] { null, "", "REFRESH", "memory", "space", "refresh ", "ms-settings:display", "https://example.invalid", "file:///C:/Windows/System32/cmd.exe",
            "..\\..\\cmd", "power\0", "__proto__", "toString", "constructor" })
            Assert.Null(Checkup.SettingsPageFor(nasty));
    }

    // ---------- Windows' raw answers, made up byte by byte ----------

    [Fact]
    public void Ddr4_above_its_standard_top_speed_means_the_fast_setting_is_on()
    {
        // Windows reports the same number twice here, so only the kind of memory tells
        Assert.Equal(Verdict.Good, Checkup.Memory([new(null, 3600, 3600) { Ddr4 = true }, new(null, 3600, 3600) { Ddr4 = true }], false).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Memory([new(null, 3200, 3200) { Ddr4 = true }], false).Verdict);
        Assert.Equal(Verdict.CantTell, Checkup.Memory([new(null, 5600, 5600)], false).Verdict);
        Assert.Equal(Verdict.WorthALook, Checkup.Memory([new(null, 3600, 2133) { Ddr4 = true }], false).Verdict);
    }

    static byte[] Smbios(params byte[][] entries)
    {
        var table = entries.SelectMany(e => e).Concat(new byte[] { 127, 4, 0, 0, 0, 0 }).ToArray();
        var raw = new byte[8 + table.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), (uint)table.Length);
        table.CopyTo(raw, 8);
        return raw;
    }

    static byte[] Type17(ushort size, ushort speed, ushort configured, string? locator, uint extSpeed = 0, uint extConfigured = 0, byte length = 0x5C)
    {
        var f = new byte[length];
        f[0] = 17; f[1] = length;
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(0x0C), size);
        f[0x10] = (byte)(locator is null ? 0 : 1);
        BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(0x15), speed);
        if (length >= 0x22) BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(0x20), configured);
        if (length >= 0x58) BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(0x54), extSpeed);
        if (length >= 0x5C) BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(0x58), extConfigured);
        var strings = locator is null ? new byte[] { 0, 0 } : [.. Encoding.ASCII.GetBytes(locator), 0, 0];
        return [.. f, .. strings];
    }

    [Fact]
    public void Memory_sticks_are_read_from_the_firmware_table_and_empty_slots_skipped()
    {
        var other = new byte[] { 4, 6, 0, 0, 1, 0, (byte)'C', (byte)'P', (byte)'U', 0, 0 };   // a processor entry with one string
        var raw = Smbios(other, Type17(8192, 3200, 2133, "DIMM A1"), Type17(0, 0, 0, "DIMM A2"), Type17(16384, 0xFFFF, 0xFFFF, null, 8000, 6400), Type17(4096, 2400, 0, "Short", length: 0x1C));
        var mods = Checkup.ParseSmbiosMemory(raw)!;
        Assert.Equal(3, mods.Count);
        Assert.Equal(new MemoryModule("DIMM A1", 3200, 2133), mods[0]);
        Assert.Equal(new MemoryModule(null, 8000, 6400), mods[1]);
        Assert.Equal(new MemoryModule("Short", 2400, null), mods[2]);   // an old, short entry has no "configured" field
    }

    [Fact]
    public void Broken_firmware_tables_give_no_answer_or_fewer_sticks_never_a_crash()
    {
        Assert.Null(Checkup.ParseSmbiosMemory([]));
        Assert.Null(Checkup.ParseSmbiosMemory(new byte[8]));
        var good = Smbios(Type17(8192, 3200, 3200, "A"));
        var tooLong = (byte[])good.Clone(); BinaryPrimitives.WriteUInt32LittleEndian(tooLong.AsSpan(4), 999999);
        Assert.Null(Checkup.ParseSmbiosMemory(tooLong));
        var rng = new Random(17);
        for (int i = 0; i < 2000; i++)
        {
            var junk = (byte[])good.Clone();
            for (int k = 0; k < 6; k++) junk[8 + rng.Next(junk.Length - 8)] = (byte)rng.Next(256);
            _ = Checkup.ParseSmbiosMemory(junk);
            _ = Checkup.ParseSmbiosMemory(good.AsSpan(0, rng.Next(good.Length)));
        }
        // a nasty locator comes out as plain, printable text only
        var nasty = Checkup.ParseSmbiosMemory(Smbios(Type17(8192, 3200, 3200, "<img src=x onerror=alert(1)>\u0007\u001b[31m")))!;
        Assert.DoesNotContain(nasty[0].Slot!, c => c < 0x20 || c >= 0x7F);
    }

    static byte[] Descriptor(StorageBus bus, bool removable, string? vendor, string? product)
    {
        var b = new byte[256];
        b[10] = (byte)(removable ? 1 : 0);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(28), (uint)bus);
        int at = 40;
        void Put(int field, string? s)
        {
            if (s is null) return;
            BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(field), (uint)at);
            Encoding.ASCII.GetBytes(s).CopyTo(b, at); at += s.Length + 1;
        }
        Put(12, vendor); Put(16, product);
        return b;
    }

    [Fact]
    public void Disk_descriptions_give_the_connection_and_a_plain_model_name()
    {
        Assert.Equal((StorageBus.Sata, false, "Made-up Disk 2TB"), Checkup.ParseDeviceDescriptor(Descriptor(StorageBus.Sata, false, "ATA", "Made-up Disk 2TB")));
        Assert.Equal((StorageBus.Usb, true, "Brand Stick"), Checkup.ParseDeviceDescriptor(Descriptor(StorageBus.Usb, true, "Brand", "Stick")));
        Assert.Equal((StorageBus.Nvme, false, "Brand SSD"), Checkup.ParseDeviceDescriptor(Descriptor(StorageBus.Nvme, false, "Brand", "Brand SSD")));
        Assert.Equal((StorageBus.Unknown, false, null), Checkup.ParseDeviceDescriptor(Descriptor((StorageBus)77, false, null, null)));
        Assert.Null(Checkup.ParseDeviceDescriptor(new byte[10]));
        var bad = Descriptor(StorageBus.Sata, false, "ATA", "X");
        BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(16), 0xFFFFFF00);   // an offset past the end
        Assert.Equal((StorageBus.Sata, false, null), Checkup.ParseDeviceDescriptor(bad));
    }

    [Fact]
    public void Drive_letters_are_matched_to_disks_and_odd_answers_give_none()
    {
        var b = new byte[8 + 24 * 3];
        BinaryPrimitives.WriteUInt32LittleEndian(b, 3);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(32), 5);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(56), 2);
        Assert.Equal([2, 5], Checkup.ParseDiskExtents(b));
        Assert.Null(Checkup.ParseDiskExtents(b.AsSpan(0, 40)));   // says 3, holds fewer
        Assert.Null(Checkup.ParseDiskExtents(new byte[8]));       // says 0
        Assert.Null(Checkup.ParseDiskExtents(new byte[4]));
    }
}
