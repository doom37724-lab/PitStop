namespace PitStop.Core;

public sealed record StorageEntry(string Name, string Path, bool IsFolder, long Bytes, long Files, bool Partial);

public sealed record StorageLevel(string Path, long Bytes, long Files, bool Partial, List<StorageEntry> Entries);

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

        long counted = 0;
        foreach (var c in children)
        {
            ct.ThrowIfCancellationRequested();
            if (c is FileInfo f) { entries.Add(new(f.Name, f.FullName, false, Safe(() => f.Length), 1, false)); continue; }
            var sub = Norm(c.FullName);
            (long bytes, long files, bool partial) size;
            bool known;
            lock (_lock) known = _sizes.TryGetValue(sub, out size);
            if (!known)
            {
                size = Walk(sub, 0, ref counted, progress, ct);
            }
            entries.Add(new(c.Name, sub, true, size.bytes, size.files, size.partial));
        }
        long total = entries.Sum(e => e.Bytes), files = entries.Sum(e => e.Files);
        partial |= entries.Any(e => e.Partial);
        lock (_lock) _sizes[path] = (total, files, partial);
        return new(path, total, files, partial, entries.OrderByDescending(e => e.Bytes).ToList());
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
                    bytes += Safe(() => f.Length); files++;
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

    static long Safe(Func<long> f) { try { return f(); } catch { return 0; } }
    static string Norm(string p) { var full = System.IO.Path.GetFullPath(p); return full.Length > 3 ? full.TrimEnd('\\') : full; }
}
