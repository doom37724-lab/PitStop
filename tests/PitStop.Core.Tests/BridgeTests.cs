using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PitStop.App;

namespace PitStop.Core.Tests;

/// <summary>
/// The part between the page and the rest of PitStop, without a window: messages go in, answers are collected.
/// Made-up files, a made-up list of apps in its own test key, its own history file and a stand-in clipboard. Nothing real is changed.
/// </summary>
public class BridgeTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("PitStopTest-").FullName;
    readonly string _key = @"Software\PitStop-Tests-" + Guid.NewGuid().ToString("N")[..8];
    readonly History _history;
    readonly List<JsonElement> _answers = [];
    readonly List<string> _copied = [];
    readonly List<string> _links = [];
    readonly List<string> _opened = [];
    readonly Bridge _bridge;
    readonly List<ProcessStartInfo> _adminAsked = [];
    bool _shellChanged;
    AppSettings _settings = new();
    CleanupFolders _folders;
    List<StartupItem> _startupItems = [];
    List<string> _startupKinds = ["UserRun", "MachineRun", "MachineRun32", "UserFolder", "CommonFolder"];
    /// <summary>What the made-up GitHub answers (null = offline). The real one is never asked.</summary>
    string? _gitHub;
    sealed class MadeUpGitHub(Func<string?> tag) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => tag() is string t
            ? Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new { tag_name = t, draft = false, prerelease = false })) })
            : throw new HttpRequestException("offline");
    }
    Func<ProcessStartInfo, Process?> _start = _ => throw new InvalidOperationException("nothing should have been started");

    public BridgeTests()
    {
        _folders = new(Dir("temp"), Dir("downloads"), []);
        _history = new(Path.Combine(_dir, "history", "history.json"));
        _bridge = new(() => _settings, f => _settings = f(_settings), j => { lock (_answers) _answers.Add(JsonDocument.Parse(j).RootElement.Clone()); }, () => 0, f => f(), _history,
            h => new(h)
            {
                Places = [(Registry.CurrentUser, _key, true)], Start = psi => _start(psi), RunningAsAdmin = () => false, FindLaunchers = () => new(null, null),
                Wait = new(TimeSpan.FromMilliseconds(300), TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(50)),
            })
        { FoldersToScan = _ => _folders, ToClipboard = _copied.Add, ShellChanged = () => _shellChanged, StartAdmin = psi => { _adminAsked.Add(psi); return null; },
          Versions = new(() => new MadeUpGitHub(() => _gitHub)), MyVersion = new(0, 7, 0),
          CheckupReader = new MadeUpPc(), OpenUri = u => { lock (_opened) _opened.Add(u); }, CheckupTimeLimit = TimeSpan.FromSeconds(10),
          GameReports = new(Path.Combine(_dir, "reports")),
          StartupWatch = new(Path.Combine(_dir, "startup")), ReadStartup = () => (_startupItems.ToList(), _startupKinds.ToList()),
          StorageGrowth = new(Path.Combine(_dir, "storage")) };
    }

    public void Dispose()
    {
        _history.UndoAll();                                                       // nothing of ours stays in the Recycle Bin
        Registry.CurrentUser.DeleteSubKeyTree(_key, false);
        foreach (var l in _links) try { Directory.Delete(l, false); } catch { }   // the links themselves, never what they point to
        try { Directory.Delete(_dir, true); } catch { }
    }

    string Dir(params string[] parts) { var d = Path.Combine([_dir, .. parts]); Directory.CreateDirectory(d); return d; }

    static string Old(string dir, string name, byte fill = 1)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, Enumerable.Repeat(fill, 10).ToArray());
        var t = new DateTime(2025, 1, 1, 12, 0, 0);
        File.SetCreationTime(p, t); File.SetLastWriteTime(p, t); File.SetLastAccessTime(p, t);
        return p;
    }

    string Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
        _links.Add(link);
        return link;
    }

    void Register(string sub, string name, string cmd)
    {
        using var k = Registry.CurrentUser.CreateSubKey(_key + "\\" + sub);
        k.SetValue("DisplayName", name); k.SetValue("UninstallString", cmd);
    }
    string Id(string sub) => $@"HKCU\{_key}\{sub}";
    Change OpenedEarlier(string sub, string name) =>
        _history.Finish(_history.Begin("uninstall", "Uninstall " + name, [name], new { Id = Id(sub), Name = name }).Id, ChangeState.CannotUndo, "Opened it.", label: InstalledApps.Opened);

    /// <summary>Sends a message like the page does, and waits for the next answer of one kind (or an error).</summary>
    JsonElement Ask(object message, string answer) { int from; lock (_answers) from = _answers.Count; _bridge.Handle(JsonSerializer.Serialize(message)); return Next(from, answer); }
    /// <summary>The Startup screen gets the old entries first and then the full list: this waits for the full one.</summary>
    JsonElement AskStartup()
    {
        int from; lock (_answers) from = _answers.Count;
        _bridge.Handle(JsonSerializer.Serialize(new { type = "st.load" }));
        for (var sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromSeconds(60); Thread.Sleep(20))
            lock (_answers)
                foreach (var a in _answers.Skip(from))
                    if (a.GetProperty("type").GetString() == "st.list" && !a.GetProperty("reading").GetBoolean()) return a;
        throw new TimeoutException("no full startup list");
    }
    JsonElement Next(int from, string answer)
    {
        for (var sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromSeconds(60); Thread.Sleep(20))
            lock (_answers)
                foreach (var a in _answers.Skip(from))
                {
                    var t = a.GetProperty("type").GetString();
                    if (t == answer) return a;
                    Assert.False(t == "error", a.ToString());
                }
        throw new TimeoutException("no answer: " + answer);
    }
    static string? Text(JsonElement e, string name) => e.GetProperty(name).GetString();

    // ---------- after-game reports ----------

    [Fact]
    public void After_game_reports_are_listed_deleted_and_switched_off_in_settings()
    {
        var empty = Ask(new { type = "gr.list" }, "gr.list");
        Assert.True(empty.GetProperty("on").GetBoolean());
        Assert.Empty(empty.GetProperty("reports").EnumerateArray());

        foreach (var id in new[] { "a1", "b2" })
            _bridge.GameReports.Add(new GameReport { Id = id, Game = "<b>Made Up</b>", Answer = "processor", Headline = "h", Explain = "e", Numbers = ["n"], Minutes = 12, Started = new DateTime(2026, 12, 13, 20, 5, 0) });
        var list = Ask(new { type = "gr.list" }, "gr.list").GetProperty("reports").EnumerateArray().ToList();
        Assert.Equal(["b2", "a1"], list.Select(r => Text(r, "id")));
        Assert.Equal("<b>Made Up</b>", Text(list[0], "game"));                 // plain text; the page shows it as text
        Assert.Equal("Sun 13 Dec, 8:05 PM", Text(list[0], "when"));

        var left = Ask(new { type = "gr.delete", id = "a1" }, "gr.list").GetProperty("reports").EnumerateArray();
        Assert.Equal(["b2"], left.Select(r => Text(r, "id")));
        Assert.Empty(Ask(new { type = "gr.delete", all = true }, "gr.list").GetProperty("reports").EnumerateArray());

        Ask(new { type = "se.save", warningsOn = true, cpuLimit = 70, memoryLimit = 40, minutes = 3, weeklyCheckOn = true, afterGameOn = false }, "se.state");
        Assert.False(_settings.AfterGameReportOn);
        Assert.False(_settings.BackAfterGameOn);                                     // off until switched on
        Assert.True(Ask(new { type = "se.save", backAfterGameOn = true }, "se.state").GetProperty("backAfterGameOn").GetBoolean());
        Assert.Null(_bridge.BackToNormalAfterGame());                                // Game mode isn't on: nothing happens
        Assert.False(Ask(new { type = "gr.list" }, "gr.list").GetProperty("on").GetBoolean());
    }

    // ---------- new at startup (made-up entries only; the real startup list is never read or changed) ----------

    static StartupItem MadeUpEntry(string name, bool on = true) =>
        new($"UserRun|{name}", name, $@"""C:\Made Up\{name}.exe""", "Your account (Run)", on, false, null, "x", "Your choice", "y", $@"C:\Made Up\{name}.exe");

    [Fact]
    public void New_at_startup_marks_new_entries_and_never_switches_anything()
    {
        _startupItems = [MadeUpEntry("Old App")];
        Assert.Empty(AskStartup().GetProperty("newIds").EnumerateArray());   // first look: all known

        _startupItems = [MadeUpEntry("Old App"), MadeUpEntry("Example App")];
        var untold = _bridge.LookAtStartup();                                     // the look by the clock
        Assert.Equal("Example App", Assert.Single(untold!).Name);
        var list = AskStartup();
        Assert.Equal(["UserRun|Example App"], list.GetProperty("newIds").EnumerateArray().Select(e => e.GetString()));
        Assert.All(list.GetProperty("items").EnumerateArray(), i => Assert.True(i.GetProperty("enabled").GetBoolean()));
        Assert.Empty(_bridge.StartupWatch.Untold());                              // seen on the Startup screen: no note afterwards
        Assert.Empty(_bridge.LookAtStartup()!);

        // switched off in Settings: no marks, and turning it back on starts over quietly
        Ask(new { type = "se.save", newStartupOn = false }, "se.state");
        Assert.False(_settings.NewStartupNoteOn);
        Assert.Empty(AskStartup().GetProperty("newIds").EnumerateArray());
        _startupItems = [MadeUpEntry("Old App"), MadeUpEntry("Example App"), MadeUpEntry("Added While Off")];
        var on = Ask(new { type = "se.save", newStartupOn = true }, "se.state");
        Assert.True(on.GetProperty("newStartupOn").GetBoolean());
        Assert.Empty(AskStartup().GetProperty("newIds").EnumerateArray());
        Assert.Empty(_bridge.LookAtStartup()!);
    }

    [Fact]
    public void The_Startup_screen_gets_the_old_entries_first_then_tasks_and_Store_apps()
    {
        _startupItems = [MadeUpEntry("Old App")];
        int from; lock (_answers) from = _answers.Count;
        var full = AskStartup();
        List<JsonElement> lists; lock (_answers) lists = _answers.Skip(from).Where(a => a.GetProperty("type").GetString() == "st.list").ToList();
        Assert.True(lists[0].GetProperty("reading").GetBoolean());                // the quick list first
        Assert.False(full.GetProperty("reading").GetBoolean());
        Assert.Equal(0, full.GetProperty("hidden").GetInt32());
        Assert.False(full.GetProperty("slow").GetBoolean());
    }

    [Fact]
    public void A_place_that_could_not_be_read_is_left_out_quietly()
    {
        _startupItems = [MadeUpEntry("Old App")];
        AskStartup();
        _startupItems = []; _startupKinds = [];                                   // nothing could be read this time
        Assert.Empty(_bridge.LookAtStartup()!);
        _startupItems = [MadeUpEntry("Old App")]; _startupKinds = ["UserRun"];
        Assert.Empty(_bridge.LookAtStartup()!);                                   // it was never called gone, so it isn't new now
    }

    // ---------- new version note (no internet: only the settings and the fixed address) ----------

    [Fact]
    public void The_new_version_note_is_off_until_switched_on_and_opens_only_the_fixed_releases_page()
    {
        var st = Ask(new { type = "se.load" }, "se.state");
        Assert.False(st.GetProperty("versionCheckOn").GetBoolean());
        Assert.Equal(JsonValueKind.Null, st.GetProperty("newestVersion").ValueKind);

        // a newer version GitHub named, while the switch is off: not shown
        _settings = _settings with { NewestVersion = "99.0.0" };
        Assert.Equal(JsonValueKind.Null, Ask(new { type = "se.load" }, "se.state").GetProperty("newestVersion").ValueKind);

        var on = Ask(new { type = "se.save", versionCheckOn = true }, "se.state");
        Assert.True(_settings.VersionCheckOn);
        Assert.Equal("99.0.0", on.GetProperty("newestVersion").GetString());
        Assert.Matches(@"^\d+\.\d+\.\d+$", on.GetProperty("version").GetString()!);

        // the same or an older version is never shown as new
        _settings = _settings with { NewestVersion = on.GetProperty("version").GetString() };
        Assert.Equal(JsonValueKind.Null, Ask(new { type = "se.load" }, "se.state").GetProperty("newestVersion").ValueKind);

        // the page can't choose the address
        _bridge.Handle(JsonSerializer.Serialize(new { type = "ver.open", url = "https://example.invalid/x.exe", uri = "file:///C:/Windows" }));
        _bridge.Handle("{\"type\":\"ver.open\"}");
        for (var sw = Stopwatch.StartNew(); _opened.Count < 2 && sw.Elapsed < TimeSpan.FromSeconds(10);) Thread.Sleep(20);
        lock (_opened) Assert.Equal([VersionCheck.ReleasesPage, VersionCheck.ReleasesPage], _opened);

        // switched off: forgets what it found
        _settings = _settings with { NewestVersion = "99.0.0" };
        Ask(new { type = "se.save", versionCheckOn = false }, "se.state");
        Assert.False(_settings.VersionCheckOn);
        Assert.Null(_settings.NewestVersion);
        // another setting saved doesn't switch it on or off
        Ask(new { type = "se.save", warningsOn = false }, "se.state");
        Assert.False(_settings.VersionCheckOn);
    }

    [Fact]
    public void Check_now_answers_with_the_note_off_and_saves_nothing_then()
    {
        (string kind, string? newest) Check()
        {
            var a = Ask(new { type = "ver.check", url = "https://example.invalid" }, "ver.answer");
            return (a.GetProperty("kind").GetString()!, a.GetProperty("newest").GetString());
        }
        var before = _settings;
        Assert.Equal(("unknown", null), Check());                                 // offline is never called up to date
        _gitHub = "v0.7.0"; Assert.Equal(("newest", null), Check());
        _gitHub = "v0.6.0"; Assert.Equal(("newest", null), Check());
        _gitHub = "v0.10.0"; Assert.Equal(("newer", "0.10.0"), Check());
        _gitHub = "<b>9</b>"; Assert.Equal(("unknown", null), Check());
        Assert.Equal(before, _settings);

        // with the daily note on: today's question is asked, and the clock won't tell the same version again
        _settings = _settings with { VersionCheckOn = true };
        _gitHub = "v0.10.0"; Assert.Equal(("newer", "0.10.0"), Check());
        Assert.Equal("0.10.0", _settings.NewestVersion);
        Assert.Equal("0.10.0", _settings.VersionToldFor);
        Assert.False(VersionCheck.Due(_settings.LastVersionCheck, DateTime.UtcNow));
        _gitHub = "v0.7.0"; Check();
        Assert.Null(_settings.NewestVersion);
    }

    // ---------- What grew? (made-up summary; no drive is scanned) ----------

    [Fact]
    public void Saved_folder_sizes_can_be_deleted_and_never_go_into_the_test_report()
    {
        Assert.False(Ask(new { type = "se.load" }, "se.state").GetProperty("storageSaved").GetBoolean());
        _bridge.StorageGrowth.CompareAndRemember(new DriveSummary("C:", "1", DateTime.UtcNow, 0, false, [new FolderSize("Made Up Secret Folder", 1L << 30, false)]));
        Assert.True(Ask(new { type = "se.load" }, "se.state").GetProperty("storageSaved").GetBoolean());
        var report = Ask(new { type = "rp.load" }, "rp.show").GetProperty("text").GetString()!;
        Assert.DoesNotContain("Made Up Secret Folder", report);
        Assert.True(Ask(new { type = "sx.forget" }, "sx.forgot").GetProperty("ok").GetBoolean());
        Assert.False(_bridge.StorageGrowth.HasSaved);
        Assert.False(Ask(new { type = "se.load" }, "se.state").GetProperty("storageSaved").GetBoolean());
    }

    // ---------- history and uninstalling ----------

    [Fact]
    public void Opening_history_first_checks_uninstallers_that_were_only_opened()
    {
        Register("Still", "Still Here", "x");
        OpenedEarlier("Still", "Still Here"); OpenedEarlier("Gone", "Gone App");
        var items = Ask(new { type = "hi.load" }, "hi.list").GetProperty("items").EnumerateArray().ToDictionary(i => Text(i, "title")!, i => Text(i, "label"));
        Assert.Equal("Removed", items["Removed Gone App"]);
        Assert.Equal("Not finished", items["Uninstall Still Here"]);
    }

    [Fact]
    public void Undo_answers_with_an_up_to_date_history_too()
    {
        OpenedEarlier("Gone", "Gone App");
        foreach (var ask in new object[] { new { type = "hi.undo", id = "none" }, new { type = "hi.undoAll" } })
        {
            var item = Ask(ask, "hi.result").GetProperty("items").EnumerateArray().Single();
            Assert.Equal(("Removed Gone App", "Removed"), (Text(item, "title"), Text(item, "label")));
        }
    }

    [Fact]
    public void Apps_say_how_they_are_removed_or_why_not()
    {
        var exe = Path.Combine(Dir("App"), "unins000.exe"); File.WriteAllText(exe, "Inno Setup");
        Register("Good", "Good App", $"\"{exe}\""); Register("Script", "Script App", "cmd /c something");
        var all = Ask(new { type = "ap.load" }, "ap.list").GetProperty("all").EnumerateArray().ToDictionary(a => Text(a, "name")!);
        Assert.True(all["Good App"].GetProperty("quiet").GetBoolean());
        Assert.Null(Text(all["Good App"], "refusal")); Assert.Equal("quietly", Text(all["Good App"], "how"));
        Assert.False(all["Good App"].GetProperty("admin").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(Text(all["Script App"], "refusal")));

        var done = Ask(new { type = "ap.remove", id = Id("Script") }, "ap.done");                       // asked anyway: nothing is started
        Assert.False(done.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void The_storage_screen_knows_why_an_app_cant_be_uninstalled()
    {
        var home = Dir("Script App"); File.WriteAllText(Path.Combine(home, "readme.txt"), "x");
        Register("Script", "Script App", "cmd /c something");
        using (var k = Registry.CurrentUser.OpenSubKey(_key + @"\Script", true)) k!.SetValue("InstallLocation", home);
        var app = Ask(new { type = "sx.open", path = home }, "sx.level").GetProperty("app");
        Assert.Equal("Script App", Text(app, "name")); Assert.False(string.IsNullOrWhiteSpace(Text(app, "refusal")));
    }

    [Fact]
    public void History_updates_by_itself_when_an_opened_uninstaller_finishes()
    {
        var exe = Path.Combine(Dir("App"), "uninstall.exe"); File.WriteAllText(exe, "x");
        Register("Some", "Some App", $"\"{exe}\"");
        Process? open = null;   // a stand-in for an open uninstaller: waits a minute, no window
        _start = _ => { var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!; open = Process.GetProcessById(p.Id); return p; };
        try
        {
            var done = Ask(new { type = "ap.remove", id = Id("Some") }, "ap.done");
            Assert.False(done.GetProperty("removed").GetBoolean());
            Assert.Equal("Uninstaller opened", Text(done.GetProperty("change"), "label"));
            int from; lock (_answers) from = _answers.Count;
            Registry.CurrentUser.DeleteSubKeyTree(_key + @"\Some", false);
            Next(from, "ap.gone");                                                                      // nobody asked for this one
            Assert.Equal("Removed", Text(Next(from, "hi.list").GetProperty("items").EnumerateArray().Single(), "label"));
        }
        finally { try { open?.Kill(); } catch { } open?.Dispose(); }
    }

    // ---------- cleanup ----------

    [Fact]
    public void Only_offered_files_are_recycled_and_they_come_back()
    {
        var file = Old(_folders.Downloads, "old.txt"); var other = Old(_dir, "never-offered.txt");
        Assert.Equal(file, Text(Ask(new { type = "cl.scan" }, "cl.list").GetProperty("items").EnumerateArray().Single(), "path"));
        var done = Ask(new { type = "cl.recycle", paths = new[] { file, other } }, "cl.done");
        Assert.Equal(1, done.GetProperty("moved").GetInt32());
        Assert.Equal(other, Text(done.GetProperty("skipped").EnumerateArray().Single(), "path"));
        Assert.False(File.Exists(file)); Assert.True(File.Exists(other));
        Assert.True(Ask(new { type = "hi.undo", id = Text(done.GetProperty("change"), "id") }, "hi.result").GetProperty("ok").GetBoolean());
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void A_cleanup_recorded_by_an_older_pitstop_can_still_be_undone()
    {
        var file = Old(_folders.Downloads, "old.txt");
        Ask(new { type = "cl.scan" }, "cl.list");
        var id = Text(Ask(new { type = "cl.recycle", paths = new[] { file } }, "cl.done").GetProperty("change"), "id")!;
        using var data = JsonDocument.Parse(_history.Get(id)!.Data);                                    // before 0.3.2 only the list of files was kept
        _history.Finish(id, ChangeState.Done, data: new { Files = data.RootElement.GetProperty("Files").Clone() });
        Assert.DoesNotContain("RealPaths", _history.Get(id)!.Data);
        Assert.True(Ask(new { type = "hi.undo", id }, "hi.result").GetProperty("ok").GetBoolean());
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Only_the_folders_of_the_scan_on_screen_are_trusted()
    {
        var sub = Dir("downloads", "sub"); var precious = Dir("precious");
        var picked = Old(sub, "f.txt"); var mine = Old(precious, "f.txt", 2);                          // same name, size and date
        Ask(new { type = "cl.scan" }, "cl.list");
        Directory.Move(sub, Path.Combine(_dir, "moved-away")); Junction(sub, precious);
        _folders = new(Dir("temp"), sub, []);                                                           // a later look in the background starts at the link itself
        _bridge.ScanOwnFiles(_settings, 90, null);
        var done = Ask(new { type = "cl.recycle", paths = new[] { picked } }, "cl.done");
        Assert.Equal(0, done.GetProperty("moved").GetInt32());
        Assert.True(File.Exists(mine));
    }

    [Fact]
    public void No_admin_prompt_when_the_way_programs_start_was_changed()
    {
        JsonElement Clean() => Ask(new { type = "sy.clean", ids = new[] { "logs" } }, "sy.done");         // nothing is started: StartAdmin is a stand-in
        _shellChanged = true;
        var done = Clean();
        Assert.False(done.GetProperty("ok").GetBoolean()); Assert.Contains("Something changed how Windows starts programs", Text(done, "note"));
        Assert.Empty(_adminAsked);
        _shellChanged = false;
        Clean();
        Assert.Equal("runas", Assert.Single(_adminAsked).Verb);
    }

    [Fact]
    public void Folders_added_in_the_settings_count_when_undoing_an_older_cleanup()
    {
        var link = Junction(Path.Combine(_dir, "added"), Dir("other-drive"));
        _settings = _settings with { DuplicateFolders = [link] };
        var cleanup = (Cleanup)typeof(Bridge).GetField("_cleanup", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_bridge)!;
        Assert.Equal([link], cleanup.OlderFolders());
    }

    // ---------- test report ----------

    [Fact]
    public void Copy_uses_exactly_the_report_that_was_shown()
    {
        Assert.False(Ask(new { type = "rp.copy", text = "from the page" }, "rp.copied").GetProperty("ok").GetBoolean());
        Assert.Empty(_copied);                                                                          // nothing was shown yet
        var shown = Text(Ask(new { type = "rp.load" }, "rp.show"), "text");
        Assert.True(Ask(new { type = "rp.copy", text = "from the page" }, "rp.copied").GetProperty("ok").GetBoolean());
        Assert.Equal([shown!], _copied);
        Assert.Contains(typeof(Bridge).Assembly.GetName().Version!.ToString(3), shown);
    }

    // ---------- checkup ----------

    /// <summary>A made-up PC with a nasty screen name and one screen below its best rate.</summary>
    sealed class MadeUpPc : ICheckupReader
    {
        public IReadOnlyList<MonitorReading>? Monitors() => [new("<img src=x onerror=alert(1)>", false, 1920, 1080, 60, 144)];
        public IReadOnlyList<MemoryModule>? Memory() => null;
        public IReadOnlyList<DriveSpace>? Drives() => [new(@"C:\", null, 500L << 30, 300L << 30, true)];
        public IReadOnlyList<DiskReading>? Disks() => [new(0, "Made-up disk", ["C:"], StorageBus.Nvme, false, false, false, false)];
        public PowerReading? Power() => new(null, false, false, PowerPlan.Balanced, null, PowerMode.None);
        public RestartReading? Restart() => new(TimeSpan.FromDays(1), true);
    }

    [Fact]
    public void Checkup_answers_with_every_check_and_opens_only_pages_from_its_own_list()
    {
        var items = Ask(new { type = "ck.run" }, "ck.list").GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(["refresh", "memory", "games", "space", "health", "power", "restart"], items.Select(i => Text(i, "id")));
        var refresh = items[0];
        Assert.Equal("look", Text(refresh, "verdict"));
        Assert.Equal("Open display settings", Text(refresh, "settings"));
        Assert.Contains("<img", Text(refresh, "found"));            // the name comes as it is; the page shows it as plain text
        Assert.Equal("unknown", Text(items[1], "verdict"));         // no memory answer: can't tell
        Assert.Empty(_opened);                                       // looking opens nothing

        foreach (var nasty in new object?[] { "memory", "REFRESH", "ms-settings:display", "https://example.invalid", "file:///C:/Windows/System32/cmd.exe", "", null, 5, new[] { "refresh" } })
            _bridge.Handle(JsonSerializer.Serialize(new { type = "ck.open", check = nasty }));
        _bridge.Handle("{\"type\":\"ck.open\",\"check\":{\"toString\":\"refresh\"}}");
        Thread.Sleep(300);
        Assert.Empty(_opened);

        _bridge.Handle(JsonSerializer.Serialize(new { type = "ck.open", check = "refresh" }));
        _bridge.Handle(JsonSerializer.Serialize(new { type = "ck.open", check = "power" }));
        for (var sw = Stopwatch.StartNew(); _opened.Count < 2 && sw.Elapsed < TimeSpan.FromSeconds(10);) Thread.Sleep(20);
        Assert.Equal(["ms-settings:display-advanced", "ms-settings:powersleep"], _opened.Order());
    }

    // ---------- the numbers ----------

    [Fact]
    public void A_failed_memory_reading_reaches_the_page_as_not_available()
    {
        JsonElement Page(long? used, long? total) => JsonSerializer.SerializeToElement(
            View.From(new Snapshot(5, used, total, 1, null, [new AppUsage("App", 5, 1L << 30, 0, 0, 1)], DateTime.Now)), View.Json);
        var failed = Page(null, null);
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("mem").ValueKind); Assert.Equal("Not available", Text(failed, "memText"));
        Assert.Equal(50, Page(8L << 30, 16L << 30).GetProperty("mem").GetDouble());
    }

    // ---------- both sides know every message ----------

    static string Source(string file, [CallerFilePath] string here = "") => File.ReadAllText(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "PitStop.App", file));
    static SortedSet<string> All(string text, string pattern) => [.. Regex.Matches(text, pattern).Select(m => m.Groups[1].Value)];

    [Fact]
    public void Every_message_has_someone_who_handles_it()
    {
        string bridge = Source("Bridge.cs"), form = Source("MainForm.cs"), view = Source("View.cs"), app = Source(@"wwwroot\app.js"), screens = Source(@"wwwroot\screens.js");
        form = Regex.Replace(form, @"#if DEBUG.*?#endif", "", RegexOptions.Singleline);                 // the developer-only test driver

        var pageAsks = All(screens, @"\bhost\(""([\w.]+)""").Union(All(app, @"postMessage\(\{ type: ""([\w.]+)""")).Order();
        Assert.Equal(All(bridge, @"case ""(\w+\.\w+)"":"), pageAsks);

        var pitStopSays = All(bridge, @"\bSend\(""([\w.]+)""").Union(All(form + view, @"\btype = ""([\w.]+)""")).Order();
        var pageHears = All(screens, @"(?m)^      case ""([\w.]+)"":");                                    // deeper ones are about which request failed
        Assert.All(pitStopSays, t => Assert.True(pageHears.Contains(t) || app.Contains($"m.type === \"{t}\""), "the page doesn't know " + t));
    }

    [Fact]
    public void Applying_while_the_startup_list_is_still_loading_reads_everything_once_more_not_twice()
    {
        int reads = 0; var answers = new List<JsonElement>();
        using var reading = new ManualResetEventSlim(); using var goOn = new ManualResetEventSlim();
        var b = new Bridge(() => _settings, f => _settings = f(_settings), j => { lock (answers) answers.Add(JsonDocument.Parse(j).RootElement.Clone()); }, () => 0, f => f(), _history)
        {
            StartupWatch = new(Path.Combine(_dir, "startup2")), ReadStartup = () => ([], []),
            ReadStartupAll = () => { if (Interlocked.Increment(ref reads) == 1) { reading.Set(); goOn.Wait(TimeSpan.FromSeconds(20)); } return new([], [], 0, false, true); },
        };
        JsonElement Wait(Func<JsonElement, bool> want)
        {
            for (var sw = Stopwatch.StartNew(); sw.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(10)) lock (answers) foreach (var a in answers) if (want(a)) return a;
            throw new TimeoutException();
        }
        bool Is(JsonElement a, string type) => a.GetProperty("type").GetString() == type;
        b.Handle("""{"type":"st.load"}""");
        Assert.True(reading.Wait(TimeSpan.FromSeconds(20)));
        b.Handle("""{"type":"st.set","ids":["UserRun|Made up, not there"],"on":false}""");
        Wait(a => Is(a, "st.done"));
        Thread.Sleep(100);
        goOn.Set();
        Wait(a => Is(a, "st.list") && !a.GetProperty("reading").GetBoolean());
        Assert.Equal(2, reads);
        // a second switch reads nothing in full
        lock (answers) answers.Clear();
        b.Handle("""{"type":"st.set","ids":["UserRun|Made up, not there"],"on":true}""");
        Wait(a => Is(a, "st.done"));
        Assert.Equal(2, reads);
    }
}
