using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;

namespace PitStop.Core.Tests;

/// <summary>Made-up apps in a test key of their own and made-up files in a temp folder. Nothing real is listed, started as admin or removed.</summary>
public class UninstallSafetyTests : IDisposable
{
    const string Guid1 = "{12345678-1234-1234-1234-123456789012}";
    static readonly string Sys = Environment.GetFolderPath(Environment.SpecialFolder.System), Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string Msi = Path.Combine(Sys, "msiexec.exe");
    static readonly string Protected = Path.Combine(Win, "explorer.exe");     // a file only Windows can change (only looked at, never started)

    readonly string _dir = Directory.CreateTempSubdirectory("PitStopTest-").FullName;
    readonly string _key = @"Software\PitStop-Tests-" + Guid.NewGuid().ToString("N")[..8];
    readonly List<Process> _started = [];

    public void Dispose()
    {
        foreach (var p in _started) { try { p.Kill(); p.WaitForExit(5000); p.Dispose(); } catch { } }
        Registry.CurrentUser.DeleteSubKeyTree(_key, false);
        try { Directory.Delete(_dir, true); } catch { }
    }

    string Make(string rel, string text = "x") { var p = Path.Combine(_dir, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); return p; }
    static CommandRead Read(string cmd, Launchers? l = null) => UninstallCommand.Read(cmd, l ?? new(null, null));
    static void Refused(string cmd, Launchers? l = null)
    {
        var r = Read(cmd, l);
        Assert.False(string.IsNullOrWhiteSpace(r.Refusal), $"should be refused: {cmd}");
        Assert.Equal("", r.Exe);
    }

    // ---------- reading commands ----------

    [Fact]
    public void Quoted_and_unquoted_paths_with_spaces_are_read()
    {
        var exe = Make(@"Program Files\App\unins.exe");
        foreach (var (cmd, args) in new[] { ($"\"{exe}\" /S", "/S"), ($"{exe} --remove me", "--remove me"), (exe[..^4], ""), ($"{exe[..^4]} /S", "/S"), ($"\"{exe} --quiet", "--quiet"), ($"\"{exe[..^4]}\"", "") })
        {
            var r = Read(cmd);
            Assert.Null(r.Refusal); Assert.Equal(exe, r.Exe, true); Assert.Equal(args, r.Args);
        }
    }

    [Fact]
    public void Exe_inside_a_folder_name_is_not_the_program()
    {
        var exe = Make(@"My.exe Tools\remove.exe");
        Assert.Equal(exe, Read(exe + " /x").Exe, true);
    }

    [Fact]
    public void Two_possible_programs_are_refused()
    {
        var exe = Make(@"Program Files\App\unins.exe"); Make("Program.exe");
        Refused(exe); Refused(exe[..^4]); Refused("\"" + exe);
        Assert.Null(Read($"\"{exe}\"").Refusal);          // quotes make it clear again
    }

    [Fact]
    public void A_shorter_name_is_not_used_when_the_real_uninstaller_is_missing()
    {
        Make("Program.exe"); Directory.CreateDirectory(Path.Combine(_dir, "Program Files"));
        Refused(Path.Combine(_dir, @"Program Files\App\unins.exe") + " /S");
        Refused(Path.Combine(_dir, @"Program Files\App\unins"));
    }

    [Fact]
    public void Folder_variables_are_read_from_windows_not_from_the_changeable_list()
    {
        var old = Environment.GetEnvironmentVariable("CommonProgramFiles");
        var planted = Make(@"Common\App\unins.exe");
        try
        {
            Environment.SetEnvironmentVariable("CommonProgramFiles", Path.Combine(_dir, "Common"));
            Refused(@"%CommonProgramFiles%\App\unins.exe");
            Environment.SetEnvironmentVariable("PITSTOP_TEST", _dir);
            Refused(@"%PITSTOP_TEST%\Common\App\unins.exe");
        }
        finally { Environment.SetEnvironmentVariable("CommonProgramFiles", old); Environment.SetEnvironmentVariable("PITSTOP_TEST", null); }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (planted.StartsWith(local, StringComparison.OrdinalIgnoreCase)) Assert.Equal(planted, Read("\"%LOCALAPPDATA%" + planted[local.Length..] + "\" /S").Exe, true);
    }

    [Theory]
    [InlineData(@"\\server\share\unins.exe")]
    [InlineData("\"\\\\server\\share\\unins.exe\" /S")]
    [InlineData(@"\\?\C:\Windows\explorer.exe")]
    [InlineData(@"\\.\C:\Windows\explorer.exe")]
    [InlineData("https://example.com/unins.exe")]
    [InlineData("some-app://uninstall")]
    [InlineData("unins.exe /S")]
    [InlineData(@"..\App\unins.exe")]
    [InlineData(@"C:unins.exe")]
    [InlineData(@"\App\unins.exe")]
    [InlineData("winget uninstall --product-code Some.App")]
    [InlineData("\"C:\\App\\unins.exe\"extra")]
    [InlineData("C:\\App\\unins.exe\n/S")]
    [InlineData("")]
    public void Anything_but_a_full_path_on_this_pc_is_refused(string cmd) => Refused(cmd);

    [Fact]
    public void Scripts_shortcuts_and_hidden_streams_are_refused()
    {
        foreach (var ext in new[] { "bat", "cmd", "ps1", "vbs", "js", "lnk", "com" })
        {
            var f = Make(@"App\remove." + ext);
            Refused($"\"{f}\""); Refused(f + " /S");
        }
        Refused($"\"{Make(@"App\unins.exe")}:hidden.exe\"");
        Refused($"\"{_dir}\\Other\\..\\App\\unins.exe\"");
    }

    [Fact]
    public void Programs_that_run_other_programs_are_refused()
    {
        foreach (var n in new[] { "cmd.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "forfiles.exe", "reg.exe", @"WindowsPowerShell\v1.0\powershell.exe" })
            Refused($"\"{Path.Combine(Sys, n)}\" /c something");
        foreach (var n in new[] { "pwsh.exe", "PowerShell.exe", "python.exe", "java.exe" }) Refused($"\"{Make(@"tools\" + n)}\" -x");
        Refused("cmd /c del something"); Refused("rundll32 thing.dll,Go");
    }

    [Theory]
    [InlineData("MsiExec.exe /I" + Guid1)]
    [InlineData("msiexec /x " + Guid1)]
    [InlineData("msiexec.exe /X" + Guid1 + " /qb /norestart")]
    [InlineData("\"%SystemRoot%\\System32\\msiexec.exe\" /X" + Guid1)]
    public void A_plain_product_uninstall_always_uses_windows_own_installer(string cmd)
    {
        var r = Read(cmd);
        Assert.Null(r.Refusal); Assert.Equal(Msi, r.Exe); Assert.Equal("/X" + Guid1, r.Args);
    }

    [Theory]
    [InlineData("msiexec /i https://example.com/bad.msi")]
    [InlineData("msiexec /i https://example.com/bad.msi /qn " + Guid1)]
    [InlineData("msiexec /X" + Guid1 + " /i https://example.com/bad.msi")]
    [InlineData("msiexec /X" + Guid1 + " TRANSFORMS=\\\\server\\x.mst")]
    [InlineData("msiexec /X" + Guid1 + " /L*v C:\\somewhere.txt")]
    [InlineData("msiexec /a " + Guid1)]
    [InlineData("msiexec /y C:\\bad.dll")]
    [InlineData("msiexec")]
    [InlineData("\"C:\\Other Place\\msiexec.exe\" /X" + Guid1)]
    public void Any_other_windows_installer_command_is_refused(string cmd) => Refused(cmd);

    [Fact]
    public void Only_the_real_launcher_and_only_a_plain_game_uninstall()
    {
        var steam = Make(@"Steam\steam.exe"); var epic = Make(@"Epic\EpicGamesLauncher.exe"); var fake = Make(@"Fake\steam.exe");
        var l = new Launchers(steam, epic);
        foreach (var cmd in new[] { $"\"{steam}\" steam://uninstall/123", $"{steam} steam://uninstall/123", "steam://uninstall/123" })
        {
            var r = Read(cmd, l);
            Assert.Equal((CommandKind.Steam, steam.ToLowerInvariant(), "steam://uninstall/123"), (r.Kind, r.Exe.ToLowerInvariant(), r.Args));
        }
        Assert.Equal(CommandKind.Epic, Read($"\"{epic}\" com.epicgames.launcher://apps/abc%3Adef?action=uninstall&silent=false", l).Kind);
        Refused($"\"{fake}\" steam://uninstall/123", l);
        Refused($"\"{steam}\" steam://run/123", l);
        Refused($"\"{steam}\" steam://uninstall/123 -other", l);
        Refused($"\"{steam}\" -other steam://uninstall/123", l);
        Refused("steam://uninstall/12a", l);
        Refused("com.epicgames.launcher://apps/abc?action=launch", l);
        Refused("com.epicgames.launcher://apps/abc?action=uninstall&silent=true", l);
        Refused("steam://uninstall/123");                 // no Steam on this PC
    }

    // ---------- admin rights ----------

    InstalledApp App(string cmd, bool perUser, string? quiet = null, bool changeable = false, string key = "SomeApp") =>
        new((perUser ? "HKCU" : "HKLM") + @"\Test\" + key, "Some App", null, "1.0", null, null, cmd, perUser, "some app") { QuietUninstall = quiet, EntryChangeable = changeable };
    static UninstallPlan Plan(InstalledApp a) => InstalledApps.MakePlan(a, new(null, null));

    [Fact]
    public void Who_can_change_a_file_is_worked_out()
    {
        Assert.False(UninstallCommand.OthersCanChange(Protected));
        Assert.True(UninstallCommand.OthersCanChange(Make("unins.exe")));
        Assert.True(UninstallCommand.OthersCanChange(Path.Combine(_dir, "missing.exe")));      // unknown counts as changeable
        using var mine = Registry.CurrentUser.CreateSubKey(_key); using var windows = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
        Assert.True(UninstallCommand.OthersCanChange(mine)); Assert.False(UninstallCommand.OthersCanChange(windows!));
    }

    [Fact]
    public void An_all_users_uninstaller_anyone_can_change_is_not_run_quietly_or_as_admin()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup");
        var p = Plan(App($"\"{exe}\"", false, $"\"{exe}\" /VERYSILENT"));
        Assert.False(p.Quiet); Assert.False(p.Admin); Assert.True(p.Changeable); Assert.Equal("", p.Args);
        Assert.False(InstalledApps.StartInfo(p).UseShellExecute); Assert.Equal("", InstalledApps.StartInfo(p).Verb);
    }

    [Fact]
    public void A_protected_all_users_uninstaller_still_runs_as_admin()
    {
        var p = Plan(App($"MsiExec.exe /I{Guid1}", false));
        Assert.True(p.Quiet); Assert.True(p.Admin); Assert.Equal($"/X{Guid1} /qn /norestart", p.Args);
        var psi = InstalledApps.StartInfo(p);
        Assert.Equal(("runas", true, Msi), (psi.Verb, psi.UseShellExecute, psi.FileName));
        Assert.False(Plan(App($"MsiExec.exe /I{Guid1}", false, changeable: true)).Admin);       // the entry itself can be changed by anyone
    }

    [Fact]
    public void Just_for_me_apps_never_run_as_admin()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup");
        foreach (var a in new[] { App($"\"{exe}\"", true), App($"\"{exe}\"", true, $"\"{exe}\" /q"), App($"msiexec /X{Guid1}", true), App($"msiexec /X{Guid1}", true, key: Guid1) })
        {
            var p = Plan(a);
            Assert.Null(p.Refusal); Assert.False(p.Admin); Assert.Equal("", InstalledApps.StartInfo(p).Verb);
        }
        Assert.True(Plan(App($"\"{exe}\"", true)).Quiet);
        Assert.True(Plan(App($"msiexec /X{Guid1}", true, key: Guid1)).Quiet);
        Assert.False(Plan(App($"msiexec /X{Guid1}", true)).Quiet);      // names some other product: Windows Installer asks, showing the real name
    }

    [Fact]
    public void The_plan_follows_the_file_when_it_changes()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup"); var app = App($"\"{exe}\"", true);
        Assert.True(InstalledApps.PlanFor(app).Quiet);
        File.WriteAllText(exe, "something else entirely");
        Assert.False(InstalledApps.PlanFor(app).Quiet);
        File.Delete(exe);
        Assert.NotNull(InstalledApps.PlanFor(app).Refusal);
    }

    // ---------- removing, and what History says ----------

    string HistoryFile => Path.Combine(_dir, "history", "history.json");
    string Id(string sub = "SomeApp", bool perUser = true) => $@"{(perUser ? "HKCU" : "HKLM")}\{_key}\{sub}";
    void Register(string cmd, string sub = "SomeApp", string name = "Some App")
    {
        using var k = Registry.CurrentUser.CreateSubKey(_key + "\\" + sub);
        k.SetValue("DisplayName", name); k.SetValue("DisplayVersion", "1.0"); k.SetValue("UninstallString", cmd);
    }
    void Unregister(string sub = "SomeApp") => Registry.CurrentUser.DeleteSubKeyTree(_key + "\\" + sub, false);

    InstalledApps Apps(History h, Func<ProcessStartInfo, Process?> start, bool perUser = true, bool admin = false, int limitMs = 20000) => new(h)
    {
        Places = [(Registry.CurrentUser, _key, perUser)], Start = start, RunningAsAdmin = () => admin, FindLaunchers = () => new(null, null),
        Wait = new(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(limitMs), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(50)),
    };
    static Process? Never(ProcessStartInfo _) => throw new InvalidOperationException("nothing should have been started");
    static bool Until(Func<bool> f) { for (int i = 0; i < 200; i++) { if (f()) return true; Thread.Sleep(50); } return f(); }

    [Fact]
    public void History_says_uninstall_first_and_removed_only_when_the_app_is_gone()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup"); Register($"\"{exe}\"");
        var h = new History(HistoryFile); string? during = null;
        var r = Apps(h, psi => { during = new History(HistoryFile).Items.Single().Title; Assert.Equal(exe, psi.FileName, true); Unregister(); return null; }).Remove(Id());
        Assert.Equal("Uninstall Some App", during);                       // written to disk before the uninstaller started
        Assert.True(r.Removed); Assert.Equal(("Removed Some App", "Removed", ChangeState.CannotUndo), (r.Change.Title, r.Change.Label, r.Change.State));
    }

    [Fact]
    public void A_quiet_uninstall_that_fails_is_not_called_removed()
    {
        Register($"\"{Make(@"App\unins000.exe", "Inno Setup")}\"");
        var r = Apps(new(HistoryFile), _ => null).Remove(Id());
        Assert.False(r.Ok); Assert.False(r.Removed);
        Assert.Equal(("Uninstall Some App", "Not finished", ChangeState.Failed), (r.Change.Title, r.Change.Label, r.Change.State));
    }

    /// <summary>A stand-in for an open uninstaller: waits a minute, with no window at all.</summary>
    Process Dummy() { var p = Process.Start(new ProcessStartInfo(Path.Combine(Sys, "ping.exe"), "-n 60 127.0.0.1") { UseShellExecute = false, CreateNoWindow = true })!; var mine = Process.GetProcessById(p.Id); _ = mine.SafeHandle; _started.Add(mine); return p; }   // the open handle keeps its number from being reused

    [Fact]
    public void An_opened_uninstaller_is_watched_until_the_app_is_gone()
    {
        Register($"\"{Make(@"App\uninstall.exe")}\""); var h = new History(HistoryFile);
        var apps = Apps(h, _ => Dummy()); Change? told = null; apps.Updated += c => told = c;
        var sw = Stopwatch.StartNew();
        var r = apps.Remove(Id());
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10)); Assert.True(r.Ok); Assert.False(r.Removed);
        Assert.Equal(("Uninstall Some App", "Uninstaller opened"), (r.Change.Title, r.Change.Label));
        Thread.Sleep(1000); apps.RefreshOpened();
        Assert.Equal("Uninstaller opened", h.Get(r.Change.Id)!.Label);    // still open: not called unfinished yet
        Unregister();
        Assert.True(Until(() => told is not null));
        Assert.Equal(("Removed Some App", "Removed"), (h.Get(r.Change.Id)!.Title, h.Get(r.Change.Id)!.Label));
    }

    [Fact]
    public void A_closed_uninstaller_is_not_finished_and_a_later_look_can_still_find_it_removed()
    {
        Register($"\"{Make(@"App\uninstall.exe")}\""); var h = new History(HistoryFile);
        var apps = Apps(h, _ => Dummy());
        var id = apps.Remove(Id()).Change.Id;
        _started[0].Kill();
        Assert.True(Until(() => h.Get(id)!.Label == "Not finished"));
        Assert.Equal("Uninstall Some App", h.Get(id)!.Title);
        Unregister(); Thread.Sleep(200); apps.RefreshOpened();
        Assert.Equal(("Removed Some App", "Removed"), (h.Get(id)!.Title, h.Get(id)!.Label));
    }

    [Fact]
    public void A_program_that_hands_over_to_a_copy_of_itself_still_counts_as_running()
    {
        var before = DateTime.UtcNow;
        // hidden, no window: cmd starts ping (which just waits a few seconds) and exits at once
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Sys, "cmd.exe"), "/c start /b ping -n 5 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true })!;
        var tree = new ProcessTree(p, before);
        Assert.True(Until(() => { tree.Update(); return p.HasExited; }));
        tree.Update(); Assert.True(tree.Alive);
        Assert.True(Until(() => { tree.Update(); return !tree.Alive; }));
    }

    [Fact]
    public void Refused_commands_run_nothing_and_say_why()
    {
        Register("cmd /c something"); var h = new History(HistoryFile);
        var r = Apps(h, Never).Remove(Id());
        Assert.False(r.Ok); Assert.Contains("PitStop", r.Note);
        Assert.Equal(("Uninstall Some App", ChangeState.Failed), (r.Change.Title, r.Change.State));
    }

    [Fact]
    public void Nothing_runs_when_the_command_changed_after_it_was_shown()
    {
        Register($"\"{Make(@"App\unins000.exe", "Inno Setup")}\""); var apps = Apps(new(HistoryFile), Never);
        apps.List();
        Register($"\"{Make(@"Other\unins000.exe", "Inno Setup")}\"");
        Assert.Contains("changed", apps.Remove(Id()).Note);
    }

    [Fact]
    public void Entry_and_file_are_checked_again_right_before_starting()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup"); Register($"\"{exe}\"");
        int reads = 0;      // the entry is swapped after the plan was made, just before the start
        var apps = new InstalledApps(new(HistoryFile))
        {
            Places = [(Registry.CurrentUser, _key, true)], Start = Never, RunningAsAdmin = () => false,
            FindLaunchers = () => { if (++reads == 4) Register($"\"{Make(@"Other\unins000.exe", "Inno Setup")}\""); return new(null, null); },
        };
        Assert.Contains("changed", apps.Remove(Id()).Note);
    }

    [Fact]
    public void The_file_cannot_be_swapped_while_it_is_being_started()
    {
        var exe = Make(@"App\unins000.exe", "Inno Setup"); Register($"\"{exe}\""); bool locked = false;
        Apps(new(HistoryFile), _ => { try { File.WriteAllText(exe, "swapped"); } catch (IOException) { locked = true; } Unregister(); return null; }).Remove(Id());
        Assert.True(locked);
    }

    [Fact]
    public void A_just_for_me_uninstaller_that_wants_admin_is_refused_an_all_users_one_asks_itself()
    {
        Register($"\"{Make(@"App\uninstall.exe")}\""); int tries = 0;
        var mine = Apps(new(HistoryFile), _ => { tries++; throw new Win32Exception(740); }).Remove(Id());
        Assert.False(mine.Ok); Assert.Equal(1, tries); Assert.Contains("admin", mine.Note);

        var seen = new List<(bool shell, string verb)>();
        var h = new History(HistoryFile);
        var all = Apps(h, psi => { seen.Add((psi.UseShellExecute, psi.Verb)); if (seen.Count == 1) throw new Win32Exception(740); return null; }, perUser: false).Remove(Id(perUser: false));
        Assert.True(all.Ok); Assert.Equal([(false, ""), (true, "")], seen); Assert.Contains("didn't run it as admin", all.Note);
        Assert.True(Until(() => h.Get(all.Change.Id)!.Label == "Not finished"));       // the watch has ended, so it can't write after the test tidied up
    }

    [Fact]
    public void Nothing_is_started_for_me_when_pitstop_itself_is_admin()
    {
        Register($"\"{Make(@"App\unins000.exe", "Inno Setup")}\"");
        Assert.Contains("running as admin", Apps(new(HistoryFile), Never, admin: true).Remove(Id()).Note);
    }

    [Fact]
    public void Only_a_pitstop_opened_as_admin_counts_as_admin()
    {
        Assert.True(Native.Elevation.Decide(true, 2));
        Assert.False(Native.Elevation.Decide(true, 1));       // Windows' admin prompts are off: "open it normally" wouldn't help
        Assert.True(Native.Elevation.Decide(true, 0));        // unknown: careful
        Assert.False(Native.Elevation.Decide(false, 3)); Assert.False(Native.Elevation.Decide(false, 1));
        Assert.InRange(Native.Elevation.Kind(), 1, 3);          // Windows really answers
        if (Environment.IsPrivilegedProcess) Assert.NotEqual(3, Native.Elevation.Kind()); else Assert.NotEqual(2, Native.Elevation.Kind());
    }

    [Fact]
    public void A_changed_way_of_starting_programs_is_noticed()
    {
        using var account = Registry.CurrentUser.CreateSubKey(_key + @"\Account");      // stands in for the whole account; the real one isn't touched
        account.CreateSubKey(@"Software\Classes\.txt").Dispose();
        Assert.False(UninstallCommand.ShellChanged(account));
        foreach (var (path, value) in new[] { (@"Software\Classes\.exe", "evilfile"), (@"Software\Classes\exefile\shell\runas\command", "x"), (@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.exe\UserChoice", "x") })
        {
            using (var k = account.CreateSubKey(path)) k.SetValue("", value);
            Assert.True(UninstallCommand.ShellChanged(account), path);
            account.DeleteSubKeyTree(@"Software\Classes", false); account.DeleteSubKeyTree(@"Software\Microsoft", false);
        }
        Assert.False(UninstallCommand.ShellChanged(account));
    }

    [Fact]
    public void No_admin_prompt_for_an_uninstaller_when_starting_programs_was_changed()
    {
        Register($"\"{Make(@"App\uninstall.exe")}\""); int tries = 0;
        var apps = new InstalledApps(new(HistoryFile))
        {
            Places = [(Registry.CurrentUser, _key, false)], RunningAsAdmin = () => false, FindLaunchers = () => new(null, null), ShellChanged = () => true,
            Start = _ => { tries++; throw new Win32Exception(740); },
        };
        var r = apps.Remove(Id(perUser: false));
        Assert.False(r.Ok); Assert.Equal(1, tries); Assert.Contains("Something changed how Windows starts programs", r.Note);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(Microsoft.Win32.SafeHandles.SafeFileHandle h, uint code, byte[] input, int size, nint output, int outSize, out int got, nint overlapped);

    [Fact]
    public void A_windows_app_shortcut_is_refused_with_the_real_reason()
    {
        var alias = Make(@"App\remove-it.exe", "");
        byte[] text = System.Text.Encoding.Unicode.GetBytes("Made.Up\0Made.Up!App\0C:\\nowhere\\x.exe\00\0"), mark = [.. BitConverter.GetBytes(0x8000001Bu), .. BitConverter.GetBytes((ushort)(text.Length + 4)), 0, 0, .. BitConverter.GetBytes(3), .. text];
        using (var h = File.OpenHandle(alias, FileMode.Open, FileAccess.ReadWrite))
            Assert.True(DeviceIoControl(h, 0x900A4 /* set the mark */, mark, mark.Length, 0, 0, out _, 0), "couldn't make the stand-in: " + System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
        Assert.Contains("Windows app shortcut", Read($"\"{alias}\" uninstall").Refusal);
    }

    [Fact]
    public void A_real_program_is_started_and_waited_for()
    {
        var exe = Path.Combine(_dir, "uninstall.exe"); File.Copy(Path.Combine(Sys, "ping.exe"), exe);      // harmless: waits about 2 seconds, no window
        Register($"\"{exe}\"");
        using (var k = Registry.CurrentUser.OpenSubKey(_key + @"\SomeApp", true)) k!.SetValue("QuietUninstallString", $"\"{exe}\" -n 3 127.0.0.1");
        int pid = 0; var sw = Stopwatch.StartNew();
        var r = Apps(new(HistoryFile), psi => { var p = Process.Start(psi); pid = p!.Id; return p; }).Remove(Id());
        Assert.NotEqual(0, pid); Assert.True(sw.Elapsed > TimeSpan.FromSeconds(1.5)); Assert.Equal("Not finished", r.Change.Label);
    }

    [Fact]
    public void Saying_no_to_admin_rights_is_not_called_removed()
    {
        Register($"\"{Make(@"App\unins000.exe", "Inno Setup")}\"");
        var r = Apps(new(HistoryFile), _ => throw new Win32Exception(1223)).Remove(Id());
        Assert.Equal("Uninstall Some App", r.Change.Title); Assert.Equal(ChangeState.Failed, r.Change.State);
    }

    [Fact]
    public void Refresh_corrects_old_entries_and_never_throws()
    {
        Register("x", "StillHere", "Still Here"); Register("x", "New", "Updated App 2.0");
        var h = new History(HistoryFile);
        Change Add(string name, string id, ChangeState s, string? note, string? label = null, string[]? others = null)
        {
            var c = h.Begin("uninstall", "Removed " + name, [], new { Id = id, Name = name, Group = InstalledApps.GroupName(name), Others = others });
            return s == ChangeState.InProgress ? c : h.Finish(c.Id, s, note, label: label);
        }
        var still = Add("Still Here", Id("StillHere"), ChangeState.CannotUndo, "Opened Still Here's own uninstaller (its normal uninstaller).");
        var gone = Add("Gone App", Id("Gone"), ChangeState.CannotUndo, "Opened Gone App's own uninstaller (its normal uninstaller).");
        var failed = Add("Failed App", Id("Failed"), ChangeState.Failed, "You said no to admin rights, so nothing was removed.");
        var cut = Add("Cut Off", Id("CutOff"), ChangeState.InProgress, null);
        var updated = Add("Updated App 1.0", Id("Old"), ChangeState.Failed, "n", "Not finished", [Id("Old")]);
        var strange = Add("Strange", "nonsense", ChangeState.CannotUndo, "Opened it");
        var broken = h.Begin("uninstall", "Removed ?", [], "not an object");
        Apps(h, Never).RefreshOpened();
        Assert.Contains("or it was installed again", h.Get(still.Id)!.Note);      // PitStop wasn't watching, so it can't say "wasn't removed"
        (string, string?) Now(Change c) => (h.Get(c.Id)!.Title, h.Get(c.Id)!.Label);
        Assert.Equal(("Uninstall Still Here", "Not finished"), Now(still));
        Assert.Equal(("Removed Gone App", "Removed"), Now(gone));
        Assert.Equal(("Uninstall Failed App", null), Now(failed));
        Assert.Equal(("Removed Cut Off", "Removed"), Now(cut));
        Assert.NotEqual("Removed", Now(updated).Item2);          // the app updated itself; it isn't gone
        Assert.Equal(("Removed Strange", null), Now(strange));
        Assert.Equal(("Removed ?", null), Now(broken));
    }

    enum OldState { InProgress, Done, PartlyDone, Failed, Undone, CannotUndo }
    sealed record OldChange(string Id, string Title, [property: System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter<OldState>))] OldState State);

    [Fact]
    public void An_older_pitstop_can_still_read_the_history_file()
    {
        var h = new History(HistoryFile); var c = h.Begin("uninstall", "Uninstall X", [], new { });
        h.Finish(c.Id, ChangeState.CannotUndo, "n", label: "Uninstaller opened", title: "Uninstall X");
        Assert.Equal(OldState.CannotUndo, JsonSerializer.Deserialize<List<OldChange>>(File.ReadAllText(HistoryFile))!.Single().State);
        Assert.Equal("Uninstaller opened", new History(HistoryFile).Items.Single().Label);
    }
}
