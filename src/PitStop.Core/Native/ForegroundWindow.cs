using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>
/// Which program owns the window in front, and whether that window covers its whole screen (full-screen or borderless).
/// Only asks Windows about the window's position: nothing is drawn over it and the program isn't opened or looked inside.
/// </summary>
public static class ForegroundWindow
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint GetShellWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint hwnd, out RECT r);
    [DllImport("user32.dll")] static extern nint MonitorFromWindow(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint hwnd, int index);
    const int GWL_STYLE = -16, WS_CAPTION = 0x00C00000;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    const uint MONITOR_DEFAULTTONULL = 0;

    /// <summary>The process id of the window in front and whether it covers its screen, or null when there's no such window.</summary>
    public static (int pid, bool coversScreen)? Read()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == 0 || hwnd == GetShellWindow() || IsIconic(hwnd)) return null;
        if (GetWindowThreadProcessId(hwnd, out var pid) == 0 || pid == 0) return null;
        bool covers = false;
        // a maximized window with a title bar (a browser, a windowed game) can reach every edge when the taskbar hides itself: not full screen
        if (IsZoomed(hwnd) && (GetWindowLongW(hwnd, GWL_STYLE) & WS_CAPTION) == WS_CAPTION) return ((int)pid, false);
        var mon = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONULL);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        if (mon != 0 && GetMonitorInfoW(mon, ref info) && GetWindowRect(hwnd, out var r))
            covers = Covers(r.Left, r.Top, r.Right, r.Bottom, info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
        return ((int)pid, covers);
    }

    /// <summary>A window covers the screen when it reaches every edge of it (a window a little bigger, as some games make, counts too).</summary>
    public static bool Covers(int l, int t, int r, int b, int ml, int mt, int mr, int mb) =>
        mr > ml && mb > mt && l <= ml && t <= mt && r >= mr && b >= mb;
}
