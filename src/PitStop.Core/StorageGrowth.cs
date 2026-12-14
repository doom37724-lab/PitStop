using System.Runtime.InteropServices;
using System.Text.Json;

namespace PitStop.Core;

/// <summary>One folder in a saved summary: its place on the drive (like "Users\Videos"), its size, and whether it was measured fully.</summary>
public sealed record FolderSize(string Path, long Bytes, bool Partial);

/// <summary>
/// The small summary PitStop keeps of a finished scan of a whole drive, to compare with the next one.
/// <paramref name="VolumeId"/> tells drives apart when a drive letter moves to another drive (null when Windows couldn't say).
/// </summary>
public sealed record DriveSummary(string Drive, string? VolumeId, DateTime ScanUtc, long Bytes, bool Partial, List<FolderSize> Folders);

/// <summary>
/// One line of "What grew?". Kind: "grew" (measured fully both times), "new" (not in the last summary: new, or too small to be
/// saved then), "moved" (looks moved or renamed from <paramref name="MovedFrom"/>: not growth), "cantTell" (not measured fully in one
/// of the scans, so the numbers are only "at least").
/// </summary>
public sealed record GrowthItem(string Path, string Name, long Before, long Now, string Kind, string? MovedFrom)
{
    public long Change => Now - Before;
}

/// <summary>
/// State: "first" (nothing saved yet for this drive), "otherDrive" (the letter now belongs to another drive), "unsure" (PitStop
/// couldn't check it's the same drive), "compared". TotalChange is null when the drive couldn't be measured fully in either scan.
/// </summary>
public sealed record GrowthResult(string State, DateTime? SinceUtc, long? TotalChange, List<GrowthItem> Items, int SmallChanges);

/// <summary>
/// "What grew?" in Storage. After the owner scans a whole drive, PitStop compares it with its last scan of the same drive.
/// Only a small summary is kept on this PC (see the limits below and docs/design.md). It holds folder names, so it never goes
/// into the test report or the error list, and the owner can delete it. It only shows: nothing here deletes or moves anything,
/// and nothing is scanned in the background.
/// </summary>
public sealed class StorageGrowth(string folder)
{
    public const string FileName = "storage-summary.json";
    /// <summary>Folders down to this many levels below the drive are kept (C:\Users\Name\Videos is 3).</summary>
    public const int MaxDepth = 3;
    /// <summary>Only folders at least this big are kept.</summary>
    public const long MinFolder = 50L << 20;
    /// <summary>At most this many folders per drive (the biggest), and this many drives.</summary>
    public const int MaxFolders = 1500, MaxDrives = 26;
    /// <summary>A change smaller than this is "about the same".</summary>
    public const long Small = 100L << 20;
    /// <summary>The whole file is never bigger than this; a bigger one isn't PitStop's and is ignored.</summary>
    public const int MaxFileBytes = 2 << 20;
    const int MaxPathChars = 260, MaxShown = 20;

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    static readonly object Lock = new();
    static int _deletes;
    string FilePath => System.IO.Path.Combine(folder, FileName);

    internal sealed record FileShape(int Version, List<DriveSummary>? Drives);

    // swapped by the tests to act out a busy or damaged file without a real lock
    internal Func<string, string> ReadText { get; init; } = File.ReadAllText;
    internal Action<string, string> WriteText { get; init; } = (path, text) =>
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    };

    /// <summary>Is anything saved? (For the Delete button.)</summary>
    public bool HasSaved { get { lock (Lock) return File.Exists(FilePath); } }

    /// <summary>
    /// Goes up by one each time the owner deletes the summary. A scan that started before a delete doesn't save afterwards, so
    /// "Delete" is never undone by a scan that was still running.
    /// </summary>
    public int Deletes { get { lock (Lock) return _deletes; } }

    /// <summary>Deletes the saved summary. True when nothing is left.</summary>
    public bool Delete()
    {
        lock (Lock)
        {
            _deletes++;
            try { File.Delete(FilePath); File.Delete(FilePath + ".tmp"); return !File.Exists(FilePath); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The saved summaries; an empty list when there's none or the file is damaged. Throws IOException when it's busy.</summary>
    List<DriveSummary> ReadAll()
    {
        if (!File.Exists(FilePath)) return [];
        if (new FileInfo(FilePath).Length > MaxFileBytes) return [];
        string text = ReadText(FilePath);
        try
        {
            var f = JsonSerializer.Deserialize<FileShape>(text, Json);
            if (f is not { Version: 1, Drives: not null }) return [];
            return f.Drives.Where(d => d is not null && IsDrive(d.Drive) && d.Folders is not null && d.Bytes >= 0)
                .Select(d => d with { Folders = d.Folders.Where(x => x is { Path.Length: > 0 and <= MaxPathChars, Bytes: >= 0 }).Take(MaxFolders).ToList() })
                .GroupBy(d => d.Drive, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(MaxDrives).ToList();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { return []; }
    }

    static bool IsDrive(string? d) => d is { Length: 2 } && char.IsAsciiLetter(d[0]) && d[1] == ':';

    /// <summary>The drive part of a root like "C:\" ("C:"), or null when it isn't a whole drive.</summary>
    public static string? DriveOf(string path)
    {
        var p = path.TrimEnd('\\', '/');
        return IsDrive(p) ? char.ToUpperInvariant(p[0]) + ":" : null;
    }

    /// <summary>
    /// The summary of a finished scan: folders down to <see cref="MaxDepth"/> levels, at least <see cref="MinFolder"/>, biggest first,
    /// at most <see cref="MaxFolders"/>. <paramref name="folders"/> are full paths with their sizes.
    /// </summary>
    public static DriveSummary Summarize(string drive, string? volumeId, DateTime scanUtc, long bytes, bool partial, IEnumerable<(string path, long bytes, bool partial)> folders)
    {
        string root = drive.TrimEnd('\\') + "\\";
        var keep = folders
            .Where(f => f.path.StartsWith(root, StringComparison.OrdinalIgnoreCase) && f.path.Length > root.Length && (f.bytes >= MinFolder || f.partial))   // one that couldn't be read is kept, so it isn't called new when it can be
            .Select(f => new FolderSize(f.path[root.Length..].TrimEnd('\\'), f.bytes, f.partial))
            .Where(f => f.Path.Length <= MaxPathChars && f.Path.Count(c => c == '\\') < MaxDepth && !f.Path.Any(char.IsControl))
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(f => f.Bytes).Take(MaxFolders).ToList();
        return new(drive.TrimEnd('\\').ToUpperInvariant(), volumeId, scanUtc, bytes, partial, keep);
    }

    /// <summary>The last saved summary of a drive, or null. Throws IOException when the file is busy.</summary>
    public DriveSummary? Last(string drive) { lock (Lock) return ReadAll().FirstOrDefault(d => d.Drive.Equals(drive, StringComparison.OrdinalIgnoreCase)); }

    /// <summary>
    /// Compares a finished scan with the last one of the same drive, then keeps the new summary in its place.
    /// When the file is busy nothing is compared or saved (null): the screen just shows no "What grew?" this time.
    /// <paramref name="deletesAtStart"/> is <see cref="Deletes"/> from when the scan started: if the owner deleted the summary since,
    /// nothing is compared or saved (null). <paramref name="stillThere"/> says whether a folder (full path) is still on the drive.
    /// </summary>
    public GrowthResult? CompareAndRemember(DriveSummary now, int? deletesAtStart = null, Func<string, bool>? stillThere = null)
    {
        lock (Lock)
        {
            if (deletesAtStart is int d0 && d0 != _deletes) return null;
            try
            {
                var all = ReadAll();
                var old = all.FirstOrDefault(d => d.Drive.Equals(now.Drive, StringComparison.OrdinalIgnoreCase));
                var result = Compare(old, now, stillThere);
                all.RemoveAll(d => d.Drive.Equals(now.Drive, StringComparison.OrdinalIgnoreCase));
                all.Insert(0, now);   // first, so it's never the one left out
                // the newest drives stay when there are too many; the file stays under its limit
                all = all.OrderByDescending(d => d.ScanUtc).Take(MaxDrives).ToList();
                string text = JsonSerializer.Serialize(new FileShape(1, all), Json);
                static int Size(string t) => System.Text.Encoding.UTF8.GetByteCount(t);
                while (Size(text) > MaxFileBytes / 2 && all.Count > 1) { all.RemoveAt(all.Count - 1); text = JsonSerializer.Serialize(new FileShape(1, all), Json); }
                if (Size(text) <= MaxFileBytes / 2)
                {
                    Directory.CreateDirectory(folder);
                    WriteText(FilePath, text);
                }
                return result;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
    }

    /// <summary>
    /// What grew between two scans of a drive. Reads and writes nothing itself; <paramref name="stillThere"/> (a full path) tells a
    /// folder that is gone from one that only got smaller than the size that's kept, so a shrunk folder never "moved".
    /// </summary>
    public static GrowthResult Compare(DriveSummary? old, DriveSummary now, Func<string, bool>? stillThere = null)
    {
        if (old is null) return new("first", null, null, [], 0);
        if (old.VolumeId is not null && now.VolumeId is not null && old.VolumeId != now.VolumeId) return new("otherDrive", old.ScanUtc, null, [], 0);
        if (old.VolumeId is null || now.VolumeId is null) return new("unsure", old.ScanUtc, null, [], 0);
        long? total = old.Partial || now.Partial ? null : now.Bytes - old.Bytes;

        var before = old.Folders.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var after = now.Folders.GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        // gone since the last scan (or shrunk below the size that's kept): a new folder of about the same size looks moved or renamed
        string root = now.Drive + "\\";
        var gone = before.Values.Where(b => !after.ContainsKey(b.Path) && !SafeThere(stillThere, root + b.Path)).ToList();
        // folders that weren't measured fully, with no smaller such folder known inside them: what's missing may be anywhere in them
        var partly = before.Values.Where(b => b.Partial).ToList();
        var unread = partly.Where(b => !partly.Any(x => Inside(x.Path, b.Path))).ToList();
        var candidates = new List<GrowthItem>();
        int small = 0;
        foreach (var a in after.Values)
        {
            if (before.TryGetValue(a.Path, out var b))
            {
                long change = a.Bytes - b.Bytes;
                if (change <= 0) continue;                 // got smaller or stayed the same: not growth
                if (change < Small) { small++; continue; }
                candidates.Add(new(root + a.Path, Name(a.Path), b.Bytes, a.Bytes, a.Partial || b.Partial ? "cantTell" : "grew", null));
            }
            else
            {
                if (a.Bytes < Small) continue;
                var twin = gone.Where(g => !g.Partial && !a.Partial && Similar(g.Bytes, a.Bytes))
                    .OrderBy(g => SameName(g.Path, a.Path) ? 0 : 1).ThenBy(g => Math.Abs(g.Bytes - a.Bytes)).FirstOrDefault();
                if (twin is not null) { gone.Remove(twin); candidates.Add(new(root + a.Path, Name(a.Path), twin.Bytes, a.Bytes, "moved", root + twin.Path)); }
                else candidates.Add(new(root + a.Path, Name(a.Path), 0, a.Bytes, a.Partial || unread.Any(u => Inside(a.Path, u.Path)) ? "cantTell" : "new", null));
            }
        }

        // a folder inside one that was moved or renamed is explained by it
        var moved = candidates.Where(c => c.Kind == "moved").ToList();
        candidates.RemoveAll(c => c.Kind != "moved" && moved.Any(m => Inside(c.Path, m.Path)));
        candidates.RemoveAll(c => c.Kind == "moved" && moved.Any(m => m != c && Inside(c.Path, m.Path)));
        // a folder whose growth is mostly in a folder inside it: show the inner one only (deepest first)
        var growth = candidates.Where(c => c.Kind != "moved").OrderByDescending(c => c.Path.Count(ch => ch == '\\')).ToList();
        var dropped = new HashSet<GrowthItem>();
        foreach (var p in growth)
        {
            var nearest = candidates.Where(c => c != p && Inside(c.Path, p.Path) && !candidates.Any(m => m != c && m != p && Inside(c.Path, m.Path) && Inside(m.Path, p.Path)));
            // a folder moved here from elsewhere explains its whole size; one moved within this folder only what it grew
            long covered = nearest.Sum(c => c.Kind == "moved" && !Inside(c.MovedFrom!, p.Path) ? c.Now : c.Change);
            if (p.Change > 0 && covered >= p.Change * 8 / 10) dropped.Add(p);
        }
        var items = candidates.Where(c => !dropped.Contains(c))
            .OrderBy(c => c.Kind == "moved" ? 1 : 0).ThenByDescending(c => c.Kind == "moved" ? c.Now : c.Change)
            .Take(MaxShown).ToList();
        return new("compared", old.ScanUtc, total, items, small);
    }

    static bool SafeThere(Func<string, bool>? stillThere, string path)
    {
        if (stillThere is null) return false;
        try { return stillThere(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    static bool Similar(long a, long b) => Math.Abs(a - b) <= Math.Max(Small / 2, Math.Max(a, b) / 20);
    static bool SameName(string a, string b) => Name(a).Equals(Name(b), StringComparison.OrdinalIgnoreCase);
    static string Name(string p) { int i = p.LastIndexOf('\\'); return i < 0 ? p : p[(i + 1)..]; }
    static bool Inside(string inner, string outer) => inner.Length > outer.Length + 1 && inner.StartsWith(outer + "\\", StringComparison.OrdinalIgnoreCase);

    // ---------- which drive this is ----------

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string root, nint name, uint nameSize, out uint serial, out uint maxComponent, out uint flags, nint fsName, uint fsNameSize);

    /// <summary>The drive's serial number, which changes when the letter moves to another drive; null when Windows can't say.</summary>
    public static string? VolumeIdOf(string root)
    {
        try { return GetVolumeInformationW(root.TrimEnd('\\') + "\\", 0, 0, out var serial, out _, out _, 0, 0) ? serial.ToString("X8") : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }
}
