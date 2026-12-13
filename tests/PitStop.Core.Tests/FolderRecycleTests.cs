using System.Diagnostics;
using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>
/// Whole folders to the real Recycle Bin and back (Windows only). Works only on made-up folders in its own test folder,
/// and takes everything back out of the Recycle Bin afterwards. Folder links are junctions, which need no admin rights.
/// </summary>
public class FolderRecycleTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "PitStopFolderTest-" + Guid.NewGuid().ToString("N")[..8]);
    readonly List<string> _links = [];
    readonly List<BinEntry> _inBin = [];

    public FolderRecycleTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { RecycleBin.Restore(_inBin); } catch { }                             // nothing of ours stays in the Recycle Bin
        foreach (var l in _links) try { Directory.Delete(l, false); } catch { }   // the links themselves, never what they point to
        try { Directory.Delete(_root, true); } catch { }
    }

    string Dir(params string[] parts) { var d = Path.Combine([_root, .. parts]); Directory.CreateDirectory(d); return d; }

    string Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
        p.WaitForExit();
        Assert.True(Directory.Exists(link), "mklink /J failed");
        _links.Add(link);
        return link;
    }

    [Fact]
    public void A_whole_folder_goes_to_the_recycle_bin_and_comes_back_exactly()
    {
        var app = Dir("Made Up App");
        File.WriteAllBytes(Path.Combine(Dir("Made Up App", "data"), "a.bin"), Enumerable.Repeat((byte)7, 1234).ToArray());
        File.WriteAllText(Path.Combine(app, "settings.json"), "{}");

        var (moved, skipped) = RecycleBin.RecycleFolders([app]);
        _inBin.AddRange(moved);
        Assert.Empty(skipped);
        var e = Assert.Single(moved);
        Assert.True(e.Folder);
        Assert.False(Directory.Exists(app));

        var (n, problems) = RecycleBin.Restore(moved);
        Assert.Empty(problems);
        Assert.Equal(1, n);
        _inBin.Clear();
        Assert.Equal(Enumerable.Repeat((byte)7, 1234), File.ReadAllBytes(Path.Combine(app, "data", "a.bin")));
        Assert.True(File.Exists(Path.Combine(app, "settings.json")));
    }

    [Fact]
    public void A_folder_back_in_its_place_gets_restored_next_to_it()
    {
        var app = Dir("Made Up App");
        File.WriteAllText(Path.Combine(app, "old.txt"), "old");
        var (moved, _) = RecycleBin.RecycleFolders([app]);
        _inBin.AddRange(moved);
        File.WriteAllText(Path.Combine(Dir("Made Up App"), "new.txt"), "new");   // the app was installed again
        var (n, problems) = RecycleBin.Restore(moved);
        Assert.Empty(problems); Assert.Equal(1, n); _inBin.Clear();
        Assert.True(File.Exists(Path.Combine(app, "new.txt")));
        Assert.True(File.Exists(Path.Combine(app + " (restored)", "old.txt")));
    }

    [Fact]
    public void A_second_name_clash_gets_a_numbered_name()
    {
        var app = Dir("Made Up App");
        File.WriteAllText(Path.Combine(app, "old.txt"), "old");
        var (moved, _) = RecycleBin.RecycleFolders([app]);
        _inBin.AddRange(moved);
        Dir("Made Up App"); Dir("Made Up App (restored)");   // installed and cleaned before: both names are taken
        var (n, problems) = RecycleBin.Restore(moved);
        Assert.Empty(problems); Assert.Equal(1, n); _inBin.Clear();
        Assert.True(File.Exists(Path.Combine(app + " (restored 2)", "old.txt")));
    }

    [Fact]
    public void A_folder_with_a_file_in_use_keeps_track_of_whatever_did_move()
    {
        var app = Dir("Made Up App");
        File.WriteAllText(Path.Combine(app, "a.txt"), "a");
        File.WriteAllText(Path.Combine(Dir("Made Up App", "sub"), "b.txt"), "b");
        var busy = Path.Combine(app, "busy.txt");
        File.WriteAllText(busy, "busy");
        List<BinEntry> moved; List<(string path, string why)> skipped;
        using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.Read))   // no delete sharing: it can't move
            (moved, skipped) = RecycleBin.RecycleFolders([app]);
        _inBin.AddRange(moved);
        Assert.True(File.Exists(busy));
        Assert.Contains("in use", Assert.Single(skipped).why);
        // everything that left the folder must be in the list, so it can be put back
        foreach (var f in new[] { Path.Combine(app, "a.txt"), Path.Combine(app, "sub", "b.txt") })
            if (!File.Exists(f)) Assert.Contains(moved, e => f.StartsWith(e.Original, StringComparison.OrdinalIgnoreCase));
        RecycleBin.Restore(moved); _inBin.Clear();
        // back in place, or (if Windows kept the moved part as one folder) next to it as "(restored)"
        bool Back(params string[] rel) => File.Exists(Path.Combine([app, .. rel])) || File.Exists(Path.Combine([app + " (restored)", .. rel]));
        Assert.True(Back("a.txt") && Back("sub", "b.txt"));
    }

    [Fact]
    public void A_folder_that_is_a_link_is_never_moved_and_what_it_leads_to_stays()
    {
        var precious = Dir("precious");
        File.WriteAllText(Path.Combine(precious, "photo.jpg"), "x");
        var link = Junction(Path.Combine(_root, "Made Up App"), precious);
        var (moved, skipped) = RecycleBin.RecycleFolders([link]);
        _inBin.AddRange(moved);
        Assert.Empty(moved);
        Assert.Contains("link", Assert.Single(skipped).why);
        Assert.True(File.Exists(Path.Combine(precious, "photo.jpg")));
    }

    [Fact]
    public void The_last_look_can_stop_the_move()
    {
        var app = Dir("Made Up App");
        var precious = Dir("precious");
        File.WriteAllText(Path.Combine(precious, "photo.jpg"), "x");
        Junction(Path.Combine(app, "photos"), precious);   // a link put inside after PitStop looked
        string? seen = null;
        var (moved, skipped) = RecycleBin.RecycleFolders([app], lastLook: real => { seen = real; return "stopped"; });
        _inBin.AddRange(moved);
        Assert.Empty(moved);
        Assert.Equal("stopped", Assert.Single(skipped).why);
        Assert.NotNull(seen);
        Assert.True(Directory.Exists(app) && File.Exists(Path.Combine(precious, "photo.jpg")));
    }

    [Fact]
    public void A_folder_inside_a_link_is_left_alone()
    {
        var real = Dir("real");
        Dir("real", "Made Up App");
        var link = Junction(Path.Combine(_root, "via"), real);
        var (moved, skipped) = RecycleBin.RecycleFolders([Path.Combine(link, "Made Up App")]);
        _inBin.AddRange(moved);
        Assert.Empty(moved);
        Assert.Single(skipped);
        Assert.True(Directory.Exists(Path.Combine(real, "Made Up App")));
    }

    [Fact]
    public void An_older_history_entry_without_the_folder_mark_still_reads_as_a_file()
    {
        var e = System.Text.Json.JsonSerializer.Deserialize<BinEntry>("""{"Original":"C:\\x.txt","BinData":"C:\\$Recycle.Bin\\S\\$Rabc.txt","BinInfo":"C:\\$Recycle.Bin\\S\\$Iabc.txt","Size":1}""")!;
        Assert.False(e.Folder);
    }
}
