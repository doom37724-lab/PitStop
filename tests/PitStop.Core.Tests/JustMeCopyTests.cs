using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.Win32;

namespace PitStop.Core.Tests;

/// <summary>
/// Moving from "just for me" to "everyone", with a throwaway installer that behaves like PitStop 0.3.1 (its uninstaller
/// deletes the whole data folder) under a made-up name. The real PitStop, its history and its startup entry are never touched.
/// </summary>
public class JustMeCopyTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("PitStopTest-").FullName;
    readonly string _tag = "PitStopMoveTest" + Guid.NewGuid().ToString("N")[..8];
    string Key => @"Software\" + _tag;
    string Uninstall => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + _tag + "_is1";
    string App => Path.Combine(_dir, "old-app");
    string Data => Path.Combine(_dir, "data");
    string NewExe => Path.Combine(_dir, "new-app", "PitStop.exe");
    string History => Path.Combine(Data, "history.json");
    static readonly byte[] On = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public void Dispose()
    {
        var un = Path.Combine(App, "unins000.exe");
        if (File.Exists(un) && new FileInfo(un).Length > 1000) { Process.Start(un, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")!.WaitForExit(30000); for (int i = 0; i < 50 && File.Exists(un); i++) Thread.Sleep(100); }
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        Registry.CurrentUser.DeleteSubKeyTree(Uninstall, false);
        try { Directory.Delete(_dir, true); } catch { }
    }

    JustMeCopy Mover(bool exposed = false, bool admin = false, string? exe = null) => new()
    {
        UninstallKey = Uninstall, RunKey = Key + @"\Run", ApprovedKey = Key + @"\Approved", RunName = _tag, Data = Data, Exe = exe ?? NewExe,
        OthersCanChange = _ => exposed, StartedAsAdmin = () => admin, Patience = TimeSpan.FromSeconds(30),
    };

    void Use()
    {
        Directory.CreateDirectory(Path.Combine(Data, "WebView2")); Directory.CreateDirectory(Path.Combine(Data, "more"));
        File.WriteAllText(History, "my history"); File.WriteAllText(Path.Combine(Data, "settings.json"), "my settings"); File.WriteAllText(Path.Combine(Data, "more", "x.txt"), "x");
        using var r = Registry.CurrentUser.CreateSubKey(Key + @"\Run"); r.SetValue(_tag, JustMeCopy.StartCommand(Path.Combine(App, "PitStop.exe")));
        using var a = Registry.CurrentUser.CreateSubKey(Key + @"\Approved"); a.SetValue(_tag, On, RegistryValueKind.Binary);
    }

    static string Here([CallerFilePath] string p = "") => Path.GetDirectoryName(p)!;

    static string? Iscc() => new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Inno Setup 6\ISCC.exe"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Inno Setup 6\ISCC.exe") }.FirstOrDefault(File.Exists);

    bool InstallOld()
    {
        if (Iscc() is not { } iscc) return false; // build-installer.ps1 needs Inno Setup anyway, so a release is always tested
        var src = Path.Combine(_dir, "src"); Directory.CreateDirectory(src); File.WriteAllText(Path.Combine(src, "PitStop.exe"), "stand-in");
        Run(iscc, ["/Q", "/DAppIdValue=" + _tag, "/DAppName=" + _tag, @"/DMutexName=Local\" + _tag, "/DSrc=" + src, "/DDataDir=" + Data, "/DRunKey=" + Key + @"\Run",
            "/O" + _dir, "/Fold", Path.Combine(Here(), "..", "installer", "old-style.iss")]);
        Run(Path.Combine(_dir, "old.exe"), ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/CURRENTUSER", "/NORESTART", "/DIR=" + App]);
        Assert.True(File.Exists(Path.Combine(App, "unins000.exe")));
        return true;
    }

    static void Run(string exe, string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })!;
        Assert.True(p.WaitForExit(60000)); Assert.Equal(0, p.ExitCode);
    }

    string? RunEntry() { using var k = Registry.CurrentUser.OpenSubKey(Key + @"\Run"); return k?.GetValue(_tag) as string; }

    void AssertKept()
    {
        Assert.Equal("my history", File.ReadAllText(History));
        Assert.Equal("my settings", File.ReadAllText(Path.Combine(Data, "settings.json")));
        Assert.True(File.Exists(Path.Combine(Data, "more", "x.txt")));
        Assert.Empty(Directory.GetDirectories(_dir, "data.kept-*"));
    }

    [Fact]
    public void The_old_copy_goes_and_history_settings_and_startup_stay()
    {
        if (!InstallOld()) return;
        Use();
        Assert.Equal(MoveResult.Moved, Mover().Move());
        AssertKept();
        Assert.False(Directory.Exists(App));
        Assert.Equal($"\"{NewExe}\" --clock", RunEntry());
        Assert.Equal(MoveResult.NothingToDo, Mover().Move()); // and only once
    }

    [Fact]
    public void Startup_stays_off_when_it_was_off()
    {
        if (!InstallOld()) return;
        Use(); Registry.CurrentUser.DeleteSubKeyTree(Key);
        Assert.Equal(MoveResult.Moved, Mover().Move());
        Assert.Null(RunEntry());
    }

    [Fact]
    public void Nothing_is_removed_when_it_would_not_be_safer_or_would_run_as_admin()
    {
        if (!InstallOld()) return;
        Use();
        var before = RunEntry();
        Assert.Equal(MoveResult.NotProtected, Mover(exposed: true).Move());
        Assert.Equal(before, RunEntry());
        Assert.Equal(MoveResult.OpenedAsAdmin, Mover(admin: true).Move());
        Assert.Equal($"\"{NewExe}\" --clock", RunEntry()); // so the new one starts next time and can finish the move
        Assert.Equal(MoveResult.NothingToDo, Mover(exe: Path.Combine(App, "PitStop.exe")).Move()); // the just-me copy never removes itself
        Assert.True(File.Exists(Path.Combine(App, "PitStop.exe")));
        AssertKept();
    }

    [Fact]
    public void A_history_in_use_stops_the_move_and_loses_nothing()
    {
        if (!InstallOld()) return;
        Use();
        using (File.Open(History, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Equal(MoveResult.HistoryInUse, Mover().Move());
        Assert.True(File.Exists(Path.Combine(App, "PitStop.exe")));
        AssertKept();
        Assert.Equal(MoveResult.Moved, Mover().Move()); // the next try works
        AssertKept();
    }

    [Fact]
    public void A_failing_uninstaller_leaves_everything_as_it_was()
    {
        Use(); Directory.CreateDirectory(App);
        File.WriteAllText(Path.Combine(App, "unins000.exe"), "not a program");
        Register(Path.Combine(App, "unins000.exe"));
        Assert.Equal(MoveResult.OldCopyStayed, Mover().Move());
        AssertKept();
        Assert.Equal($"\"{NewExe}\" --clock", RunEntry());
        Assert.Equal(MoveResult.TriedBefore, Mover().Move(again: false)); // an ordinary start doesn't keep trying
        Assert.Equal(MoveResult.OldCopyStayed, Mover().Move());           // the installer does
    }

    [Fact]
    public void The_history_stays_away_from_an_uninstaller_that_is_still_busy()
    {
        Use(); Directory.CreateDirectory(App);
        // the dummy app stands in for an uninstaller that hangs: it keeps running until it's stopped
        var built = Path.GetFullPath(Path.Combine(Here(), "..", "PitStopDummy", "bin", "Debug", "net10.0-windows"));
        foreach (var f in Directory.GetFiles(built, "PitStopDummy.*")) File.Copy(f, Path.Combine(App, Path.GetFileName(f)));
        var un = Path.Combine(App, "unins000.exe"); File.Move(Path.Combine(App, "PitStopDummy.exe"), un);
        Register(un);
        var quick = new JustMeCopy { UninstallKey = Uninstall, RunKey = Key + @"\Run", ApprovedKey = Key + @"\Approved", RunName = _tag, Data = Data, Exe = NewExe,
            OthersCanChange = _ => false, StartedAsAdmin = () => false, Patience = TimeSpan.FromSeconds(1) };
        try
        {
            Assert.Equal(MoveResult.StillRunning, quick.Move());
            Assert.False(File.Exists(History));
            Assert.Equal(MoveResult.StillRunning, quick.Move(again: false)); // and it isn't started twice, or given the history back
            Assert.False(File.Exists(History));
        }
        finally { foreach (var p in Process.GetProcessesByName("unins000")) using (p) if (p.MainModule?.FileName == un) { p.Kill(); p.WaitForExit(); } }
        File.WriteAllText(un, "not a program");
        Assert.Equal(MoveResult.OldCopyStayed, quick.Move());
        AssertKept(); // back as soon as it has stopped
    }

    [Fact]
    public void Only_an_uninstaller_in_the_old_copys_own_folder_is_run()
    {
        Use(); Directory.CreateDirectory(App);
        foreach (var other in new[] { Path.Combine(_dir, "unins000.exe"), Path.Combine(App, "other.exe") })
        {
            File.WriteAllText(other, "x"); Register(other);
            Assert.Equal(MoveResult.NothingToDo, Mover().Move());
        }
        AssertKept();
    }

    [Fact]
    public void A_move_cut_off_halfway_gets_its_history_back()
    {
        foreach (var d in new[] { "20200101000000", "20210101000000" }) { Directory.CreateDirectory(Data + ".kept-" + d); File.WriteAllText(Path.Combine(Data + ".kept-" + d, "history.json"), d); }
        Assert.Equal(MoveResult.NothingToDo, Mover().Move());
        Assert.Equal("20210101000000", File.ReadAllText(History));                  // the newest
        Assert.Single(Directory.GetDirectories(_dir, "data.kept-*"));               // the older one isn't thrown away
    }

    void Register(string uninstaller)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Uninstall);
        k.SetValue("UninstallString", $"\"{uninstaller}\""); k.SetValue("InstallLocation", App + @"\");
    }
}
