using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PitStop.Core;

/// <summary>One file PitStop moved to the Recycle Bin, and where it sits there (so it can be put back).</summary>
public sealed record BinEntry(string Original, string BinData, string BinInfo, long Size);

/// <summary>
/// Moves files to the Recycle Bin (never permanent), finds them there again, and puts them back.
/// Only local fixed drives are used, because USB sticks and network drives have no Recycle Bin.
/// </summary>
public static class RecycleBin
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public nint hwnd; public uint wFunc; public string pFrom; public string? pTo; public ushort fFlags;
        public int fAnyOperationsAborted; public nint hNameMappings; public string? lpszProgressTitle;
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref SHFILEOPSTRUCT op);
    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_NO_CONNECTED_ELEMENTS = 0x2000, FOF_WANTNUKEWARNING = 0x4000;

    /// <summary>Files per call to Windows. Small, so little time passes between checking a file and moving it.</summary>
    const int ChunkSize = 50;

    /// <summary>True if this file's drive has a Recycle Bin PitStop can use.</summary>
    public static bool CanRecycle(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return root is { Length: 3 } && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        catch { return false; }
    }

    /// <summary>
    /// Move files to the Recycle Bin. Returns the ones that really landed there (found again in the bin).
    /// Files that are in use, gone, on a drive without a bin, or not really where their path says are left alone and reported.
    /// The moved entries carry each file's real place (links followed), so putting it back never depends on a link.
    /// <para>What this can't close: Windows moves files by name, so a program that swaps the file itself for another with the
    /// same name in the same folder, in the moment between check and move, gets that other file moved (to the Recycle Bin, so it
    /// can still be put back). The folders can't be swapped in that moment: they're held open until the move is done, and a
    /// file whose folder can't be held is left alone.</para>
    /// </summary>
    public static (List<BinEntry> moved, List<(string path, string why)> skipped) Recycle(IEnumerable<string> paths, nint owner = 0, IReadOnlyCollection<TrustedRoot>? roots = null)
    {
        var skipped = new List<(string, string)>();
        var todo = new List<string>();
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(p)) skipped.Add((p, "It's already gone."));
            else if (!CanRecycle(p)) skipped.Add((p, "Its drive has no Recycle Bin, so PitStop won't touch it."));
            else todo.Add(p);
        }

        var started = DateTime.UtcNow.AddSeconds(-2);
        var ok = new List<(string path, string real)>();
        var sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var chunk in todo.Chunk(ChunkSize))
        {
            var holds = new List<SafeFileHandle>();
            try
            {
                var now = new List<string>();
                foreach (var p in chunk)
                {
                    var (real, why, hold) = PathGuard.CheckFile(p, roots);
                    if (hold is not null) holds.Add(hold);
                    if (why is not null) skipped.Add((p, why));
                    else if (!CanRecycle(real!)) skipped.Add((p, "Its drive has no Recycle Bin, so PitStop won't touch it."));
                    else if (!sent.Add(real!)) skipped.Add((p, "It's the same file as another one you picked."));
                    else { now.Add(real!); ok.Add((p, real!)); }
                }
                if (now.Count > 0) ToBin(now, owner);
            }
            finally { holds.ForEach(h => h.Dispose()); }
        }

        var moved = new List<BinEntry>();
        var found = FindInBin(ok.Select(x => x.real).Where(r => !File.Exists(r)), started);
        foreach (var (p, real) in ok)
        {
            if (File.Exists(real)) skipped.Add((p, "It's in use, so Windows didn't move it."));
            else if (found.TryGetValue(real, out var e)) moved.Add(e);
            else skipped.Add((p, "It left its folder but PitStop couldn't find it in the Recycle Bin."));
        }
        return (moved, skipped);
    }

    static void ToBin(List<string> files, nint owner)
    {
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner, wFunc = FO_DELETE, pFrom = string.Join('\0', files) + "\0\0",
            // NO_CONNECTED_ELEMENTS = don't take a saved web page's "_files" folder along: the owner didn't pick it.
            // ALLOWUNDO = Recycle Bin. WANTNUKEWARNING = if Windows would ever delete permanently instead, it must ask first.
            fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_NO_CONNECTED_ELEMENTS | FOF_WANTNUKEWARNING),
        };
        SHFileOperationW(ref op);
    }

    /// <summary>Put files back where they were. A file that's already back counts as done; a name clash gets " (restored)".
    /// A file whose old folder now leads somewhere else stays in the Recycle Bin. So does an entry that doesn't fit this bin:
    /// the history is an ordinary file any program can edit, and it must never make PitStop move or delete something else.</summary>
    public static (int restored, List<string> problems) Restore(IEnumerable<BinEntry> entries, IReadOnlyCollection<TrustedRoot>? roots = null)
    {
        int n = 0; var problems = new List<string>();
        foreach (var e in entries)
        {
            try
            {
                if (!InThisBin(e))
                {
                    problems.Add($"{Path.GetFileName(e.Original)}: its place in the Recycle Bin looks wrong, so PitStop left it alone.");
                    continue;
                }
                if (!File.Exists(e.BinData))
                {
                    if (File.Exists(e.Original)) { n++; continue; } // put back already (e.g. from the Recycle Bin window)
                    problems.Add($"{Path.GetFileName(e.Original)}: no longer in the Recycle Bin (it may have been emptied).");
                    continue;
                }
                // the bin's own note must name the same file
                if (!string.Equals(ParseInfo(e.BinInfo)?.path, e.Original, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add($"{Path.GetFileName(e.Original)}: the Recycle Bin doesn't list it under that name any more, so PitStop left it there.");
                    continue;
                }
                // Check the part of the path that's still there before making missing folders, then the whole folder, and hold it during the move.
                var dir = Path.GetDirectoryName(Path.GetFullPath(e.Original))!;
                var there = dir;
                while (!Directory.Exists(there) && Path.GetDirectoryName(there) is { } up) there = up;
                string? real, why; SafeFileHandle? hold;
                (real, why, hold) = PathGuard.CheckFolder(there, roots);
                using (hold)
                    if (why is null && there != dir)
                    {
                        // a whole folder can be missing: judge where the file would end up, not just the part that exists
                        if (PathGuard.IsProtected(Path.Combine(real!, Path.GetRelativePath(there, dir)))) why = "protected";
                        else Directory.CreateDirectory(dir);
                    }
                if (why is null) (real, why, hold) = PathGuard.CheckFolder(dir, roots);
                using var held = hold;
                if (why is not null)
                {
                    problems.Add($"{Path.GetFileName(e.Original)}: {(why == PathGuard.BusyWhy ? "another program is using its old folder" : "its old folder now leads somewhere else")}, so PitStop left it in the Recycle Bin.");
                    continue;
                }
                var target = Path.Combine(real!, Path.GetFileName(e.Original));
                if (File.Exists(target))
                    target = Path.Combine(Path.GetDirectoryName(target)!, Path.GetFileNameWithoutExtension(target) + " (restored)" + Path.GetExtension(target));
                File.Move(e.BinData, target);
                try { File.Delete(e.BinInfo); } catch { }
                n++;
            }
            catch (Exception ex) { problems.Add($"{Path.GetFileName(e.Original)}: {ex.Message}"); }
        }
        return (n, problems);
    }

    /// <summary>The two files of one entry ("$R..." and "$I..." with the same ending), directly in this user's own bin on that drive.</summary>
    static bool InThisBin(BinEntry e)
    {
        string data = Path.GetFullPath(e.BinData), info = Path.GetFullPath(e.BinInfo), d = Path.GetFileName(data), i = Path.GetFileName(info);
        var bin = Path.Combine(Path.GetPathRoot(data)!, "$Recycle.Bin", WindowsIdentity.GetCurrent().User!.Value);
        bool In(string f) => string.Equals(Path.GetDirectoryName(f), bin, StringComparison.OrdinalIgnoreCase);
        return In(data) && In(info) && d.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && i.StartsWith("$I", StringComparison.OrdinalIgnoreCase)
            && d[2..].Equals(i[2..], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Look through this user's Recycle Bin for the given original paths, deleted after a moment.</summary>
    public static Dictionary<string, BinEntry> FindInBin(IEnumerable<string> originals, DateTime deletedAfterUtc)
    {
        var want = new HashSet<string>(originals, StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, BinEntry>(StringComparer.OrdinalIgnoreCase);
        if (want.Count == 0) return result;
        string sid = WindowsIdentity.GetCurrent().User!.Value;
        foreach (var root in want.Select(p => Path.GetPathRoot(p)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var dir = Path.Combine(root, "$Recycle.Bin", sid);
            if (!Directory.Exists(dir)) continue;
            foreach (var info in Directory.EnumerateFiles(dir, "$I*"))
            {
                var parsed = ParseInfo(info);
                if (parsed is null) continue;
                var (orig, size, when) = parsed.Value;
                if (when < deletedAfterUtc || !want.Contains(orig)) continue;
                var data = Path.Combine(dir, "$R" + Path.GetFileName(info)[2..]);
                if (!File.Exists(data)) continue;
                if (!result.TryGetValue(orig, out var prev) || File.GetCreationTimeUtc(prev.BinInfo) < File.GetCreationTimeUtc(info))
                    result[orig] = new BinEntry(orig, data, info, size);
            }
        }
        return result;
    }

    /// <summary>Reads a Recycle Bin "$I" file: the original path, size and when it was deleted.</summary>
    public static (string path, long size, DateTime deletedUtc)? ParseInfo(string infoFile)
    {
        try
        {
            var b = File.ReadAllBytes(infoFile);
            if (b.Length < 24) return null;
            long version = BitConverter.ToInt64(b, 0), size = BitConverter.ToInt64(b, 8);
            var when = DateTime.FromFileTimeUtc(BitConverter.ToInt64(b, 16));
            string path;
            if (version == 2) { int chars = BitConverter.ToInt32(b, 24); path = Encoding.Unicode.GetString(b, 28, Math.Max(0, (chars - 1) * 2)); }
            else path = Encoding.Unicode.GetString(b, 24, Math.Min(520, b.Length - 24)).TrimEnd('\0');
            return (path, size, when);
        }
        catch { return null; }
    }
}
