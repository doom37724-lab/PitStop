using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PitStop.Core;

/// <summary>
/// Gives each process a friendly name ("Google Chrome" instead of "chrome.exe") from the
/// description inside its program file. Cached per process. If Windows won't tell us the
/// file (protected processes), we fall back to the plain file name.
/// </summary>
public sealed class AppNames
{
    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(nint h, int flags, StringBuilder path, ref int size);
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    static readonly Dictionary<string, string> Special = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System"] = "Windows (System)",
        ["Registry"] = "Windows (Registry)",
        ["Memory Compression"] = "Windows (memory compression)",
        ["Secure System"] = "Windows (Secure System)",
        ["svchost.exe"] = "Windows services",
        ["dwm.exe"] = "Windows (desktop drawing)",
        ["explorer.exe"] = "Windows Explorer",
        ["MsMpEng.exe"] = "Windows Security (antivirus)",
        ["msedgewebview2.exe"] = "Edge WebView (used by apps)",
    };

    Dictionary<(int, long), string> _cache = new();
    readonly Dictionary<string, string> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public string NameOf(ProcSample p)
    {
        if (_cache.TryGetValue((p.Pid, p.CreateTime), out var n)) return n;
        n = Lookup(p);
        _cache[(p.Pid, p.CreateTime)] = n;
        return n;
    }

    /// <summary>Forget processes that have exited.</summary>
    public void Prune(IEnumerable<ProcSample> alive)
    {
        var keep = new Dictionary<(int, long), string>();
        foreach (var p in alive)
            if (_cache.TryGetValue((p.Pid, p.CreateTime), out var n)) keep[(p.Pid, p.CreateTime)] = n;
        _cache = keep;
    }

    string Lookup(ProcSample p)
    {
        if (Special.TryGetValue(p.ExeName, out var s)) return s;
        var fallback = Path.GetFileNameWithoutExtension(p.ExeName);
        var path = PathOf(p.Pid);
        if (path is null) return fallback;
        if (_byPath.TryGetValue(path, out var known)) return known;
        string name = fallback;
        try
        {
            var vi = FileVersionInfo.GetVersionInfo(path);
            var desc = vi.FileDescription?.Trim();
            if (string.IsNullOrEmpty(desc) || desc.Length > 40) desc = vi.ProductName?.Trim();
            if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) name = desc;
        }
        catch { /* file unreadable: keep the plain name */ }
        _byPath[path] = name;
        return name;
    }

    public static string? PathOf(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }
}
