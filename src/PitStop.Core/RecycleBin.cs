using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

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
    const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400, FOF_WANTNUKEWARNING = 0x4000;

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
    /// Files that are in use, gone, or on a drive without a bin are left alone and reported.
    /// </summary>
    public static (List<BinEntry> moved, List<(string path, string why)> skipped) Recycle(IEnumerable<string> paths, nint owner = 0)
    {
        var skipped = new List<(string, string)>();
        var ok = new List<string>();
        foreach (var p in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(p)) skipped.Add((p, "It's already gone."));
            else if (!CanRecycle(p)) skipped.Add((p, "Its drive has no Recycle Bin, so PitStop won't touch it."));
            else ok.Add(p);
        }

        var started = DateTime.UtcNow.AddSeconds(-2);
        foreach (var chunk in ok.Chunk(400))
        {
            var op = new SHFILEOPSTRUCT
            {
                hwnd = owner, wFunc = FO_DELETE, pFrom = string.Join('\0', chunk) + "\0\0",
                // ALLOWUNDO = Recycle Bin. WANTNUKEWARNING = if Windows would ever delete permanently instead, it must ask first.
                fFlags = (ushort)(FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT | FOF_WANTNUKEWARNING),
            };
            SHFileOperationW(ref op);
        }

        var moved = new List<BinEntry>();
        var found = FindInBin(ok.Where(p => !File.Exists(p)), started);
        foreach (var p in ok)
        {
            if (File.Exists(p)) skipped.Add((p, "It's in use, so Windows didn't move it."));
            else if (found.TryGetValue(p, out var e)) moved.Add(e);
            else skipped.Add((p, "It left its folder but PitStop couldn't find it in the Recycle Bin."));
        }
        return (moved, skipped);
    }

    /// <summary>Put files back where they were. A file that's already back counts as done; a name clash gets " (restored)".</summary>
    public static (int restored, List<string> problems) Restore(IEnumerable<BinEntry> entries)
    {
        int n = 0; var problems = new List<string>();
        foreach (var e in entries)
        {
            try
            {
                if (!File.Exists(e.BinData))
                {
                    if (File.Exists(e.Original)) { n++; continue; } // put back already (e.g. from the Recycle Bin window)
                    problems.Add($"{Path.GetFileName(e.Original)}: no longer in the Recycle Bin (it may have been emptied).");
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(e.Original)!);
                var target = e.Original;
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
