using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace PitStop.Core;

public sealed record CleanupItem(string Path, string Category, long Size, string Detail, string? CloudNote, string? DuplicateOf);

public sealed record CleanupFolders(string Temp, string Downloads, IReadOnlyList<string> DuplicateFolders)
{
    /// <summary>Drives to look across for big old files and duplicates (empty = don't). Defaults to every fixed drive.</summary>
    public IReadOnlyList<string> Drives { get; init; } = [];

    public static IReadOnlyList<string> FixedDrives() =>
        DriveInfo.GetDrives().Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady; } catch { return false; } }).Select(d => d.RootDirectory.FullName).ToList();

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

    public const string Temp = "Old temporary files", OldDownloads = "Old downloads", Installers = "Leftover installers", Duplicates = "Duplicate files",
        BigOld = "Big old files";
    static readonly string[] InstallerExt = [".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle"];
    const long MinDuplicateSize = 1024 * 1024;           // in Downloads / Desktop / folders the owner added
    const long MinDriveDuplicateSize = 10 * 1024 * 1024; // across whole drives
    const long MinBigFile = 500L * 1024 * 1024;
    const int BigFileDays = 180;
    /// <summary>Big files that are in use even when they look untouched (virtual PCs, mail stores): never listed as "big old".</summary>
    static readonly string[] InUseExt = [".vhd", ".vhdx", ".vmdk", ".vdi", ".qcow2", ".avhdx", ".pst", ".ost", ".sparsebundle"];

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

        progress?.Report((40, "Looking in the folders you picked…"));
        var candidates = f.DuplicateFolders.Where(Directory.Exists).SelectMany(d => UserFiles(d, ct)).Where(fi => fi.Length >= MinDuplicateSize).ToList();

        // every drive: big files nobody changed in a long time, and big duplicates
        var listed = items.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int d = 0; d < f.Drives.Count; d++)
        {
            var drive = f.Drives[d];
            int seen = 0;
            foreach (var fi in DriveFiles(drive, ct))
            {
                if (++seen % 2000 == 0) progress?.Report((40 + 30 * d / f.Drives.Count, $"Looking across drive {drive.TrimEnd('\\')} ({seen:N0} files so far)…"));
                if (fi.Length >= MinDriveDuplicateSize) candidates.Add(fi);
                if (fi.Length < MinBigFile || listed.Contains(fi.FullName) || InUseExt.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase)) continue;
                var changed = fi.LastWriteTime > fi.CreationTime ? fi.LastWriteTime : fi.CreationTime;
                var age = now - changed;
                if (age.TotalDays >= BigFileDays)
                    items.Add(new(fi.FullName, BigOld, fi.Length, $"Not changed for {Days(age)}. PitStop can't tell when it was last opened.", Cloud(fi), null));
            }
        }

        progress?.Report((70, "Looking for duplicate files…"));
        var dups = FindDuplicates(candidates, progress, ct).ToList();
        var dupPaths = dups.Select(x => x.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var keptPaths = dups.Select(x => x.DuplicateOf!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // A duplicate is shown once, as a duplicate. The copy PitStop keeps is not offered anywhere else,
        // so ticking two lists can never send both copies to the Recycle Bin.
        items.RemoveAll(i => dupPaths.Contains(i.Path) || keptPaths.Contains(i.Path));
        items.AddRange(dups);
        progress?.Report((100, "Done"));
        return items;
    }

    IEnumerable<CleanupItem> FindDuplicates(IEnumerable<FileInfo> candidates, IProgress<(int, string)>? progress, CancellationToken ct)
    {
        var files = candidates
            .Where(fi => !IsCloudOnly(fi))   // never open online-only cloud files (it would download them)
            .DistinctBy(fi => fi.FullName, StringComparer.OrdinalIgnoreCase)
            .GroupBy(fi => fi.Length).Where(g => g.Count() > 1).ToList();
        int done = 0;
        foreach (var sameSize in files)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report((70 + 29 * done++ / Math.Max(1, files.Count), $"Comparing files ({done} of {files.Count} groups)…"));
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

    sealed record Moved(List<BinEntry>? Files);
    /// <summary>What <see cref="Recycle"/> records before it starts (so a crash midway can still be undone).</summary>
    sealed record PlannedFiles(List<string>? Planned);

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
        if (files is null)
        {
            // PitStop stopped before it could note what moved: find the planned files in the Recycle Bin instead.
            var planned = History.Read<PlannedFiles>(c).Planned ?? [];
            var found = RecycleBin.FindInBin(planned.Where(p => !File.Exists(p)), c.When.ToUniversalTime().AddSeconds(-2));
            files = found.Values.ToList();
            if (files.Count == 0) return (true, "Nothing from this change was in the Recycle Bin, so there was nothing to put back.");
        }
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
        int failures = 0;
        using (e)
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                FileInfo? fi;
                try { if (!e.MoveNext()) yield break; fi = e.Current; failures = 0; }
                catch { if (++failures >= 100) yield break; continue; } // a folder that keeps failing (e.g. it vanished): stop, don't spin
                yield return fi;
            }
    }

    /// <summary>
    /// Files that belong to the owner, skipping any folder that holds a program or game (it has .exe/.dll files —
    /// games ship duplicate files on purpose and removing them breaks the game), project folders and hidden folders.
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
            if (!isRoot && IsHandsOff(files, subs)) continue; // a program/game folder or a project folder (code, Obsidian vault): hands off
            foreach (var fi in files) yield return fi;
            foreach (var sub in subs)
                if (!sub.Name.StartsWith('.') && (sub.Attributes & FileAttributes.Hidden) == 0 && !SkipFolderNames.Contains(sub.Name))
                    stack.Push((sub, false));
        }
    }

    /// <summary>
    /// Every file on a drive that could be the owner's, skipping: Windows and program folders, AppData, the Recycle Bin,
    /// program/game folders (.exe/.dll inside), project folders (code, game projects, Obsidian vaults), hidden and system folders.
    /// </summary>
    public static IEnumerable<FileInfo> DriveFiles(string root, CancellationToken ct)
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
            if (!isRoot && IsHandsOff(files, subs)) continue;
            foreach (var fi in files) yield return fi;
            foreach (var sub in subs)
                if (!sub.Name.StartsWith('.') && !sub.Name.StartsWith('$') && (sub.Attributes & FileAttributes.Hidden) == 0
                    && !SkipFolderNames.Contains(sub.Name) && !DriveSkipNames.Contains(sub.Name))
                    stack.Push((sub, false));
        }
    }

    /// <summary>A program/game folder or a project folder: PitStop never suggests removing anything inside it.</summary>
    public static bool IsHandsOff(List<FileInfo> files, List<DirectoryInfo> subs) =>
        files.Any(fi => ProgramExt.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase) || ProjectFiles.Contains(fi.Name) || ProjectExt.Contains(fi.Extension, StringComparer.OrdinalIgnoreCase))
        || subs.Any(d => ProjectDirs.Contains(d.Name));

    /// <summary>Programs, game files, mods, scripts and AI model files: a folder holding any of these belongs to a program, game or tool.</summary>
    static readonly string[] ProgramExt = [".exe", ".dll", ".pak", ".sys", ".jar", ".py", ".ps1", ".bat", ".cmd", ".onnx", ".gguf", ".safetensors", ".ckpt", ".pth", ".pt"];
    static readonly HashSet<string> SkipFolderNames = new(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "steamapps", "Games", "Program Files", "AppData", "SteamLibrary", "Epic Games", "XboxGames", "GOG Games", "Riot Games", "WindowsApps", "curseforge", ".minecraft", "Modrinth", "PrismLauncher", "mods", "LM Studio", ".lmstudio", "models", "My Games", "Saved Games" };
    static readonly HashSet<string> DriveSkipNames = new(StringComparer.OrdinalIgnoreCase)
        { "Windows", "Windows.old", "Program Files (x86)", "ProgramData", "System Volume Information", "Recovery", "PerfLogs", "Config.Msi",
          "MSOCache", "OneDriveTemp", "Intel", "AMD", "NVIDIA", "Drivers", "inetpub", "msys64", "cygwin64", "Python", "venv", ".venv", "__pycache__" };
    static readonly HashSet<string> ProjectFiles = new(StringComparer.OrdinalIgnoreCase)
        { "project.godot", "package.json", "Cargo.toml", "pyproject.toml", "go.mod", "CMakeLists.txt", "pom.xml", "build.gradle", "Makefile" };
    static readonly string[] ProjectExt = [".sln", ".slnx", ".csproj", ".uproject"];
    static readonly HashSet<string> ProjectDirs = new(StringComparer.OrdinalIgnoreCase) { ".git", ".obsidian", ".godot", ".vs", ".idea", "ProjectSettings" };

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
