using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>
/// Windows performance counters for the graphics card and disks, through PDH with English
/// counter names (so it also works on non-English Windows). Read-only.
/// A reading that Windows can't give us comes back as null: "Not available", never a guess.
/// </summary>
public sealed class Pdh : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQueryW(string? source, nint userData, out nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounterW(nint query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")] static extern uint PdhCloseQuery(nint query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bufferSize, out uint itemCount, nint buffer);

    const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;

    readonly nint _query, _gpu, _disk, _vram;
    readonly bool _hasGpu, _hasDisk, _hasVram;
    int _collections;
    long _lastAt;

    public Pdh()
    {
        if (PdhOpenQueryW(null, 0, out _query) != 0) return;
        _hasGpu = PdhAddEnglishCounterW(_query, @"\GPU Engine(*)\Utilization Percentage", 0, out _gpu) == 0;
        _hasDisk = PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\% Idle Time", 0, out _disk) == 0;
        // each graphics card's own memory in use, in bytes (for the after-game report); read with the other graphics card numbers
        _hasVram = PdhAddEnglishCounterW(_query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out _vram) == 0;
    }

    /// <param name="VramUsed">Bytes of each graphics card's own memory in use, by the card's id (LUID); null when not read.</param>
    public sealed record Reading(double? GpuTotal, IReadOnlyDictionary<int, double> GpuByPid, double? DiskActive,
        IReadOnlyDictionary<(uint high, uint low), double>? VramUsed = null)
    {
        /// <summary>The same two numbers without the card's separate video parts; null when not read.</summary>
        public double? GpuDrawTotal { get; init; }
        public IReadOnlyDictionary<int, double>? GpuDrawByPid { get; init; }
    }
    public static readonly Reading Skipped = new(null, new Dictionary<int, double>(), null);

    public Reading Collect()
    {
        var empty = new Dictionary<int, double>();
        if (_query == 0 || PdhCollectQueryData(_query) != 0) return new(null, empty, null);
        // Rate counters need two collections before they mean anything. After a long pause (the window was closed and no game was
        // in front) the counters would average over the whole pause, so that collection is only a new starting point too.
        long at = Environment.TickCount64, since = at - _lastAt;
        _lastAt = at;
        if (++_collections < 2 || since > 15_000) return new(null, empty, null);

        double? gpuTotal = null, drawTotal = null; IReadOnlyDictionary<int, double> byPid = empty, drawByPid = empty;
        if (_hasGpu && Read(_gpu) is { } gpuItems) 
        {
            (gpuTotal, byPid) = GpuFromInstances(gpuItems);
            (drawTotal, drawByPid) = GpuFromInstances(gpuItems.Where(i => !IsVideoEngine(i.name)));
        }

        double? disk = null;
        if (_hasDisk && Read(_disk) is { } diskItems)
        {
            var disks = diskItems.Where(i => i.name != "_Total").ToList();
            if (disks.Count > 0) disk = disks.Max(i => Math.Clamp(100 - i.value, 0, 100)); // busiest disk, like Task Manager
        }
        IReadOnlyDictionary<(uint, uint), double>? vram = _hasVram && Read(_vram) is { } vramItems ? VramFromInstances(vramItems) : null;
        return new(gpuTotal, byPid, disk, vram) { GpuDrawTotal = drawTotal, GpuDrawByPid = drawByPid };
    }

    /// <summary>Instance names look like "luid_0x00000000_0x0000D1F2_phys_0". Bytes in use per card (all its parts added up).</summary>
    public static Dictionary<(uint high, uint low), double> VramFromInstances(IEnumerable<(string name, double value)> items)
    {
        var result = new Dictionary<(uint, uint), double>();
        foreach (var (name, value) in items)
        {
            if (LuidOf(name) is not { } luid || double.IsNaN(value) || value < 0) continue;
            result[luid] = result.GetValueOrDefault(luid) + value;
        }
        return result;
    }

    /// <summary>The card's id from a counter instance name, or null if it isn't in the usual shape.</summary>
    public static (uint high, uint low)? LuidOf(string name)
    {
        int at = name.IndexOf("luid_0x", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var parts = name[(at + 5)..].Split('_');
        if (parts.Length < 2 || !parts[0].StartsWith("0x", StringComparison.OrdinalIgnoreCase) || !parts[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return null;
        return uint.TryParse(parts[0].AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var hi)
            && uint.TryParse(parts[1].AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out var lo) ? (hi, lo) : null;
    }

    /// <summary>The card's video encoder, decoder and the like ("engtype_VideoEncode", "engtype_Video Codec 0"): separate from the part that draws games.</summary>
    public static bool IsVideoEngine(string name) => name.Contains("_engtype_video", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Instance names look like "pid_1234_luid_0x0_0xD1F2_phys_0_eng_3_engtype_3D".
    /// Per program: its busiest engine. Whole card: the busiest engine, all programs added up (same as Task Manager).
    /// </summary>
    public static (double total, Dictionary<int, double> byPid) GpuFromInstances(IEnumerable<(string name, double value)> items)
    {
        var perEngine = new Dictionary<string, double>();
        var byPid = new Dictionary<int, double>();
        foreach (var (name, value) in items)
        {
            if (!name.StartsWith("pid_")) continue;
            int us = name.IndexOf('_', 4);
            if (us < 0 || !int.TryParse(name.AsSpan(4, us - 4), out int pid)) continue;
            int luid = name.IndexOf("_luid_", StringComparison.Ordinal);
            int engType = name.IndexOf("_engtype_", StringComparison.Ordinal);
            if (luid < 0) continue;
            string engine = engType > luid ? name[luid..engType] : name[luid..];
            var v = Math.Max(0, value);
            perEngine[engine] = perEngine.GetValueOrDefault(engine) + v;
            byPid[pid] = Math.Max(byPid.GetValueOrDefault(pid), v);
        }
        double total = perEngine.Count == 0 ? 0 : Math.Min(100, perEngine.Values.Max());
        foreach (var k in byPid.Keys.ToList()) byPid[k] = Math.Min(100, byPid[k]);
        return (total, byPid);
    }

    static unsafe List<(string name, double value)>? Read(nint counter)
    {
        uint size = 0;
        uint st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, 0);
        if (st != PDH_MORE_DATA || size == 0) return st == 0 ? new() : null;
        var buf = (nint)NativeMemory.Alloc(size);
        try
        {
            st = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out uint count, buf);
            if (st != 0) return null;
            var list = new List<(string, double)>((int)count);
            // PDH_FMT_COUNTERVALUE_ITEM_W on 64-bit: name pointer (8), CStatus (4), padding (4), double (8) = 24 bytes
            for (int i = 0; i < count; i++)
            {
                byte* item = (byte*)buf + i * 24;
                uint cstatus = *(uint*)(item + 8);
                if (cstatus > 1) continue; // only VALID_DATA (0) or NEW_DATA (1)
                list.Add((new string(*(char**)item), *(double*)(item + 16)));
            }
            return list;
        }
        finally { NativeMemory.Free((void*)buf); }
    }

    public void Dispose() { if (_query != 0) PdhCloseQuery(_query); }
}
