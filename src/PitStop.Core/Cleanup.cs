using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PitStop.Core;

public sealed record CleanupItem(string Path, string Category, long Size, string Detail, string? CloudNote, string? DuplicateOf);

public sealed record CleanupFolders(string Temp, string Downloads, IReadOnlyList<string> DuplicateFolders)
{
    public static CleanupFolders Default(IReadOnlyList<string>? duplicateFolders = null)
    {
        var downloads = KnownFolder.Downloads();
        return new(System.IO.Path.GetTempPath(), downloads,
            duplicateFolders ?? [downloads, Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)]);
    }
}

/// <summary>
/// Finds old temp files, old downloads, leftover installers and duplicate files (looking only), and moves the
/// owner's picks to the Recycle Bin, recorded in the history so they can be put back.
/// </summary>
public sealed class Cleanup(History history) : IUndoer
{
    public const string ChangeKind = "cleanup";
    public string Kind => ChangeKind;

    public const string Temp = "Old temporary files", OldDownloads = "Old downloads", Installers = "Leftover installers", Duplicates = "Duplicate files";
    static readonly string[] InstallerExt = [".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle"];
    const long MinDuplicateSize = 1024 * 1024;

    /// <summary>Look only. Progress reports real steps (0-100) with a plain sentence.</summary>
    public List<CleanupItem> Scan(CleanupFolders f, int downloadsOlderThanDays, int tempOlderThanDays = 7,
        IProgress<(int pct, string text)>? progress = null, CancellationToken ct = default)
    {
        var items = new List<CleanupItem>();
        var now = DateTime.Now;

        progress?.Report((5, "Looking at temporary files…"));
        foreach (var file in Files(f.Temp, ct))
        {
            var age = now - Newest(file);
            if (age.TotalDays >= tempOlderThanDays)
                items.Add(new(file.FullName, Temp, file.Length, $"Not touched for {Days(age)}", Cloud(file), null));
        }

        progress?.Report((30, "Looking at your Downloads folder…"));
        var downloadsTop = Path.GetFullPath(f.Downloads).TrimEnd('\\');
        foreach (var file in UserFiles(f.Downloads, ct))
        {
            var downloaded = file.CreationTime < file.LastWriteTime ? file.CreationTime : file.LastWriteTime;
            var age = now - downloaded;
            bool topLevel = string.Equals(file.DirectoryName?.TrimEnd('\\'), downloadsTop, StringComparison.OrdinalIgnoreCase);
            if (topLevel && InstallerExt.Contains(file.Extension, StringComparer.OrdinalIgnoreCase))
                items.Add(new(file.FullName, Installers, file.Length, $"Installer, downloaded {Days(age)} ago", Cloud(file), null));
            else if (age.TotalDays >= downloadsOlderThanDays)
                items.Add(new(file.FullName, OldDownloads, file.Length, $"Downloaded {Days(age)} ago", Cloud(file), null));
        }

        progress?.Report((55, "Looking for duplicate files…"));
        items.AddRange(FindDuplicates(f.DuplicateFolders, progress, ct));
        progress?.Report((100, "Done"));
        return items;
    }

    IEnumerable<CleanupItem> FindDuplicates(IReadOnlyList<string> folders, IProgress<(int, string)>? progress, CancellationToken ct)
    {
        var files = folders.Where(Directory.Exists).SelectMany(d => UserFiles(d, ct))
            .Where(fi => fi.Length >= MinDuplicateSize && !IsCloudOnly(fi))   // never open online-only cloud files (it would download them)
            .DistinctBy(fi => fi.FullName, StringComparer.OrdinalIgnoreCase)
            .GroupBy(fi => fi.Length).Where(g => g.Count() > 1).ToList();
        int done = 0;
        foreach (var sameSize in files)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((55 + 44 * done++ / Math.Max(1, files.Count), $"Comparing files ({done} of {files.Count} groups)…"));
            // quick check first (start + end of the file), full read only for files that still look the same
            var maybe = sameSize.GroupBy(QuickHash).Where(g => g.Key is not null && g.Count() > 1).SelectMany(g => g);
            foreach (var same in maybe.GroupBy(Hash).Where(g => g.Key is not null && g.Count() > 1))
            {
                var keep = same.OrderBy(fi => fi.CreationTime).First();   // keep the oldest copy
                foreach (var dup in same.Where(fi => fi != keep))
                    yield return new(dup.FullName, Duplicates, dup.Length, $"Same as {keep.Name} in {ShortDir(keep.DirectoryName)}", Cloud(dup), keep.FullName);
            }
        }
    }

    static string? QuickHash(FileInfo fi)
    {
        try
        {
            using var s = fi.OpenRead();
            var buf = new byte[128 * 1024];
            int n = s.ReadAtLeast(buf.AsSpan(0, 64 * 1024), 64 * 1024, throwOnEndOfStream: false);
            if (fi.Length > 128 * 1024) { s.Seek(-64 * 1024, SeekOrigin.End); n += s.ReadAtLeast(buf.AsSpan(n, 64 * 1024), 64 * 1024, false); }
            return Convert.ToHexString(SHA256.HashData(buf.AsSpan(0, n)));
        }
        catch { return null; }
    }

    static string? Hash(FileInfo fi)
    {
        try { using var s = fi.OpenRead(); return Convert.ToHexString(SHA256.HashData(s)); }
        catch { return null; }
    }

    // ---------- making the change ----------

    sealed record Moved(List<BinEntry> Files);

    /// <summary>Move the picked files to the Recycle Bin. Recorded first; afterwards the record lists exactly what moved.</summary>
    public (Change change, int moved, long bytes, List<(string path, string why)> skipped) Recycle(IReadOnlyCollection<string> paths, nint owner = 0)
    {
        var names = paths.Take(30).Select(System.IO.Path.GetFileName).Select(n => n ?? "").ToList();
        if (paths.Count > 30) names.Add($"…and {paths.Count - 30} more");
        var change = history.Begin(ChangeKind, $"Moved {paths.Count} file{(paths.Count == 1 ? "" : "s")} to the Recycle Bin", names, new { Planned = paths });
        var (moved, skipped) = RecycleBin.Recycle(paths, owner);
        long bytes = moved.Sum(m => m.Size);
        var state = moved.Count == paths.Count ? ChangeState.Done : moved.Count == 0 ? ChangeState.Failed : ChangeState.PartlyDone;
        change = history.Finish(change.Id, state,
            skipped.Count == 0 ? $"{Explain.Bytes(bytes)} moved. Space is freed when you empty the Recycle Bin." : $"{moved.Count} moved, {skipped.Count} left alone.",
            new Moved(moved));
        return (change, moved.Count, bytes, skipped);
    }

    public (bool ok, string note) Undo(Change c)
    {
        var files = History.Read<Moved>(c).Files;
        var (n, problems) = RecycleBin.Restore(files);
        return problems.Count == 0
            ? (true, $"Put back {n} file{(n == 1 ? "" : "s")} where they were.")
            : (false, $"Put back {n} of {files.Count}. " + string.Join(" ", problems.Take(5)) + (problems.Count > 5 ? $" (+{problems.Count - 5} more)" : ""));
    }

    // ---------- helpers ----------

    static IEnumerable<FileInfo> Files(string dir, CancellationToken ct)
    {
        if (!Directory.Exists(dir)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
        IEnumerator<FileInfo> e;
        try { e = new DirectoryInfo(dir).EnumerateFiles("*", opts).GetEnumerator(); } catch { yield break; }
        using (e)
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                FileInfo? fi;
                try { if (!e.MoveNext()) yield break; fi = e.Current; } catch { continue; }
                yield return fi;
            }
    }

    /// <summary>
    /// Files that belong to the owner, skipping any folder that holds a program or game (it has .exe/.dll files —
    /// games ship duplicate files on purpose and removing them breaks the game) and hidden folders.
    /// Files sitting directly in the starting folder are always included.
    /// </summary>
    static IEnumerable<FileInfo> UserFiles(string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) yield break;
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.ReparsePoint };
        var stack = new Stack<(DirectoryInfo dir, bool isRoot)>();
        stack.Push((new DirectoryInfo(root), true));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, isRoot) = stack.Pop();
            List<FileInfo> files; List<DirectoryInfo> subs;
            try { files = dir.EnumerateFiles("*", opts).ToList(); subs = dir.EnumerateDirectories("*", opts).ToList(); }
            catch { continue; }
            if (!isRoot && files.Any(fi => ProgramExt.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase))) continue; // a program/game folder: hands off
            foreach (var fi in files) yield return fi;
            foreach (var sub in subs)
                if (!sub.Name.StartsWith('.') && (sub.Attributes & FileAttributes.Hidden) == 0 && !SkipFolderNames.Contains(sub.Name))
                    stack.Push((sub, false));
        }
    }

    static readonly string[] ProgramExt = [".exe", ".dll", ".pak", ".sys"];
    static readonly HashSet<string> SkipFolderNames = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "steamapps", "Games", "Program Files", "AppData" };

    static DateTime Newest(FileInfo f) => new[] { f.LastWriteTime, f.CreationTime, f.LastAccessTime }.Max();

    const FileAttributes Offline = FileAttributes.Offline, RecallOnOpen = (FileAttributes)0x40000, RecallOnData = (FileAttributes)0x400000,
        Pinned = (FileAttributes)0x80000, Unpinned = (FileAttributes)0x100000;

    static bool IsCloudOnly(FileInfo f) => (f.Attributes & (Offline | RecallOnOpen | RecallOnData)) != 0;

    static readonly string[] CloudRoots = new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
        .Select(Environment.GetEnvironmentVariable).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!.TrimEnd('\\') + "\\").ToArray();

    static string? Cloud(FileInfo f)
    {
        bool inCloudFolder = CloudRoots.Any(r => f.FullName.StartsWith(r, StringComparison.OrdinalIgnoreCase));
        bool cloudFile = (f.Attributes & (Offline | RecallOnOpen | RecallOnData | Pinned | Unpinned)) != 0;
        return inCloudFolder || cloudFile ? "In a cloud folder: recycling it also removes it from your cloud and your other devices." : null;
    }

    static string Days(TimeSpan t) => t.TotalDays >= 365 * 2 ? $"{(int)(t.TotalDays / 365)} years" : t.TotalDays >= 60 ? $"{(int)(t.TotalDays / 30)} months" : $"{Math.Max(1, (int)t.TotalDays)} days";
    static string ShortDir(string? d) => d is null ? "" : System.IO.Path.GetFileName(d.TrimEnd('\\')) is { Length: > 0 } n ? n : d;
}

/// <summary>Where Windows really keeps the Downloads folder (people move it).</summary>
public static class KnownFolder
{
    [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token, out nint path);
    static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    public static string Downloads()
    {
        if (SHGetKnownFolderPath(DownloadsId, 0, 0, out var p) == 0)
            try { return Marshal.PtrToStringUni(p)!; } finally { Marshal.FreeCoTaskMem(p); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }
}
