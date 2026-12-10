using Microsoft.Win32;
using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>Uses a made-up startup entry ("PitStopTest-…") in your own account only, removed afterwards. Real entries are only read.</summary>
public class StartupTests : IDisposable
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    readonly string _name = "PitStopTest-" + Guid.NewGuid().ToString("N")[..6];
    readonly string _dir = Path.Combine(Path.GetTempPath(), "PitStopTest-" + Guid.NewGuid().ToString("N")[..8]);

    public StartupTests()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        k.SetValue(_name, $"\"{Path.Combine(AppContext.BaseDirectory, "PitStopDummy.exe")}\" --from-startup-test");
    }

    public void Dispose()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey)) k.DeleteValue(_name, false);
        using (var k = Registry.CurrentUser.CreateSubKey(ApprovedKey)) k.DeleteValue(_name, false);
        try { Directory.Delete(_dir, true); } catch { }
    }

    static (bool, string?) NoAdmin(List<RegWrite> _) => (false, "test: no admin");

    [Fact]
    public void Turning_off_works_like_task_manager_and_undo_puts_it_back_exactly()
    {
        var h = new History(Path.Combine(_dir, "h.json"));
        var s = new Startup(h, NoAdmin);
        h.Register(s);
        string id = "UserRun|" + _name;
        Assert.True(Assert.Single(s.List(), i => i.Id == id).Enabled);

        var (change, problems) = s.TurnOff([id]);
        Assert.Empty(problems);
        Assert.Equal(ChangeState.Done, change.State);
        Assert.False(Assert.Single(s.List(), i => i.Id == id).Enabled);
        using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey)) Assert.Equal(3, ((byte[])k!.GetValue(_name)!)[0]);
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) Assert.NotNull(k!.GetValue(_name)); // the entry itself is never deleted

        Assert.True(h.Undo(change.Id).ok);
        Assert.True(Assert.Single(s.List(), i => i.Id == id).Enabled);
        using (var k = Registry.CurrentUser.OpenSubKey(ApprovedKey)) Assert.Null(k!.GetValue(_name)); // it had no switch before, so none now
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(new byte[] { 2, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 6, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 3, 0, 0, 0 }, false)]
    [InlineData(new byte[] { 1, 0, 0, 0 }, false)]
    public void Windows_on_off_rule(byte[]? bytes, bool on) => Assert.Equal(on, Startup.IsEnabled(bytes));

    [Theory]
    [InlineData("\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", "C:\\Program Files (x86)\\Steam\\steam.exe")]
    [InlineData("C:\\Program Files\\NZXT CAM\\NZXT CAM.exe --startup", "C:\\Program Files\\NZXT CAM\\NZXT CAM.exe")]
    public void Program_path_is_found_in_the_command(string cmd, string exe) => Assert.Equal(exe, Startup.ExeFromCommand(cmd));

    [Fact]
    public void Unknown_apps_say_so_honestly()
    {
        var (what, verdict, why) = StartupKnowledge.Lookup("zzz-unknown", "zzz", "Acme Ltd");
        Assert.Equal("PitStop doesn't know this one", what);
        Assert.Equal("Not sure", verdict);
        Assert.Contains("Acme Ltd", why);
    }
}
