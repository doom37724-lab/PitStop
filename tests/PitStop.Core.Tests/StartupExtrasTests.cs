using PitStop.Core;
using Xunit;

namespace PitStop.Core.Tests;

/// <summary>
/// Scheduled tasks and Store apps at startup, with made-up ones only. The real Task Scheduler and registry are never touched:
/// a made-up stand-in keeps the switches, and History is a file in a temporary folder.
/// </summary>
public sealed class StartupExtrasTests : IDisposable
{
    const string Win = @"C:\Windows", Pf = @"C:\Program Files";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pitstop-sx-" + Guid.NewGuid().ToString("N"));
    readonly History _history;
    readonly FakeExtras _fake = new();
    readonly Startup _startup;

    public StartupExtrasTests()
    {
        _history = new(Path.Combine(_dir, "history.json"));
        _startup = new Startup(_history, _ => throw new InvalidOperationException("no admin job may be asked for")) { Extras = _fake, WindowsDir = Win, ProgramFilesDir = Pf, ReadClassic = () => ([], ["UserRun", "MachineRun", "MachineRun32", "UserFolder", "CommonFolder"]) };
        _history.Register(_startup);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static RawTask Task(string path, bool on = true, string? exe = @"C:\Made Up\Helper\helper.exe", string? author = "Made Up Ltd", bool yours = true,
        bool highest = false, bool group = false, bool signIn = true, bool boot = false, bool com = false) =>
        new(path, path[(path.LastIndexOf('\\') + 1)..], on, signIn, boot, author, exe, "--quiet", com, yours ? "me" : "SYSTEM", highest, yours, group, "<Task>" + path + "</Task>");

    sealed class FakeExtras : IStartupExtras
    {
        public readonly Dictionary<string, RawTask> Tasks = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<RawStoreTask> Store = [];
        public readonly Dictionary<string, int?> States = new(StringComparer.OrdinalIgnoreCase);
        public bool TimedOut, Refuse, ThrowOnRead;
        public int Writes, Reads;
        public ExtrasRead Read(CancellationToken ct)
        {
            Reads++;
            if (ThrowOnRead) throw new System.Runtime.InteropServices.COMException("Task Scheduler isn't there.");
            return new([.. Tasks.Values], Store.Select(s => s with { State = States.GetValueOrDefault(s.Family + "!" + s.TaskId) }).ToList(), !TimedOut, true, TimedOut);
        }
        public RawTask? Task(string path) => Tasks.GetValueOrDefault(path);
        public void SetTaskEnabled(string path, bool on)
        {
            if (Refuse) throw new UnauthorizedAccessException("Access is denied.");
            Writes++;
            Tasks[path] = Tasks[path] with { Enabled = on };
        }
        public int? StoreState(string family, string taskId) => States.GetValueOrDefault(family + "!" + taskId);
        public void SetStoreState(string family, string taskId, int? state)
        {
            if (Refuse) throw new UnauthorizedAccessException("Access is denied.");
            Writes++;
            if (state is null) States.Remove(family + "!" + taskId); else States[family + "!" + taskId] = state;
        }
    }

    StartupItem Item(string id) => _startup.ReadAll().Items.Single(i => i.Id == id);

    // ---------- what's shown ----------

    [Fact]
    public void Tasks_at_sign_in_or_start_up_are_listed_and_Windows_own_are_hidden_with_a_count()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Real Windows"] = Task(@"\Microsoft\Windows\Made Up\Real Windows", exe: @"%windir%\system32\rundll32.exe", author: "Microsoft Corporation") with { Arguments = null };
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Handler"] = Task(@"\Microsoft\Windows\Made Up\Handler", exe: null, com: true, author: "$(@%SystemRoot%\\system32\\x.dll,-1)");
        // in Windows' folder, but runs a program from the user's own folders: not Windows' own, so it's shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Sneaky"] = Task(@"\Microsoft\Windows\Made Up\Sneaky", exe: @"C:\Made Up\AppData\sneaky.exe", author: "Microsoft Corporation");
        // in Windows' folder and running a Windows program, but written by someone else: shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Other Author"] = Task(@"\Microsoft\Windows\Made Up\Other Author", exe: @"C:\Windows\system32\cmd.exe", author: "Made Up Ltd");
        // escapes the Windows folder with ..: shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Dots"] = Task(@"\Microsoft\Windows\Made Up\Dots", exe: @"C:\Windows\..\Made Up\x.exe", author: "Microsoft");
        // a bare Windows program name is Windows' own; any other bare name is shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Bare"] = Task(@"\Microsoft\Windows\Made Up\Bare", exe: "svchost.exe", author: "Microsoft Corporation");
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Bare Other"] = Task(@"\Microsoft\Windows\Made Up\Bare Other", exe: "updater.exe", author: "Microsoft Corporation");
        // a Windows program told to run a file from a user folder is shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Runs Elsewhere"] = Task(@"\Microsoft\Windows\Made Up\Runs Elsewhere", exe: @"C:\Windows\system32\cmd.exe", author: "Microsoft") with { Arguments = @"/c ""C:\Made Up\AppData\x.cmd""" };
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Runs Env"] = Task(@"\Microsoft\Windows\Made Up\Runs Env", exe: @"C:\Windows\system32\wscript.exe", author: "Microsoft") with { Arguments = "%APPDATA%\\x.vbs" };
        // a program that runs whatever it's told (rundll32, PowerShell…) given more than switches: shown, even with Windows' own files
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Own Args"] = Task(@"\Microsoft\Windows\Made Up\Own Args", exe: @"C:\Windows\system32\rundll32.exe", author: "Microsoft") with { Arguments = @"C:\Windows\system32\x.dll,Run more" };
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Encoded"] = Task(@"\Microsoft\Windows\Made Up\Encoded", exe: @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", author: "Microsoft Corporation") with { Arguments = "-w hidden -enc ZQBjAGgAbwA=" };
        // any %name% but %windir% and %SystemRoot% points elsewhere; a folder anyone can write to inside Windows isn't Windows' own
        _fake.Tasks[@"\Microsoft\Windows\Made Up\All Users"] = Task(@"\Microsoft\Windows\Made Up\All Users", exe: @"C:\Windows\system32\svchost.exe", author: "Microsoft") with { Arguments = @"-k ""%ALLUSERSPROFILE%\e.dll""" };
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Temp"] = Task(@"\Microsoft\Windows\Made Up\Temp", exe: @"C:\Windows\Temp\e.exe", author: "Microsoft");
        // the first program is Windows' own, the second isn't: shown
        _fake.Tasks[@"\Microsoft\Windows\Made Up\Second"] = Task(@"\Microsoft\Windows\Made Up\Second", exe: @"C:\Windows\system32\svchost.exe", author: "Microsoft")
            with { MoreActions = [(@"C:\Made Up\Public\x.exe", null)] };
        var l = _startup.ReadAll();
        Assert.Equal(3, l.WindowsTasksHidden);
        Assert.Equal(12, l.Items.Count(i => i.Type == "task"));
        Assert.Contains(StartupExtras.TaskKind, l.KindsRead);
        Assert.Equal("Scheduled task, at sign-in", Item(@"Task|\Made Up Updater").Where);
    }

    [Fact]
    public void Tasks_that_need_admin_rights_are_shown_with_the_reason_and_cannot_be_switched()
    {
        _fake.Tasks[@"\System Thing"] = Task(@"\System Thing", yours: false, boot: true, signIn: false);
        _fake.Tasks[@"\Highest"] = Task(@"\Highest", highest: true);
        _fake.Tasks[@"\Group"] = Task(@"\Group", group: true);
        foreach (var id in new[] { @"Task|\System Thing", @"Task|\Highest", @"Task|\Group" })
        {
            var i = Item(id);
            Assert.False(i.CanSwitch);
            Assert.Contains("admin rights", i.CantWhy);
        }
        Assert.Equal("Scheduled task, when the PC starts", Item(@"Task|\System Thing").Where);
        var (change, problems) = _startup.TurnOff([@"Task|\System Thing", @"Task|\Highest"]);
        Assert.Equal(2, problems.Count);
        Assert.Equal(0, _fake.Writes);
        Assert.True(_fake.Tasks[@"\System Thing"].Enabled);
    }

    [Fact]
    public void Store_app_switches_are_read_the_way_Windows_marks_them()
    {
        void App(string id, int? state, bool onByDefault = true) { _fake.Store.Add(new("MadeUp." + id + "_abc123", "Task" + id, "Made Up " + id, "Made Up Ltd", null, onByDefault, null)); if (state is not null) _fake.States[$"MadeUp.{id}_abc123!Task{id}"] = state; }
        App("Never", null); App("NeverOff", null, onByDefault: false); App("AppOff", 0); App("YouOff", 1); App("On", 2); App("PolicyOff", 3); App("PolicyOn", 4); App("Odd", 9);
        var l = _startup.ReadAll().Items.Where(i => i.Type == "store").ToDictionary(i => i.Name);
        Assert.True(l["Made Up Never"].Enabled && l["Made Up Never"].CanSwitch);
        Assert.True(!l["Made Up NeverOff"].Enabled && !l["Made Up NeverOff"].CanSwitch);
        Assert.True(!l["Made Up AppOff"].Enabled && !l["Made Up AppOff"].CanSwitch);
        Assert.True(!l["Made Up YouOff"].Enabled && l["Made Up YouOff"].CanSwitch);
        Assert.Contains("Windows Settings", l["Made Up YouOff"].CantWhy);
        Assert.True(l["Made Up On"].Enabled && l["Made Up On"].CanSwitch);
        Assert.True(!l["Made Up PolicyOff"].Enabled && !l["Made Up PolicyOff"].CanSwitch);
        Assert.Contains("organization", l["Made Up PolicyOff"].CantWhy);
        Assert.True(l["Made Up PolicyOn"].Enabled && !l["Made Up PolicyOn"].CanSwitch);
        Assert.False(l["Made Up Odd"].CanSwitch);
        Assert.Equal("Store app", l["Made Up On"].Where);
    }

    // ---------- switching, History and undo ----------

    [Fact]
    public void After_a_switch_only_the_switched_entries_are_read_again()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _fake.Tasks[@"\Other"] = Task(@"\Other");
        _fake.Store.Add(new("MadeUp.Chat_abc123", "ChatStartup", "Made Up Chat", "Made Up Ltd", null, true, null));
        var list = _startup.ReadAll();
        string[] ids = [@"Task|\Made Up Updater", "StoreApp|MadeUp.Chat_abc123!ChatStartup"];
        Assert.Empty(_startup.TurnOff(ids).problems);
        var after = _startup.Refresh(list, ids);
        Assert.Equal(1, _fake.Reads);                              // every task was read once, not again after the switch
        Assert.All(ids, id => Assert.False(after.Items.Single(i => i.Id == id).Enabled));
        Assert.True(after.Items.Single(i => i.Id == @"Task|\Other").Enabled);
        Assert.Equal(_startup.ReadAll().Items, after.Items);       // the same as reading everything
        Assert.Equal(list.KindsRead, after.KindsRead);
        // and straight back on, checked against what the refreshed list showed
        _startup.Refresh(after, ids);
        Assert.Empty(_startup.TurnOn(ids).problems);
        // a task that's gone is taken off the list
        _fake.Tasks.Remove(@"\Made Up Updater");
        Assert.DoesNotContain(_startup.Refresh(after, ids).Items, i => i.Id == ids[0]);
    }

    [Fact]
    public void Switching_a_task_off_uses_only_its_own_switch_and_undo_puts_it_back()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        var before = _fake.Tasks[@"\Made Up Updater"];
        _startup.ReadAll();
        var (change, problems) = _startup.TurnOff([@"Task|\Made Up Updater"]);
        Assert.Empty(problems);
        Assert.Equal(ChangeState.Done, change.State);
        var after = _fake.Tasks[@"\Made Up Updater"];
        Assert.False(after.Enabled);
        Assert.Equal(before.Xml, after.Xml);                       // nothing else about the task changed
        Assert.Contains(_history.Items, c => c.Id == change.Id);    // written to History
        var (ok, _) = _history.Undo(change.Id);
        Assert.True(ok);
        Assert.Equal(before, _fake.Tasks[@"\Made Up Updater"]);
    }

    [Fact]
    public void A_Store_app_is_switched_with_its_own_switch_and_undo_puts_back_exactly_what_was_there()
    {
        _fake.Store.Add(new("MadeUp.Chat_abc123", "ChatStartup", "Made Up Chat", "Made Up Ltd", null, true, null));
        _startup.ReadAll();
        var (change, problems) = _startup.TurnOff(["StoreApp|MadeUp.Chat_abc123!ChatStartup"]);
        Assert.Empty(problems);
        Assert.Equal(1, _fake.States["MadeUp.Chat_abc123!ChatStartup"]);   // what Task Manager writes for "off"
        Assert.True(_history.Undo(change.Id).ok);
        Assert.False(_fake.States.ContainsKey("MadeUp.Chat_abc123!ChatStartup")); // there was no value before, and there's none now

        // switched off in Windows Settings, then on with PitStop, then undo: back to "off by you"
        _fake.States["MadeUp.Chat_abc123!ChatStartup"] = 1;
        _startup.ReadAll();
        var (on, p2) = _startup.TurnOn(["StoreApp|MadeUp.Chat_abc123!ChatStartup"]);
        Assert.Empty(p2);
        Assert.Equal(2, _fake.States["MadeUp.Chat_abc123!ChatStartup"]);
        Assert.True(_history.Undo(on.Id).ok);
        Assert.Equal(1, _fake.States["MadeUp.Chat_abc123!ChatStartup"]);
    }

    [Fact]
    public void Something_that_changed_since_the_list_was_read_is_left_alone()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _fake.Store.Add(new("MadeUp.Chat_abc123", "ChatStartup", "Made Up Chat", null, null, true, null));
        _startup.ReadAll();
        // the task was edited by its program, and the Store app was switched off in Windows Settings, after PitStop read them
        _fake.Tasks[@"\Made Up Updater"] = _fake.Tasks[@"\Made Up Updater"] with { Xml = "<Task>changed</Task>" };
        _fake.States["MadeUp.Chat_abc123!ChatStartup"] = 1;
        var (_, problems) = _startup.TurnOff([@"Task|\Made Up Updater", "StoreApp|MadeUp.Chat_abc123!ChatStartup"]);
        Assert.Equal(2, problems.Count);
        Assert.All(problems, p => Assert.Contains("changed since PitStop read the list", p));
        Assert.Equal(0, _fake.Writes);
        Assert.False(_history.Items.Any());   // nothing happened, so History has nothing to say
        // gone in the meantime
        _startup.ReadAll();
        _fake.Tasks.Remove(@"\Made Up Updater");
        Assert.Contains("is gone", Assert.Single(_startup.TurnOff([@"Task|\Made Up Updater"]).problems));
        // never listed at all
        Assert.Contains("wasn't in PitStop's last look", Assert.Single(_startup.TurnOff([@"Task|\Never Listed"]).problems));
    }

    [Fact]
    public void When_Windows_refuses_nothing_is_claimed_as_done()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _startup.ReadAll();
        _fake.Refuse = true;
        var (change, problems) = _startup.TurnOff([@"Task|\Made Up Updater"]);
        Assert.Contains("didn't let PitStop", Assert.Single(problems));
        Assert.Equal(ChangeState.Failed, change.State);
        Assert.True(_fake.Tasks[@"\Made Up Updater"].Enabled);
    }

    // ---------- reading ----------

    [Fact]
    public void Running_out_of_time_shows_what_was_read_and_never_counts_tasks_as_read()
    {
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _fake.TimedOut = true;
        var l = _startup.ReadAll();
        Assert.True(l.TimedOut);
        Assert.DoesNotContain(StartupExtras.TaskKind, l.KindsRead);   // so nothing of that sort is ever called gone
        Assert.Single(l.Items, i => i.Type == "task");
    }

    [Fact]
    public void Task_Scheduler_failing_leaves_the_old_entries()
    {
        _fake.ThrowOnRead = true;
        var l = _startup.ReadAll();
        Assert.DoesNotContain(StartupExtras.TaskKind, l.KindsRead);
        Assert.DoesNotContain(StartupExtras.StoreKind, l.KindsRead);
        Assert.Empty(l.Items.Where(i => i.Type != "app"));
    }

    [Fact]
    public void A_full_list_of_tasks_is_shown()
    {
        for (int i = 0; i < 400; i++) _fake.Tasks[$@"\Made Up {i:D3}"] = Task($@"\Made Up {i:D3}");
        Assert.Equal(400, _startup.ReadAll().Items.Count(i => i.Type == "task"));
    }

    [Fact]
    public void Nasty_task_names_are_plain()
    {
        string nasty = "Evil\u202Egpj.exe\r\n<b>x</b>" + new string('y', 200);
        _fake.Tasks[@"\" + nasty] = Task(@"\" + nasty, exe: null);
        var i = _startup.ReadAll().Items.Single(x => x.Type == "task");
        Assert.DoesNotContain('\u202E', i.Name);
        Assert.DoesNotContain('\n', i.Name);
        Assert.True(i.Name.Length <= 80);
        Assert.Equal("No program", i.Command);
    }

    // ---------- new kinds and the "New at startup" watch ----------

    [Fact]
    public void The_new_kinds_are_known_the_first_time_after_the_update_then_new_ones_are_told()
    {
        var dir = Path.Combine(_dir, "watch");
        var watch = new StartupWatch(dir);
        // 0.6.0 + job 4 knew only the Run lists and folders
        watch.Check([new StartupSeen("UserRun|Old", "UserRun", "Old", "Old")], ["UserRun", "MachineRun", "MachineRun32", "UserFolder", "CommonFolder"]);
        _fake.Tasks[@"\Made Up Updater"] = Task(@"\Made Up Updater");
        _fake.Store.Add(new("MadeUp.Chat_abc123", "ChatStartup", "Made Up Chat", null, null, true, null));
        var l = _startup.ReadAll();
        var seen = l.Items.Select(Startup.Seen).Append(new StartupSeen("UserRun|Old", "UserRun", "Old", "Old")).ToList();
        Assert.Empty(watch.Check(seen, l.KindsRead).New);                 // first time after the update: quiet
        _fake.Tasks[@"\Brand New Task"] = Task(@"\Brand New Task");
        l = _startup.ReadAll();
        seen = l.Items.Select(Startup.Seen).Append(new StartupSeen("UserRun|Old", "UserRun", "Old", "Old")).ToList();
        Assert.Equal("Brand New Task", Assert.Single(watch.Check(seen, l.KindsRead).New).Name);
    }

    // ---------- small rules ----------

    [Theory]
    [InlineData("Made Up Antivirus", null, "security")]
    [InlineData("Helper", "Realtek Semiconductor", "driver")]
    [InlineData("Made Up Backup", null, "backup")]
    [InlineData("OneDrive", "Microsoft Corporation", "backup")]
    [InlineData("Made Up Chat", "Made Up Ltd", null)]
    [InlineData("Preset Manager", "Made Up Ltd", null)]          // whole words only: not ESET
    [InlineData("Intelligent Notes", "Made Up Ltd", null)]       // not Intel
    [InlineData("Made Up Helper", "Intel Corporation", "driver")]
    public void Security_driver_and_backup_programs_get_a_plain_warning(string name, string? publisher, string? kind)
    {
        var w = StartupExtras.Careful(name, publisher, null);
        if (kind is null) Assert.Null(w); else Assert.Contains(kind, w);
    }

    [Fact]
    public void A_Store_manifest_gives_its_startup_tasks_and_refuses_tricks()
    {
        const string xml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" xmlns:uap5="http://schemas.microsoft.com/appx/manifest/uap/windows10/5">
              <Identity Name="MadeUp.Chat" Publisher="CN=Made Up" Version="1.0.0.0" />
              <Properties><DisplayName>ms-resource:AppName</DisplayName><PublisherDisplayName>Made Up Ltd</PublisherDisplayName></Properties>
              <Applications><Application Id="App"><Extensions>
                <uap5:Extension Category="windows.startupTask" Executable="chat\chat.exe" EntryPoint="Windows.FullTrustApplication">
                  <uap5:StartupTask TaskId="ChatStartup" Enabled="true" DisplayName="Made Up Chat&#x202E;" />
                </uap5:Extension>
                <uap5:Extension Category="windows.startupTask" Executable="..\..\evil.exe">
                  <uap5:StartupTask TaskId="Second" Enabled="false" DisplayName="ms-resource:x" />
                </uap5:Extension>
              </Extensions></Application></Applications>
            </Package>
            """;
        var tasks = StoreManifest.StartupTasks(xml);
        Assert.Equal(2, tasks.Count);
        Assert.Equal(("ChatStartup", "Made Up Chat", "Made Up Ltd", true, @"chat\chat.exe"), tasks[0]);
        Assert.Equal("MadeUp.Chat", tasks[1].name);   // no usable name: the package's own
        Assert.Null(tasks[1].exe);                     // a path that climbs out of the app's folder is dropped
        Assert.ThrowsAny<System.Xml.XmlException>(() => StoreManifest.StartupTasks("<!DOCTYPE x [<!ENTITY a SYSTEM \"file:///c:/x\">]><x>&a;</x>"));
    }

    [Theory]
    [InlineData(@"C:\WINDOWS\system32\oobe\Made.dll", null, true)]
    [InlineData(@"%SystemRoot%\system32\Made.dll", null, true)]
    [InlineData(@"C:\Made Up\evil.dll", "Microsoft Corporation", false)]        // the file decides, not what the task says about itself
    [InlineData(@"C:\Windows\System32\..\Temp\evil.dll", null, false)]
    [InlineData("", null, false)]                                                // can't tell: shown
    [InlineData("", "Microsoft Corporation", true)]
    [InlineData("?", "Microsoft Corporation", false)]                            // this account has its own version of the handler
    public void A_handler_task_is_windows_own_when_its_file_is(string file, string? author, bool own)
    {
        var t = new RawTask(@"\Microsoft\Windows\Made Up\H", "H", true, true, false, author, null, null, true, null, false, false, true, "<x/>") { HandlerFiles = [file] };
        Assert.Equal(own, StartupExtras.IsWindowsOwn(t, @"C:\Windows", @"C:\Program Files"));
        Assert.False(StartupExtras.IsWindowsOwn(t with { Path = @"\Made Up\H" }, @"C:\Windows", @"C:\Program Files"));
    }

    [Theory]
    [InlineData(@"%systemroot%\system32\cmd.exe", @"/d /c %systemroot%\system32\hpatchmonTask.cmd", true)]
    [InlineData(@"%windir%\system32\rundll32.exe", @"%windir%\system32\AppxDeploymentClient.dll,AppxPreStageClean", true)]
    [InlineData(@"%windir%\system32\cmd.exe", @"/c %windir%\system32\x.cmd & other.exe", false)]
    [InlineData(@"%windir%\system32\cmd.exe", @"/c %windir%\system32\sub\x.cmd", false)]
    [InlineData(@"%windir%\system32\cmd.exe", @"/c x.cmd", false)]
    [InlineData(@"%windir%\system32\rundll32.exe", @"C:\Made Up\x.dll,Run", false)]
    [InlineData(@"%windir%\system32\sc.exe", "start MadeUpService", false)]
    [InlineData("schtasks", @"/run /tn \Vendor\Agent", false)]
    [InlineData(@"%windir%\system32\spool\drivers\color\x.exe", null, false)]
    [InlineData(@"%windir%\system32\Tasks\x.exe", null, false)]
    public void Windows_own_command_lines_are_told_from_lookalikes(string exe, string? args, bool own) =>
        Assert.Equal(own, StartupExtras.IsWindowsOwn(Task(@"\Microsoft\Windows\Made Up\C", exe: exe, author: null) with { Arguments = args }, @"C:\WINDOWS", @"C:\Program Files"));

    [Fact]
    public void Names_that_say_nothing_are_replaced_by_the_entrys_own_name()
    {
        Assert.True(StartupExtras.IsInterpreter(@"C:\Made Up\.venv\Scripts\pythonw.exe"));
        Assert.False(StartupExtras.IsInterpreter(@"C:\Made Up\helper.exe"));
        Assert.True(StartupExtras.NotFilledIn("TODO: <File description>"));
        Assert.True(StartupExtras.NotFilledIn("<Company name>"));
        Assert.False(StartupExtras.NotFilledIn("Todoist"[4..]));
        Assert.False(StartupExtras.NotFilledIn(null));
    }
}
