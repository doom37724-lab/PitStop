using PitStop.Core;
using Xunit;

namespace PitStop.Core.Tests;

/// <summary>"What grew?" with made-up folders and sizes only. No real drive is scanned.</summary>
public sealed class StorageGrowthTests : IDisposable
{
    const long MB = 1L << 20, GB = 1L << 30;
    readonly string _dir = Path.Combine(Path.GetTempPath(), "pitstop-sg-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    static readonly DateTime Then = new(2026, 12, 1, 18, 0, 0, DateTimeKind.Utc), Now = new(2026, 12, 13, 18, 0, 0, DateTimeKind.Utc);

    static DriveSummary Drive(DateTime when, params (string path, long bytes, bool partial)[] folders) =>
        new("C:", "1234ABCD", when, folders.Where(f => !f.path.Contains('\\')).Sum(f => f.bytes), folders.Any(f => f.partial), folders.Select(f => new FolderSize(f.path, f.bytes, f.partial)).ToList());

    [Fact]
    public void The_first_scan_has_nothing_to_compare()
    {
        var r = StorageGrowth.Compare(null, Drive(Now, ("Games", 10 * GB, false)));
        Assert.Equal("first", r.State);
        Assert.Empty(r.Items);
    }

    [Fact]
    public void Folders_that_grew_are_shown_with_how_much_and_the_date_of_the_last_scan()
    {
        var r = StorageGrowth.Compare(Drive(Then, ("Games", 10 * GB, false), ("Videos", 2 * GB, false), ("Docs", 1 * GB, false)),
                                      Drive(Now, ("Games", 14 * GB, false), ("Videos", 2 * GB + 30 * MB, false), ("Docs", 1 * GB, false)));
        Assert.Equal("compared", r.State);
        Assert.Equal(Then, r.SinceUtc);
        var g = Assert.Single(r.Items);              // 30 MB is a small change and is left out
        Assert.Equal((@"C:\Games", "grew", 4 * GB), (g.Path, g.Kind, g.Change));
        Assert.Equal(1, r.SmallChanges);
        Assert.Equal(4 * GB + 30 * MB, r.TotalChange);
    }

    [Fact]
    public void A_folder_not_measured_fully_in_either_scan_is_never_called_growth()
    {
        var old = Drive(Then, ("Windows", 20 * GB, true), ("Games", 10 * GB, false));
        var now = Drive(Now, ("Windows", 25 * GB, false), ("Games", 12 * GB, false));
        var r = StorageGrowth.Compare(old, now);
        Assert.Null(r.TotalChange);                  // the whole drive: can't tell
        Assert.Equal("cantTell", r.Items.Single(i => i.Name == "Windows").Kind);
        Assert.Equal("grew", r.Items.Single(i => i.Name == "Games").Kind);
        // locked now, measured before
        r = StorageGrowth.Compare(Drive(Then, ("Windows", 20 * GB, false)), Drive(Now, ("Windows", 25 * GB, true)));
        Assert.Equal("cantTell", Assert.Single(r.Items).Kind);
        Assert.Null(r.TotalChange);
    }

    [Fact]
    public void Another_drive_with_the_same_letter_is_can_not_tell()
    {
        var old = Drive(Then, ("Games", 10 * GB, false));
        var r = StorageGrowth.Compare(old, Drive(Now, ("Games", 50 * GB, false)) with { VolumeId = "99990000" });
        Assert.Equal("otherDrive", r.State);
        Assert.Empty(r.Items);
        Assert.Null(r.TotalChange);
        Assert.Equal("unsure", StorageGrowth.Compare(old, Drive(Now) with { VolumeId = null }).State);
    }

    [Fact]
    public void A_moved_or_renamed_folder_is_not_growth()
    {
        var old = Drive(Then, ("Games", 30 * GB, false), (@"Games\Old Racer", 20 * GB, false), (@"Games\Old Racer\Data", 19 * GB, false));
        var now = Drive(Now, ("Games", 10 * GB, false), ("Racing", 20 * GB, false), (@"Racing\Data", 19 * GB, false));
        var r = StorageGrowth.Compare(old, now);
        var m = Assert.Single(r.Items);              // the folder inside it is explained by the move
        Assert.Equal(("moved", @"C:\Games\Old Racer", @"C:\Racing"), (m.Kind, m.MovedFrom, m.Path));
        Assert.Equal(0, r.TotalChange);
    }

    [Fact]
    public void A_folder_that_wasnt_there_is_new_not_moved_when_nothing_like_it_went()
    {
        var r = StorageGrowth.Compare(Drive(Then, ("Games", 10 * GB, false)), Drive(Now, ("Games", 10 * GB, false), ("New Game", 8 * GB, false)));
        var n = Assert.Single(r.Items);
        Assert.Equal(("new", 8 * GB), (n.Kind, n.Now));
    }

    [Fact]
    public void Growth_inside_a_folder_is_shown_where_it_happened()
    {
        var old = Drive(Then, ("Users", 20 * GB, false), (@"Users\Name", 19 * GB, false), (@"Users\Name\Videos", 5 * GB, false), (@"Users\Name\Music", 3 * GB, false));
        var now = Drive(Now, ("Users", 30 * GB, false), (@"Users\Name", 29 * GB, false), (@"Users\Name\Videos", 15 * GB, false), (@"Users\Name\Music", 3 * GB, false));
        var g = Assert.Single(StorageGrowth.Compare(old, now).Items);
        Assert.Equal(@"C:\Users\Name\Videos", g.Path);
        // growth spread over the folder itself is shown on the folder
        now = Drive(Now, ("Users", 30 * GB, false), (@"Users\Name", 29 * GB, false), (@"Users\Name\Videos", 6 * GB, false), (@"Users\Name\Music", 3 * GB, false));
        Assert.Contains(StorageGrowth.Compare(old, now).Items, i => i.Path == @"C:\Users\Name");
    }

    [Fact]
    public void The_summary_keeps_only_big_folders_a_few_levels_deep_and_drops_strange_names()
    {
        var folders = new List<(string, long, bool)>
        {
            (@"C:\Games", 10 * GB, false), (@"C:\Games\A", 5 * GB, false), (@"C:\Games\A\B", 4 * GB, false), (@"C:\Games\A\B\C", 3 * GB, false),
            (@"C:\Tiny", 10 * MB, false), (@"D:\Other drive", 10 * GB, false), ("C:\\Bad\nName", 2 * GB, false),
            (@"C:\" + new string('x', 300), 2 * GB, false),
        };
        var s = StorageGrowth.Summarize("C:", "1", Now, 20 * GB, false, folders);
        Assert.Equal(["Games", @"Games\A", @"Games\A\B"], s.Folders.Select(f => f.Path));
        var many = Enumerable.Range(0, 5000).Select(i => ($@"C:\F{i}", (100 + i) * MB, false));
        var big = StorageGrowth.Summarize("C:", "1", Now, 0, false, many);
        Assert.Equal(StorageGrowth.MaxFolders, big.Folders.Count);
        Assert.Equal(@"F4999", big.Folders[0].Path);  // the biggest are kept
    }

    [Fact]
    public void Compare_and_remember_saves_the_new_scan_in_place_of_the_old_one()
    {
        var g = new StorageGrowth(_dir);
        Assert.False(g.HasSaved);
        Assert.Equal("first", g.CompareAndRemember(Drive(Then, ("Games", 10 * GB, false)))!.State);
        Assert.True(g.HasSaved);
        var r = g.CompareAndRemember(Drive(Now, ("Games", 12 * GB, false)))!;
        Assert.Equal(Then, r.SinceUtc);
        Assert.Equal(Now, g.Last("C:")!.ScanUtc);
        g.CompareAndRemember(Drive(Now) with { Drive = "D:" });
        Assert.NotNull(g.Last("C:"));
        Assert.True(g.Delete());
        Assert.False(g.HasSaved);
        Assert.Equal("first", g.CompareAndRemember(Drive(Now, ("Games", 12 * GB, false)))!.State);
    }

    [Fact]
    public void A_damaged_or_too_big_file_starts_over_and_a_busy_one_is_left_alone()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, StorageGrowth.FileName);
        File.WriteAllText(file, "{ not json");
        Assert.Equal("first", new StorageGrowth(_dir).CompareAndRemember(Drive(Now))!.State);
        File.WriteAllText(file, """{"Version":1,"Drives":[{"Drive":"..\\x","Folders":[]},null,{"Drive":"C:","VolumeId":"1234ABCD","ScanUtc":"2026-12-01T18:00:00Z","Bytes":-5,"Folders":[]}]}""");
        Assert.Equal("first", new StorageGrowth(_dir).CompareAndRemember(Drive(Now))!.State);
        File.WriteAllText(file, new string(' ', StorageGrowth.MaxFileBytes + 10));
        Assert.Equal("first", new StorageGrowth(_dir).CompareAndRemember(Drive(Now))!.State);
        var busy = new StorageGrowth(_dir) { ReadText = _ => throw new IOException("busy") };
        Assert.Null(busy.CompareAndRemember(Drive(Now)));
        var full = new StorageGrowth(_dir) { WriteText = (_, _) => throw new IOException("disk full") };
        Assert.Null(full.CompareAndRemember(Drive(Now)));
    }

    [Fact]
    public void The_file_stays_small_with_many_drives()
    {
        var g = new StorageGrowth(_dir);
        var folders = Enumerable.Range(0, 3000).Select(i => ($@"C:\{new string('n', 200)}{i}", GB + i, false));
        for (char d = 'C'; d <= 'Z'; d++)
        {
            var s = StorageGrowth.Summarize("C:", "1", Now, 0, false, folders) with { Drive = d + ":" };
            Assert.NotNull(g.CompareAndRemember(s));
        }
        Assert.True(new FileInfo(Path.Combine(_dir, StorageGrowth.FileName)).Length <= StorageGrowth.MaxFileBytes);
        Assert.NotNull(g.Last("Z:"));                // the newest is always kept
    }

    [Theory]
    [InlineData(@"C:\", "C:")]
    [InlineData("d:", "D:")]
    [InlineData(@"C:\Users", null)]
    [InlineData(@"\\server\share", null)]
    public void Only_a_whole_drive_counts(string path, string? drive) => Assert.Equal(drive, StorageGrowth.DriveOf(path));

    [Fact]
    public void A_storage_scan_says_whether_it_was_measured_just_now()
    {
        var root = Path.Combine(_dir, "map");
        Directory.CreateDirectory(Path.Combine(root, "a", "b"));
        File.WriteAllBytes(Path.Combine(root, "a", "b", "f.bin"), new byte[1000]);
        var map = new StorageMap();
        Assert.True(map.Open(root).Fresh);
        Assert.False(map.Open(root).Fresh);           // from the earlier look: not a new scan
        Assert.Contains(map.Measured(root, 3), m => m.path.EndsWith("b") && m.bytes == 1000);
        map.Forget();
        Assert.True(map.Open(root).Fresh);
    }

    [Fact]
    public void A_folder_that_got_much_smaller_is_not_a_small_change_and_not_growth()
    {
        var r = StorageGrowth.Compare(Drive(Then, ("Games", 30 * GB, false), ("Videos", 2 * GB, false)),
                                      Drive(Now, ("Games", 10 * GB, false), ("Videos", 2 * GB + 20 * MB, false)));
        Assert.Empty(r.Items);
        Assert.Equal(1, r.SmallChanges);             // only Videos (+20 MB); Games shrank and isn't counted
    }

    [Fact]
    public void A_folder_that_only_got_smaller_than_the_size_kept_never_looks_moved()
    {
        // "Old" is still there (now under 50 MB, so it's not in the new summary); "New" is about the same size it was
        var old = Drive(Then, ("Old", 400 * MB, false));
        var now = Drive(Now, ("New", 400 * MB, false));
        var r = StorageGrowth.Compare(old, now, p => p == @"C:\Old");
        Assert.Equal("new", Assert.Single(r.Items).Kind);
        Assert.Equal("moved", Assert.Single(StorageGrowth.Compare(old, now, _ => false).Items).Kind);
        Assert.Equal("moved", Assert.Single(StorageGrowth.Compare(old, now, _ => throw new IOException("busy")).Items).Kind);
    }

    [Fact]
    public void A_scan_that_was_running_when_the_summary_was_deleted_does_not_save_it_again()
    {
        var g = new StorageGrowth(_dir);
        g.CompareAndRemember(Drive(Then, ("Games", 10 * GB, false)));
        int atStart = g.Deletes;                     // the scan starts
        Assert.True(g.Delete());                     // the owner deletes the summary while it runs
        Assert.Null(g.CompareAndRemember(Drive(Now, ("Games", 12 * GB, false)), atStart));
        Assert.False(g.HasSaved);
        Assert.Equal("first", g.CompareAndRemember(Drive(Now, ("Games", 12 * GB, false)), g.Deletes)!.State);   // the next scan saves as usual
        Assert.True(g.HasSaved);
    }

    [Fact]
    public void A_folder_something_was_moved_into_did_not_grow()
    {
        var r = StorageGrowth.Compare(Drive(Then, ("Foo", 50 * GB, false), ("Old", 5 * GB, false)),
                                      Drive(Now, ("Old", 55 * GB, false), (@"Old\Foo", 50 * GB, false)));
        Assert.Equal("moved", Assert.Single(r.Items).Kind);
        // renamed inside a folder that really grew by something else: still shown
        r = StorageGrowth.Compare(Drive(Then, ("Games", 60 * GB, false), (@"Games\A", 50 * GB, false)),
                                  Drive(Now, ("Games", 70 * GB, false), (@"Games\B", 50 * GB, false)));
        Assert.Equal("grew", r.Items.Single(i => i.Name == "Games").Kind);
    }

    [Fact]
    public void A_folder_that_could_not_be_read_last_time_is_not_new()
    {
        var old = StorageGrowth.Summarize("C:", "1234ABCD", Then, 10 * GB, true, [(@"C:\Users", 10 * GB, true), (@"C:\Users\Kid", 0, true), (@"C:\Games", 60 * GB, false)]);
        Assert.Contains(old.Folders, f => f.Path == @"Users\Kid" && f.Partial);
        var now = StorageGrowth.Summarize("C:", "1234ABCD", Now, 60 * GB, false,
            [(@"C:\Users", 50 * GB, false), (@"C:\Users\Kid", 40 * GB, false), (@"C:\Users\Kid\Videos", 39 * GB, false), (@"C:\Games", 90 * GB, false), (@"C:\Games\Made Up", 30 * GB, false), (@"C:\Users\New", 2 * GB, false)]);
        var r = StorageGrowth.Compare(old, now);
        Assert.All(r.Items.Where(i => i.Path.Contains("Kid")), i => Assert.Equal("cantTell", i.Kind));
        Assert.Equal("new", r.Items.Single(i => i.Name == "Made Up").Kind);
        Assert.Equal("new", r.Items.Single(i => i.Path == @"C:\Users\New").Kind);   // the unread part was in Kid, not here
    }
}
