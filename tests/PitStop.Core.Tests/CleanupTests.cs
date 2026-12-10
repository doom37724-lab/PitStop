using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>Works only on made-up files in a test folder. The round-trip test briefly puts its own test files in the Recycle Bin and takes them back out.</summary>
public class CleanupTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "PitStopTest-" + Guid.NewGuid().ToString("N")[..8]);
    string Temp => Path.Combine(_root, "temp");
    string Down => Path.Combine(_root, "downloads");
    string Desk => Path.Combine(_root, "desktop");
    public CleanupTests() { Directory.CreateDirectory(Temp); Directory.CreateDirectory(Down); Directory.CreateDirectory(Desk); }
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
    public void Scan_sorts_files_into_honest_categories_and_changes_nothing()
    {
        Make(Temp, "old.tmp", 10, 30); Make(Temp, "fresh.tmp", 10, 0);
        Make(Down, "setup.exe", 10, 2); Make(Down, "old-photo.jpg", 10, 200); Make(Down, "new.pdf", 10, 3);
        var original = Make(Desk, "video.mp4", 2 * 1024 * 1024, 50, fill: 7);
        Make(Down, "video (1).mp4", 2 * 1024 * 1024, 5, fill: 7);
        Make(Down, "other.mp4", 2 * 1024 * 1024, 5, fill: 8);   // same size, different content: not a duplicate

        var c = new Cleanup(new History(Path.Combine(_root, "h.json")));
        var items = c.Scan(new CleanupFolders(Temp, Down, [Down, Desk]), downloadsOlderThanDays: 90);

        Assert.Equal(["old.tmp"], items.Where(i => i.Category == Cleanup.Temp).Select(i => Path.GetFileName(i.Path)));
        Assert.Equal(["setup.exe"], items.Where(i => i.Category == Cleanup.Installers).Select(i => Path.GetFileName(i.Path)));
        Assert.Equal(["old-photo.jpg"], items.Where(i => i.Category == Cleanup.OldDownloads).Select(i => Path.GetFileName(i.Path)));
        var dup = Assert.Single(items, i => i.Category == Cleanup.Duplicates);
        Assert.Equal("video (1).mp4", Path.GetFileName(dup.Path));     // the newer copy; the oldest is kept
        Assert.Equal(original, dup.DuplicateOf);
        Assert.Equal(8, Directory.GetFiles(_root, "*", SearchOption.AllDirectories).Length); // nothing touched
    }

    [Fact]
    public void Program_and_game_folders_are_never_offered()
    {
        var game = Path.Combine(Down, "SomeGame", "textures");
        Directory.CreateDirectory(game);
        Make(Path.Combine(Down, "SomeGame"), "game.exe", 10, 400);
        Make(game, "rock.dds", 2 * 1024 * 1024, 400, fill: 3);
        Make(game, "rock-copy.dds", 2 * 1024 * 1024, 400, fill: 3);
        var hidden = Path.Combine(Down, ".cache"); Directory.CreateDirectory(hidden);
        Make(hidden, "x.bin", 10, 400);
        var loose = Path.Combine(Down, "Holiday"); Directory.CreateDirectory(loose);
        Make(loose, "old-note.txt", 10, 400);

        var items = new Cleanup(new History(Path.Combine(_root, "h.json"))).Scan(new CleanupFolders(Temp, Down, [Down]), 90);
        Assert.Equal(["old-note.txt"], items.Select(i => Path.GetFileName(i.Path)));
    }

    [Fact]
    public void Recycle_then_undo_puts_the_exact_files_back()
    {
        var a = Make(Down, "a.txt", 1234, 200, fill: 42);
        var b = Make(Down, "b.txt", 10, 200);
        var h = new History(Path.Combine(_root, "h.json"));
        var c = new Cleanup(h); h.Register(c);

        var (change, moved, bytes, skipped) = c.Recycle([a, b]);
        Assert.Equal(2, moved);
        Assert.Empty(skipped);
        Assert.Equal(1244, bytes);
        Assert.False(File.Exists(a));
        Assert.Equal(ChangeState.Done, change.State);

        var (ok, note) = h.Undo(change.Id);
        Assert.True(ok, note);
        Assert.Equal(Enumerable.Repeat((byte)42, 1234), File.ReadAllBytes(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public void Missing_files_are_reported_not_faked()
    {
        var h = new History(Path.Combine(_root, "h.json"));
        var (change, moved, _, skipped) = new Cleanup(h).Recycle([Path.Combine(Down, "nope.txt")]);
        Assert.Equal(0, moved);
        Assert.Equal("It's already gone.", Assert.Single(skipped).why);
        Assert.Equal(ChangeState.Failed, change.State);
    }

    [Fact]
    public void Network_and_odd_paths_are_never_recycled()
    {
        Assert.False(RecycleBin.CanRecycle(@"\\server\share\file.txt"));
        Assert.True(RecycleBin.CanRecycle(Path.Combine(Path.GetTempPath(), "x.txt")));
    }
}
