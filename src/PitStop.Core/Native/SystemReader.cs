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

    public static (long used, long total) Memory()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
        return ((long)(m.ullTotalPhys - m.ullAvailPhys), (long)m.ullTotalPhys);
    }
}
