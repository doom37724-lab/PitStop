using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>Whole-PC CPU and memory numbers. Read-only.</summary>
public sealed class SystemReader
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    long _idle, _kernel, _user;
    bool _primed;

    /// <summary>Total CPU busy % since the last call, or null on the first call / on failure.</summary>
    public double? CpuPercent()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        double? result = null;
        if (_primed)
        {
            long total = (kernel - _kernel) + (user - _user); // kernel time includes idle time
            long idleD = idle - _idle;
            if (total > 0) result = Math.Clamp(100.0 * (total - idleD) / total, 0, 100);
        }
        (_idle, _kernel, _user, _primed) = (idle, kernel, user, true);
        return result;
    }

    /// <summary>Memory in use and in total, or null when Windows couldn't say. A failed reading is never shown as 0.</summary>
    public static (long used, long total)? Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return Memory(GlobalMemoryStatusEx(ref m), m.ullTotalPhys, m.ullAvailPhys);
    }

    /// <summary>Turns Windows' answer into a reading. Numbers that make no sense (no memory at all, more free than there is) count as failed.</summary>
    public static (long used, long total)? Memory(bool ok, ulong total, ulong free) =>
        ok && total > 0 && free <= total ? ((long)(total - free), (long)total) : null;
}
