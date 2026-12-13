using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PitStop.Core.Native;

/// <summary>
/// Reads what the Checkup screen needs from Windows. Look-only: it changes nothing, needs no admin rights,
/// opens disks with no read or write access (so nothing on them is read), and doesn't ask a resting disk about its health.
/// Every method returns null when Windows didn't answer, never a made-up value.
/// </summary>
public sealed class CheckupReader : ICheckupReader
{
    // ---------- screens ----------

    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);
    [DllImport("user32.dll")] static extern unsafe int QueryDisplayConfig(uint flags, ref uint numPaths, byte* paths, ref uint numModes, byte* modes, IntPtr topologyId);
    [DllImport("user32.dll")] static extern unsafe int DisplayConfigGetDeviceInfo(byte* packet);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern unsafe bool EnumDisplaySettingsW(string deviceName, int modeNum, byte* devMode);

    const uint QDC_ONLY_ACTIVE_PATHS = 2;
    const int PathSize = 72, ModeSize = 64, SourceNameSize = 84, TargetNameSize = 420, DevModeSize = 220;
    const int ENUM_CURRENT_SETTINGS = -1;

    public unsafe IReadOnlyList<MonitorReading>? Monitors()
    {
        uint np = 0, nm = 0;
        byte[] paths = [], modes = [];
        for (int tries = 0; ; tries++)   // the screens can change between the two calls; then Windows says "too small" and PitStop asks again
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out np, out nm) != 0) return null;
            paths = new byte[Math.Max(1, np) * PathSize]; modes = new byte[Math.Max(1, nm) * ModeSize];
            int r;
            fixed (byte* p = paths) fixed (byte* m = modes) r = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref np, p, ref nm, m, IntPtr.Zero);
            if (r == 0) break;
            if (r != 122 /* ERROR_INSUFFICIENT_BUFFER */ || tries >= 3) return null;
        }

        var list = new List<MonitorReading>();
        for (int i = 0; i < np; i++)
        {
            var path = paths.AsSpan(i * PathSize, PathSize);
            long srcAdapter = BinaryPrimitives.ReadInt64LittleEndian(path); uint srcId = BinaryPrimitives.ReadUInt32LittleEndian(path[8..]);
            var target = path[20..];
            long tgtAdapter = BinaryPrimitives.ReadInt64LittleEndian(target); uint tgtId = BinaryPrimitives.ReadUInt32LittleEndian(target[8..]);
            uint tech = BinaryPrimitives.ReadUInt32LittleEndian(target[16..]);
            uint num = BinaryPrimitives.ReadUInt32LittleEndian(target[28..]), den = BinaryPrimitives.ReadUInt32LittleEndian(target[32..]);
            bool builtIn = tech is 0x80000000 or 6 /* LVDS */ or 11 /* DisplayPort, built in */ or 13 /* UDI, built in */;

            string? name = null, gdi = null;
            var tn = new byte[TargetNameSize];
            if (Ask(tn, 2 /* GET_TARGET_NAME */, tgtAdapter, tgtId)) name = Wide(tn.AsSpan(36, 128));
            var sn = new byte[SourceNameSize];
            if (Ask(sn, 1 /* GET_SOURCE_NAME */, srcAdapter, srcId)) gdi = Wide(sn.AsSpan(20, 64));

            double? current = den != 0 && num != 0 ? (double)num / den : null;
            int w = 0, h = 0; double? best = null;
            if (gdi is not null)
            {
                var dm = new byte[DevModeSize];
                if (EnumMode(gdi, ENUM_CURRENT_SETTINGS, dm, out var cw, out var ch, out var cf, out _))
                {
                    (w, h) = (cw, ch);
                    if (current is null && cf > 1) current = cf;
                    int top = 0;
                    for (int k = 0; k < 5000 && EnumMode(gdi, k, dm, out var mw, out var mh, out var mf, out var interlaced); k++)
                        if (!interlaced && ((mw == w && mh == h) || (mw == h && mh == w)) && mf > top) top = mf;
                    if (top > 1) best = top;
                }
            }
            list.Add(new(name, builtIn, w, h, current, best));
        }
        return list;
    }

    static unsafe bool Ask(byte[] packet, uint type, long adapter, uint id)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(packet, type);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
        BinaryPrimitives.WriteInt64LittleEndian(packet.AsSpan(8), adapter);
        BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), id);
        fixed (byte* p = packet) return DisplayConfigGetDeviceInfo(p) == 0;
    }

    static unsafe bool EnumMode(string device, int n, byte[] dm, out int w, out int h, out int hz, out bool interlaced)
    {
        Array.Clear(dm);
        BinaryPrimitives.WriteUInt16LittleEndian(dm.AsSpan(68), DevModeSize);
        bool ok;
        fixed (byte* p = dm) ok = EnumDisplaySettingsW(device, n, p);
        w = ok ? BinaryPrimitives.ReadInt32LittleEndian(dm.AsSpan(172)) : 0;
        h = ok ? BinaryPrimitives.ReadInt32LittleEndian(dm.AsSpan(176)) : 0;
        interlaced = ok && (BinaryPrimitives.ReadUInt32LittleEndian(dm.AsSpan(180)) & 2) != 0;
        hz = ok ? BinaryPrimitives.ReadInt32LittleEndian(dm.AsSpan(184)) : 0;
        return ok;
    }

    /// <summary>A fixed-size UTF-16 name, up to its first zero. Control characters are dropped; the page shows it as plain text either way.</summary>
    static string? Wide(ReadOnlySpan<byte> b)
    {
        var s = MemoryMarshal.Cast<byte, char>(b);
        int z = s.IndexOf('\0');
        var t = new string((z < 0 ? s : s[..z]).ToArray().Where(c => !char.IsControl(c)).Take(64).ToArray()).Trim();
        return t.Length == 0 ? null : t;
    }

    // ---------- memory ----------

    [DllImport("kernel32.dll", SetLastError = true)] static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);
    const uint RSMB = 0x52534D42;

    public IReadOnlyList<MemoryModule>? Memory()
    {
        uint size = GetSystemFirmwareTable(RSMB, 0, null, 0);
        if (size == 0 || size > 16 << 20) return null;
        var buf = new byte[size];
        uint got = GetSystemFirmwareTable(RSMB, 0, buf, size);
        if (got == 0 || got > size) return null;
        return Checkup.ParseSmbiosMemory(buf.AsSpan(0, (int)got));
    }

    // ---------- drives and disks ----------

    public IReadOnlyList<DriveSpace>? Drives()
    {
        var sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var list = new List<DriveSpace>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                list.Add(new(d.Name, d.VolumeLabel, d.TotalSize, d.AvailableFreeSpace, string.Equals(d.Name, sys, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandleLite CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandleLite h, uint code, byte[]? inBuf, int inSize, byte[] outBuf, int outSize, out int returned, IntPtr overlapped);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetDevicePowerState(SafeFileHandleLite h, out bool on);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetDriveTypeW(string root);

    sealed class SafeFileHandleLite : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeFileHandleLite() : base(true) { }
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    const uint OPEN_EXISTING = 3, SHARE_READ_WRITE = 3;
    const uint IOCTL_STORAGE_QUERY_PROPERTY = 0x2D1400, IOCTL_STORAGE_PREDICT_FAILURE = 0x2D1100, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x560000;

    /// <summary>No read or write access: Windows lets PitStop ask about the device, but nothing on it can be read or changed through this handle.</summary>
    static SafeFileHandleLite Open(string path) => CreateFileW(path, 0, SHARE_READ_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);

    static byte[]? Property(SafeFileHandleLite h, int property, int size)
    {
        var q = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(q, property);   // QueryType 0 = "tell me"
        var outBuf = new byte[size];
        return DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, q, q.Length, outBuf, outBuf.Length, out var n, IntPtr.Zero) && n > 0 ? outBuf.AsSpan(0, n).ToArray() : null;
    }

    [DllImport("kernel32.dll")] static extern bool SetThreadErrorMode(uint mode, out uint old);
    const uint SEM_FAILCRITICALERRORS = 1, SEM_NOOPENFILEERRORBOX = 0x8000;

    public IReadOnlyList<DiskReading>? Disks()
    {
        // an empty card reader must not make Windows show a "No disk" box
        bool quiet = SetThreadErrorMode(SEM_FAILCRITICALERRORS | SEM_NOOPENFILEERRORBOX, out var oldMode);
        try { return ReadDisks(); }
        finally { if (quiet) SetThreadErrorMode(oldMode, out _); }
    }

    static List<DiskReading> ReadDisks()
    {
        // which drive letters are on which disks
        var letters = new Dictionary<int, List<string>>();
        for (char c = 'C'; c <= 'Z'; c++)
        {
            var root = c + ":\\";
            uint type = GetDriveTypeW(root);
            if (type is not (2 /* removable */ or 3 /* fixed */)) continue;
            using var v = Open($"\\\\.\\{c}:");
            if (v.IsInvalid) continue;
            var buf = new byte[8 + 24 * 32];
            if (!DeviceIoControl(v, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, buf, buf.Length, out var n, IntPtr.Zero)) continue;
            foreach (var d in Checkup.ParseDiskExtents(buf.AsSpan(0, n)) ?? [])
                (letters.TryGetValue(d, out var l) ? l : letters[d] = []).Add(c + ":");
        }

        var list = new List<DiskReading>();
        int missing = 0;
        for (int i = 0; i < 64 && missing < 16; i++)
        {
            using var h = Open($"\\\\.\\PhysicalDrive{i}");
            if (h.IsInvalid) { missing++; continue; }
            missing = 0;
            var desc = Property(h, 0 /* StorageDeviceProperty */, 1024) is { } raw ? Checkup.ParseDeviceDescriptor(raw) : null;
            bool? resting = GetDevicePowerState(h, out var on) ? !on : null;
            bool? seek = resting == true ? null : Property(h, 7 /* StorageDeviceSeekPenaltyProperty */, 12) is { Length: >= 9 } sp ? sp[8] != 0 : null;
            bool? predict = null; string? note = null;
            // Only SSDs are asked directly about their health (Windows' storage list covers the rest, see StorageList). Asking a hard disk sends it a command that can spin it up when its own timer
            // has put it to sleep, and Windows doesn't always know when it has (only the disk could say, and asking needs admin rights).
            bool ssd = seek == false || desc?.bus == StorageBus.Nvme;
            if (resting == true) note = "it was resting, and PitStop doesn't wake drives to ask";
            else if (!ssd) note = seek == true ? "it's a hard disk, and PitStop doesn't ask those directly" : "Windows didn't say what kind of disk it is, so PitStop didn't ask it directly";
            else
            {
                var pf = new byte[4 + 512];
                if (DeviceIoControl(h, IOCTL_STORAGE_PREDICT_FAILURE, null, 0, pf, pf.Length, out var n, IntPtr.Zero) && n >= 4)
                    predict = BinaryPrimitives.ReadUInt32LittleEndian(pf) != 0;
                else note = "it doesn't report its health to normal programs";
            }
            list.Add(new(i, desc?.model, letters.TryGetValue(i, out var l) ? l : [], desc?.bus ?? StorageBus.Unknown, desc?.removable ?? false, resting, seek, predict, note));
        }
        return list;
    }

    // ---------- Windows' storage list (health for disks that can't be asked directly, or don't answer) ----------

    /// <summary>
    /// Reads HealthStatus and MediaType from MSFT_PhysicalDisk in root\Microsoft\Windows\Storage, only for the given disk numbers.
    /// Uses Windows' own scripting interface (WbemScripting.SWbemLocator) through late binding, so no extra package is needed.
    /// Runs on the checkup's own background thread, which has a time limit, because the list can be slow or missing.
    /// </summary>
    public IReadOnlyList<StorageListDisk>? StorageList(IReadOnlyList<int> diskNumbers)
    {
        if (diskNumbers.Count == 0) return [];
        var type = Type.GetTypeFromProgID("WbemScripting.SWbemLocator", false);
        if (type is null) return null;
        var held = new List<object>();
        T Keep<T>(T o) { if (o is not null && Marshal.IsComObject(o)) held.Add(o); return o; }
        static object? Call(object target, string name, params object?[] args) =>
            target.GetType().InvokeMember(name, System.Reflection.BindingFlags.InvokeMethod, null, target, args);
        static object? Get(object target, string name) =>
            target.GetType().InvokeMember(name, System.Reflection.BindingFlags.GetProperty, null, target, null);
        try
        {
            var locator = Keep(Activator.CreateInstance(type))!;
            var service = Keep(Call(locator, "ConnectServer", ".", @"root\Microsoft\Windows\Storage"));
            if (service is null) return null;
            // numbers only, so the query can't be bent by anything Windows reports
            var where = string.Join(" OR ", diskNumbers.Distinct().Select(n => $"DeviceId = '{n.ToString(System.Globalization.CultureInfo.InvariantCulture)}'"));
            // flags 0: a plain query that waits here, on the time-limited thread (0x10 would return at once, 0x20 would allow only one pass, so Count wouldn't work)
            var rows = Keep(Call(service, "ExecQuery", $"SELECT DeviceId, HealthStatus, MediaType FROM MSFT_PhysicalDisk WHERE {where}", "WQL", 0));
            if (rows is null) return null;
            int count = Convert.ToInt32(Get(rows, "Count"), System.Globalization.CultureInfo.InvariantCulture);
            var list = new List<StorageListDisk>();
            for (int i = 0; i < count && i < 64; i++)
            {
                var row = Keep(Call(rows, "ItemIndex", i));
                if (row is null) continue;
                var props = Keep(Get(row, "Properties_"))!;
                object? Value(string name)
                {
                    try { var p = Keep(Call(props, "Item", name, 0)); return p is null ? null : Get(p, "Value"); }
                    catch (Exception e) when (e is COMException or System.Reflection.TargetInvocationException) { return null; }
                }
                static int? Int(object? v) { try { return v is null || v is DBNull ? null : Convert.ToInt32(v, System.Globalization.CultureInfo.InvariantCulture); } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; } }
                list.Add(new(Value("DeviceId") as string, Int(Value("HealthStatus")), Int(Value("MediaType"))));
            }
            return list;
        }
        catch (Exception e) when (e is COMException or System.Reflection.TargetInvocationException or InvalidCastException or FormatException or OverflowException)
        {
            return null;   // no storage list on this PC, or no permission: the health check says it couldn't tell
        }
        finally
        {
            for (int i = held.Count - 1; i >= 0; i--) { try { Marshal.FinalReleaseComObject(held[i]); } catch (ArgumentException) { } }
        }
    }

    // ---------- power ----------

    [StructLayout(LayoutKind.Sequential)]
    struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);
    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, byte[]? buffer, ref uint size);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    public PowerReading? Power()
    {
        bool? onBattery = null, hasBattery = null, saver = null;
        if (GetSystemPowerStatus(out var s))
        {
            onBattery = s.ACLineStatus switch { 0 => true, 1 => false, _ => null };
            hasBattery = s.BatteryFlag switch { 128 => false, 255 => null, _ => true };
            saver = s.SystemStatusFlag switch { 0 => false, 1 => true, _ => null };
        }
        var plan = PowerPlan.Unknown; string? planName = null; int? maxProcessor = null;
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            var g = Marshal.PtrToStructure<Guid>(ptr);
            LocalFree(ptr);
            plan = Checkup.PlanOf(g);
            Guid processor = new("54533251-82be-4824-96c1-47b60b740d00"), maximum = new("bc5038f7-23e0-4960-96da-33abaf5935ec");
            if (PowerReadACValueIndex(IntPtr.Zero, ref g, ref processor, ref maximum, out var percent) == 0 && percent is >= 1 and <= 100) maxProcessor = (int)percent;
            if (plan == PowerPlan.Custom)
            {
                uint size = 0;
                if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, null, ref size) == 0 && size is > 2 and < 4096)
                {
                    var buf = new byte[size];
                    if (PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) == 0) planName = Wide(buf);
                }
            }
        }
        if (onBattery is null && hasBattery is null && saver is null && plan == PowerPlan.Unknown) return null;
        return new(onBattery, hasBattery, saver, plan, planName, Mode()) { MaxProcessor = maxProcessor };
    }

    /// <summary>The power mode slider. Older Windows doesn't have it, so the function is looked up rather than linked.</summary>
    static unsafe PowerMode Mode()
    {
        if (!NativeLibrary.TryLoad("powrprof.dll", out var lib)) return PowerMode.Unknown;
        if (!NativeLibrary.TryGetExport(lib, "PowerGetEffectiveOverlayScheme", out var fn)) return PowerMode.Unknown;
        Guid g;
        return ((delegate* unmanaged[Stdcall]<Guid*, uint>)fn)(&g) == 0 ? Checkup.ModeOf(g) : PowerMode.Unknown;
    }

    // ---------- last restart ----------

    [DllImport("powrprof.dll")] [return: MarshalAs(UnmanagedType.U1)] static extern bool GetPwrCapabilities(byte[] caps);   // returns a one-byte BOOLEAN

    public RestartReading? Restart()
    {
        // TickCount64 counts from the last full start, and keeps counting while the PC sleeps or hibernates (Fast Startup is a kind of hibernate)
        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        bool? fast = null;
        try
        {
            var v = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", null);
            var caps = new byte[256];
            bool? hiberFile = GetPwrCapabilities(caps) ? caps[8] != 0 : null;
            fast = v is int i ? (i != 0 ? hiberFile : false) : null;   // Fast Startup needs the hibernation file
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        return new(up, fast);
    }
}
