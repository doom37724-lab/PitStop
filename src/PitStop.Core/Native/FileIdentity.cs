using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PitStop.Core.Native;

/// <summary>Which file this really is: the drive's number plus the file's number on it. Two names with the same key are one file.</summary>
public readonly record struct FileKey(ulong Volume, UInt128 Id);

/// <summary>A file's real identity and how many names (hard links) it has.</summary>
public readonly record struct FileFacts(FileKey Key, uint Names);

/// <summary>
/// Asks Windows what a path really is: which file, whether it's a link, and where it really sits.
/// Read-only, and never opens a file's contents, so an online-only cloud file isn't downloaded.
/// </summary>
public static unsafe class FileIdentity
{
    const uint ReadAttributes = 0x80, ListDirectory = 0x1, ShareRead = 1, ShareWrite = 2, ShareDelete = 4, OpenExisting = 3;
    const uint BackupSemantics = 0x02000000 /* needed to open folders */, OpenReparsePoint = 0x00200000 /* the link itself, not its target */, NoRecall = 0x00100000;
    const int FileAttributeTagInfo = 9, FileIdInfo = 18, SharingViolation = 32;
    /// <summary>"App execution alias": an empty stand-in Windows makes for Store apps. It can be started, but not opened to look at.</summary>
    const uint AppAliasTag = 0x8000001B;

    /// <summary>BY_HANDLE_FILE_INFORMATION: thirteen 32-bit fields.</summary>
    const int InfoFields = 13, FVolume = 7, FLinks = 10, FIndexHigh = 11, FIndexLow = 12;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandle(SafeFileHandle h, uint* info);
    [DllImport("kernel32.dll")] static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int infoClass, void* info, uint size);
    [DllImport("kernel32.dll")] static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, char* path, uint chars, uint flags);

    /// <summary>Null when Windows can't say (gone, no access).</summary>
    public static FileFacts? Read(string path)
    {
        using var h = Open(path, ReadAttributes, ShareRead | ShareWrite | ShareDelete, OpenReparsePoint | NoRecall);
        uint* b = stackalloc uint[InfoFields];
        if (h.IsInvalid || !GetFileInformationByHandle(h, b)) return null;
        // the long id is needed on ReFS drives; FAT drives only know the short one
        ulong* id = stackalloc ulong[3];
        var key = GetFileInformationByHandleEx(h, FileIdInfo, id, 24)
            ? new FileKey(id[0], new UInt128(id[2], id[1]))
            : new FileKey(b[FVolume], (UInt128)(((ulong)b[FIndexHigh] << 32) | b[FIndexLow]));
        return new(key, b[FLinks]);
    }

    /// <summary>
    /// True for tags that mean "this name stands for another place" (junctions, symbolic links, mount points).
    /// Windows marks those with the name-surrogate bit. OneDrive folders and compressed files also carry tags, but without it.
    /// </summary>
    public static bool IsLinkTag(uint tag) => (tag & 0x20000000) != 0;

    /// <summary>Is this file or folder itself a link to somewhere else?</summary>
    public static bool IsLink(string path) => IsLinkTag(Tag(path));

    /// <summary>Is this file a Windows app shortcut (see <see cref="AppAliasTag"/>)?</summary>
    public static bool IsAppAlias(string path) => Tag(path) == AppAliasTag;

    /// <summary>The special mark on a file or folder, or 0 when it has none or Windows can't say.</summary>
    static uint Tag(string path)
    {
        using var h = Open(path, ReadAttributes, ShareRead | ShareWrite | ShareDelete, OpenReparsePoint | NoRecall);
        uint* info = stackalloc uint[2]; // attributes, tag
        return !h.IsInvalid && GetFileInformationByHandleEx(h, FileAttributeTagInfo, info, 8)
            && (info[0] & (uint)FileAttributes.ReparsePoint) != 0 ? info[1] : 0;
    }

    /// <summary>
    /// Opens a folder (following links) and says where it really is. While the handle stays open, Windows refuses to rename,
    /// move or delete that folder or any folder above it, so nobody can swap it for a link in the meantime.
    /// real is null when it can't be held. busy = because another program already has it open in a way that lets that program
    /// rename it: a lighter handle would still open then, but wouldn't stop the swap, so it's never used as a hold.
    /// </summary>
    public static SafeFileHandle HoldFolder(string dir, out string? real, out bool busy)
    {
        var h = Open(dir, ReadAttributes | ListDirectory, ShareRead | ShareWrite, 0);
        busy = h.IsInvalid && Marshal.GetLastPInvokeError() == SharingViolation;
        real = h.IsInvalid ? null : FinalPath(h);
        return h;
    }

    /// <summary>Where a folder really is once every link is followed. Only looks, holds nothing. Null when Windows can't say.</summary>
    public static string? RealFolder(string dir)
    {
        using var h = Open(dir, ReadAttributes, ShareRead | ShareWrite | ShareDelete, 0);
        return h.IsInvalid ? null : FinalPath(h);
    }

    static string? FinalPath(SafeFileHandle h)
    {
        var buf = new char[512];
        while (true)
        {
            uint n;
            fixed (char* p = buf) n = GetFinalPathNameByHandleW(h, p, (uint)buf.Length, 0);
            if (n == 0) return null;
            if (n >= buf.Length) { buf = new char[n + 1]; continue; }
            var s = new string(buf, 0, (int)n);
            return s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + s[8..] : s.StartsWith(@"\\?\") ? s[4..] : s;
        }
    }

    static SafeFileHandle Open(string path, uint access, uint share, uint flags)
    {
        var full = Path.GetFullPath(path);
        var name = full.StartsWith(@"\\?\") ? full : full.StartsWith(@"\\") ? @"\\?\UNC\" + full[2..] : @"\\?\" + full; // works past 260 letters too
        return CreateFileW(name, access, share, 0, OpenExisting, BackupSemantics | flags, 0);
    }
}
