using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>
/// Looking for what a removed app left behind. Everything here is made up: a pretend PC (user folders, AppData, ProgramData,
/// Start menu, desktop) inside a new temp folder, made-up installed apps and startup entries, and "shortcuts" that are plain
/// text files holding where they lead. Nothing real is read, moved or changed, and these run on any OS.
/// Many tests try to make PitStop pick the wrong thing.
/// </summary>
public class LeftoverTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "PitStopLeftoverTest-" + Guid.NewGuid().ToString("N")[..8]);
    readonly History _h;
    readonly LeftoverPlaces _p;
    List<InstalledApp> _installed = [];
    List<StartupItem> _startup = [];
    readonly List<(IReadOnlyList<string> folders, IReadOnlyList<string> files, bool recordedFirst)> _binCalls = [];
    readonly List<IReadOnlyCollection<string>> _startupOffs = [];

    public LeftoverTests()
    {
        string P(params string[] parts) => Path.Combine([_root, .. parts]);
        var profile = P("Users", "me");
        var roaming = Path.Combine(profile, "AppData", "Roaming");
        var local = Path.Combine(profile, "AppData", "Local");
        var programData = P("ProgramData");
        _p = new LeftoverPlaces(
            Roaming: roaming, Local: local, LocalLow: Path.Combine(profile, "AppData", "LocalLow"), LocalPrograms: Path.Combine(local, "Programs"),
            ProgramData: programData, StartMenu: Path.Combine(roaming, "Microsoft", "Windows", "Start Menu", "Programs"),
            CommonStartMenu: Path.Combine(programData, "Microsoft", "Windows", "Start Menu", "Programs"), Desktop: Path.Combine(profile, "Desktop"),
            PublicDesktop: P("Users", "Public", "Desktop"), Users: P("Users"), Profile: profile,
            NeedAdmin: [P("Program Files"), programData, P("Windows"), P("Users", "Public")],
            Shared: [P("Program Files"), P("Program Files", "Common Files"), P("Windows"), programData, P("Users"), P("Users", "Public"), profile, roaming, local,
                Path.Combine(profile, "AppData"), Path.Combine(profile, "AppData", "LocalLow"), Path.Combine(local, "Programs"), Path.Combine(local, "Temp"),
                Path.Combine(roaming, "Microsoft"), Path.Combine(local, "Microsoft"), Path.Combine(programData, "Microsoft"),
                Path.Combine(profile, "Desktop"), Path.Combine(profile, "Documents"), Path.Combine(profile, "Downloads")]);
        foreach (var d in new[] { _p.Roaming, _p.Local, _p.LocalLow, _p.LocalPrograms, _p.ProgramData, _p.StartMenu, _p.CommonStartMenu, _p.Desktop, _p.PublicDesktop, P("Program Files") })
            Directory.CreateDirectory(d);
        _h = new History(P("history.json"));
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    static (bool, string?) NoAdmin(List<RegWrite> _) => (false, "test: no admin");

    Leftovers Make(Func<string, long?>? binRoom = null, bool binBreaks = false) => new(_h, new Startup(_h, NoAdmin), () => _installed)
    {
        Places = _p,
        BinRoom = binRoom ?? (_ => null),
        StartupNow = () => _startup,
        ShortcutTarget = f => { var t = File.ReadAllText(f).Trim(); return t.Length == 0 ? null : t; },
        ToBin = (folders, files, _, _, lastLook) =>
        {
            // History must already hold the change, still in progress, before anything moves
            bool first = _h.Items.Any(c => c.Kind == Leftovers.ChangeKind && c.State == ChangeState.InProgress);
            _binCalls.Add((folders, files, first));
            if (binBreaks) throw new IOException("test: Windows broke halfway");
            var moved = new List<BinEntry>(); var skipped = new List<(string, string)>();
            foreach (var f in folders)
            {
                if (lastLook(f) is { } no) { skipped.Add((f, no)); continue; }
                var bin = Path.Combine(_root, "bin", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.GetDirectoryName(bin)!);
                Directory.Move(f, bin);
                moved.Add(new BinEntry(f, bin, bin + ".info", 1) { Folder = true });
            }
            foreach (var f in files)
            {
                var bin = Path.Combine(_root, "bin", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.GetDirectoryName(bin)!);
                File.Move(f, bin);
                moved.Add(new BinEntry(f, bin, bin + ".info", 1));
            }
            return (moved, skipped);
        },
        FromBin = entries =>
        {
            int n = 0;
            foreach (var e in entries) { if (e.Folder) Directory.Move(e.BinData, e.Original); else File.Move(e.BinData, e.Original); n++; }
            return (n, []);
        },
        TurnOffStartup = ids => { _startupOffs.Add(ids); return (_h.Begin(Startup.ChangeKind, "test", [], new { }), []); },
    };

    static InstalledApp App(string name, string? publisher = null, string? location = null, string? id = null) =>
        new(id ?? "HKCU\\" + name, name, publisher, "1.0", null, null, "uninstall.exe", true, InstalledApps.GroupName(name)) { Location = location };

    static StartupItem Start(string id, string file, bool enabled = true) =>
        new(id, Path.GetFileNameWithoutExtension(file), $"\"{file}\"", "Your account", enabled, false, null, "", "", "", file);

    static string Folder(string path, params (string name, int bytes)[] files)
    {
        Directory.CreateDirectory(path);
        foreach (var (n, b) in files) { var f = Path.Combine(path, n); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllBytes(f, new byte[b]); }
        return path;
    }

    static string Shortcut(string lnk, string target) { Directory.CreateDirectory(Path.GetDirectoryName(lnk)!); File.WriteAllText(lnk, target); return lnk; }

    /// <summary>A pretend uninstall in History: noted first (with the snapshot), then finished as really removed.</summary>
    string Removed(Leftovers lf, InstalledApp app, bool removed = true, bool withSnapshot = true)
    {
        var before = withSnapshot ? lf.Snapshot(app) : null;
        var c = _h.Begin(InstalledApps.ChangeKind, $"Uninstall {app.Name}", [app.Name], new { app.Id, app.Name, app.Version, How = "test", app.Group, Others = new List<string>(), Before = before });
        return removed
            ? _h.Finish(c.Id, ChangeState.CannotUndo, "removed", label: InstalledApps.Removed, title: $"Removed {app.Name}").Id
            : _h.Finish(c.Id, ChangeState.CannotUndo, "opened", label: InstalledApps.Opened).Id;
    }

    static LeftoverItem Item(LeftoverScan s, string path) =>
        s.Items.SingleOrDefault(i => string.Equals(i.Path, Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        ?? throw new Xunit.Sdk.XunitException($"not offered: {path}\noffered: {string.Join(", ", s.Items.Select(i => i.Path))}\nleft alone: {string.Join(", ", s.LeftAlone.Select(a => a.Path + " (" + a.Why + ")"))}");

    static bool Offered(LeftoverScan s, string path) => s.Items.Any(i => string.Equals(i.Path, Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase));

    // ---------- the normal case ----------

    [Fact]
    public void Finds_the_install_folder_its_AppData_folders_dead_shortcuts_and_dead_startup_entries()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1000), ("data/pack.bin", 500));
        var app = App("Orbit Paint 2.1 (x64)", "Acme Studios, Inc.", install);
        var lnk = Shortcut(Path.Combine(_p.StartMenu, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        var desk = Shortcut(Path.Combine(_p.Desktop, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        _startup = [Start("UserRun|Orbit", Path.Combine(install, "orbit.exe"))];
        var lf = Make();
        var id = Removed(lf, app);

        // the uninstaller removed the program itself but left its folder, settings and the rest
        File.Delete(Path.Combine(install, "orbit.exe"));
        var roaming = Folder(Path.Combine(_p.Roaming, "OrbitPaint"), ("settings.json", 10));
        var local = Folder(Path.Combine(_p.Local, "Acme Studios", "Orbit Paint"), ("cache.bin", 300));
        var low = Folder(Path.Combine(_p.LocalLow, "orbit-paint"), ("x.dat", 3));

        var s = lf.Find(id);
        Assert.Null(s.Refusal);
        var f = Item(s, install);
        Assert.True(f.Sure); Assert.Equal(Leftovers.KindFolder, f.Kind); Assert.Equal(500, f.Bytes); Assert.Null(f.Blocked);
        Assert.Equal(Leftovers.MarkSettings, Item(s, roaming).Mark);
        Assert.True(Item(s, local).Sure);   // inside the maker's folder, which itself is never offered
        Assert.False(Offered(s, Path.Combine(_p.Local, "Acme Studios")));
        Assert.True(Offered(s, low));
        Assert.Equal(Leftovers.KindShortcut, Item(s, lnk).Kind);
        Assert.True(Offered(s, desk));
        var st = Assert.Single(s.Items, i => i.Kind == Leftovers.KindStartup);
        Assert.StartsWith("s:UserRun|Orbit|#", st.Id);
        Assert.Equal(Leftovers.MarkSaves, Item(s, low).Mark);   // LocalLow is where games keep saves
    }

    [Fact]
    public void Nothing_but_the_noted_app_is_offered_and_an_unrelated_folder_with_a_similar_word_is_not()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("a", 1));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        Folder(Path.Combine(_p.Roaming, "Orbit"), ("mine.txt", 1));            // a part of the name only
        Folder(Path.Combine(_p.Roaming, "Orbit Paint Projects"), ("p.txt", 1)); // longer name: not the same name
        Folder(Path.Combine(_p.Roaming, "Paint"), ("p.txt", 1));
        var s = lf.Find(id);
        Assert.Equal([Path.GetFullPath(install)], s.Items.Select(i => i.Path));
    }

    // ---------- short, common and shared names ----------

    [Fact]
    public void Short_and_common_names_are_never_matched_and_five_letter_ones_are_not_sure()
    {
        var lf = Make();
        var zap = Removed(lf, App("Zap", "Zap"));
        Folder(Path.Combine(_p.Roaming, "Zap"), ("a", 1));
        Assert.Empty(lf.Find(zap).Items);

        var upd = Removed(lf, App("Updater", "Some Maker"));
        Folder(Path.Combine(_p.Local, "Updater"), ("a", 1));
        Assert.Empty(lf.Find(upd).Items);

        var nimbo = Removed(lf, App("Nimbo", "Nimbo Labs"));
        var n = Folder(Path.Combine(_p.Roaming, "Nimbo"), ("a", 1));
        var item = Item(lf.Find(nimbo), n);
        Assert.False(item.Sure);
        Assert.Contains("short", item.Why);
    }

    [Fact]
    public void A_makers_folder_is_never_offered_and_one_shared_with_another_installed_app_is_left_alone()
    {
        var lf = Make();
        // the app is named after its maker, and the maker has another app still installed
        _installed = [App("Acme Sound", "Acme Corp", Folder(Path.Combine(_p.LocalPrograms, "Acme Sound"), ("a", 1)))];
        var id = Removed(lf, App("Acme", "Acme Corp"));
        var shared = Folder(Path.Combine(_p.Roaming, "Acme"), ("sound-settings.json", 1));
        var s = lf.Find(id);
        Assert.False(Offered(s, shared));
        Assert.Contains(s.LeftAlone, a => a.Why.Contains("Acme Sound"));
    }

    [Fact]
    public void A_folder_named_like_another_installed_app_or_close_to_it()
    {
        var lf = Make();
        _installed = [App("Orbit Paint Beta", "Acme"), App("Starfield Viewer", "Other")];
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var close = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("a", 1));
        Assert.False(Item(lf.Find(id), close).Sure);   // "Orbit Paint Beta" is still installed

        var id2 = Removed(lf, App("Starfield Viewer", "Other", id: "HKCU\\old-viewer"));
        Assert.NotNull(lf.Find(id2).Refusal);           // same name installed now: could be its files
    }

    [Fact]
    public void Folders_many_apps_share_are_never_offered_even_when_the_install_folder_points_there()
    {
        var lf = Make();
        foreach (var bad in new[] { _p.Local, _p.LocalPrograms, _p.Roaming, _p.ProgramData, Path.Combine(_root, "Program Files", "Common Files"), Path.GetPathRoot(_root)!, _p.Desktop, _p.Profile })
        {
            Directory.CreateDirectory(bad);
            var id = Removed(lf, App("Weird Installer " + Guid.NewGuid().ToString("N")[..4], "Odd", bad));
            Assert.False(Offered(lf.Find(id), bad), bad);
        }
    }

    [Fact]
    public void A_folder_another_installed_app_lives_in_is_left_alone()
    {
        var games = Folder(Path.Combine(_p.LocalPrograms, "Orbit Games"), ("orbit.exe", 1));
        Folder(Path.Combine(games, "Other Game"), ("game.exe", 1));
        _installed = [App("Other Game", "X", Path.Combine(games, "Other Game"))];
        var lf = Make();
        var id = Removed(lf, App("Orbit Games", "Orbit", games));
        var s = lf.Find(id);
        Assert.False(Offered(s, games));
        Assert.Contains(s.LeftAlone, a => a.Why.Contains("Other Game"));
    }

    [Fact]
    public void An_install_folder_whose_name_does_not_match_the_app_is_not_sure()
    {
        var odd = Folder(Path.Combine(_p.LocalPrograms, "inst42"), ("a", 1));
        var lf = Make();
        var item = Item(lf.Find(Removed(lf, App("Orbit Paint", "Acme", odd))), odd);
        Assert.False(item.Sure);
    }

    [Fact]
    public void Another_persons_folder_is_left_alone()
    {
        var theirs = Folder(Path.Combine(_p.Users, "someone", "AppData", "Local", "Orbit Paint"), ("a", 1));
        var lf = Make();
        var s = lf.Find(Removed(lf, App("Orbit Paint", "Acme", theirs)));
        Assert.False(Offered(s, theirs));
        Assert.Contains(s.LeftAlone, a => a.Why.Contains("another person"));
    }

    // ---------- links ----------

    [Fact]
    public void A_folder_that_is_a_link_or_holds_a_link_is_left_alone()
    {
        if (OperatingSystem.IsWindows()) return;   // a symbolic link needs admin rights or developer mode on Windows; LinkSafetyTests uses junctions there
        var precious = Folder(Path.Combine(_root, "precious"), ("photo.jpg", 100));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var outer = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("a", 1));
        Directory.CreateSymbolicLink(Path.Combine(outer, "photos"), precious);
        var linked = Path.Combine(_p.Local, "Orbit Paint");
        Directory.CreateSymbolicLink(linked, precious);
        var s = lf.Find(id);
        Assert.False(Offered(s, outer));
        Assert.False(Offered(s, linked));
        Assert.Equal(2, s.LeftAlone.Count(a => a.Why.Contains("link")));
    }

    [Fact]
    public void A_link_put_in_after_looking_stops_the_move()
    {
        if (OperatingSystem.IsWindows()) return;
        var precious = Folder(Path.Combine(_root, "precious"), ("photo.jpg", 100));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var outer = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("a", 1));
        var item = Item(lf.Find(id), outer);
        // between Find and the move, something adds a link: the fake bin runs the last look, as the real one does
        Directory.CreateSymbolicLink(Path.Combine(outer, "photos"), precious);
        var r = lf.Clean(id, [item.Id]);
        Assert.Equal(0, r.Moved);
        Assert.True(Directory.Exists(outer) && File.Exists(Path.Combine(precious, "photo.jpg")));
    }

    // ---------- what's still in use ----------

    [Fact]
    public void A_folder_a_working_startup_entry_runs_from_is_left_alone_and_a_live_startup_entry_is_not_offered()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("helper.exe", 1));
        _startup = [Start("UserRun|Helper", Path.Combine(install, "helper.exe"))];
        var lf = Make();
        var s = lf.Find(Removed(lf, App("Orbit Paint", "Acme", install)));
        Assert.False(Offered(s, install));
        Assert.DoesNotContain(s.Items, i => i.Kind == Leftovers.KindStartup);
    }

    [Fact]
    public void A_startup_entry_that_is_already_off_or_not_the_apps_is_not_offered()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("a", 1));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        _startup = [Start("UserRun|Off", Path.Combine(install, "gone.exe"), enabled: false), Start("UserRun|Other", Path.Combine(_root, "elsewhere", "gone.exe"))];
        Assert.DoesNotContain(lf.Find(id).Items, i => i.Kind == Leftovers.KindStartup);
    }

    [Fact]
    public void Shortcuts_that_still_work_lead_elsewhere_or_cant_be_read_are_not_offered()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1));
        var lf = Make();
        var other = Folder(Path.Combine(_root, "Other"), ("other.exe", 1));
        var alive = Shortcut(Path.Combine(_p.StartMenu, "Alive.lnk"), Path.Combine(install, "orbit.exe"));
        var elsewhere = Shortcut(Path.Combine(_p.StartMenu, "Elsewhere.lnk"), Path.Combine(_root, "Gone", "x.exe"));
        var unreadable = Shortcut(Path.Combine(_p.Desktop, "Unreadable.lnk"), "");
        var otherApp = Shortcut(Path.Combine(_p.Desktop, "Other.lnk"), Path.Combine(other, "other.exe"));
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        var s = lf.Find(id);
        Assert.True(Offered(s, install));
        foreach (var l in new[] { alive, elsewhere, unreadable, otherApp }) Assert.False(Offered(s, l), l);
    }

    [Fact]
    public void A_start_menu_folder_with_only_the_apps_dead_shortcuts_goes_whole_otherwise_one_by_one()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1), ("help.exe", 1));
        var menu = Path.Combine(_p.StartMenu, "Orbit Paint");
        Shortcut(Path.Combine(menu, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        Shortcut(Path.Combine(menu, "Help.lnk"), Path.Combine(install, "help.exe"));
        File.WriteAllText(Path.Combine(menu, "desktop.ini"), "x");
        var mixed = Path.Combine(_p.StartMenu, "Acme Tools");
        var mine = Shortcut(Path.Combine(mixed, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        Shortcut(Path.Combine(mixed, "Readme.lnk"), Path.Combine(_root, "readme.txt"));
        File.WriteAllText(Path.Combine(_root, "readme.txt"), "x");
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        Directory.Delete(install, true);
        var s = lf.Find(id);
        Assert.Equal(Leftovers.KindMenuFolder, Item(s, menu).Kind);
        Assert.Equal(Leftovers.KindShortcut, Item(s, mine).Kind);
        Assert.False(Offered(s, mixed));
    }

    [Fact]
    public void Shortcuts_in_a_startup_folder_are_not_offered_as_shortcuts()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1));
        var lnk = Shortcut(Path.Combine(_p.StartMenu, "Startup", "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        Directory.Delete(install, true);
        Assert.False(Offered(lf.Find(id), lnk));
    }

    // ---------- when PitStop won't look at all ----------

    [Fact]
    public void Refuses_when_the_app_is_back_was_only_opened_or_wasnt_noted_first()
    {
        var lf = Make();
        var app = App("Orbit Paint", "Acme");
        var back = Removed(lf, app);
        _installed = [app];
        Assert.Contains("again", lf.Find(back).Refusal);
        _installed = [App("Orbit Paint 3", "Acme", id: "HKCU\\new")];   // a newer version under a longer name: everything is "not sure"
        Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("a", 1));
        var s3 = lf.Find(back);
        Assert.Null(s3.Refusal);
        Assert.NotEmpty(s3.Items);
        Assert.All(s3.Items, i => Assert.False(i.Sure));
        _installed = [];

        Assert.NotNull(lf.Find(Removed(lf, app, removed: false)).Refusal);
        var old = Removed(lf, app, withSnapshot: false);
        Assert.Contains("didn't note", lf.Find(old).Refusal);
        Assert.False(Leftovers.CanLook(_h.Get(old)!));
        Assert.NotNull(lf.Find("no-such-change").Refusal);
        var other = _h.Begin("cleanup", "x", [], new { });
        Assert.NotNull(lf.Find(other.Id).Refusal);
        Assert.False(Leftovers.CanLook(other));
    }

    // ---------- marks and admin ----------

    [Fact]
    public void Folders_that_may_hold_saves_or_own_files_are_marked()
    {
        var lf = Make();
        var id = Removed(lf, App("Starfield Rangers", "Nova Games"));
        var saves = Folder(Path.Combine(_p.LocalLow, "Nova Games", "Starfield Rangers"), ("Saves/slot1.dat", 10));
        var docs = Folder(Path.Combine(_p.Roaming, "StarfieldRangers"), ("notes.docx", 10));
        var s = lf.Find(id);
        Assert.Equal(Leftovers.MarkSaves, Item(s, saves).Mark);
        Assert.Equal(Leftovers.MarkFiles, Item(s, docs).Mark);
    }

    [Fact]
    public void Leftovers_that_need_admin_rights_are_shown_but_cant_be_cleaned()
    {
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var pd = Folder(Path.Combine(_p.ProgramData, "Orbit Paint"), ("a", 1));
        var s = lf.Find(id);
        var item = Item(s, pd);
        Assert.NotNull(item.Blocked);
        var r = lf.Clean(id, [item.Id]);
        Assert.Equal(0, r.Moved);
        Assert.Empty(_binCalls);
        Assert.True(Directory.Exists(pd));
    }

    // ---------- cleaning ----------

    [Fact]
    public void Clean_records_first_moves_only_what_was_ticked_and_still_offered_and_undo_puts_it_back()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1));
        var lnk = Shortcut(Path.Combine(_p.Desktop, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        _startup = [Start("UserRun|Orbit", Path.Combine(install, "orbit.exe"))];
        var lf = Make();
        _h.Register(lf);
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        File.Delete(Path.Combine(install, "orbit.exe"));
        var roaming = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("settings.json", 10));
        var s = lf.Find(id);
        Assert.Equal(4, s.Items.Count);

        // the page can only name ids; one that was never offered, and a path made up by the page, are ignored
        var r = lf.Clean(id, [Item(s, install).Id, Item(s, lnk).Id, Assert.Single(s.Items, i => i.Kind == Leftovers.KindStartup).Id, "f:" + _p.Profile, "f:" + Path.Combine(_root, "made-up")]);
        var call = Assert.Single(_binCalls);
        Assert.True(call.recordedFirst);
        Assert.Equal([Path.GetFullPath(install)], call.folders);
        Assert.Equal([Path.GetFullPath(lnk)], call.files);
        Assert.Equal(["UserRun|Orbit"], Assert.Single(_startupOffs));
        Assert.Equal(2, r.Moved);
        Assert.Equal(2, r.Skipped.Count);
        Assert.True(Directory.Exists(_p.Profile) && Directory.Exists(roaming));   // not ticked: untouched
        Assert.False(Directory.Exists(install));
        Assert.Equal(ChangeState.Done, r.Change!.State);
        Assert.True(Offered(r.Scan, roaming) && !Offered(r.Scan, install));

        var (ok, _) = _h.Undo(r.Change.Id);
        Assert.True(ok);
        Assert.True(Directory.Exists(install) && File.Exists(lnk));
    }

    [Fact]
    public void Clean_looks_again_first_so_a_reinstalled_app_stops_it()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("a", 1));
        var lf = Make();
        var app = App("Orbit Paint", "Acme", install);
        var id = Removed(lf, app);
        var item = Item(lf.Find(id), install);
        _installed = [app];
        var r = lf.Clean(id, [item.Id]);
        Assert.Null(r.Change);
        Assert.Empty(_binCalls);
        Assert.True(Directory.Exists(install));
    }

    // ---------- noting before the uninstall ----------

    [Fact]
    public void The_snapshot_notes_only_shortcuts_and_startup_entries_that_lead_into_the_apps_folder()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1));
        var mine = Shortcut(Path.Combine(_p.StartMenu, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        Shortcut(Path.Combine(_p.StartMenu, "Orbit Paint Fan Site.lnk"), Path.Combine(_root, "Orbit Paint Extra", "x.exe"));   // same start of the path, other folder
        _startup = [Start("UserRun|Orbit", Path.Combine(install, "orbit.exe")), Start("UserRun|Other", Path.Combine(_root, "Orbit Paint Extra", "x.exe"))];
        var snap = Make().Snapshot(App("Orbit Paint", "Acme", install));
        Assert.Equal([Path.GetFullPath(mine)], snap.Shortcuts);
        Assert.Equal(["UserRun|Orbit"], snap.Startup.Select(x => x.Id));
        Assert.Empty(Make().Snapshot(App("No Folder", "Acme")).Shortcuts);
    }

    [Fact]
    public void Names_are_compared_squashed_and_without_company_endings()
    {
        Assert.Equal("orbitpaint21", Leftovers.Norm("Orbit-Paint 2.1"));
        Assert.Equal("Acme", Leftovers.StripMaker("Acme Studios, Inc."));
        Assert.Equal("Nova", Leftovers.StripMaker("Nova Games Ltd."));
        Assert.True(Leftovers.IsIn(Path.Combine("a", "b", "c"), Path.Combine("a", "b")));
        Assert.False(Leftovers.IsIn(Path.Combine("a", "bc"), Path.Combine("a", "b")));
    }

    // ---------- found in the review ----------

    record MovedProbe(string App, List<BinEntry>? Entries);

    [Fact]
    public void An_install_folder_with_a_general_name_and_what_leads_into_it_are_not_sure()
    {
        // "Handy Tools Pack" was installed straight into a folder called Tools, which also holds another portable program
        var tools = Folder(Path.Combine(_root, "Tools"), ("handy.exe", 1), ("other/other.exe", 5));
        var lf = Make();
        var deadBefore = Shortcut(Path.Combine(_p.Desktop, "Old Thing.lnk"), Path.Combine(tools, "oldthing.exe"));   // broken long before
        _startup = [Start("UserRun|Old", Path.Combine(tools, "oldthing.exe"))];
        var id = Removed(lf, App("Handy Tools Pack", "Handy Ltd", tools));
        File.Delete(Path.Combine(tools, "handy.exe"));
        var s = lf.Find(id);
        Assert.False(Item(s, tools).Sure);
        Assert.Contains("other apps", Item(s, tools).Blocked);   // shown, but can't be ticked
        Assert.False(Item(s, deadBefore).Sure);
        Assert.False(Assert.Single(s.Items, i => i.Kind == Leftovers.KindStartup).Sure);
    }

    [Theory]
    [InlineData("Nova Racer", "games")]                        // GTA-style: the whole games folder is given as "the" folder
    [InlineData("Nova", "Nova Entertainment Games")]           // the name is in there, but it's the maker's folder
    public void A_folder_that_may_hold_other_games_can_never_be_ticked(string app, string folder)
    {
        var games = Folder(Path.Combine(_root, folder), ("Other Game/other.exe", 5));
        var lf = Make();
        var id = Removed(lf, App(app, "Somebody", games));
        var item = Item(lf.Find(id), games);
        Assert.False(item.Sure); Assert.NotNull(item.Blocked);
        Assert.Equal(0, lf.Clean(id, [item.Id]).Moved);
        Assert.True(File.Exists(Path.Combine(games, "Other Game", "other.exe")));
    }

    [Theory]
    [InlineData(".git/config")]
    [InlineData("notes/.obsidian/app.json")]
    [InlineData("mygame/project.godot")]
    public void A_folder_with_a_project_or_notes_is_never_offered(string inside)
    {
        var install = Folder(Path.Combine(_root, "Orbit Paint"), ("a", 1), (inside, 1));
        var lf = Make();
        var s = lf.Find(Removed(lf, App("Orbit Paint", "Orbit", install)));
        Assert.False(Offered(s, install));
        Assert.Contains(s.LeftAlone, a => a.Why.Contains("project or notes"));
    }

    [Fact]
    public void An_install_folder_named_after_a_maker_with_another_installed_app_is_left_alone()
    {
        var acme = Folder(Path.Combine(_p.LocalPrograms, "Acme"), ("sound.exe", 1), ("Draw/draw.exe", 1));
        var lf = Make();
        var id = Removed(lf, App("Acme Sound", "Acme Corp", acme));
        _installed = [App("Draw Studio", "Acme Corp")];   // no install folder noted for it
        var s = lf.Find(id);
        Assert.False(Offered(s, acme));
        Assert.Contains(s.LeftAlone, a => a.Path == Path.GetFullPath(acme));
    }

    [Fact]
    public void Part_of_the_app_name_or_a_general_install_folder_name_is_not_enough()
    {
        var install = Folder(Path.Combine(_root, "Program Files", "Seagate", "Toolkit"), ("a", 1));
        var lf = Make();
        var id = Removed(lf, App("Seagate Toolkit", "Seagate Technology", install));
        var loose = Folder(Path.Combine(_p.Roaming, "Toolkit"), ("x", 1));
        var inMaker = Folder(Path.Combine(_p.Roaming, "Seagate", "Toolkit"), ("x", 1));
        var s = lf.Find(id);
        Assert.False(Item(s, loose).Sure);
        Assert.True(Item(s, inMaker).Sure);

        // a browser-style install folder ending in "Application" must not pull in a folder called Application
        var chrome = Folder(Path.Combine(_p.LocalPrograms, "Big", "Browser", "Application"), ("b", 1));
        var id2 = Removed(lf, App("Big Browser", "Big Co", chrome));
        var generic = Folder(Path.Combine(_p.Local, "Application"), ("y", 1));
        var s2 = lf.Find(id2);
        Assert.False(Offered(s2, generic));
        Assert.False(Item(s2, chrome).Sure);
    }

    [Fact]
    public void A_makers_folder_that_is_a_link_is_never_looked_through()
    {
        if (OperatingSystem.IsWindows()) return;   // symbolic links need admin rights or developer mode on Windows
        var real = Folder(Path.Combine(_root, "elsewhere"), ("Orbit Paint/keep.txt", 5));
        Directory.CreateSymbolicLink(Path.Combine(_p.Roaming, "Acme"), real);
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", null));
        Assert.Empty(lf.Find(id).Items);
    }

    [Fact]
    public void A_pick_made_before_the_folder_changed_is_not_acted_on()
    {
        var roaming = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("settings.json", 10));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var old = Item(lf.Find(id), roaming);
        Folder(roaming, ("saves/slot1.sav", 3));      // a save turns up after the owner looked
        var r = lf.Clean(id, [old.Id]);
        Assert.Empty(_binCalls);
        Assert.Contains("changed", Assert.Single(r.Skipped).why);
        Assert.True(Directory.Exists(roaming));
    }

    [Fact]
    public void A_folder_found_twice_is_offered_once_and_cleaning_it_works()
    {
        // an app installed inside the Start menu, holding only its own (now dead) shortcut
        var install = Folder(Path.Combine(_p.StartMenu, "Orbit Paint"), ("orbit.exe", 1));
        var lnk = Shortcut(Path.Combine(install, "Orbit Paint.lnk"), Path.Combine(install, "orbit.exe"));
        var lf = Make();
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        File.Delete(Path.Combine(install, "orbit.exe"));
        var s = lf.Find(id);
        Assert.Equal(s.Items.Count, s.Items.Select(i => i.Id).Distinct().Count());
        var r = lf.Clean(id, s.Items.Where(i => i.Blocked is null).Select(i => i.Id).ToList());
        Assert.NotNull(r.Change);
    }

    [Fact]
    public void A_damaged_snapshot_without_its_lists_does_not_break_looking()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("a", 1));
        var c = _h.Begin(InstalledApps.ChangeKind, "Uninstall Orbit Paint", ["Orbit Paint"],
            new { Id = "HKCU\\Orbit Paint", Name = "Orbit Paint", Group = (string?)null, Before = new { Name = "Orbit Paint", Publisher = "Acme", Location = install, Taken = DateTime.Now } });
        var id = _h.Finish(c.Id, ChangeState.CannotUndo, "removed", label: InstalledApps.Removed).Id;
        var s = Make().Find(id);
        Assert.Null(s.Refusal);
        Assert.True(Offered(s, install));
    }

    [Fact]
    public void What_the_Recycle_Bin_cant_take_and_all_users_startup_entries_are_shown_but_cant_be_ticked()
    {
        var install = Folder(Path.Combine(_p.LocalPrograms, "Orbit Paint"), ("orbit.exe", 1), ("big.bin", 5000));
        var everyone = new StartupItem("MachineRun|Orbit", "Orbit", "", "Everyone", true, true, null, "", "", "", Path.Combine(install, "orbit.exe"));
        _startup = [everyone];
        var lf = Make(binRoom: _ => 1000);
        var id = Removed(lf, App("Orbit Paint", "Acme", install));
        File.Delete(Path.Combine(install, "orbit.exe"));
        var s = lf.Find(id);
        Assert.Contains("too big", Item(s, install).Blocked);
        Assert.Contains("admin", Assert.Single(s.Items, i => i.Kind == Leftovers.KindStartup).Blocked);
        var r = lf.Clean(id, s.Items.Select(i => i.Id).ToList());
        Assert.Empty(_binCalls); Assert.Empty(_startupOffs); Assert.Null(r.Change);
        Assert.Contains("can't take it", Item(Make(binRoom: _ => 0).Find(id), install).Blocked);
    }

    [Fact]
    public void If_moving_breaks_halfway_undo_looks_in_the_Recycle_Bin_instead_of_trusting_an_empty_list()
    {
        var roaming = Folder(Path.Combine(_p.Roaming, "Orbit Paint"), ("settings.json", 10));
        var lf = Make(binBreaks: true);
        var id = Removed(lf, App("Orbit Paint", "Acme"));
        var r = lf.Clean(id, [Item(lf.Find(id), roaming).Id]);
        Assert.Equal(ChangeState.Failed, r.Change!.State);
        Assert.Null(History.Read<MovedProbe>(r.Change).Entries);
    }
}
