using System.Diagnostics;
using Microsoft.Win32;

namespace PitStop.Core;

/// <summary>One kind of Windows leftover, cleaned by Windows' own cleaner (Disk Cleanup) handlers.</summary>
public sealed record SystemItem(string Id, string Name, string What, string? Warning, string[] Handlers, string[] Paths);

public sealed record SystemItemSize(string Id, long? Bytes, bool Present, bool Partial);

/// <summary>
/// Windows leftovers. These can't go to the Recycle Bin, so they're the ONLY permanent removals in PitStop:
/// always listed one by one, marked "can't be undone", never pre-ticked, and done by Windows' own cleaner
/// with admin rights. Deliberately NOT offered: shader caches (games stutter while rebuilding them),
/// "Reset this PC" files, language packs, Downloads, the Recycle Bin, file versions and Defender files.
/// </summary>
public static class SystemCleanup
{
    const string VolumeCaches = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";
    const string Flag = "StateFlags0731";   // PitStop's own Disk Cleanup "profile" number
    static string Win => Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static string SysDrive => Path.GetPathRoot(Win)!;

    public static readonly SystemItem[] Items =
    [
        new("windows-old", "Previous Windows installation",
            "The copy of your old Windows kept after an upgrade (the Windows.old folder and upgrade leftovers).",
            "After this you can't go back to your previous Windows version (Settings → System → Recovery → Go back).",
            ["Previous Installations", "Upgrade Discarded Files", "Temporary Setup Files"],
            [Path.Combine(SysDrive, "Windows.old"), Path.Combine(SysDrive, "$Windows.~BT"), Path.Combine(SysDrive, "$Windows.~WS")]),
        new("update-cleanup", "Old Windows Update files",
            "Older copies of Windows parts that newer updates replaced.",
            "Afterwards, updates that are already installed can't be uninstalled.",
            ["Update Cleanup"], []),
        new("delivery", "Update sharing files (Delivery Optimization)",
            "Update pieces Windows keeps to share with other PCs. Windows downloads them again if needed.",
            null,
            ["Delivery Optimization Files"],
            [Path.Combine(Win, @"SoftwareDistribution\DeliveryOptimization"), Path.Combine(Win, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")]),
        new("windows-temp", "Windows' temporary files",
            "Windows' own temporary files and logs that nothing has used for a week.",
            null,
            ["Temporary Files"], [Path.Combine(Win, "Temp")]),
        new("error-reports", "Error reports and crash dumps",
            "Reports and memory dumps saved after crashes. Only useful if someone is fixing a crash.",
            "If you're sending crash details to someone (like a game's support team), do that first.",
            ["Windows Error Reporting Files", "System error memory dump files", "System error minidump files", "Old ChkDsk Files", "Feedback Hub Archive log files", "Diagnostic Data Viewer database files"],
            [@"C:\ProgramData\Microsoft\Windows\WER", Path.Combine(Win, "MEMORY.DMP"), Path.Combine(Win, "Minidump"), Path.Combine(Win, "LiveKernelReports")]),
        new("logs", "Old upgrade and setup logs",
            "Notes Windows wrote while installing or upgrading.", null,
            ["Windows Upgrade Log Files", "Setup Log Files", "Windows Reset Log Files"], [Path.Combine(Win, "Panther")]),
        new("thumbnails", "Picture thumbnails",
            "Small previews of your pictures and videos. Windows makes them again when you open a folder (it's a bit slower the first time).",
            null, ["Thumbnail Cache"], [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Windows\Explorer")]),
        new("driver-packages", "Old driver versions",
            "Older copies of drivers that newer ones replaced.",
            "Afterwards you can't roll a driver back to those older versions.",
            ["Device Driver Packages"], []),
    ];

    public static bool IsKnownId(string id) => Items.Any(i => i.Id == id);

    /// <summary>Measure each leftover. Run with admin rights for exact numbers; without, sizes are "at least".</summary>
    public static List<SystemItemSize> Measure()
    {
        var list = new List<SystemItemSize>();
        foreach (var item in Items)
        {
            if (item.Paths.Length == 0) { list.Add(new(item.Id, null, true, false)); continue; }
            long total = 0; bool present = false, partial = false;
            foreach (var p in item.Paths)
            {
                if (File.Exists(p)) { present = true; try { total += new FileInfo(p).Length; } catch { partial = true; } continue; }
                if (!Directory.Exists(p)) continue;
                present = true;
                var (bytes, denied) = FolderSize(p, item.Id == "thumbnails" ? "thumbcache_*.db" : "*");
                total += bytes; partial |= denied;
            }
            list.Add(new(item.Id, present ? total : 0, present, partial));
        }
        return list;
    }

    static (long bytes, bool denied) FolderSize(string dir, string pattern)
    {
        long sum = 0; bool denied = false;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        var stack = new Stack<string>(); stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            try
            {
                foreach (var f in new DirectoryInfo(d).EnumerateFiles(pattern, new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })) sum += f.Length;
                if (pattern == "*") foreach (var s in Directory.EnumerateDirectories(d, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })) stack.Push(s);
            }
            catch (UnauthorizedAccessException) { denied = true; }
            catch (IOException) { denied = true; }
        }
        return (sum, denied);
    }

    /// <summary>
    /// How Windows' cleaner is started. It finds the folders to empty through variables like %TEMP% and %WINDIR%, and any program
    /// can change those for this account, so they're all filled in here from Windows itself. TEMP becomes Windows' own temp folder:
    /// the owner's is already covered by "Your files", which uses the Recycle Bin.
    /// </summary>
    internal static ProcessStartInfo CleanerStart()
    {
        var sys = Environment.SystemDirectory;
        var psi = new ProcessStartInfo(Path.Combine(sys, "cleanmgr.exe"), "/sagerun:731") { UseShellExecute = false, WorkingDirectory = sys };
        var v = psi.Environment;
        v["windir"] = v["SystemRoot"] = Win;
        v["SystemDrive"] = WindowsFolders.Drive;
        v["TEMP"] = v["TMP"] = Path.Combine(Win, "Temp");
        v["PATH"] = sys + ";" + Win;
        v["ProgramData"] = v["ALLUSERSPROFILE"] = WindowsFolders.ProgramData;
        v["PUBLIC"] = WindowsFolders.Public;
        v["USERPROFILE"] = WindowsFolders.Profile;
        v["LOCALAPPDATA"] = WindowsFolders.LocalAppData;
        v["APPDATA"] = WindowsFolders.AppData;
        return psi;
    }

    /// <summary>
    /// ADMIN ONLY (run inside the admin helper). Ticks the chosen Disk Cleanup handlers under PitStop's own profile
    /// number, runs Windows' cleaner with it, then removes PitStop's ticks again. Only ids from <see cref="Items"/> are accepted.
    /// </summary>
    public static AdminExit RunCleaner(IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0 || !ids.All(IsKnownId)) return AdminExit.UnknownItem;
        var handlers = Items.Where(i => ids.Contains(i.Id)).SelectMany(i => i.Handlers).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var root = Registry.LocalMachine.OpenSubKey(VolumeCaches, writable: true);
        if (root is null) return AdminExit.CleanerMissing;
        try
        {
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name, writable: true);
                if (k is null) continue;
                if (handlers.Contains(name)) k.SetValue(Flag, 2, RegistryValueKind.DWord);
                else k.DeleteValue(Flag, throwOnMissingValue: false);
            }
            using var p = Process.Start(CleanerStart());
            if (p is null) return AdminExit.CleanerDidNotStart;
            bool finished = p.WaitForExit(TimeSpan.FromMinutes(45));
            // cleanmgr hands some work to child processes; give them a while to finish, but never wait forever
            // (another cleanmgr the owner opened would otherwise keep this helper, and PitStop's ticks, around for good)
            var deadline = DateTime.UtcNow.AddMinutes(10);
            while (DateTime.UtcNow < deadline)
            {
                var left = Process.GetProcessesByName("cleanmgr");
                bool any = left.Length > 0;
                foreach (var x in left) x.Dispose();
                if (!any) break;
                Thread.Sleep(1000);
            }
            return finished ? AdminExit.Done : AdminExit.CleanerTimedOut;
        }
        catch { return AdminExit.CleanerFailed; }
        finally
        {
            foreach (var name in root.GetSubKeyNames())
                try { using var k = root.OpenSubKey(name, writable: true); k?.DeleteValue(Flag, throwOnMissingValue: false); } catch { }
        }
    }
}

/// <summary>Records Windows-leftover cleanups in the History. They're permanent, so Undo only explains that.</summary>
public sealed class SystemCleanupRecord(History history) : IUndoer
{
    public const string ChangeKind = "system-cleanup";
    public string Kind => ChangeKind;

    public Change Begin(IReadOnlyCollection<string> ids) =>
        history.Begin(ChangeKind, "Windows leftovers removed (can't be undone)",
            SystemCleanup.Items.Where(i => ids.Contains(i.Id)).Select(i => i.Name), new { ids });

    public Change Finish(Change c, bool ok, string? error, long? freedBytes) =>
        history.Finish(c.Id, ok ? ChangeState.CannotUndo : ChangeState.Failed,
            ok ? $"Windows' own cleaner removed them{(freedBytes > 0 ? $" and about {Explain.Bytes(freedBytes.Value)} was freed" : "")}. This can't be undone." : error);

    public (bool ok, string note) Undo(Change c) => (false, "Windows leftovers are removed for good, so this can't be undone.");
}
