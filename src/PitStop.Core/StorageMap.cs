namespace PitStop.Core;

public sealed record StorageEntry(string Name, string Path, bool IsFolder, long Bytes, long Files, bool Partial);

public sealed record StorageLevel(string Path, long Bytes, long Files, bool Partial, List<StorageEntry> Entries)
{
    /// <summary>Everything in it was measured just now (nothing came from an earlier look), so it's a real new scan.</summary>
    public bool Fresh { get; init; }
}

/// <summary>
/// "What's taking up space?" like File Explorer, but with folder sizes. Looks only.
/// Measuring a folder walks everything inside it once and remembers the size of every folder a few levels down,
/// so clicking into them afterwards is instant. Deeper folders are measured when you open them.
/// Shortcuts/links (junctions) aren't followed, so nothing is counted twice.
/// </summary>
public sealed class StorageMap
{
    const int RememberDepth = 4;
    readonly Dictionary<string, (long bytes, long files, bool partial)> _sizes = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    static readonly EnumerationOptions Opts = new() { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };

    public void Forget() { lock (_lock) _sizes.Clear(); }

    /// <summary>The folders and files directly inside <paramref name="path"/>, biggest first, with full sizes.</summary>
    public StorageLevel Open(string path, IProgress<(long files, string where)>? progress = null, CancellationToken ct = default)
    {
        path = Norm(path);
        var dir = new DirectoryInfo(path);
        var entries = new List<StorageEntry>();
        bool partial = false;
        List<FileSystemInfo> children;
        try { children = dir.EnumerateFileSystemInfos("*", Opts).ToList(); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return new(path, 0, 0, true, []); }

        // a whole drive that wasn't measured to the end yet: start clean, so leftovers of a stopped scan don't make it half a scan
        if (path.Length <= 3)
            lock (_lock)
                if (!_sizes.ContainsKey(path))
                    foreach (var k in _sizes.Keys.Where(k => k.StartsWith(path, StringComparison.OrdinalIgnoreCase)).ToList()) _sizes.Remove(k);

        long counted = 0;
        bool fresh = true;
        foreach (var c in children)
        {
            ct.ThrowIfCancellationRequested();
            if (c is FileInfo f) { entries.Add(new(f.Name, f.FullName, false, SizeOf(f), 1, false)); continue; }
            var sub = Norm(c.FullName);
            (long bytes, long files, bool partial) size;
            bool known;
            lock (_lock) known = _sizes.TryGetValue(sub, out size);
            if (!known) size = Walk(sub, 0, ref counted, progress, ct);
            else fresh = false;
            if (size.partial && fresh && !Directory.Exists(path)) fresh = false;   // the drive was unplugged meanwhile
            entries.Add(new(c.Name, sub, true, size.bytes, size.files, size.partial));
        }
        long total = entries.Sum(e => e.Bytes), files = entries.Sum(e => e.Files);
        partial |= entries.Any(e => e.Partial);
        lock (_lock) _sizes[path] = (total, files, partial);
        return new(path, total, files, partial, entries.OrderByDescending(e => e.Bytes).ToList()) { Fresh = fresh };
    }

    (long bytes, long files, bool partial) Walk(string path, int depth, ref long counted, IProgress<(long, string)>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        long bytes = 0, files = 0; bool partial = false;
        try
        {
            foreach (var c in new DirectoryInfo(path).EnumerateFileSystemInfos("*", Opts))
            {
                if (c is FileInfo f)
                {
                    bytes += SizeOf(f); files++;
                    if (++counted % 5000 == 0) progress?.Report((counted, path));
                }
                else
                {
                    var (b, n, p) = Walk(c.FullName, depth + 1, ref counted, progress, ct);
                    bytes += b; files += n; partial |= p;
                }
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException) { partial = true; }
        if (depth < RememberDepth) lock (_lock) _sizes[Norm(path)] = (bytes, files, partial);
        return (bytes, files, partial);
    }

    /// <summary>The folders measured inside <paramref name="root"/>, down to <paramref name="depth"/> levels, with their sizes.</summary>
    public List<(string path, long bytes, bool partial)> Measured(string root, int depth)
    {
        root = Norm(root);
        char sep = System.IO.Path.DirectorySeparatorChar;
        string prefix = root.EndsWith(sep) ? root : root + sep;
        lock (_lock)
            return _sizes.Where(kv => kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && kv.Key.Length > prefix.Length
                    && kv.Key[prefix.Length..].Count(c => c == sep) < depth)
                .Select(kv => (kv.Key, kv.Value.bytes, kv.Value.partial)).ToList();
    }

    /// <summary>Files that are only online (OneDrive and the like) take almost no space here, so they count as 0.</summary>
    static long SizeOf(FileInfo f) => Safe(() => Cleanup.IsCloudOnly(f) ? 0 : f.Length);

    static long Safe(Func<long> f) { try { return f(); } catch { return 0; } }
    static string Norm(string p) { var full = System.IO.Path.GetFullPath(p); return full.Length > 3 ? full.TrimEnd('\\') : full; }
}
