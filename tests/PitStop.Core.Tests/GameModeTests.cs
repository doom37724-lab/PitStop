using System.Diagnostics;
using PitStop.Core;
using PitStop.Core.Native;

namespace PitStop.Core.Tests;

/// <summary>Real tests on this PC, but only against PitStop's own harmless dummy window. No real app is touched.</summary>
public class GameModeTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "PitStopTest-" + Guid.NewGuid().ToString("N")[..8]);
    static readonly string Dummy = Path.Combine(AppContext.BaseDirectory, "PitStopDummy.exe");

    public void Dispose()
    {
        foreach (var p in Process.GetProcessesByName("PitStopDummy")) { try { p.Kill(); } catch { } p.Dispose(); }
        try { Directory.Delete(_dir, true); } catch { }
    }

    static Process StartDummy(string args)
    {
        var p = Process.Start(new ProcessStartInfo(Dummy, args) { UseShellExecute = false })!;
        p.WaitForInputIdle(5000);
        Thread.Sleep(400);
        return p;
    }

    [Fact]
    public void Closes_politely_and_back_to_normal_reopens_with_the_same_arguments()
    {
        var history = new History(Path.Combine(_dir, "h.json"));
        var gm = new GameMode(history);
        history.Register(gm);
        var dummy = StartDummy("--hello world");

        var (change, outcomes) = gm.Start(["pitstopdummy"], forceIfNeeded: false, TimeSpan.FromSeconds(5));
        Assert.Equal("Closed.", Assert.Single(outcomes).Result);
        Assert.True(dummy.WaitForExit(2000));
        Assert.Equal(ChangeState.Done, change.State);
        Assert.Equal(change.Id, gm.Active()?.Id);

        var (ok, note) = history.Undo(change.Id);
        Assert.True(ok, note);
        Thread.Sleep(1500);
        var back = Assert.Single(Process.GetProcessesByName("PitStopDummy"));
        Assert.Equal("--hello world", ProcessControl.ArgsOnly(ProcessControl.CommandLineOf(back.Id)));
        Assert.Null(gm.Active());
    }

    [Fact]
    public void Stubborn_app_is_reported_honestly_and_only_forced_when_asked()
    {
        var history = new History(Path.Combine(_dir, "h.json"));
        var gm = new GameMode(history);
        var dummy = StartDummy("--stubborn");

        var (polite, outcomes) = gm.Start(["pitstopdummy"], forceIfNeeded: false, TimeSpan.FromSeconds(2));
        Assert.StartsWith("Didn't close", Assert.Single(outcomes).Result);
        Assert.Equal(ChangeState.Failed, polite.State);
        Assert.False(dummy.HasExited);

        var (forced, outcomes2) = gm.Start(["pitstopdummy"], forceIfNeeded: true, TimeSpan.FromSeconds(1));
        Assert.Equal("Closed (had to force it).", Assert.Single(outcomes2).Result);
        Assert.True(dummy.WaitForExit(3000));
        Assert.Equal(ChangeState.Done, forced.State);
    }

    [Fact]
    public void Suggestions_never_include_windows_or_pitstop_and_nothing_is_closed_by_looking()
    {
        var gm = new GameMode(new History(Path.Combine(_dir, "h.json")));
        var before = Process.GetProcesses().Length;
        var list = gm.Suggest(new HashSet<string>(), new HashSet<string>());
        Assert.DoesNotContain(list, a => a.Key is "explorer" or "pitstop" or "dwm" or "msedgewebview2" or "svchost");
        Assert.All(list, a => Assert.False(a.Category == "Using a lot right now" && a.Ticked)); // unknown apps are never ticked for you
        Assert.InRange(Process.GetProcesses().Length, before - 15, before + 15);
    }

    [Fact]
    public void Args_are_split_from_the_program_path()
    {
        Assert.Equal("--a b", ProcessControl.ArgsOnly("\"C:\\Program Files\\X\\x.exe\" --a b"));
        Assert.Equal("", ProcessControl.ArgsOnly("\"C:\\Program Files\\X\\x.exe\""));
        Assert.Equal("/background", ProcessControl.ArgsOnly("C:\\x\\OneDrive.exe /background"));
        Assert.Equal("", ProcessControl.ArgsOnly(null));
    }
}
