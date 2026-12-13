using System.Runtime.InteropServices;

namespace PitStop.Core.Native;

/// <summary>
/// How much memory of its own each graphics card has, from Windows' graphics interface (DXGI), by the card's id (LUID).
/// Read the first time a game is followed, and kept until the card's id changes. Only asks for each card's description; nothing is drawn or changed.
/// Graphics built into the processor (1 GB or less of their own, or AMD's by name: those can have more set aside) and Windows' software card are left out, because
/// they mostly use the PC's memory and a "full" reading would mislead.
/// </summary>
public static unsafe class VideoMemory
{
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(in Guid riid, out nint factory);
    static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    const int VtRelease = 2, VtEnumAdapters1 = 12, VtGetDesc1 = 10;
    const int DescSize = 312, OffVendor = 256, OffDedicated = 272, OffLuidLow = 296, OffLuidHigh = 300, OffFlags = 304;
    const uint FlagSoftware = 2, VendorAmd = 0x1002;
    const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    const long BuiltInAtMost = 1L << 30;

    static Dictionary<(uint high, uint low), long>? _cache;
    static long _readAt;
    static readonly object Lock = new();

    /// <summary>Bytes of its own memory per graphics card, or null when Windows wouldn't say.</summary>
    /// <param name="inUse">The cards in the performance counters. A card gets a new id when its driver restarts: then the list is read again.</param>
    public static IReadOnlyDictionary<(uint high, uint low), long>? Totals(IEnumerable<(uint high, uint low)>? inUse = null)
    {
        lock (Lock)
        {
            // a card list is kept; an empty answer is asked again after 10 minutes (a driver may have been starting)
            if (_cache is not null && (Environment.TickCount64 - _readAt < 600_000 || (_cache.Count > 0 && (inUse is null || inUse.Any(_cache.ContainsKey))))) return _cache.Count > 0 ? _cache : null;
            _readAt = Environment.TickCount64;
            try { _cache = Read(); }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or SEHException or COMException) { _cache = []; }
            return _cache.Count > 0 ? _cache : null;
        }
    }

    /// <summary>
    /// AMD's processors can set aside 2 to 8 GB for their own graphics, so size alone can't tell them from a real card. Their names end in
    /// "Graphics" ("AMD Radeon 780M Graphics", "AMD Radeon RX Vega 11 Graphics") or have no RX, VII or Pro. A card left out by mistake
    /// only gives "can't tell".
    /// </summary>
    public static bool IsSeparateAmdCard(string name)
    {
        var words = name.Split([' ', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 0 && !words[^1].Equals("Graphics", StringComparison.OrdinalIgnoreCase)
            && words.Any(w => w.Equals("RX", StringComparison.OrdinalIgnoreCase) || w.Equals("VII", StringComparison.OrdinalIgnoreCase) || w.Equals("Pro", StringComparison.OrdinalIgnoreCase));
    }

    static void Release(nint p) { if (p != 0) ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)p)[VtRelease])(p); }

    static Dictionary<(uint, uint), long> Read()
    {
        var result = new Dictionary<(uint, uint), long>();
        if (CreateDXGIFactory1(IID_IDXGIFactory1, out var factory) < 0 || factory == 0) return result;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[VtEnumAdapters1];
            var desc = stackalloc byte[DescSize];
            for (uint i = 0; i < 16; i++)
            {
                nint adapter = 0;
                int hr = enumAdapters(factory, i, &adapter);
                if (hr == DXGI_ERROR_NOT_FOUND || hr < 0 || adapter == 0) break;
                try
                {
                    new Span<byte>(desc, DescSize).Clear();
                    var getDesc = (delegate* unmanaged[Stdcall]<nint, byte*, int>)(*(nint**)adapter)[VtGetDesc1];
                    if (getDesc(adapter, desc) < 0) continue;
                    long own = (long)*(nuint*)(desc + OffDedicated);
                    uint flags = *(uint*)(desc + OffFlags);
                    if ((flags & FlagSoftware) != 0 || own <= BuiltInAtMost) continue;
                    if (*(uint*)(desc + OffVendor) == VendorAmd && !IsSeparateAmdCard(new string((char*)desc, 0, 128).Split('\0')[0])) continue;
                    result[(*(uint*)(desc + OffLuidHigh), *(uint*)(desc + OffLuidLow))] = own;
                }
                finally { Release(adapter); }
            }
        }
        finally { Release(factory); }
        return result;
    }

    /// <summary>The fullest card in percent: bytes in use (from the performance counters) against its own memory. Null when they can't be matched.</summary>
    public static double? FullestPercent(IReadOnlyDictionary<(uint high, uint low), double>? used, IReadOnlyDictionary<(uint high, uint low), long>? totals)
    {
        if (used is null || totals is null) return null;
        double? best = null;
        foreach (var (luid, bytes) in used)
            if (totals.TryGetValue(luid, out var total) && total > 0)
                best = Math.Max(best ?? 0, Math.Min(100, 100.0 * bytes / total));
        return best;
    }
}
