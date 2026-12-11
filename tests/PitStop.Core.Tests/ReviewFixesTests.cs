using System.Text.Json;
using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>Checks for the fixes made in the December 2026 review. Works only on made-up files in a test folder.</summary>
public class ReviewFixesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "PitStopTest-" + Guid.NewGuid().ToString("N")[..8]);
    string Temp => Path.Combine(_root, "temp");
    string Down => Path.Combine(_root, "downloads");
    public ReviewFixesTests() { Directory.CreateDirectory(Temp); Directory.CreateDirectory(Down); }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Make(string dir, string name, int size, int daysOld, byte fill = 1)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, Enumerable.Repeat(fill, size).ToArray());
        var t = DateTime.Now.AddDays(-daysOld);
        File.SetCreationTime(p, t); File.SetLastWriteTime(p, t); File.SetLastAccessTime(p, t);
        return p;
    }

    [Fact]
    public void Undo_of_a_cleanup_that_stopped_before_it_finished_does_not_crash()
    {
        var h = new History(Path.Combine(_root, "h.json"));
        var c = new Cleanup(h); h.Register(c);
        var kept = Make(Down, "still-here.pdf", 10, 200);
        // PitStop stopped after noting the plan but before noting what moved: the file never left.
        var change = h.Begin(Cleanup.ChangeKind, "Moved 1 file to the Recycle Bin", ["still-here.pdf"], new { Planned = new[] { kept } });
        var (ok, note) = c.Undo(change);
        Assert.True(ok);
        Assert.Contains("nothing to put back", note);
        Assert.True(File.Exists(kept));
    }

    [Fact]
    public void Project_folders_in_downloads_are_never_offered()
    {
        var proj = Path.Combine(Down, "my-site"); Directory.CreateDirectory(proj);
        Make(proj, "package.json", 10, 400);
        Make(proj, "notes.txt", 10, 400);
        var loose = Path.Combine(Down, "Holiday"); Directory.CreateDirectory(loose);
        Make(loose, "old-note.txt", 10, 400);

        var items = new Cleanup(new History(Path.Combine(_root, "h.json"))).Scan(new CleanupFolders(Temp, Down, [Down]), 90);
        Assert.Equal(["old-note.txt"], items.Select(i => Path.GetFileName(i.Path)));
    }

    [Fact]
    public void The_copy_that_is_kept_is_never_offered_in_another_list()
    {
        var keep = Make(Down, "video.mp4", 2 * 1024 * 1024, 300, fill: 7);   // oldest copy: kept, and also an old download
        Make(Down, "video (1).mp4", 2 * 1024 * 1024, 5, fill: 7);

        var items = new Cleanup(new History(Path.Combine(_root, "h.json"))).Scan(new CleanupFolders(Temp, Down, [Down]), 90);
        Assert.DoesNotContain(items, i => i.Path == keep);
        var dup = Assert.Single(items);
        Assert.Equal(Cleanup.Duplicates, dup.Category);
        Assert.Equal(keep, dup.DuplicateOf);
    }

    [Fact]
    public void Clock_going_backwards_starts_the_count_again_and_does_not_silence_warnings()
    {
        const long GB = 1024L * 1024 * 1024;
        var t0 = new DateTime(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);
        var w = new HogWatch(new HogLimits(CpuPercent: 70, MemoryPercent: 40, Minutes: 3, CooldownMinutes: 30));
        var s = new Snapshot(10, 8 * GB, 16 * GB, 0, 0, [new AppUsage("Chrome", 1, 7 * GB, 0, 0, 20)], t0);
        var first = new List<HogWarning>();
        for (double m = 0; m <= 3; m += 0.5) first.AddRange(w.Feed(s, t0.AddMinutes(m)));
        Assert.Single(first);
        // the clock is set back an hour: the count starts again, and the earlier warning doesn't block the next one
        var after = new List<HogWarning>();
        for (double m = -60; m <= -58; m += 0.5) after.AddRange(w.Feed(s, t0.AddMinutes(m)));
        Assert.Empty(after);
        Assert.Single(w.Feed(s, t0.AddMinutes(-57)));
    }

    [Theory]
    [InlineData("Digital Photo Professional", false)]
    [InlineData("Legit Game Launcher", false)]
    [InlineData("Git", true)]
    [InlineData("Eclipse Temurin JDK with Hotspot 21", true)]
    [InlineData("Microsoft Visual C++ 2015-2022 Redistributable (x64)", true)]
    [InlineData("Vulkan Run Time Libraries", true)]
    public void Shared_runtimes_are_kept_but_similar_names_are_not(string name, bool sideBySide) =>
        Assert.Equal(sideBySide, InstalledApps.IsSideBySide(name));

    [Fact]
    public void An_uninstall_command_with_an_unclosed_quote_is_still_split()
    {
        var (exe, args) = InstalledApps.SplitCommand("\"C:\\Apps\\uninstall.exe --quiet");
        Assert.Equal("C:\\Apps\\uninstall.exe", exe);
        Assert.Equal("--quiet", args);
    }

    [Fact]
    public void Hand_edited_settings_fall_back_to_safe_values()
    {
        var s = JsonSerializer.Deserialize<AppSettings>("""{"CpuLimit":0,"MemoryLimit":500,"Minutes":-3,"CooldownMinutes":0,"DownloadsAgeDays":1,"GameModeTicked":null,"DuplicateFolders":null}""")!.Normalized();
        Assert.Equal(10, s.CpuLimit); Assert.Equal(95, s.MemoryLimit); Assert.Equal(1, s.Minutes);
        Assert.Equal(1, s.CooldownMinutes); Assert.Equal(7, s.DownloadsAgeDays);
        Assert.Empty(s.GameModeTicked); Assert.Empty(s.DuplicateFolders);
    }

    [Fact]
    public void Admin_helper_only_writes_startup_switches()   // Windows only: Startup reads the registry when it loads
    {
        const string run = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        var on = new byte[12]; on[0] = 2;
        Assert.True(Startup.IsAllowedAdminWrite(new RegWrite(true, run, "Steam", on)));
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(true, @"Software\Microsoft\Windows\CurrentVersion\Run", "Steam", on)));
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(true, run + "Evil", "Steam", on)));
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(false, run, "Steam", on)));
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(true, run, "Steam", new byte[] { 2, 0, 0 })));   // not a 12-byte switch
    }
}
