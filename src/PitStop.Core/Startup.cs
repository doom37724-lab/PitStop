using System.Diagnostics;
using Microsoft.Win32;

namespace PitStop.Core;

public enum StartupSource { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }

public sealed record StartupItem(
    string Id, string Name, string Command, string Where, bool Enabled, bool AllUsers,
    string? Publisher, string What, string Verdict, string Why, string? FilePath);

/// <summary>One registry write. Bytes null = delete the value. Used directly, or by the admin helper for all-users entries.</summary>
public sealed record RegWrite(bool Machine, string Key, string Name, byte[]? Bytes);

/// <summary>
/// Apps that start with Windows, read from the same places Task Manager uses. Turning one off works exactly
/// like Task Manager (it flips Windows' own on/off switch, it doesn't delete anything), so it can always be put back.
/// </summary>
public sealed class Startup(History history, Func<List<RegWrite>, (bool ok, string? error)> runAsAdmin) : IUndoer
{
    public const string ChangeKind = "startup-off";
    public string Kind => ChangeKind;

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    static (bool machine, string approvedKey, string where) Info(StartupSource s) => s switch
    {
        StartupSource.UserRun => (false, Approved + "Run", "Your account"),
        StartupSource.MachineRun => (true, Approved + "Run", "Everyone on this PC"),
        StartupSource.MachineRun32 => (true, Approved + "Run32", "Everyone on this PC"),
        StartupSource.UserFolder => (false, Approved + "StartupFolder", "Your Startup folder"),
        _ => (true, Approved + "StartupFolder", "Everyone's Startup folder"),
    };

    /// <summary>Windows' own rule: an even first byte (or no value) = on, odd = off.</summary>
    public static bool IsEnabled(byte[]? approved) => approved is null || approved.Length == 0 || (approved[0] & 1) == 0;

    /// <summary>The bytes Task Manager writes to turn an entry off: 03 00 00 00 + the time it was turned off.</summary>
    public static byte[] DisabledBytes(DateTime when)
    {
        var b = new byte[12];
        b[0] = 3;
        BitConverter.GetBytes(when.ToFileTimeUtc()).CopyTo(b, 4);
        return b;
    }

    public List<StartupItem> List() => Read().items;

    /// <summary>
    /// The list, plus which places could be read completely. A place that can't be read (no permission, a broken folder) is
    /// left out instead of stopping the whole list, and the "New at startup" note never calls its entries gone.
    /// </summary>
    public (List<StartupItem> items, List<string> kindsRead) Read()
    {
        var items = new List<StartupItem>();
        var kinds = new List<string>();
        void Place(StartupSource src, Action<List<StartupItem>> read)
        {
            var found = new List<StartupItem>();
            try { read(found); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return; }
            items.AddRange(found);
            kinds.Add(src.ToString());
        }
        void FromRun(RegistryKey hive, string key, StartupSource src) => Place(src, found =>
        {
            using var k = hive.OpenSubKey(key);
            if (k is null) return;
            foreach (var name in k.GetValueNames())
                if (k.GetValue(name) is string cmd && !string.IsNullOrWhiteSpace(cmd)) found.Add(Make(src, name, cmd, ExeFromCommand(cmd)));
        });
        void FromFolder(string folder, StartupSource src) => Place(src, found =>
        {
            if (!Directory.Exists(folder)) return;
            foreach (var f in Directory.GetFiles(folder))
            {
                if (Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                var target = Path.GetExtension(f).Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(f) : f;
                found.Add(Make(src, Path.GetFileName(f), target ?? f, target));
            }
        });
        FromRun(Registry.CurrentUser, RunKey, StartupSource.UserRun);
        FromRun(Registry.LocalMachine, RunKey, StartupSource.MachineRun);
        FromRun(Registry.LocalMachine, Run32Key, StartupSource.MachineRun32);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.UserFolder);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.CommonFolder);
        return (items.OrderBy(i => !i.Enabled).ThenBy(i => Order(i.Verdict)).ThenBy(i => i.Name).ToList(), kinds);
    }

    /// <summary>An entry as the "New at startup" watch sees it: where it is and its name there, never its on/off switch.</summary>
    public static StartupSeen Seen(StartupItem i)
    {
        int bar = i.Id.IndexOf('|');
        return new(i.Id, bar > 0 ? i.Id[..bar] : i.Id, bar > 0 ? i.Id[(bar + 1)..] : i.Id, i.Name, i.FilePath);
    }

    static int Order(string verdict) => verdict switch { "Not needed" => 0, "Your choice" => 1, "Not sure" => 2, _ => 3 };

    StartupItem Make(StartupSource src, string valueName, string command, string? file)
    {
        var (machine, approvedKey, where) = Info(src);
        var approved = ReadApproved(machine, approvedKey, valueName);
        string? publisher = null; string? desc = null;
        if (file is not null && File.Exists(file))
            try { var vi = FileVersionInfo.GetVersionInfo(file); publisher = vi.CompanyName?.Trim(); desc = vi.FileDescription?.Trim(); } catch { }
        var key = file is null ? valueName : Path.GetFileNameWithoutExtension(file);
        var (what, verdict, why) = StartupKnowledge.Lookup(key, valueName, publisher);
        string name = !string.IsNullOrEmpty(desc) && desc.Length <= 40 ? desc : valueName;
        return new StartupItem($"{src}|{valueName}", name, command, where, IsEnabled(approved), machine, publisher, what, verdict, why, file);
    }

    static byte[]? ReadApproved(bool machine, string key, string name)
    {
        using var k = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(key);
        return k?.GetValue(name) as byte[];
    }

    sealed record UndoData(string Id, string Name, bool Machine, string ApprovedKey, string ValueName, byte[]? Previous);

    public (Change change, List<string> problems) TurnOff(IReadOnlyCollection<string> ids) => Set(ids, on: false);
    public (Change change, List<string> problems) TurnOn(IReadOnlyCollection<string> ids) => Set(ids, on: true);

    /// <summary>The bytes Task Manager writes to turn an entry on.</summary>
    public static byte[] EnabledBytes() => [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Turn the picked entries off (or on). Recorded in the history first; all-users entries ask Windows for admin rights once.</summary>
    (Change change, List<string> problems) Set(IReadOnlyCollection<string> ids, bool on)
    {
        var all = List().Where(i => ids.Contains(i.Id) && i.Enabled != on).ToList();
        var plan = all.Select(i =>
        {
            var src = Enum.Parse<StartupSource>(i.Id.Split('|')[0]);
            var (machine, approvedKey, _) = Info(src);
            var valueName = i.Id[(i.Id.IndexOf('|') + 1)..];
            return new UndoData(i.Id, i.Name, machine, approvedKey, valueName, ReadApproved(machine, approvedKey, valueName));
        }).ToList();
        var change = history.Begin(ChangeKind, $"Turned {(on ? "on" : "off")} {Plural(plan.Count)} at startup", plan.Select(p => p.Name), plan);

        var now = DateTime.Now;
        var problems = new List<string>();
        byte[] Bytes() => on ? EnabledBytes() : DisabledBytes(now);
        var userWrites = plan.Where(p => !p.Machine).Select(p => new RegWrite(false, p.ApprovedKey, p.ValueName, Bytes())).ToList();
        var adminWrites = plan.Where(p => p.Machine).Select(p => new RegWrite(true, p.ApprovedKey, p.ValueName, Bytes())).ToList();
        var (okUser, errUser) = Apply(userWrites);
        if (!okUser) problems.Add(errUser ?? "Couldn't change your startup apps.");
        if (adminWrites.Count > 0)
        {
            var (okAdmin, errAdmin) = runAsAdmin(adminWrites);
            if (!okAdmin) problems.Add(errAdmin ?? "Admin rights were not given, so apps for everyone on this PC were left on.");
        }

        // what really changed = entries that now read the way we wanted
        var done = plan.Where(p => IsEnabled(ReadApproved(p.Machine, p.ApprovedKey, p.ValueName)) == on).ToList();
        var state = done.Count == plan.Count ? ChangeState.Done : done.Count == 0 ? ChangeState.Failed : ChangeState.PartlyDone;
        change = history.Finish(change.Id, state, problems.Count == 0 ? null : string.Join(" ", problems), done);
        return (change, problems);
    }

    /// <summary>Put each entry's switch back exactly as it was before (including "no switch at all").</summary>
    public (bool ok, string note) Undo(Change c)
    {
        var data = History.Read<List<UndoData>>(c);
        var writes = data.Select(d => new RegWrite(d.Machine, d.ApprovedKey, d.ValueName, d.Previous)).ToList();
        var (okU, errU) = Apply(writes.Where(w => !w.Machine).ToList());
        var machine = writes.Where(w => w.Machine).ToList();
        var (okM, errM) = machine.Count > 0 ? runAsAdmin(machine) : (true, null);
        var back = data.Where(d => IsEnabled(ReadApproved(d.Machine, d.ApprovedKey, d.ValueName)) == IsEnabled(d.Previous)).Select(d => d.Name).ToList();
        bool ok = okU && okM && back.Count == data.Count;
        return (ok, ok ? $"Put back as before: {string.Join(", ", back)}." : string.Join(" ", new[] { errU, errM, $"Put back {back.Count} of {data.Count}." }.Where(s => s is not null)));
    }

    /// <summary>
    /// The admin helper only ever writes Windows' startup on/off switches: anything else is refused,
    /// so the elevated helper can't be misused to change other parts of the system.
    /// </summary>
    public static bool IsAllowedAdminWrite(RegWrite w) => AdminTask.CheckWrite(w) == AdminExit.Done;

    /// <summary>The only lists the admin helper may write: the all-users on/off switches Task Manager uses.</summary>
    static readonly string[] AdminLists = ["Run", "Run32", "StartupFolder"];

    /// <summary>The short name the admin helper is given for a registry key, or null if it may not touch that key.</summary>
    public static string? AdminListFor(string? key) => AdminLists.FirstOrDefault(l => string.Equals(Approved + l, key, StringComparison.OrdinalIgnoreCase));
    /// <summary>The other way round: the helper builds the registry key itself, from this fixed list only.</summary>
    public static string? AdminKeyFor(string? list) => AdminLists.Contains(list) ? Approved + list : null;

    /// <summary>Apply registry writes in this process (used for your own account, and by the admin helper).</summary>
    public static (bool ok, string? error) Apply(IReadOnlyList<RegWrite> writes)
    {
        try
        {
            foreach (var w in writes)
            {
                using var k = (w.Machine ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey(w.Key, writable: true);
                if (w.Bytes is null) k.DeleteValue(w.Name, throwOnMissingValue: false);
                else k.SetValue(w.Name, w.Bytes, RegistryValueKind.Binary);
            }
            return (true, null);
        }
        catch (Exception ex) { return (false, "Couldn't change the startup setting: " + ex.Message); }
    }

    /// <summary>"C:\x y\a.exe" -silent → C:\x y\a.exe ; C:\a\b.exe --x → C:\a\b.exe</summary>
    public static string? ExeFromCommand(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.StartsWith('"')) { int e = cmd.IndexOf('"', 1); return e > 1 ? cmd[1..e] : null; }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? cmd[..(exe + 4)] : cmd.Split(' ')[0];
    }

    /// <summary>Where a .lnk shortcut leads, or null when Windows can't say.</summary>
    internal static string? ShortcutTarget(string lnk)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            dynamic sc = shell.CreateShortcut(lnk);
            string target = sc.TargetPath;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch { return null; }
    }

    static string Plural(int n) => n == 1 ? "1 app" : $"{n} apps";
}
