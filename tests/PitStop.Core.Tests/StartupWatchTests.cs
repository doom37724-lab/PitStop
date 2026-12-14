using PitStop.Core;
using Xunit;

namespace PitStop.Core.Tests;

/// <summary>
/// "New at startup" with made-up startup entries in a temporary folder. Nothing is read from or written to this PC's real
/// startup list, and nothing is switched off.
/// </summary>
public sealed class StartupWatchTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pitstop-sw-" + Guid.NewGuid().ToString("N"));
    DateTime _now = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    static readonly string[] AllKinds = ["UserRun", "MachineRun", "MachineRun32", "UserFolder", "CommonFolder"];

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    StartupWatch Watch() => new(_dir, () => _now) { IsOwn = s => s.Kind == "UserRun" && s.ValueName == "PitStop" };
    static StartupSeen E(string name, string kind = "UserRun", string? value = null, string? path = null) =>
        new($"{kind}|{value ?? name}", kind, value ?? name, name, path ?? $@"C:\Made Up\{name}.exe");

    static readonly StartupSeen[] Usual = [E("Example Chat"), E("Example Sync", "MachineRun"), E("Example Helper", "UserFolder")];

    [Fact]
    public void First_run_everything_already_there_is_known()
    {
        var w = Watch();
        var c = w.Check(Usual, AllKinds);
        Assert.True(c.FirstTime);
        Assert.Empty(c.New);
        Assert.Empty(w.Untold());
        Assert.Empty(w.NewIds());
    }

    [Fact]
    public void One_new_entry_is_told_once()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        _now += TimeSpan.FromHours(1);
        var c = w.Check([.. Usual, E("Example App")], AllKinds);
        Assert.False(c.FirstTime);
        Assert.Equal("Example App", Assert.Single(c.New).Name);
        var untold = w.Untold();
        Assert.Single(untold);
        var (title, text) = StartupWatch.NoteFor(untold);
        Assert.Equal("Example App now starts with Windows", title);
        Assert.Contains("hasn't switched anything off", text);
        Assert.True(w.MarkTold(untold.Select(u => u.Id)));
        Assert.Empty(w.Untold());
        // still marked New on the Startup screen for a week, then not
        Assert.Contains("UserRun|Example App", w.NewIds());
        _now += TimeSpan.FromDays(8);
        w.Check([.. Usual, E("Example App")], AllKinds);
        Assert.Empty(w.NewIds());
        // looking again finds nothing new
        Assert.Empty(w.Check([.. Usual, E("Example App")], AllKinds).New);
    }

    [Fact]
    public void Several_new_entries_make_one_note()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        w.Check([.. Usual, E("Alpha"), E("Beta", "MachineRun"), E("Gamma", "CommonFolder"), E("Delta")], AllKinds);
        var untold = w.Untold();
        Assert.Equal(4, untold.Count);
        var (title, text) = StartupWatch.NoteFor(untold);
        Assert.Equal("4 apps now start with Windows", title);
        Assert.StartsWith("Alpha, Beta and 2 more.", text);
        var (t2, x2) = StartupWatch.NoteFor(untold.Take(2).ToList());
        Assert.Equal("2 apps now start with Windows", t2);
        Assert.StartsWith("Alpha and Beta.", x2);
    }

    [Fact]
    public void While_PitStop_was_closed_new_entries_are_kept_until_told()
    {
        Watch().Check(Usual, AllKinds);
        Watch().Check([.. Usual, E("Example App")], AllKinds);   // looked, then PitStop closed before the note
        var later = Watch();                                       // opened again: the note still waits
        Assert.Equal("Example App", Assert.Single(later.Untold()).Name);
    }

    [Fact]
    public void An_update_with_a_new_path_or_name_is_not_new()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        var updated = new StartupSeen("UserRun|Example Chat", "UserRun", "Example Chat", "Example Chat 2.1", @"C:\Made Up\v2.1\chat.exe");
        Assert.Empty(w.Check([updated, Usual[1], Usual[2]], AllKinds).New);
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void Moving_between_your_account_and_everyone_is_not_new()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        var moved = E("Example Chat", "MachineRun");
        Assert.Empty(w.Check([moved, Usual[1], Usual[2]], AllKinds).New);
        // and back again
        Assert.Empty(w.Check(Usual, AllKinds).New);
        // a folder shortcut moving to the shared Startup folder is the same too
        Assert.Empty(w.Check([Usual[0], Usual[1], E("Example Helper", "CommonFolder")], AllKinds).New);
    }

    [Fact]
    public void Switching_off_and_on_by_PitStop_or_Task_Manager_and_undo_are_not_new()
    {
        // the on/off switch isn't part of what the watch sees: the same entry with the same name in the same place
        var w = Watch();
        w.Check(Usual, AllKinds);
        for (int i = 0; i < 3; i++) Assert.Empty(w.Check(Usual, AllKinds).New);   // off, on, undo: still the same ids
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void Removed_and_added_again_soon_is_quiet_but_after_30_days_it_is_new()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        w.Check(Usual[1..], AllKinds);                       // an installer removed it while updating
        _now += TimeSpan.FromDays(2);
        Assert.Empty(w.Check(Usual, AllKinds).New);          // and put it back
        w.Check(Usual[1..], AllKinds);                       // removed for good
        _now += TimeSpan.FromDays(31);
        w.Check(Usual[1..], AllKinds);                       // forgotten after 30 days away
        Assert.Equal("Example Chat", Assert.Single(w.Check(Usual, AllKinds).New).Name);
    }

    [Fact]
    public void A_new_entry_removed_before_the_note_is_not_told()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        w.Check([.. Usual, E("Example App")], AllKinds);
        w.Check(Usual, AllKinds);
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void A_place_that_could_not_be_read_is_never_called_gone()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        _now += TimeSpan.FromDays(40);
        // the machine list couldn't be read this time: its entry stays known
        w.Check([Usual[0], Usual[2]], ["UserRun", "UserFolder", "CommonFolder"]);
        Assert.Empty(w.Check(Usual, AllKinds).New);
    }

    [Fact]
    public void A_sort_of_entry_PitStop_could_not_read_before_is_known_the_first_time()
    {
        var w = Watch();
        w.Check(Usual, ["UserRun", "MachineRun", "MachineRun32"]);   // the folders weren't readable the first time
        var c = w.Check([.. Usual, E("Later Folder App", "UserFolder")], AllKinds);
        Assert.Empty(c.New);
        // from then on a new one of that sort is news
        Assert.Single(w.Check([.. Usual, E("Later Folder App", "UserFolder"), E("Brand New", "UserFolder")], AllKinds).New);
    }

    [Fact]
    public void PitStops_own_entry_never_counts()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        Assert.Empty(w.Check([.. Usual, E("PitStop")], AllKinds).New);
    }

    [Fact]
    public void A_damaged_list_starts_over_quietly()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        File.WriteAllText(Path.Combine(_dir, StartupWatch.FileName), "{ not json at all");
        var c = w.Check([.. Usual, E("Example App")], AllKinds);
        Assert.True(c.FirstTime);
        Assert.Empty(c.New);
        // a list far bigger than PitStop writes isn't trusted either
        File.WriteAllText(Path.Combine(_dir, StartupWatch.FileName), new string(' ', 600 * 1024));
        Assert.True(w.Check(Usual, AllKinds).FirstTime);
        // wrong version or missing parts
        File.WriteAllText(Path.Combine(_dir, StartupWatch.FileName), """{"version":9,"kinds":[],"entries":[]}""");
        Assert.True(w.Check(Usual, AllKinds).FirstTime);
        File.WriteAllText(Path.Combine(_dir, StartupWatch.FileName), "null");
        Assert.True(w.Check(Usual, AllKinds).FirstTime);
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void A_busy_list_is_left_alone_and_read_again_later()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        string path = Path.Combine(_dir, StartupWatch.FileName);
        string before = File.ReadAllText(path);
        var busyRead = new StartupWatch(_dir, () => _now) { ReadText = _ => throw new IOException("in use") };
        var c = busyRead.Check([.. Usual, E("Example App")], AllKinds);
        Assert.True(c.Busy);
        Assert.Empty(c.New);
        Assert.Equal(before, File.ReadAllText(path));   // never overwritten
        Assert.Empty(busyRead.Untold());
        Assert.False(busyRead.MarkTold(["UserRun|Example App"]));
        Assert.Empty(busyRead.NewIds());

        var busyWrite = new StartupWatch(_dir, () => _now) { WriteText = (_, _) => throw new IOException("in use") };
        Assert.True(busyWrite.Check([.. Usual, E("Example App")], AllKinds).Busy);
        Assert.Equal(before, File.ReadAllText(path));

        // later the list is free: the new one is found then
        Assert.Single(Watch().Check([.. Usual, E("Example App")], AllKinds).New);
    }

    [Fact]
    public void Nasty_names_are_plain_and_short()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        string nasty = "Evil\u202Eexe.txt\r\n<script>alert(1)</script>\u0000\u200B" + new string('x', 300);
        w.Check([.. Usual, E(nasty, value: "weird"), E("   ", value: "blank"), E("Party 🎉 App")], AllKinds);
        var untold = w.Untold();
        var evil = untold.Single(u => u.ValueName == "weird");
        Assert.DoesNotContain('\u202E', evil.Name);
        Assert.DoesNotContain('\n', evil.Name);
        Assert.DoesNotContain('\0', evil.Name);
        Assert.DoesNotContain('\u200B', evil.Name);
        Assert.True(evil.Name.Length <= 80);
        Assert.EndsWith("…", evil.Name);
        Assert.Equal("An app", untold.Single(u => u.ValueName == "blank").Name);
        Assert.Equal("Party 🎉 App", untold.Single(u => u.ValueName == "Party 🎉 App").Name);
        var (title, text) = StartupWatch.NoteFor(untold);
        Assert.True(title.Length <= 63);
        Assert.True(text.Length <= 250);
        var (one, _) = StartupWatch.NoteFor([evil]);
        Assert.True(one.Length <= 63);
    }

    [Fact]
    public void Cut_never_splits_an_emoji()
    {
        string s = new string('a', 61) + "🎉🎉";
        string cut = NoteText.Cut(s, 63);
        Assert.Equal(new string('a', 61) + "…", cut);
        Assert.Equal("\uFFFDx", NoteText.Plain("\uD800x"));
    }

    [Fact]
    public void A_full_list_is_kept_small()
    {
        var w = Watch();
        var many = Enumerable.Range(0, 1500).Select(i => E($"Made Up {i}")).ToList();
        w.Check(many, AllKinds);
        Assert.True(new FileInfo(Path.Combine(_dir, StartupWatch.FileName)).Length < 512 * 1024);
        // still readable and quiet afterwards
        var c = w.Check(many.Take(1000), AllKinds);
        Assert.False(c.FirstTime);
    }

    [Fact]
    public void Forget_starts_over_quietly()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        w.Forget();
        var c = w.Check([.. Usual, E("Added While Off")], AllKinds);
        Assert.True(c.FirstTime);
        Assert.Empty(c.New);
    }

    [Fact]
    public void The_list_holds_no_commands_or_paths()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        w.Check([.. Usual, E("Example App", path: @"C:\Users\someone\AppData\Example\app.exe")], AllKinds);
        string text = File.ReadAllText(Path.Combine(_dir, StartupWatch.FileName));
        Assert.DoesNotContain("AppData", text);
        Assert.DoesNotContain(".exe", text);
    }

    // ---------- on and off ----------

    [Fact]
    public void An_entry_that_is_off_is_quiet_and_told_when_it_is_switched_on()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        var off = E("Made Up Store App") with { On = false };
        Assert.Empty(w.Check([.. Usual, off], AllKinds).New);
        Assert.Empty(w.Untold());
        Assert.Equal("Made Up Store App", Assert.Single(w.Check([.. Usual, off with { On = true }], AllKinds).New).Name);
        Assert.True(w.MarkTold([off.Id]));
        // off and on again later: never again
        w.Check([.. Usual, off], AllKinds);
        Assert.Empty(w.Check([.. Usual, off with { On = true }], AllKinds).New);
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void Off_at_the_first_look_is_told_when_switched_on_but_not_when_the_owner_did_it_in_pitstop()
    {
        var w = Watch();
        StartupSeen a = E("Made Up A") with { On = false }, b = E("Made Up B") with { On = false };
        w.Check([a, b], AllKinds);
        w.SwitchedOnByOwner([a.Id]);
        Assert.Equal("Made Up B", Assert.Single(w.Check([a with { On = true }, b with { On = true }], AllKinds).New).Name);
    }

    [Fact]
    public void Switched_off_again_before_the_note_showed_is_not_told()
    {
        var w = Watch();
        w.Check(Usual, AllKinds);
        var n = E("Made Up New");
        w.Check([.. Usual, n], AllKinds);
        w.Check([.. Usual, n with { On = false }], AllKinds);
        Assert.Empty(w.Untold());
    }

    [Fact]
    public void An_updater_with_a_new_number_in_its_name_is_not_new()
    {
        string[] kinds = [.. AllKinds, "Task"];
        static StartupSeen T(string path) => new("Task|" + path, "Task", path, path.Split('\\')[^1]);
        var old = T(@"\MadeUp\UpdaterTaskUser159.0.8140.0{A8A56E49-0000-0000-0000-000000000001}");
        var opera = T(@"\Made Up Browser scheduled Autoupdate 1793561610");
        var w = Watch();
        w.Check([old, opera], kinds);
        // both versions side by side for a while, then only the new one
        var next = T(@"\MadeUp\UpdaterTaskUser160.0.8193.0{895AB86E-0000-0000-0000-000000000002}");
        Assert.Empty(w.Check([old, next, T(@"\Made Up Browser scheduled Autoupdate 1794163783")], kinds).New);
        Assert.Empty(w.Check([next], kinds).New);
        // another task, or the same name in another folder, is new
        Assert.Equal(2, w.Check([next, T(@"\MadeUp\OtherTask160.0.8193.0"), T(@"\Elsewhere\UpdaterTaskUser160.0.8193.0{895AB86E-0000-0000-0000-000000000002}")], kinds).New.Count);
        // names that are little more than a number are only compared whole
        Assert.Null(StartupWatch.Stem("1234567"));
        Assert.Null(StartupWatch.Stem("Made Up App 2"));
    }
}

/// <summary>The notes by the clock come one at a time and none pushes another away (made-up notes, no real tray icon).</summary>
public class ClockNotesTests
{
    static readonly DateTime T0 = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    static ClockNote N(string kind, string? view = null, bool waitForQuiet = true) => new(kind, kind + " title", kind + " text", view, WaitForQuiet: waitForQuiet);

    [Fact]
    public void Nothing_waits_during_a_game_or_full_screen_except_hog_warnings()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Game, "game"));
        q.Add(N(ClockNote.Startup, "startup"));
        Assert.Null(q.Next(T0, gameInFront: true, fullScreenBusy: false));
        Assert.Null(q.Next(T0, gameInFront: false, fullScreenBusy: true));
        q.Add(N(ClockNote.Hog, waitForQuiet: false));
        Assert.Equal(ClockNote.Hog, q.Next(T0, true, false)?.Kind);
        Assert.Equal(2, q.WaitingCount);
    }

    [Fact]
    public void After_game_and_new_at_startup_both_waiting_come_one_at_a_time()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Game, "game"));
        q.Add(N(ClockNote.Startup, "startup"));
        var first = q.Next(T0, false, false);
        Assert.Equal(ClockNote.Game, first?.Kind);
        Assert.Null(q.Next(T0.AddSeconds(5), false, false));            // the first is still showing
        Assert.True(q.IsWaiting(ClockNote.Game, T0.AddSeconds(5)));     // counts while showing
        Assert.Null(q.Next(T0.AddSeconds(30), false, false));           // Windows may keep a note up longer: no word yet that it's gone
        var second = q.Next(T0.AddSeconds(63), false, false);
        Assert.Equal(ClockNote.Startup, second?.Kind);
        Assert.Null(q.Next(T0.AddSeconds(70), false, false));
    }

    [Fact]
    public void Closing_a_note_lets_the_next_come_after_a_short_gap()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Weekly, "cleanup"));
        q.Add(N(ClockNote.Startup, "startup"));
        q.Next(T0, false, false);
        q.Closed(T0.AddSeconds(3));
        Assert.Null(q.Next(T0.AddSeconds(4), false, false));
        Assert.Equal(ClockNote.Startup, q.Next(T0.AddSeconds(5.5), false, false)?.Kind);
    }

    [Fact]
    public void A_click_opens_the_screen_of_the_note_that_was_shown()
    {
        var q = new ClockNotes();
        q.Add(new ClockNote(ClockNote.Game, "t", "x", "game", "report-1"));
        q.Add(N(ClockNote.Startup, "startup"));
        q.Next(T0, false, false);
        var c = q.Clicked();
        Assert.Equal("game", c?.View);
        Assert.Equal("report-1", c?.Report);
        Assert.Null(q.Clicked());                                        // each counts once
        q.Next(T0.AddSeconds(4), false, false);                          // a click closes the note: the next may come soon after
        Assert.Equal("startup", q.Clicked()?.View);
    }

    [Fact]
    public void A_newer_note_of_the_same_kind_takes_the_place_of_the_waiting_one()
    {
        var q = new ClockNotes();
        q.Add(new ClockNote(ClockNote.Startup, "1 app", "x", "startup"));
        q.Add(new ClockNote(ClockNote.Startup, "2 apps", "x", "startup"));
        Assert.Equal(1, q.WaitingCount);
        Assert.Equal("2 apps", q.Next(T0, false, false)?.Title);
    }

    [Fact]
    public void A_note_whose_news_is_no_longer_true_is_dropped_and_the_next_shows()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Startup, "startup"));
        q.Add(N(ClockNote.Weekly, "cleanup"));
        var n = q.Next(T0, false, false, x => x.Kind == ClockNote.Startup ? null : x);
        Assert.Equal(ClockNote.Weekly, n?.Kind);
        Assert.Equal(0, q.WaitingCount);
        // and one brought up to date just before it shows
        q.Add(N(ClockNote.Startup, "startup"));
        var u = q.Next(T0.AddSeconds(63), false, false, x => x with { Title = "updated" });
        Assert.Equal("updated", u?.Title);
        Assert.Equal("updated", q.Clicked()?.Title);
    }

    [Fact]
    public void Hog_warnings_go_first_then_the_rest_in_order()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Weekly, "cleanup"));
        q.Add(N(ClockNote.Startup, "startup"));
        q.Add(N(ClockNote.Hog, waitForQuiet: false));
        Assert.Equal(ClockNote.Hog, q.Next(T0, false, false)?.Kind);
        Assert.Equal(ClockNote.Weekly, q.Next(T0.AddSeconds(63), false, false)?.Kind);
        Assert.Equal(ClockNote.Startup, q.Next(T0.AddSeconds(126), false, false)?.Kind);
    }

    [Fact]
    public void A_note_that_was_shown_stops_counting_as_waiting_once_it_is_gone()
    {
        // otherwise a second after-game note would wait until some other note came along
        var q = new ClockNotes();
        q.Add(N(ClockNote.Game, "game"));
        q.Next(T0, false, false);
        Assert.True(q.IsWaiting(ClockNote.Game, T0.AddSeconds(3)));
        Assert.False(q.IsWaiting(ClockNote.Game, T0.AddSeconds(63)));    // timed out, with no word from Windows
        q.Add(N(ClockNote.Game, "game"));
        q.Next(T0.AddSeconds(70), false, false);
        q.Closed(T0.AddSeconds(76));
        Assert.False(q.IsWaiting(ClockNote.Game, T0.AddSeconds(79)));    // closed by Windows
    }

    [Fact]
    public void A_late_click_after_the_note_closed_opens_just_the_window()
    {
        var q = new ClockNotes();
        q.Add(new ClockNote(ClockNote.Game, "t", "x", "game", "report-1"));
        q.Next(T0, false, false);
        q.Closed(T0.AddSeconds(5));
        Assert.Null(q.Clicked());
    }

    [Fact]
    public void A_late_closed_from_an_older_note_does_not_end_the_one_showing_now()
    {
        var q = new ClockNotes();
        q.Add(N(ClockNote.Weekly, "cleanup"));
        q.Add(N(ClockNote.Startup, "startup"));
        q.Next(T0, false, false);
        q.Closed(T0.AddSeconds(0.5));
        Assert.Null(q.Next(T0.AddSeconds(5), false, false));
        Assert.Equal("cleanup", q.Clicked()?.View);
    }

    [Fact]
    public void Many_notes_waiting_at_once_all_come_one_at_a_time()
    {
        var q = new ClockNotes();
        foreach (var k in new[] { ClockNote.Weekly, ClockNote.Game, ClockNote.Startup, ClockNote.Version, ClockNote.Tip }) q.Add(N(k, k));
        q.Add(N(ClockNote.Hog, "overview", waitForQuiet: false));
        var seen = new List<string>();
        var t = T0;
        for (int i = 0; i < 6; i++)
        {
            var n = q.Next(t, false, false)!;
            seen.Add(n.Kind);
            Assert.Equal(n.View, q.Clicked()!.View);                      // each click opens that note's own screen
            Assert.Null(q.Next(t.AddSeconds(0.5), false, false));       // never two at once
            t = t.AddSeconds(4);
        }
        Assert.Equal([ClockNote.Hog, ClockNote.Weekly, ClockNote.Game, ClockNote.Startup, ClockNote.Version, ClockNote.Tip], seen);
    }
}

/// <summary>A settings file written by PitStop 0.6.0 still loads, with the new switches at their defaults.</summary>
public class SettingsCompatTests
{
    [Fact]
    public void A_060_settings_file_loads_with_the_new_defaults()
    {
        const string v060 = """
            { "WarningsOn": false, "CpuLimit": 55, "MemoryLimit": 30, "Minutes": 4, "CooldownMinutes": 30, "DownloadsAgeDays": 120,
              "WeeklyCheckOn": true, "AfterGameReportOn": false, "ClockTipShown": true, "GameModeTicked": null }
            """;
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(v060)!.Normalized();
        Assert.False(s.WarningsOn);
        Assert.Equal(55, s.CpuLimit);
        Assert.False(s.AfterGameReportOn);
        Assert.True(s.NewStartupNoteOn);
        Assert.NotNull(s.GameModeTicked);
    }
}
