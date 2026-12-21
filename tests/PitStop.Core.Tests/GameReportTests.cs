using PitStop.Core;
using PitStop.Core.Native;
using Xunit;

namespace PitStop.Core.Tests;

/// <summary>
/// The after-game report with made-up games and made-up readings. No real game is started, and nothing is read from this PC
/// except a temporary folder for the saved reports.
/// </summary>
public class GameReportTests
{
    const string GamePath = @"D:\SteamLibrary\steamapps\common\Made Up Game\MadeUp.exe";
    static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);
    static ForegroundApp Game(int pid = 100, long created = 1, string name = "Made Up Game", string path = GamePath, bool covers = true) => new(pid, created, name, path, covers);
    static readonly ForegroundApp Desktop = new(5, 1, "Explorer", @"C:\Windows\explorer.exe", false);

    /// <summary>One made-up reading every 5 seconds.</summary>
    sealed class Play(GameWatch w)
    {
        public DateTime Now = T0;
        public readonly HashSet<(int, long)> Running = [(100, 1), (5, 1)];
        public readonly List<GameReport> Reports = [];
        public double? Cpu = 40, Gpu = 70, Mem = 50, Vram = 50, Core = 40;
        public List<AppUsage> Apps = [];
        public ForegroundApp? Front = Game();

        public Play For(TimeSpan time, TimeSpan? step = null)
        {
            var s = step ?? TimeSpan.FromSeconds(5);
            for (var t = TimeSpan.Zero; t < time; t += s) Tick(s);
            return this;
        }
        public void Tick(TimeSpan? step = null)
        {
            Now += step ?? TimeSpan.FromSeconds(5);
            Reports.AddRange(w.Feed(new GameTick(Now, Front, Running, Cpu, Gpu, Mem, Vram, Core, Apps)));
        }
        public GameReport Close(int pid = 100, long created = 1)
        {
            Running.Remove((pid, created)); Front = Desktop; Tick();
            return Assert.Single(Reports);
        }
    }

    static Play Start() => new(new GameWatch(u => u));
    static GameReport Played(Action<Play> set, int minutes = 30)
    {
        var p = Start(); set(p); p.For(TimeSpan.FromMinutes(minutes)); return p.Close();
    }

    [Fact]
    public void A_busy_processor_with_a_free_graphics_card_is_the_processor()
    {
        var r = Played(p => { p.Cpu = 97; p.Gpu = 40; p.Core = 60; });
        Assert.Equal("processor", r.Answer);
        Assert.Contains("mostly idle", r.Headline);
        Assert.Contains(r.Numbers, n => n.StartsWith("Processor, whole: average 97%"));
        Assert.Contains(r.Numbers, n => n.StartsWith("Graphics card: average 40%"));
        Assert.Equal(30, r.Minutes);
        Assert.Equal("Made Up Game", r.Game);
    }

    [Fact]
    public void One_maxed_core_while_the_total_is_low_is_one_core_not_the_processor()
    {
        var r = Played(p => { p.Cpu = 35; p.Gpu = 55; p.Core = 99; });
        Assert.Equal("core", r.Answer);
        Assert.Contains("as a whole had room", r.Headline);
        Assert.Contains(r.Numbers, n => n.StartsWith("Busiest part of the game: average 99%"));
    }

    [Fact]
    public void A_busy_graphics_card_is_normal_and_good_and_says_buy_nothing()
    {
        var r = Played(p => { p.Cpu = 50; p.Gpu = 99; p.Core = 70; });
        Assert.Equal("graphics", r.Answer);
        Assert.Contains("normal", r.Headline);
        Assert.DoesNotContain("buy", (r.Headline + r.Explain).ToLowerInvariant());
        Assert.DoesNotContain("upgrade", (r.Headline + r.Explain).ToLowerInvariant());
    }

    [Fact]
    public void A_busy_graphics_card_wins_over_a_busy_core()
    {
        // the graphics card was the limit, so a busy main part didn't hold the game back
        var r = Played(p => { p.Cpu = 50; p.Gpu = 99; p.Core = 99; });
        Assert.Equal("graphics", r.Answer);
    }

    [Fact]
    public void A_graphics_card_at_1_percent_during_a_game_is_a_wrong_number_not_a_frame_limit()
    {
        // real evenings of a real game came out like this: 1% for 89 minutes
        var r = Played(p => { p.Cpu = 35; p.Gpu = 1; p.Core = 65; });
        Assert.Equal("cantTell", r.Answer);
        Assert.DoesNotContain("frame limit", r.Explain);
        Assert.Contains("can't be right", r.Explain);
        Assert.Contains(r.Numbers, n => n.StartsWith("Graphics card: can't tell, Windows said 1%"));
        Assert.Equal("nothing", Played(p => { p.Cpu = 35; p.Gpu = 14; p.Core = 65; }).Answer);   // a light game is still believed
        Assert.Equal("core", Played(p => { p.Cpu = 35; p.Gpu = 1; p.Core = 99; }).Answer);       // what is known still counts
    }

    [Fact]
    public void Memory_that_was_nearly_full_for_a_while_is_mentioned()
    {
        var p = Start(); p.For(TimeSpan.FromMinutes(27)); p.Mem = 99; p.For(TimeSpan.FromMinutes(3));
        var r = p.Close();
        Assert.Equal("nothing", r.Answer);
        Assert.Contains(r.Numbers, n => n.Contains("highest 99%, nearly full for 3 minutes"));
        Assert.Contains(r.Unsure, u => u.Contains("Memory was nearly full for 3 minutes, up to 99%"));
    }

    [Fact]
    public void Back_to_normal_waits_a_little_after_the_last_game()
    {
        var b = new BackAfterGame(); var t = T0;
        Assert.False(b.Now(t, true, true, false));                                  // just closed
        Assert.False(b.Now(t.AddSeconds(60), true, false, false));
        Assert.False(b.Now(t.AddSeconds(70), true, false, true));                   // a game opened again: forget it
        Assert.False(b.Now(t.AddMinutes(10), true, false, false));
        Assert.False(b.Now(t.AddMinutes(20), true, true, false));
        Assert.True(b.Now(t.AddMinutes(22), true, false, false));
        Assert.False(b.Now(t.AddMinutes(23), true, false, false));                  // once
        Assert.False(b.Now(t.AddMinutes(30), false, true, false));                  // switched off
        Assert.False(b.Now(t.AddMinutes(40), true, false, false));
    }

    [Fact]
    public void Even_a_short_game_counts_as_closed()
    {
        var w = new GameWatch(u => u); var p = new Play(w);
        p.For(TimeSpan.FromMinutes(1)); Assert.True(w.Following); Assert.Equal(0, w.JustClosed);
        p.Running.Remove((100, 1)); p.Front = Desktop; p.Tick();
        Assert.Equal(1, w.JustClosed); Assert.False(w.Following); Assert.Empty(p.Reports);
        p.Tick(); Assert.Equal(0, w.JustClosed);
    }

    [Fact]
    public void Full_graphics_memory_says_so_and_that_some_games_fill_it_on_purpose()
    {
        var r = Played(p => { p.Vram = 98; p.Gpu = 99; });
        Assert.Equal("vram", r.Answer);
        Assert.Contains("on purpose", r.Explain);
    }

    [Fact]
    public void Nearly_full_memory()
    {
        var r = Played(p => p.Mem = 94);
        Assert.Equal("memory", r.Answer);
        Assert.Contains(r.Numbers, n => n.StartsWith("Memory: average 94% in use"));
    }

    [Fact]
    public void Another_app_hogging_is_named()
    {
        var r = Played(p => p.Apps = [new("Video Encoder", 45, 1 << 30, 0, 30, 1), new("Made Up Game", 90, 1 << 30, 0, 90, 1), new("Windows (desktop drawing)", 30, 1, 0, 30, 1)]);
        Assert.Equal("otherApp", r.Answer);
        Assert.StartsWith("Video Encoder", r.Headline);
        Assert.Contains(r.Numbers, n => n.Contains("Busiest other app: Video Encoder"));
    }

    [Fact]
    public void The_game_itself_and_desktop_drawing_are_never_the_other_app()
    {
        var r = Played(p => p.Apps = [new("Made Up Game", 90, 1 << 30, 0, 90, 1), new("Windows (desktop drawing)", 30, 1, 0, 30, 1), new("PitStop", 25, 1, 0, 0, 1)]);
        Assert.NotEqual("otherApp", r.Answer);
        Assert.DoesNotContain(r.Numbers, n => n.Contains("Busiest other app"));
    }

    [Fact]
    public void Recording_or_streaming_on_the_cards_video_part_is_not_blamed()
    {
        var r = Played(p => p.Apps = [new("Made Up Recorder", 3, 1 << 30, 0, 40, 1) { GpuDrawPercent = 4 }]);
        Assert.NotEqual("otherApp", r.Answer);
        Assert.DoesNotContain(r.Numbers, n => n.Contains("Made Up Recorder"));
        // really drawing a lot next to the game still counts
        Assert.Equal("otherApp", Played(p => p.Apps = [new("Made Up Recorder", 3, 1 << 30, 0, 40, 1) { GpuDrawPercent = 35 }]).Answer);
    }

    [Theory]
    [InlineData("Windows Security (antivirus)")] [InlineData("Windows services")] [InlineData("Windows (System)")] [InlineData("Windows (memory compression)")] [InlineData("Windows Explorer")]
    public void Nobody_is_told_to_close_a_part_of_windows(string name)
    {
        var r = Played(p => p.Apps = [new(name, 45, 1, 0, 0, 1)]);
        Assert.Equal("otherApp", r.Answer);
        Assert.Contains("Leave it on", r.Explain);
        Assert.DoesNotContain("Closing", r.Explain);
        Assert.DoesNotContain("Game mode", r.Explain);
    }

    [Theory]
    [InlineData("AMD Radeon RX 7800 XT", true)] [InlineData("AMD Radeon VII", true)] [InlineData("AMD Radeon PRO W7800", true)] [InlineData("Radeon RX 580 Series", true)]
    [InlineData("AMD Radeon(TM) Graphics", false)] [InlineData("AMD Radeon 780M Graphics", false)] [InlineData("AMD Radeon(TM) 780M", false)]
    [InlineData("AMD Radeon RX Vega 11 Graphics", false)] [InlineData("AMD Custom GPU 0405", false)] [InlineData("", false)]
    public void Amd_graphics_built_into_the_processor_are_told_apart_by_name(string name, bool separate) =>
        Assert.Equal(separate, PitStop.Core.Native.VideoMemory.IsSeparateAmdCard(name));

    [Fact]
    public void A_reports_file_that_is_busy_is_never_overwritten()
    {
        var d = Path.Combine(Path.GetTempPath(), "PitStopBusyReports-" + Guid.NewGuid().ToString("N"));
        try
        {
            var s = new GameReports(d);
            s.Add(new GameReport { Id = "a1", Game = "One", Headline = "h", Explain = "e" });
            using (new FileStream(Path.Combine(d, "game-reports.json"), FileMode.Open, FileAccess.Read, FileShare.Delete))
                Assert.ThrowsAny<IOException>(() => s.Add(new GameReport { Id = "b2", Game = "Two", Headline = "h", Explain = "e" }));
            Assert.Equal("a1", Assert.Single(s.Load()).Id);
            s.Add(new GameReport { Id = "b2", Game = "Two", Headline = "h", Explain = "e" });
            Assert.Equal(2, s.Load().Count);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void A_short_hog_is_not_blamed()
    {
        var p = Start();
        p.Apps = [new("Updater Thing", 50, 1, 0, 0, 1)];
        p.For(TimeSpan.FromMinutes(2));
        p.Apps = [];
        p.For(TimeSpan.FromMinutes(28));
        Assert.NotEqual("otherApp", p.Close().Answer);
    }

    [Fact]
    public void Nothing_stood_out()
    {
        var r = Played(p => { p.Cpu = 40; p.Gpu = 75; p.Core = 50; });
        Assert.Equal("nothing", r.Answer);
        Assert.DoesNotContain("frame limit", r.Explain);
    }

    [Fact]
    public void An_idle_graphics_card_can_mean_a_frame_limit()
    {
        var r = Played(p => { p.Cpu = 30; p.Gpu = 35; p.Core = 45; });
        Assert.Equal("nothing", r.Answer);
        Assert.Contains("frame limit or V-Sync", r.Explain);
    }

    [Fact]
    public void Missing_graphics_card_numbers_never_become_nothing_stood_out()
    {
        var r = Played(p => { p.Gpu = null; p.Vram = null; });
        Assert.Equal("cantTell", r.Answer);
        Assert.Contains(r.Numbers, n => n.StartsWith("Graphics card: can't tell"));
        Assert.DoesNotContain(r.Numbers, n => n.StartsWith("Graphics") && n.Contains("average"));
    }

    [Fact]
    public void A_busy_processor_without_graphics_numbers_says_it_isnt_sure()
    {
        var r = Played(p => { p.Cpu = 97; p.Gpu = null; });
        Assert.Equal("processor", r.Answer);
        Assert.Contains(r.Unsure, u => u.Contains("couldn't see the graphics card"));
    }

    [Fact]
    public void Missing_processor_numbers_is_cant_tell()
    {
        Assert.Equal("cantTell", Played(p => p.Cpu = null).Answer);
    }

    [Fact]
    public void Never_says_the_processor_was_fine_from_the_total_alone()
    {
        // the total is low but PitStop couldn't see the busiest part: it must say it can't rule one core out
        var r = Played(p => { p.Cpu = 30; p.Gpu = 70; p.Core = null; });
        Assert.Equal("nothing", r.Answer);
        Assert.Contains(r.Unsure, u => u.Contains("can't rule out one processor core"));
        Assert.Contains(r.Numbers, n => n == "Busiest part of the game: can't tell");
    }

    [Fact]
    public void Short_core_spikes_are_mentioned_but_not_blamed()
    {
        var p = Start(); p.Cpu = 30; p.Gpu = 70; p.Core = 99;
        p.For(TimeSpan.FromMinutes(3));
        p.Core = 40; p.For(TimeSpan.FromMinutes(27));
        var r = p.Close();
        Assert.Equal("nothing", r.Answer);
        Assert.Contains(r.Unsure, u => u.Contains("too little to call"));
    }

    // ---------- trying to make it pick wrong: two things at once, and values right at the edge ----------

    [Theory]
    [InlineData(98.0, 94.0, 0.0, 40.0, 70.0, 40.0, "vram")]        // graphics memory and memory both full
    [InlineData(50.0, 94.0, 45.0, 40.0, 70.0, 40.0, "memory")]     // memory full and another app hogging
    [InlineData(50.0, 50.0, 45.0, 97.0, 40.0, 40.0, "otherApp")]   // another app and a busy processor
    [InlineData(50.0, 50.0, 0.0, 97.0, 40.0, 99.0, "processor")]   // processor and one core both busy
    [InlineData(50.0, 50.0, 0.0, 97.0, 99.0, 50.0, "graphics")]    // processor and graphics card both maxed
    [InlineData(50.0, 50.0, 0.0, 89.9, 40.0, 50.0, "nothing")]     // just under the processor's line
    [InlineData(50.0, 50.0, 0.0, 90.0, 40.0, 50.0, "processor")]   // right on it
    [InlineData(94.9, 50.0, 0.0, 40.0, 70.0, 50.0, "nothing")]     // graphics memory just under full
    [InlineData(50.0, 89.9, 0.0, 40.0, 70.0, 50.0, "nothing")]     // memory just under nearly full
    [InlineData(50.0, 50.0, 19.9, 40.0, 70.0, 50.0, "nothing")]    // another app just under the line
    [InlineData(50.0, 50.0, 0.0, 40.0, 94.9, 50.0, "nothing")]     // graphics card just under flat out
    [InlineData(50.0, 50.0, 0.0, 40.0, 70.0, 89.9, "nothing")]     // one core just under maxed
    public void Two_things_at_once_and_edge_values(double vram, double mem, double other, double cpu, double gpu, double core, string answer)
    {
        var r = Played(p =>
        {
            p.Vram = vram; p.Mem = mem; p.Cpu = cpu; p.Gpu = gpu; p.Core = core;
            p.Apps = other > 0 ? [new("Video Encoder", other, 1, 0, 0, 1)] : [];
        });
        Assert.Equal(answer, r.Answer);
    }

    [Fact]
    public void No_processor_numbers_is_cant_tell_even_with_graphics_memory_full()
    {
        Assert.Equal("cantTell", Played(p => { p.Cpu = null; p.Vram = 99; }).Answer);
    }

    [Theory]
    [InlineData(13, "processor")]   // 13 of 30 minutes maxed: over 40% of the time
    [InlineData(11, "nothing")]     // 11 of 30: under
    public void How_long_it_was_maxed_decides(int busyMinutes, string answer)
    {
        var p = Start(); p.Gpu = 70; p.Core = 50;
        p.Cpu = 97; p.For(TimeSpan.FromMinutes(busyMinutes));
        p.Cpu = 50; p.For(TimeSpan.FromMinutes(30 - busyMinutes));
        Assert.Equal(answer, p.Close().Answer);
    }

    [Fact]
    public void A_short_alt_tab_isnt_counted_and_the_first_reading_back_is_skipped()
    {
        var p = Start(); p.Cpu = 40; p.Gpu = 70;
        p.For(TimeSpan.FromMinutes(12));
        p.Front = Desktop; p.Tick();                          // 5 seconds away
        p.Front = Game(); p.Cpu = null; p.Gpu = null; p.Tick();   // back: that reading has no graphics card numbers yet
        p.Cpu = 40; p.Gpu = 70;
        p.For(TimeSpan.FromMinutes(12));
        var r = p.Close();
        Assert.Equal("nothing", r.Answer);
        Assert.Contains(r.Unsure, u => u.Contains("wasn't counted"));
        Assert.Contains(r.Numbers, n => n.StartsWith("Graphics card: average 70%"));
    }

    // ---------- the note by the clock ----------

    [Fact]
    public void The_note_waits_until_no_game_is_in_front_and_nothing_is_full_screen()
    {
        var n = new GameNotes();
        Assert.Null(n.Take(false, false));
        n.Add(Report("a"));
        Assert.Null(n.Take(gameInFront: true, fullScreenBusy: false));
        Assert.Null(n.Take(gameInFront: false, fullScreenBusy: true));
        var (r, more) = n.Take(false, false)!.Value;
        Assert.Equal(("a", 0), (r.Id, more));
        Assert.Null(n.Take(false, false));   // one note per game, never twice
    }

    [Fact]
    public void Several_finished_games_get_one_note_that_says_how_many_more()
    {
        var n = new GameNotes();
        n.Add(Report("a")); n.Add(Report("b")); n.Add(Report("c"));
        var (r, more) = n.Take(false, false)!.Value;
        Assert.Equal(("c", 2), (r.Id, more));
        n.Add(Report("d")); n.Clear();
        Assert.Null(n.Take(false, false));   // switched off: nothing waits
    }

    [Fact]
    public void Too_short_gives_no_report()
    {
        var p = Start();
        p.For(TimeSpan.FromMinutes(9));
        p.Running.Remove((100, 1)); p.Front = Desktop; p.Tick();
        Assert.Empty(p.Reports);
        Assert.False(new GameWatch().Following);
    }

    [Fact]
    public void Alt_tab_doesnt_end_the_game_and_the_time_away_isnt_counted()
    {
        var p = Start();
        p.For(TimeSpan.FromMinutes(8));
        p.Front = Desktop; p.For(TimeSpan.FromMinutes(20));
        Assert.Empty(p.Reports);
        p.Front = Game(); p.For(TimeSpan.FromMinutes(8));
        var r = p.Close();
        Assert.InRange(r.Minutes, 15, 17);
        Assert.Contains(r.Unsure, u => u.Contains("wasn't counted"));
    }

    [Fact]
    public void Sleep_halfway_isnt_counted_as_playing()
    {
        var p = Start();
        p.For(TimeSpan.FromMinutes(15));
        p.Tick(TimeSpan.FromHours(2));   // the PC slept with the game open
        p.For(TimeSpan.FromMinutes(15));
        var r = p.Close();
        Assert.Equal(30, r.Minutes);
        Assert.Contains(r.Unsure, u => u.Contains("slept"));
    }

    [Fact]
    public void Two_games_get_two_reports()
    {
        var p = Start(); p.Cpu = 97; p.Gpu = 30;
        p.For(TimeSpan.FromMinutes(12));
        p.Running.Add((200, 7));
        p.Front = Game(200, 7, "Other Made Up Game", @"E:\Games\Other\Other.exe"); p.Cpu = 40; p.Gpu = 99;
        p.For(TimeSpan.FromMinutes(12));
        p.Running.Remove((100, 1)); p.Tick();
        p.Running.Remove((200, 7)); p.Front = Desktop; p.Tick();
        Assert.Equal(2, p.Reports.Count);
        Assert.Equal(("Made Up Game", "processor"), (p.Reports[0].Game, p.Reports[0].Answer));
        Assert.Equal(("Other Made Up Game", "graphics"), (p.Reports[1].Game, p.Reports[1].Answer));
    }

    [Fact]
    public void The_same_process_number_reused_by_a_new_process_is_a_new_game()
    {
        var p = Start();
        p.For(TimeSpan.FromMinutes(12));
        p.Running.Remove((100, 1)); p.Running.Add((100, 2)); p.Front = Game(100, 2); p.Tick();
        Assert.Single(p.Reports);
    }

    [Fact]
    public void A_game_that_never_ends_doesnt_report_and_followed_games_are_capped()
    {
        var w = new GameWatch(u => u);
        var running = new HashSet<(int, long)>();
        var now = T0;
        for (int i = 0; i < 50; i++)
        {
            running.Add((1000 + i, 1));
            now += TimeSpan.FromSeconds(5);
            Assert.Empty(w.Feed(new GameTick(now, Game(1000 + i), running, 40, 60, 50, 50, 50, [])));
        }
        Assert.True(w.Following);
    }

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", true)]
    [InlineData(@"D:\Games\Chrome\chrome.exe", true)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SomeGame\SomeGame Launcher.exe", true)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SomeGame\UnityCrashHandler64.exe", true)]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", true)]
    [InlineData(@"D:\Games\Videos\vlc.exe", true)]
    [InlineData(@"D:\Games\Discord\Discord.exe", true)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SomeGame\SomeGame.exe", false)]
    [InlineData(@"D:\SteamLibrary\steamapps\common\SteamWorld Dig\SteamWorld.exe", false)]
    [InlineData(@"E:\Epic Games\Thing\Binaries\Win64\Thing-Client-Win64-Shipping.exe", false)]
    public void Browsers_players_calls_and_launchers_are_not_games(string path, bool notAGame)
    {
        Assert.Equal(!notAGame, GameWatch.IsGame(Game(path: path)));
    }

    [Fact]
    public void Only_a_full_screen_app_from_a_games_folder_is_a_game()
    {
        Assert.False(GameWatch.IsGame(Game(covers: false)));
        Assert.False(GameWatch.IsGame(Game(path: @"C:\Users\Someone\Desktop\MadeUp.exe")));
        Assert.False(GameWatch.IsGame(Game(path: null!)));
        Assert.False(GameWatch.IsGame(null));
        Assert.True(GameWatch.IsGame(Game()));
    }

    [Fact]
    public void A_window_that_isnt_full_screen_isnt_followed()
    {
        var p = Start(); p.Front = Game(covers: false);
        p.For(TimeSpan.FromMinutes(30));
        p.Running.Remove((100, 1)); p.Front = Desktop; p.Tick();
        Assert.Empty(p.Reports);
    }

    [Theory]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("a\u202egpj.exe")]
    [InlineData("line\r\nbreak\u2028more\u0007")]
    [InlineData("")]
    [InlineData("   ")]
    public void Nasty_game_names_are_cleaned(string name)
    {
        var r = Played(p => p.Front = Game(name: name), 11);
        Assert.DoesNotContain(r.Game, c => char.IsControl(c) || c is '\u202e' or '\u2028');
        Assert.True(r.Game.Length is > 0 and <= 65);
        Assert.Contains(r.Game, r.Headline + " " + r.Game);
    }

    [Fact]
    public void A_very_long_name_is_cut()
    {
        var r = Played(p => p.Front = Game(name: new string('W', 500)), 11);
        Assert.Equal(65, r.Game.Length);
        Assert.EndsWith("\u2026", r.Game);
    }

    [Fact]
    public void The_numbers_are_always_there()
    {
        foreach (var set in new Action<Play>[] { p => { }, p => p.Cpu = null, p => p.Gpu = null, p => { p.Cpu = 99; p.Gpu = 20; } })
        {
            var r = Played(set);
            Assert.True(r.Numbers.Count >= 6);
            Assert.StartsWith("Played: 30 minutes", r.Numbers[0]);
        }
    }

    // ---------- the saved reports ----------

    static string TempFolder() { var d = Path.Combine(Path.GetTempPath(), "pitstop-gr-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
    static GameReport Report(string id, string game = "Made Up Game") => new() { Id = id, Game = game, Answer = "nothing", Headline = "h", Explain = "e", Numbers = ["n"], Minutes = 12 };

    [Fact]
    public void Only_the_last_ten_are_kept_newest_first()
    {
        var d = TempFolder();
        try
        {
            var s = new GameReports(d);
            for (int i = 0; i < 13; i++) s.Add(Report("r" + i));
            var list = s.Load();
            Assert.Equal(10, list.Count);
            Assert.Equal("r12", list[0].Id);
            Assert.Equal("r3", list[^1].Id);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void Delete_one_or_all()
    {
        var d = TempFolder();
        try
        {
            var s = new GameReports(d);
            s.Add(Report("a")); s.Add(Report("b"));
            Assert.True(s.Delete("a"));
            Assert.False(s.Delete("nothere"));
            Assert.Equal(["b"], s.Load().Select(r => r.Id));
            Assert.True(s.Delete(null));
            Assert.Empty(s.Load());
        }
        finally { Directory.Delete(d, true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"Version\":1,\"Reports\":[null,{\"Id\":\"../../x\",\"Game\":\"g\",\"Headline\":\"h\",\"Explain\":\"e\"}]}")]
    [InlineData("{\"Version\":1,\"Reports\":\"nope\"}")]
    public void A_damaged_file_reads_as_empty_and_can_be_written_again(string text)
    {
        var d = TempFolder();
        try
        {
            File.WriteAllText(Path.Combine(d, "game-reports.json"), text);
            var s = new GameReports(d);
            Assert.Empty(s.Load());
            s.Add(Report("fresh"));
            Assert.Equal(["fresh"], s.Load().Select(r => r.Id));
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void Odd_values_in_the_file_are_tidied()
    {
        var d = TempFolder();
        try
        {
            File.WriteAllText(Path.Combine(d, "game-reports.json"),
                "{\"Version\":1,\"Reports\":[{\"Id\":\"ok1\",\"Game\":\"bad\\u202ename\",\"Answer\":\"<script>\",\"Headline\":\"h\",\"Explain\":\"e\",\"Minutes\":-5,\"Numbers\":null,\"Unsure\":[null,\"u\"]}]}");
            var r = Assert.Single(new GameReports(d).Load());
            Assert.Equal("cantTell", r.Answer);
            Assert.Equal("badname", r.Game);
            Assert.Equal(0, r.Minutes);
            Assert.Empty(r.Numbers);
            Assert.Equal(["u"], r.Unsure);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void A_huge_file_is_not_read()
    {
        var d = TempFolder();
        try
        {
            File.WriteAllText(Path.Combine(d, "game-reports.json"), new string(' ', 2 << 20));
            Assert.Empty(new GameReports(d).Load());
        }
        finally { Directory.Delete(d, true); }
    }

    // ---------- the follower, which joins PitStop's own readings to the watch ----------

    static Snapshot Snap(params ProcSample[] procs) =>
        new(40, 8L << 30, 16L << 30, 1, 70, [], T0) { Processes = procs, BusiestThread = 99, VramPercent = 50 };

    [Fact]
    public void The_follower_asks_for_the_file_once_per_process_and_only_for_a_full_screen_window()
    {
        int asked = 0;
        var f = new GameFollower(_ => { asked++; return GamePath; }, u => u);
        var game = new ProcSample(100, "MadeUp.exe", 1, 0, 0, 0);
        var now = T0;
        f.Feed(Snap(game), (100, false), now, p => "Made Up Game");
        Assert.Equal(0, asked);
        for (int i = 0; i < 10; i++) { now += TimeSpan.FromSeconds(5); f.Feed(Snap(game), (100, true), now, p => "Made Up Game"); }
        Assert.Equal(1, asked);
        Assert.Equal((100, 1L), f.GameInFront);
    }

    [Fact]
    public void The_follower_ignores_a_busiest_part_reading_meant_for_another_process()
    {
        // the first reading after a game comes to the front was measured for whatever was in front before: it's dropped
        var f = new GameFollower(_ => GamePath, u => u);
        var game = new ProcSample(100, "MadeUp.exe", 1, 0, 0, 0);
        var now = T0;
        for (int i = 0; i < 12 * 12; i++) { now += TimeSpan.FromSeconds(5); f.Feed(Snap(game), (100, true), now, p => "Made Up Game"); }
        var done = f.Feed(Snap(), null, now + TimeSpan.FromSeconds(5), p => "x");
        var r = Assert.Single(done);
        Assert.Equal("core", r.Answer);
    }

    [Fact]
    public void Turning_the_switch_off_forgets_the_game()
    {
        var f = new GameFollower(_ => GamePath, u => u);
        var game = new ProcSample(100, "MadeUp.exe", 1, 0, 0, 0);
        var now = T0;
        for (int i = 0; i < 12 * 12; i++) { now += TimeSpan.FromSeconds(5); f.Feed(Snap(game), (100, true), now, p => "Made Up Game"); }
        f.Enabled = false;
        Assert.Equal(default, f.GameInFront);
        f.Enabled = true;
        Assert.Empty(f.Feed(Snap(), null, now + TimeSpan.FromSeconds(5), p => "x"));
    }

    [Fact]
    public void With_the_switch_off_nothing_is_followed()
    {
        int asked = 0;
        var f = new GameFollower(_ => { asked++; return GamePath; }, u => u) { Enabled = false };
        Assert.Empty(f.Feed(Snap(new ProcSample(100, "MadeUp.exe", 1, 0, 0, 0)), (100, true), T0, p => "Made Up Game"));
        Assert.Equal(0, asked);
        Assert.Equal(default, f.GameInFront);
    }

    // ---------- the small readers' arithmetic ----------

    [Fact]
    public void Busiest_part_is_the_fastest_growing_thread_in_percent_of_one_core()
    {
        var u = new ThreadUsage();
        Assert.Null(u.Busiest(100, 1, [(1, 0), (2, 0)], 0));
        // 5 seconds = 50,000,000 units; thread 2 used 4.5 s of processor time
        Assert.Equal(90, u.Busiest(100, 1, [(1, 10_000_000), (2, 45_000_000)], 50_000_000)!.Value, 3);
    }

    [Fact]
    public void Busiest_part_starts_over_for_a_new_process_and_never_goes_over_100()
    {
        var u = new ThreadUsage();
        u.Busiest(100, 1, [(1, 0)], 0);
        Assert.Null(u.Busiest(100, 2, [(1, 50_000_000)], 50_000_000));   // same number, new process
        Assert.Equal(100, u.Busiest(100, 2, [(1, 500_000_000)], 100_000_000)!.Value);
        Assert.Null(u.Busiest(100, 2, null, 150_000_000));
        Assert.Null(u.Busiest(100, 2, [(1, 0)], 200_000_000));   // after a gap it starts over
    }

    [Fact]
    public void Busiest_part_ignores_threads_that_went_backwards_or_are_new()
    {
        var u = new ThreadUsage();
        u.Busiest(100, 1, [(1, 40_000_000)], 0);
        Assert.Null(u.Busiest(100, 1, [(1, 10_000_000), (9, 45_000_000)], 50_000_000));   // nothing seen both times: can't tell, not 0
    }

    [Fact]
    public void Busiest_part_after_a_long_gap_starts_over_instead_of_averaging_the_gap()
    {
        var u = new ThreadUsage();
        u.Busiest(100, 1, [(1, 0)], 0);
        Assert.Null(u.Busiest(100, 1, [(1, 50_000_000)], 600_000_000));   // a minute away
        Assert.Equal(100, u.Busiest(100, 1, [(1, 100_000_000)], 650_000_000)!.Value);
    }

    [Theory]
    [InlineData("luid_0x00000000_0x0000F2A1_phys_0", 0u, 0xF2A1u)]
    [InlineData("LUID_0x00000001_0x0000ABCD_PHYS_0", 1u, 0xABCDu)]
    public void Graphics_memory_counter_names_give_the_card(string name, uint high, uint low)
    {
        Assert.Equal((high, low), Pdh.LuidOf(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("luid_0xZZ_0x01_phys_0")]
    [InlineData("luid_0x00000000")]
    public void Odd_counter_names_are_skipped(string name)
    {
        Assert.Null(Pdh.LuidOf(name));
        Assert.Empty(Pdh.VramFromInstances([(name, 5.0)]));
    }

    [Fact]
    public void Graphics_memory_adds_up_per_card_and_skips_bad_values()
    {
        var v = Pdh.VramFromInstances([("luid_0x00000000_0x0000F2A1_phys_0", 100), ("luid_0x00000000_0x0000F2A1_phys_1", 50), ("luid_0x00000000_0x0000AAAA_phys_0", double.NaN), ("luid_0x00000000_0x0000BBBB_phys_0", -1)]);
        Assert.Equal(150, v[(0, 0xF2A1)]);
        Assert.Single(v);
    }

    [Fact]
    public void Fullest_card_in_percent()
    {
        var used = new Dictionary<(uint, uint), double> { [(0, 1)] = 3.0 * (1 << 30), [(0, 2)] = 1.0 * (1 << 30), [(0, 3)] = 9e9 };
        var totals = new Dictionary<(uint, uint), long> { [(0, 1)] = 4L << 30, [(0, 2)] = 8L << 30 };
        Assert.Equal(75, VideoMemory.FullestPercent(used, totals)!.Value, 3);
        Assert.Null(VideoMemory.FullestPercent(null, totals));
        Assert.Null(VideoMemory.FullestPercent(used, null));
        Assert.Null(VideoMemory.FullestPercent(new Dictionary<(uint, uint), double> { [(0, 3)] = 5 }, totals));
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, true)]      // exactly the screen
    [InlineData(-8, -8, 1928, 1088, true)]    // a borderless window a little bigger
    [InlineData(0, 0, 1920, 1040, false)]     // a maximized window above the taskbar
    [InlineData(100, 100, 800, 600, false)]
    public void Covers_the_whole_screen(int l, int t, int r, int b, bool covers)
    {
        Assert.Equal(covers, ForegroundWindow.Covers(l, t, r, b, 0, 0, 1920, 1080));
    }
}
