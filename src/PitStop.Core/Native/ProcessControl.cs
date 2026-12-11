using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>
/// Details about a running program and the polite way to close it (the same thing "taskkill" without /F does:
/// ask each of its windows to close). Forcing is a separate, explicit step.
/// </summary>
public static unsafe class ProcessControl
{
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, TOKEN_QUERY = 0x0008, WM_CLOSE = 0x0010;

    [DllImport("kernel32.dll", SetLastError = true)] static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint h, int cls, void* buf, int len, out int ret);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(nint h, uint access, out nint token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(nint t, int cls, out int value, int len, out int ret);
    delegate bool EnumWindowsProc(nint hwnd, nint lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, nint lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint hwnd);

    /// <summary>The command line a program was started with, or null if Windows won't say.</summary>
    public static string? CommandLineOf(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return null;
        try
        {
            const int ProcessCommandLineInformation = 60;
            NtQueryInformationProcess(h, ProcessCommandLineInformation, null, 0, out int need);
            if (need <= 0) return null;
            var buf = NativeMemory.Alloc((nuint)need);
            try
            {
                if (NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, need, out _) != 0) return null;
                ushort len = *(ushort*)buf;
                char* str = *(char**)((byte*)buf + 8);
                return str == null ? null : new string(str, 0, len / 2);
            }
            finally { NativeMemory.Free(buf); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>True when the program runs as administrator (PitStop can't close or watch it without admin rights), or can't be checked.</summary>
    public static bool IsElevatedOrHidden(int pid)
    {
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == 0) return true;
        try
        {
            if (!OpenProcessToken(h, TOKEN_QUERY, out var tok)) return true;
            try { return !GetTokenInformation(tok, 20 /* TokenElevation */, out int elevated, 4, out _) || elevated != 0; }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Everything after the program path in a command line ("C:\a b\x.exe" --flag → "--flag").</summary>
    public static string ArgsOnly(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return "";
        var s = commandLine.TrimStart();
        int end = s.StartsWith('"') ? s.IndexOf('"', 1) + 1 : s.IndexOf(' ');
        return end <= 0 || end >= s.Length ? "" : s[end..].Trim();
    }

    /// <summary>Ask every window of these processes to close, like clicking their X. Returns how many windows were asked.</summary>
    public static int AskToClose(IReadOnlyCollection<int> pids)
    {
        var set = new HashSet<int>(pids);
        var visible = new List<nint>(); var hidden = new List<nint>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            if (set.Contains(pid)) (IsWindowVisible(hwnd) ? visible : hidden).Add(hwnd);
            return true;
        }, 0);
        // Like clicking X: only the windows you can see. Programs with no visible window at all
        // (ones that live by the clock) get their hidden windows asked instead, as "taskkill" does.
        var targets = visible.Count > 0 ? visible : hidden;
        foreach (var w in targets) PostMessageW(w, WM_CLOSE, 0, 0);
        return targets.Count;
    }

    public static bool HasVisibleWindow(IReadOnlyCollection<int> pids)
    {
        var set = new HashSet<int>(pids); bool found = false;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out int pid);
            if (set.Contains(pid) && IsWindowVisible(hwnd)) { found = true; return false; }
            return true;
        }, 0);
        return found;
    }

    public static bool AnyAlive(IEnumerable<int> pids, IReadOnlyDictionary<int, long> createTimes)
    {
        var now = ProcessReader.ReadAll().ToDictionary(p => p.Pid, p => p.CreateTime);
        return pids.Any(pid => now.TryGetValue(pid, out var ct) && createTimes.TryGetValue(pid, out var was) && ct == was);
    }

    /// <summary>Force-close: only used when the owner ticked "force it". May lose unsaved work.
    /// Only kills a process that is still the same one PitStop saw (same start time): Windows reuses process numbers,
    /// so a number whose program already closed may now belong to something else.</summary>
    public static void Kill(IEnumerable<int> pids, IReadOnlyDictionary<int, long> createTimes)
    {
        var now = ProcessReader.ReadAll().GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First().CreateTime);
        foreach (var pid in pids)
        {
            if (!now.TryGetValue(pid, out var ct) || !createTimes.TryGetValue(pid, out var was) || ct != was) continue; // gone, or reused
            try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: false); } catch { /* already gone or not allowed */ }
        }
    }

    /// <summary>Start a program again the normal way (as if double-clicked), with its original arguments.</summary>
    public static bool Start(string path, string args)
    {
        if (!File.Exists(path)) return false;
        Process.Start(new ProcessStartInfo(path, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
        return true;
    }
}
