using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using PitStop.Core;
using PitStop.Core.Native;
using Xunit.Abstractions;

namespace PitStop.Core.Tests;

/// <summary>
/// Folder links (junctions) and files with two names (hard links). Works only on made-up files in its own test folder;
/// files that go to the Recycle Bin are taken back out again. No admin rights needed.
/// </summary>
public class LinkSafetyTests : IDisposable
{
    readonly ITestOutputHelper _out;
    readonly string _root = Path.Combine(Path.GetTempPath(), "PitStopLinkTest-" + Guid.NewGuid().ToString("N")[..8]);
    readonly List<string> _links = [];
    readonly History _history;
    readonly Cleanup _cleanup;
    const int MB = 1024 * 1024;

    public LinkSafetyTests(ITestOutputHelper output)
    {
        _out = output;
        Directory.CreateDirectory(_root);
        _history = new History(Path.Combine(_root, "h.json"));
        _cleanup = new Cleanup(_history); _history.Register(_cleanup);
    }

    public void Dispose()
    {
        _history.UndoAll();                                                       // nothing of ours stays in the Recycle Bin
        foreach (var l in _links) try { Directory.Delete(l, false); } catch { }   // the links themselves, never what they point to
        try { Directory.Delete(_root, true); } catch { }
    }

    string Dir(params string[] parts) { var d = Path.Combine([_root, .. parts]); Directory.CreateDirectory(d); return d; }

    static string Make(string dir, string name, int size = 10, int daysOld = 400, byte fill = 1)
    {
        var p = Path.Combine(dir, name);
        File.WriteAllBytes(p, Enumerable.Repeat(fill, size).ToArray());
        var t = DateTime.Now.AddDays(-daysOld);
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string newName, string existing, nint security);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetShortPathNameW(string path, StringBuilder buf, uint size);
    static string HardLink(string newName, string existing) { Assert.True(CreateHardLinkW(newName, existing, 0)); return newName; }

    // ---------- folder links ----------

    [Fact]
    public void A_folder_swapped_for_a_link_after_the_scan_is_refused()
    {
        var scanned = Dir("scan"); var sub = Dir("scan", "old"); var precious = Dir("precious");
        var picked = Make(sub, "f.txt"); var other = Make(precious, "f.txt");
        Directory.Move(sub, sub + "-real"); Junction(sub, precious);

        var (change, moved, _, skipped) = _cleanup.Recycle([picked], 0, [scanned]);
        Assert.Equal(0, moved);
        Assert.Contains("shortcut", Assert.Single(skipped).why);
        Assert.True(File.Exists(other));
        Assert.Equal(ChangeState.Failed, change.State);
    }

    [Fact]
    public void A_link_higher_up_in_the_path_is_refused_too()
    {
        var scanned = Dir("scan"); var deep = Dir("scan", "a", "b", "c"); Dir("else", "b", "c");
        var picked = Make(deep, "f.txt"); var other = Make(Path.Combine(_root, "else", "b", "c"), "f.txt");
        Directory.Move(Path.Combine(scanned, "a"), Path.Combine(scanned, "a2")); Junction(Path.Combine(scanned, "a"), Path.Combine(_root, "else"));
        var (_, moved, _, _) = _cleanup.Recycle([picked], 0, [scanned]);
        Assert.Equal(0, moved);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void A_downloads_folder_reached_through_a_link_still_works_and_undoes()
    {
        var real = Dir("other-drive", "dl"); Dir("other-drive", "dl", "Holiday");
        var link = Junction(Path.Combine(_root, "Downloads"), real);
        Make(Path.Combine(real, "Holiday"), "note.txt", 1234, fill: 9);
        var item = Assert.Single(_cleanup.Scan(new CleanupFolders(Dir("temp"), link, []), 90));

        var (change, moved, _, skipped) = _cleanup.Recycle([item.Path], 0, [link]);
        Assert.Empty(skipped);
        Assert.Equal(1, moved);
        var (ok, note) = _history.Undo(change.Id);
        Assert.True(ok, note);
        Assert.Equal(1234, new FileInfo(Path.Combine(real, "Holiday", "note.txt")).Length);
    }

    [Fact]
    public void A_linked_folder_that_leads_elsewhere_since_the_scan_is_refused()
    {
        var one = Dir("one"); var two = Dir("two");
        var link = Junction(Path.Combine(_root, "Downloads"), one);
        Make(one, "f.txt"); var other = Make(two, "f.txt");
        var item = Assert.Single(_cleanup.Scan(new CleanupFolders(Dir("temp"), link, []), 90));
        Directory.Delete(link, false); Junction(link, two);

        var (_, moved, _, skipped) = _cleanup.Recycle([item.Path], 0, [link]);
        Assert.Equal(0, moved);
        Assert.Contains("Look again", Assert.Single(skipped).why);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public void Short_8_3_names_for_the_scanned_folder_still_work()
    {
        var dir = Dir("a long folder name"); var f = Make(dir, "f.txt");
        var sb = new StringBuilder(600); GetShortPathNameW(dir, sb, 600);
        var shortDir = sb.ToString();
        _out.WriteLine(shortDir.Contains('~') ? "short names are on for this drive" : "NOT TESTED: this drive has no short names");
        var (change, moved, _, skipped) = _cleanup.Recycle([Path.Combine(shortDir, "f.txt")], 0, [shortDir]);
        Assert.Empty(skipped);
        Assert.Equal(1, moved);
        Assert.True(_history.Undo(change.Id).ok);
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void Undo_does_not_follow_a_folder_that_became_a_link()
    {
        var sub = Dir("scan", "old"); var elsewhere = Dir("elsewhere");
        var f = Make(sub, "f.txt");
        var (change, moved, _, _) = _cleanup.Recycle([f], 0, [Path.Combine(_root, "scan")]);
        Assert.Equal(1, moved);
        Directory.Move(sub, sub + "-real"); Junction(sub, elsewhere);

        var (ok, note) = _history.Undo(change.Id);
        Assert.False(ok);
        Assert.Contains("left it in the Recycle Bin", note);
        Assert.Empty(Directory.GetFiles(elsewhere));

        Directory.Delete(sub, false);                    // the folder is gone now: undo makes it again
        Assert.True(_history.Undo(change.Id).ok);
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void Undo_makes_no_folders_behind_a_link()
    {
        var sub = Dir("scan", "old", "deep"); var elsewhere = Dir("elsewhere");
        var f = Make(sub, "f.txt");
        var change = _cleanup.Recycle([f], 0, [Path.Combine(_root, "scan")]).change;
        var old = Path.Combine(_root, "scan", "old");
        Directory.Move(old, old + "-real"); Junction(old, elsewhere);
        Assert.False(_history.Undo(change.Id).ok);
        Assert.Empty(Directory.GetFileSystemEntries(elsewhere));
        Directory.Delete(old, false);
    }

    [Fact]
    public void The_folder_cannot_be_swapped_while_it_is_held()
    {
        var sub = Dir("scan", "a", "b"); var f = Make(sub, "f.txt");
        var (real, why, hold) = PathGuard.CheckFile(f);
        Assert.Null(why);
        Assert.Equal(f, real, ignoreCase: true);
        using (hold)
        {
            Assert.ThrowsAny<IOException>(() => Directory.Move(sub, sub + "2"));
            Assert.ThrowsAny<IOException>(() => Directory.Move(Path.Combine(_root, "scan", "a"), Path.Combine(_root, "scan", "a2")));
        }
        Directory.Move(sub, sub + "2");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    /// <summary>Opens a folder the way a program does that wants to rename it later, letting everyone else do anything too.</summary>
    static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForRenaming(string dir)
    {
        var h = CreateFileW(dir, 0x10000 /* DELETE */, 7, 0, 3, 0x02000000, 0);
        Assert.False(h.IsInvalid);
        return h;
    }

    [Fact]
    public void A_folder_another_program_could_still_swap_is_refused()
    {
        var sub = Dir("scan", "a"); var f = Make(sub, "f.txt");
        using (OpenForRenaming(sub))
        {
            var (real, why, hold) = PathGuard.CheckFile(f);
            using (hold) Assert.Null(hold);
            Assert.Null(real); Assert.Contains("Another program is using its folder", why);
            var (_, moved, _, skipped) = _cleanup.Recycle([f], 0, [Path.Combine(_root, "scan")]);
            Assert.Equal(0, moved); Assert.Contains("Another program", Assert.Single(skipped).why);
            Assert.True(File.Exists(f));
            Assert.Equal(sub, FileIdentity.RealFolder(sub), ignoreCase: true);      // only looking still works
        }
        var change = _cleanup.Recycle([f], 0, [Path.Combine(_root, "scan")]).change;
        using (OpenForRenaming(sub)) Assert.Contains("another program is using its old folder", _history.Undo(change.Id).note);
        Assert.True(_history.Undo(change.Id).ok);
    }

    [Fact]
    public void A_name_windows_would_shorten_never_costs_another_file()
    {
        var down = Dir("down"); var fresh = Make(down, "tax.txt", 10, 0);
        // "tax.txt." and a folder "old." can only be made by going around Windows' naming rules
        void Odd(string path) { using (var s = new FileStream(@"\\?\" + path, FileMode.CreateNew)) s.Write(new byte[10]); var t = DateTime.Now.AddDays(-400); File.SetCreationTime(@"\\?\" + path, t); File.SetLastWriteTime(@"\\?\" + path, t); File.SetLastAccessTime(@"\\?\" + path, t); }
        var odd = Path.Combine(down, "tax.txt") + "."; var space = Path.Combine(down, "tax.txt") + " ";
        var temp = Dir("temp"); var oddTemp = Path.Combine(temp, "x.tmp") + "."; var oddDir = Path.Combine(down, "old") + " ";
        try
        {
            Odd(odd); Odd(space); Odd(oddTemp);
            Directory.CreateDirectory(@"\\?\" + oddDir); Odd(oddDir + @"\inside.txt");
            Assert.Empty(_cleanup.Scan(new CleanupFolders(temp, down, [down]), 90));
            Assert.Equal([fresh], Cleanup.DriveFiles(down, default).Select(f => f.FullName));
            foreach (var p in new[] { odd, space })
            {
                var (_, moved, _, skipped) = _cleanup.Recycle([p], 0, [down]);          // asked for anyway
                Assert.Equal(0, moved); Assert.Contains("dot or a space", Assert.Single(skipped).why);
            }
            Assert.True(File.Exists(fresh));
        }
        finally
        {
            foreach (var p in new[] { odd, space, oddTemp, oddDir + @"\inside.txt" }) try { File.Delete(@"\\?\" + p); } catch { }
            try { Directory.Delete(@"\\?\" + oddDir); } catch { }
        }
    }

    [Fact]
    public void An_older_cleanup_through_a_linked_folder_the_owner_added_can_be_undone()
    {
        var real = Dir("other-drive", "stuff"); var link = Junction(Path.Combine(_root, "stuff"), real); Make(real, "f.txt");
        var change = _cleanup.Recycle([Path.Combine(link, "f.txt")], 0, [link]).change;
        var now = Assert.Single(History.Read<OlderMoved>(change).Files);
        // before 0.3.2 the path was kept as the owner saw it, and so did the Recycle Bin's own note
        var old = now with { Original = Path.Combine(link, "f.txt") };
        WriteBinNote(old);
        var older = _history.Begin(Cleanup.ChangeKind, "older", [], new { Files = new[] { old } });

        Assert.False(_cleanup.Undo(older).ok);                                         // a link PitStop knows nothing about
        var (ok, note) = new Cleanup(_history) { OlderFolders = () => [link] }.Undo(older);
        Assert.True(ok, note);
        Assert.True(File.Exists(Path.Combine(real, "f.txt")));
    }

    sealed record OlderMoved(List<BinEntry> Files);
    static void WriteBinNote(BinEntry e)
    {
        var name = Encoding.Unicode.GetBytes(e.Original + "\0");
        File.SetAttributes(e.BinInfo, FileAttributes.Normal);
        File.WriteAllBytes(e.BinInfo, [.. BitConverter.GetBytes(2L), .. BitConverter.GetBytes(e.Size), .. BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()), .. BitConverter.GetBytes(e.Original.Length + 1), .. name]);
    }

    [Fact]
    public void An_edited_history_cannot_move_or_delete_files_outside_the_bin()
    {
        var mine = Make(Dir("docs"), "holiday.jpg"); var other = Make(Dir("docs"), "other.txt"); var target = Path.Combine(Dir("scan"), "holiday.jpg");
        (bool ok, string note) Undo(BinEntry e) => _cleanup.Undo(_history.Begin("made-up", "Moved 1 file to the Recycle Bin", [], new { Files = new[] { e }, RealPaths = true }));
        var r = Undo(new(target, mine, other, 10));
        Assert.False(r.ok); Assert.Contains("looks wrong", r.note);
        Assert.True(File.Exists(mine)); Assert.True(File.Exists(other)); Assert.False(File.Exists(target));

        // real files in the bin, but mixed up
        var a = Make(Dir("scan"), "a.txt"); var b = Make(Dir("scan"), "b.txt");
        var change = _cleanup.Recycle([a, b], 0, [Path.Combine(_root, "scan")]).change;
        var files = History.Read<OlderMoved>(change).Files;
        Assert.False(Undo(files[0] with { BinInfo = files[1].BinInfo }).ok);
        Assert.False(Undo(files[0] with { BinInfo = other }).ok);
        Assert.False(Undo(files[0] with { Original = target }).ok);                    // the bin says it's a different file
        Assert.True(File.Exists(other)); Assert.False(File.Exists(target));
        Assert.True(_history.Undo(change.Id).ok);                                      // the true entry still works
        Assert.True(File.Exists(a) && File.Exists(b));
    }

    [Fact]
    public void Protected_places_are_refused_even_as_a_trusted_folder()   // looks only, nothing is moved
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var (_, why, hold) = PathGuard.CheckFile(Path.Combine(win, "win.ini"), [new TrustedRoot(win)]);
        Assert.Null(hold);
        Assert.Contains("won't touch", why);

        var me = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var users = Path.GetDirectoryName(me)!;
        Assert.True(PathGuard.IsProtected(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "App", "x.dat")));
        Assert.True(PathGuard.IsProtected(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "x")));
        Assert.True(PathGuard.IsProtected(@"D:\$RECYCLE.BIN\x"));
        Assert.True(PathGuard.IsProtected(Path.Combine(users, "someone-else-entirely", "Documents", "x.doc")));
        Assert.False(PathGuard.IsProtected(Path.Combine(users, "Public", "Videos", "x.mp4")));
        Assert.False(PathGuard.IsProtected(Path.Combine(me, "Downloads", "x.zip")));
        Assert.False(PathGuard.IsProtected(Path.GetTempPath()));
        Assert.False(PathGuard.IsProtected(@"D:\Windows photos\x.jpg"));
    }

    [Theory]
    [InlineData(0xA0000003, true)]    // junction or mount point
    [InlineData(0xA000000C, true)]    // symbolic link
    [InlineData(0x9000001A, false)]   // OneDrive / cloud files
    [InlineData(0x9000601A, false)]   // OneDrive, another version
    [InlineData(0x80000017, false)]   // Windows' own file compression
    public void Cloud_folders_are_not_links(uint tag, bool link) => Assert.Equal(link, FileIdentity.IsLinkTag(tag));

    [Fact]
    public void Symbolic_links_are_refused_where_the_pc_allows_making_them()
    {
        var precious = Dir("precious"); Make(precious, "f.txt");
        var link = Path.Combine(Dir("scan"), "sym");
        try { Directory.CreateSymbolicLink(link, precious); _links.Add(link); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _out.WriteLine("NOT TESTED: this PC doesn't allow making symbolic links without admin"); return; }
        _out.WriteLine("symbolic links tested");
        Assert.Contains("shortcut", PathGuard.CheckFile(Path.Combine(link, "f.txt"), [new TrustedRoot(Path.Combine(_root, "scan"))]).why);
    }

    [Fact]
    public void A_saved_web_page_does_not_take_its_files_folder_along()
    {
        var dir = Dir("scan"); var page = Make(dir, "page.html"); var extra = Make(Dir("scan", "page_files"), "picture.jpg");
        Assert.Equal(1, _cleanup.Recycle([page], 0, [dir]).moved);
        Assert.True(File.Exists(extra));
    }

    [Fact]
    public void Several_hundred_files_stay_fast()
    {
        var dirs = Enumerable.Range(0, 20).Select(i => Dir("scan", "d" + i)).ToList();
        var files = Enumerable.Range(0, 600).Select(i => Make(dirs[i % 20], $"f{i}.txt")).ToList();
        var sw = Stopwatch.StartNew();
        foreach (var f in files) PathGuard.CheckFile(f, [new TrustedRoot(_root)]).hold!.Dispose();
        _out.WriteLine($"checking 600 files: {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        var (change, moved, _, skipped) = _cleanup.Recycle(files, 0, [_root]);
        _out.WriteLine($"moving 600 files: {sw.ElapsedMilliseconds} ms");
        Assert.Empty(skipped);
        Assert.Equal(600, moved);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30));
        Assert.True(_history.Undo(change.Id).ok);
        Assert.All(files, f => Assert.True(File.Exists(f)));
    }

    [Fact]
    public void Nothing_moves_if_the_plan_cannot_be_written_to_history_first()
    {
        var f = Make(Dir("scan"), "f.txt");
        using (new FileStream(Path.Combine(_root, "h.json.tmp"), FileMode.Create, FileAccess.Write, FileShare.None))   // the history can't be saved
            Assert.ThrowsAny<IOException>(() => _cleanup.Recycle([f], 0, [_root]));
        Assert.True(File.Exists(f));
    }

    [Fact]
    public void A_cleanup_that_stopped_midway_through_a_linked_folder_can_still_be_undone()
    {
        var real = Dir("real"); var link = Junction(Path.Combine(_root, "Downloads"), real); Make(real, "f.txt");
        var change = _cleanup.Recycle([Path.Combine(link, "f.txt")], 0, [link]).change;
        // the same plan, as it looked on disk before the result was noted
        var planned = _history.Begin(Cleanup.ChangeKind, "test", [], new { Planned = new[] { Path.Combine(real, "f.txt") }, RealPaths = true });
        Assert.Contains("f.txt", change.Data);
        var (ok, note) = _cleanup.Undo(planned);
        Assert.True(ok, note);
        Assert.True(File.Exists(Path.Combine(real, "f.txt")));
    }

    // ---------- one file, two names ----------

    List<CleanupItem> Scan(string down, params string[] more) => _cleanup.Scan(new CleanupFolders(Dir("temp"), down, [down, .. more]), 90);

    [Fact]
    public void Two_names_for_one_file_are_not_duplicates_and_are_offered_nowhere()
    {
        var down = Dir("down");
        var a = Make(down, "movie.mp4", 2 * MB, 10); HardLink(Path.Combine(down, "movie again.mp4"), a);   // new: would only show as duplicates
        var old = Make(down, "old.zip", 10); HardLink(Path.Combine(_root, "old-elsewhere.zip"), old);         // old download, other name outside the scan
        var tmp = Make(Dir("temp"), "old.tmp"); HardLink(Path.Combine(_root, "tmp-elsewhere"), tmp);
        Assert.Empty(Scan(down));
    }

    [Fact]
    public void A_real_copy_next_to_a_file_with_two_names_is_still_found()
    {
        var down = Dir("down");
        var a = Make(down, "movie.mp4", 2 * MB, 300, 7); HardLink(Path.Combine(down, "movie again.mp4"), a);
        var copy = Make(down, "movie (1).mp4", 2 * MB, 5, 7);
        var dup = Assert.Single(Scan(down));
        Assert.Equal(copy, dup.Path);
        Assert.True(FileIdentity.Read(dup.DuplicateOf!)!.Value.Key == FileIdentity.Read(a)!.Value.Key);
    }

    [Fact]
    public void A_newer_copy_with_two_names_frees_nothing_so_it_is_not_offered()
    {
        var down = Dir("down");
        Make(down, "movie.mp4", 2 * MB, 30, 7);
        var b = Make(down, "copy.mp4", 2 * MB, 5, 7); HardLink(Path.Combine(_root, "copy-elsewhere.mp4"), b);
        Assert.Empty(Scan(down));
    }

    [Fact]
    public void One_file_reached_by_two_paths_is_not_a_duplicate_of_itself()
    {
        var real = Dir("real"); var link = Junction(Path.Combine(_root, "Downloads"), real);
        Make(real, "movie.mp4", 2 * MB, 10);
        Assert.Empty(Scan(link, real));
        Make(real, "old.mp4", 3 * MB, 300, 5); Make(real, "old (1).mp4", 3 * MB, 200, 5);
        var dup = Assert.Single(Scan(link, real));      // one duplicate, and the kept copy isn't offered under its other path
        Assert.Equal("old (1).mp4", Path.GetFileName(dup.Path));
    }

    [Fact]
    public void Asking_who_a_file_is_stays_cheap()
    {
        var dir = Dir("many");
        var files = Enumerable.Range(0, 2000).Select(i => Make(dir, $"f{i}")).ToList();
        var sw = Stopwatch.StartNew();
        Assert.All(files, f => Assert.Equal(1u, FileIdentity.Read(f)!.Value.Names));
        _out.WriteLine($"2000 files: {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        Assert.Equal(2000, _cleanup.Scan(new CleanupFolders(dir, Dir("down"), []), 90).Count);
        _out.WriteLine($"scan listing 2000 files: {sw.ElapsedMilliseconds} ms");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
    }
}
