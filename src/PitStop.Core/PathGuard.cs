using Microsoft.Win32.SafeHandles;
using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>
/// A folder the owner chose to look in. It may be reached through a link (a Downloads folder moved to another drive).
/// <see cref="Real"/> is where it led when PitStop looked; null = not noted, use where it leads now.
/// </summary>
public sealed record TrustedRoot(string Path, string? Real = null);

/// <summary>
/// The last check before a file is moved: is it really where its path says, with no folder swapped for a link that leads
/// elsewhere, and not inside a folder PitStop must never touch?
/// </summary>
public static class PathGuard
{
    const string LinkWhy = "A folder in its path is now a shortcut that leads somewhere else, so PitStop left it alone.";
    const string MovedWhy = "The folder PitStop looked in now leads somewhere else. Look again first.";
    const string ProtectedWhy = "It's really inside a Windows, program or other person's folder, so PitStop won't touch it.";
    internal const string BusyWhy = "Another program is using its folder, so PitStop left it alone.";
    const string UnknownWhy = "Windows couldn't say where it really is, so PitStop left it alone.";

    /// <summary>
    /// Checks a folder that exists. On success gives its real place, and a handle that keeps the folder from being swapped until
    /// it's closed. Links are only accepted at or above a trusted root, never below one.
    /// </summary>
    public static (string? real, string? why, SafeFileHandle? hold) CheckFolder(string dir, IReadOnlyCollection<TrustedRoot>? roots = null)
    {
        SafeFileHandle? hold = null;
        try
        {
            var full = Clean(dir);
            // the closest trusted folder wins: "Downloads" before "C:\"
            var trusted = (roots ?? []).Select(r => r with { Path = Clean(r.Path) }).Where(r => IsIn(full, r.Path)).MaxBy(r => r.Path.Length);
            var start = trusted?.Path ?? Path.GetPathRoot(full)!;
            var startReal = FileIdentity.RealFolder(start);
            if (startReal is null) return (null, UnknownWhy, null);
            if (trusted?.Real is { } before && !Same(before, startReal)) return (null, MovedWhy, null);

            var rel = full[start.Length..].Trim('\\');
            var at = start;
            foreach (var part in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
                if (FileIdentity.IsLink(at = Path.Combine(at, part))) return (null, LinkWhy, null);

            hold = FileIdentity.HoldFolder(full, out var real, out bool busy);
            string? why = busy ? BusyWhy : real is null ? UnknownWhy : !Same(real, Path.Combine(startReal, rel)) ? LinkWhy : IsProtected(real) ? ProtectedWhy : null;
            if (why is null) { var h = hold; hold = null; return (real, null, h); }
            return (null, why, null);
        }
        catch { return (null, UnknownWhy, null); }
        finally { hold?.Dispose(); }
    }

    /// <summary>
    /// False for names Windows can't address normally, like "tax.txt." (ending in a dot or a space). Windows quietly drops the
    /// ending, so asking it to move that file would move "tax.txt" instead. Checks the folders in the path too.
    /// </summary>
    public static bool IsPlain(string path) => !HasTrimmedEnding(path) && string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase);

    static bool HasTrimmedEnding(string path) => path.EndsWith('.') || path.EndsWith(' ') || path.Contains(@".\") || path.Contains(@" \");

    /// <summary>Checks one file. The folder handle must be closed by the caller once the file has moved.</summary>
    public static (string? real, string? why, SafeFileHandle? hold) CheckFile(string path, IReadOnlyCollection<TrustedRoot>? roots = null)
    {
        if (HasTrimmedEnding(path)) return (null, "Its name or folder ends in a dot or a space, which Windows mixes up with another one, so PitStop left it alone.", null);
        string full;
        try { full = Path.GetFullPath(path); } catch { return (null, UnknownWhy, null); }
        var (dir, why, hold) = CheckFolder(Path.GetDirectoryName(full) ?? full, roots);
        if (why is not null) return (null, why, null);
        var real = Path.Combine(dir!, Path.GetFileName(full));
        if (!FileIdentity.IsLink(real)) return (real, null, hold);
        hold!.Dispose();
        return (null, "It's a shortcut to another file, not a file itself, so PitStop left it alone.", null);
    }

    // ---------- folders that are never touched ----------

    static readonly HashSet<string> ProtectedTop = new(StringComparer.OrdinalIgnoreCase)
        { "$Recycle.Bin", "System Volume Information", "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps" };
    static readonly Lazy<(List<string> folders, List<string> users, List<string> own)> Places = new(FindPlaces);

    /// <summary>Windows, Program Files, ProgramData, the Recycle Bin (on any drive) and other people's user folders.</summary>
    public static bool IsProtected(string path)
    {
        var full = Clean(path);
        var top = full[Path.GetPathRoot(full)!.Length..].Split('\\')[0];
        if (ProtectedTop.Contains(top)) return true;
        var (folders, users, own) = Places.Value;
        if (own.Any(o => IsIn(full, o))) return folders.Any(f => own.Any(o => IsIn(f, o)) && IsIn(full, f));
        return folders.Any(f => IsIn(full, f))
            || users.Any(u => IsIn(full, u) && !Same(full, u) && !IsIn(full, Path.Combine(u, "Public")));
    }

    internal static (List<string> folders, List<string> users, List<string> own) FindPlaces()
    {
        // each place as written and as it really is (some people move C:\Users with a link)
        static List<string> Both(IEnumerable<string?> paths) => paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => Clean(p!))
            .SelectMany(p => new[] { p, FileIdentity.RealFolder(p) ?? p }).Where(p => p != Path.GetPathRoot(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        var folders = Both([Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), WindowsFolders.ProgramData]);
        return (folders, Both([WindowsFolders.Users]), Both([WindowsFolders.Profile]));
    }

    // ---------- small helpers ----------

    /// <summary>Full path without a trailing slash (a drive keeps its "C:\"). Also turns 8.3 short names into the long ones.</summary>
    static string Clean(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
    static bool Same(string a, string b) => string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
    static bool IsIn(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || folder.EndsWith('\\') || path[folder.Length] == '\\');
}
