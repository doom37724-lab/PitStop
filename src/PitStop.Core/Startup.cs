using System.Diagnostics;
using Microsoft.Win32;

namespace PitStop.Core;

public enum StartupSource { UserRun, MachineRun, MachineRun32, UserFolder, CommonFolder }

public sealed record StartupItem(
    string Id, string Name, string Command, string Where, bool Enabled, bool AllUsers,
    string? Publisher, string What, string Verdict, string Why, string? FilePath)
{
    /// <summary>"app" (Run lists and Startup folders), "task" (a scheduled task) or "store" (a Store app).</summary>
    public string Type { get; init; } = "app";
    /// <summary>False when PitStop only shows it (admin rights needed, kept by your organization...); CantWhy says why.</summary>
    public bool CanSwitch { get; init; } = true;
    public string? CantWhy { get; init; }
    /// <summary>A plain warning shown before it's switched off (security, driver-helper and backup programs).</summary>
    public string? Careful { get; init; }
}

/// <summary>The whole startup list: what was read, which places were read completely, Windows' own hidden tasks, and whether reading ran out of time.</summary>
public sealed record StartupList(List<StartupItem> Items, List<string> KindsRead, int WindowsTasksHidden, bool TimedOut, bool ExtrasRead);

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

    /// <summary>The scheduled tasks and Store apps (the tests give made-up ones).</summary>
    public IStartupExtras Extras { get; init; } = new WindowsStartupExtras();
    /// <summary>The Run lists and Startup folders (the tests give made-up ones; on a PC this is <see cref="Read"/>).</summary>
    public Func<(List<StartupItem> items, List<string> kindsRead)>? ReadClassic { get; init; }
    public string WindowsDir { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    public string ProgramFilesDir { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    /// <summary>The extra entries as the owner last saw them: a switch is only flipped when it's still exactly like that.</summary>
    readonly Dictionary<string, (string print, string name)> _listed = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, bool> _onByDefault = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Everything: the Run lists and Startup folders, then scheduled tasks and Store apps that run at sign-in or start-up.
    /// Reading tasks has a time limit; what didn't come in time isn't shown (and its place isn't counted as read).
    /// </summary>
    /// <param name="remember">false for the look by the clock: what the owner saw on the Startup screen stays what a switch is checked against.</param>
    /// <param name="extras">false: only the Run lists and Startup folders (tasks and Store apps aren't read, and their places aren't counted as read).</param>
    /// <param name="classic">The Run lists and Startup folders when they were read a moment ago, so they aren't read twice.</param>
    public StartupList ReadAll(CancellationToken ct = default, bool remember = true, bool extras = true, (List<StartupItem> items, List<string> kindsRead)? classic = null)
    {
        var (items, kinds) = classic is { } c ? (c.items, [.. c.kindsRead]) : (ReadClassic ?? Read)();
        ExtrasRead extra;
        if (!extras) extra = new([], [], false, false, false);
        else try { extra = Extras.Read(ct); }
        catch (Exception e) when (e is not OutOfMemoryException) { ErrorLog.Shared.Add("reading scheduled tasks and Store apps", e); extra = new([], [], false, false, false); }
        int hidden = 0;
        var more = new List<StartupItem>();
        lock (_listed)
        {
            foreach (var t in extra.Tasks)
            {
                if (StartupExtras.IsWindowsOwn(t, WindowsDir, ProgramFilesDir)) { hidden++; continue; }
                var item = MakeTask(t);
                if (remember) _listed[item.Id] = (StartupExtras.Print(t), item.Name);
                more.Add(item);
            }
            foreach (var a in extra.StoreApps)
            {
                var item = MakeStore(a);
                if (remember) { _listed[item.Id] = (StartupExtras.Print(a), item.Name); _onByDefault[item.Id] = a.OnByDefault; }
                more.Add(item);
            }
        }
        if (extra.TasksRead) kinds.Add(StartupExtras.TaskKind);
        if (extra.StoreAppsRead) kinds.Add(StartupExtras.StoreKind);
        return new(Sorted(items.Concat(more)), kinds, hidden, extra.TimedOut, extra.TasksRead && extra.StoreAppsRead);
    }

    static List<StartupItem> Sorted(IEnumerable<StartupItem> items) => [.. items.OrderBy(i => !i.Enabled).ThenBy(i => Order(i.Verdict)).ThenBy(i => i.Name)];

    static bool IsExtra(string id) => id.StartsWith(StartupExtras.TaskKind + "|", StringComparison.Ordinal) || id.StartsWith(StartupExtras.StoreKind + "|", StringComparison.Ordinal);

    /// <summary>
    /// The same list after a switch, without going through every scheduled task and Store app again (that takes a second or more).
    /// The Run lists and Startup folders are read again (quick), and of the rest only the entries that were switched.
    /// </summary>
    public StartupList Refresh(StartupList last, IReadOnlyCollection<string> switched, (List<StartupItem> items, List<string> kindsRead)? classic = null)
    {
        var (items, kinds) = classic ?? (ReadClassic ?? Read)();
        var ids = switched.Where(IsExtra).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var more = new List<StartupItem>();
        foreach (var i in last.Items.Where(i => IsExtra(i.Id)))
            if (!ids.Contains(i.Id)) more.Add(i); else if (Again(i) is { } now) more.Add(now);
        return last with { Items = Sorted(items.Concat(more)), KindsRead = [.. kinds, .. last.KindsRead.Where(k => k is StartupExtras.TaskKind or StartupExtras.StoreKind)] };
    }

    /// <summary>One task or Store app as it is now, remembered as what the owner sees. Null when the task is gone.</summary>
    StartupItem? Again(StartupItem i)
    {
        string key = i.Id[(i.Id.IndexOf('|') + 1)..];
        try
        {
            if (i.Type == "task")
            {
                if (Extras.Task(key) is not { } t) return null;
                var item = MakeTask(t);
                lock (_listed) _listed[item.Id] = (StartupExtras.Print(t), item.Name);
                return item;
            }
            var (family, task) = SplitStore(key);
            var state = Extras.StoreState(family, task);
            bool byDefault = OnByDefault(i.Id);
            var (on, canSwitch, why) = StartupExtras.StoreSwitch(state, byDefault);
            lock (_listed) _listed[i.Id] = (StartupExtras.Print(state, byDefault), i.Name);
            return i with { Enabled = on, CanSwitch = canSwitch, CantWhy = why };
        }
        // can't be read right now: shown as it was, and the next switch checks it again first
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException) { return i; }
    }

    StartupItem MakeTask(RawTask t)
    {
        var exe = StartupExtras.Expand(t.ExePath, WindowsDir, ProgramFilesDir);
        string? publisher = null; string? desc = null;
        // a task run through cmd, PowerShell, rundll32 and the like is named by the task, never "Windows PowerShell, by Microsoft"
        bool host = exe is not null && (StartupExtras.IsScriptHost(exe) || StartupExtras.IsInterpreter(exe));
        if (exe is not null && !host && Path.IsPathFullyQualified(exe) && File.Exists(exe))
            try { var vi = FileVersionInfo.GetVersionInfo(exe); publisher = vi.CompanyName?.Trim(); desc = vi.FileDescription?.Trim(); } catch { }
        if (StartupExtras.NotFilledIn(desc)) desc = null;
        if (StartupExtras.NotFilledIn(publisher)) publisher = null;
        string name = StartupWatch.Clean(!string.IsNullOrEmpty(desc) && desc.Length <= 40 ? desc : t.Name);
        var (what, verdict, why) = StartupKnowledge.Lookup(exe is null || host ? t.Name : Path.GetFileNameWithoutExtension(exe), t.Name, publisher);
        var cant = StartupExtras.NeedsAdmin(t);
        string when = t.AtSignIn ? "at sign-in" : "when the PC starts";
        string command = exe is null ? (t.ComHandler ? "A built-in Windows handler" : "No program") : (exe + (string.IsNullOrWhiteSpace(t.Arguments) ? "" : " " + t.Arguments));
        return new StartupItem($"{StartupExtras.TaskKind}|{t.Path}", name, command, $"Scheduled task, {when}", t.Enabled, !t.IsYours, publisher, what, verdict, why, exe)
        { Type = "task", CanSwitch = cant is null, CantWhy = cant, Careful = StartupExtras.Careful(t.Name, publisher, exe) };
    }

    StartupItem MakeStore(RawStoreTask a)
    {
        var (on, canSwitch, why) = StartupExtras.StoreSwitch(a.State, a.OnByDefault);
        var (what, verdict, whyItIs) = StartupKnowledge.Lookup(a.Exe is null ? a.Name : Path.GetFileNameWithoutExtension(a.Exe), a.Name, a.Publisher);
        return new StartupItem(StartupExtras.StoreId(a), a.Name, a.Exe ?? a.Name, "Store app", on, false, a.Publisher, what, verdict, whyItIs, a.Exe)
        { Type = "store", CanSwitch = canSwitch, CantWhy = why, Careful = StartupExtras.Careful(a.Name, a.Publisher, a.Exe) };
    }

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
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException) { return; }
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

    /// <summary>An entry as the "New at startup" watch sees it: where it is, its name there, and whether it's on.</summary>
    public static StartupSeen Seen(StartupItem i)
    {
        int bar = i.Id.IndexOf('|');
        return new(i.Id, bar > 0 ? i.Id[..bar] : i.Id, bar > 0 ? i.Id[(bar + 1)..] : i.Id, i.Name, i.FilePath, i.Enabled);
    }

    static int Order(string verdict) => verdict switch { "Not needed" => 0, "Your choice" => 1, "Not sure" => 2, _ => 3 };

    StartupItem Make(StartupSource src, string valueName, string command, string? file)
    {
        var (machine, approvedKey, where) = Info(src);
        var approved = ReadApproved(machine, approvedKey, valueName);
        string? publisher = null; string? desc = null;
        if (file is not null && File.Exists(file))
            try { var vi = FileVersionInfo.GetVersionInfo(file); publisher = vi.CompanyName?.Trim(); desc = vi.FileDescription?.Trim(); } catch { }
        if (file is not null && StartupExtras.IsInterpreter(file)) desc = publisher = null;
        if (StartupExtras.NotFilledIn(desc)) desc = null;
        if (StartupExtras.NotFilledIn(publisher)) publisher = null;
        var key = file is null ? valueName : Path.GetFileNameWithoutExtension(file);
        var (what, verdict, why) = StartupKnowledge.Lookup(key, valueName, publisher);
        string name = !string.IsNullOrEmpty(desc) && desc.Length <= 40 ? desc : valueName;
        return new StartupItem($"{src}|{valueName}", name, command, where, IsEnabled(approved), machine, publisher, what, verdict, why, file)
        { Careful = StartupExtras.Careful(valueName, publisher, file) };
    }

    static byte[]? ReadApproved(bool machine, string key, string name)
    {
        using var k = (machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(key);
        return k?.GetValue(name) as byte[];
    }

    /// <summary>
    /// What to put back. Run lists and Startup folders: the on/off bytes (Previous). Scheduled tasks and Store apps (Extra set):
    /// the task's own switch (PrevOn), or the Store app's switch value (PrevState, null = there was none).
    /// </summary>
    sealed record UndoData(string Id, string Name, bool Machine, string ApprovedKey, string ValueName, byte[]? Previous,
        string? Extra = null, string? ExtraKey = null, bool? PrevOn = null, int? PrevState = null);

    public (Change change, List<string> problems) TurnOff(IReadOnlyCollection<string> ids) => Set(ids, on: false);
    public (Change change, List<string> problems) TurnOn(IReadOnlyCollection<string> ids) => Set(ids, on: true);

    /// <summary>The bytes Task Manager writes to turn an entry on.</summary>
    public static byte[] EnabledBytes() => [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Turn the picked entries off (or on). Recorded in the history first; all-users entries ask Windows for admin rights once.</summary>
    (Change change, List<string> problems) Set(IReadOnlyCollection<string> ids, bool on)
    {
        var problems = new List<string>();
        var extras = PlanExtras(ids.Where(IsExtra).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), on, problems);
        var classic = ids.Where(i => !IsExtra(i)).ToList();
        var all = classic.Count == 0 ? [] : List().Where(i => classic.Contains(i.Id) && i.Enabled != on).ToList();
        var plan = all.Select(i =>
        {
            var src = Enum.Parse<StartupSource>(i.Id.Split('|')[0]);
            var (machine, approvedKey, _) = Info(src);
            var valueName = i.Id[(i.Id.IndexOf('|') + 1)..];
            return new UndoData(i.Id, i.Name, machine, approvedKey, valueName, ReadApproved(machine, approvedKey, valueName));
        }).Concat(extras).ToList();
        // every pick was refused (changed, gone, needs admin): nothing happens, so nothing goes into History
        if (plan.Count == 0)
            return (new Change { Kind = ChangeKind, Title = "Nothing was changed at startup", State = ChangeState.Failed, Note = problems.Count == 0 ? null : string.Join(" ", problems) }, problems);
        // written to History before anything changes
        var change = history.Begin(ChangeKind, $"Turned {(on ? "on" : "off")} {Plural(plan.Count)} at startup", plan.Select(p => p.Name), plan);

        var now = DateTime.Now;
        byte[] Bytes() => on ? EnabledBytes() : DisabledBytes(now);
        var userWrites = plan.Where(p => p.Extra is null && !p.Machine).Select(p => new RegWrite(false, p.ApprovedKey, p.ValueName, Bytes())).ToList();
        var adminWrites = plan.Where(p => p.Extra is null && p.Machine).Select(p => new RegWrite(true, p.ApprovedKey, p.ValueName, Bytes())).ToList();
        var (okUser, errUser) = userWrites.Count > 0 ? Apply(userWrites) : (true, null);
        if (!okUser) problems.Add(errUser ?? "Couldn't change your startup apps.");
        foreach (var p in plan.Where(p => p.Extra is not null))
            if (SetExtra(p, on) is { } err) problems.Add(err);
        if (adminWrites.Count > 0)
        {
            var (okAdmin, errAdmin) = runAsAdmin(adminWrites);
            if (!okAdmin) problems.Add(errAdmin ?? "Admin rights were not given, so apps for everyone on this PC were left on.");
        }

        // what really changed = entries that now read the way we wanted
        var done = plan.Where(p => IsOnNow(p) == on).ToList();
        var state = done.Count == plan.Count ? ChangeState.Done : done.Count == 0 ? ChangeState.Failed : ChangeState.PartlyDone;
        change = history.Finish(change.Id, state, problems.Count == 0 ? null : string.Join(" ", problems), done);
        return (change, problems);
    }

    /// <summary>Put each entry's switch back exactly as it was before (including "no switch at all").</summary>
    public (bool ok, string note) Undo(Change c)
    {
        var data = History.Read<List<UndoData>>(c);
        var writes = data.Where(d => d.Extra is null).Select(d => new RegWrite(d.Machine, d.ApprovedKey, d.ValueName, d.Previous)).ToList();
        var user = writes.Where(w => !w.Machine).ToList();
        var (okU, errU) = user.Count > 0 ? Apply(user) : (true, null);
        var machine = writes.Where(w => w.Machine).ToList();
        var (okM, errM) = machine.Count > 0 ? runAsAdmin(machine) : (true, null);
        var errX = data.Where(d => d.Extra is not null).Select(PutBack).Where(e => e is not null).ToList();
        var back = data.Where(d => d.Extra is null ? IsEnabled(ReadApproved(d.Machine, d.ApprovedKey, d.ValueName)) == IsEnabled(d.Previous) : IsBack(d)).Select(d => d.Name).ToList();
        bool ok = okU && okM && back.Count == data.Count;
        return (ok, ok ? $"Put back as before: {string.Join(", ", back)}." : string.Join(" ", new[] { errU, errM }.Concat(errX).Append($"Put back {back.Count} of {data.Count}.").Where(s => s is not null)));
    }

    // ---------- scheduled tasks and Store apps ----------

    /// <summary>
    /// Checks each picked task or Store app against what the owner saw: still there, unchanged, allowed to be switched.
    /// Anything that changed since the list was read is left alone with a note, never switched.
    /// </summary>
    List<UndoData> PlanExtras(List<string> ids, bool on, List<string> problems)
    {
        var plan = new List<UndoData>();
        foreach (var id in ids)
        {
            (string print, string name) seen;
            lock (_listed) if (!_listed.TryGetValue(id, out seen)) { problems.Add("Something you picked wasn't in PitStop's last look, so PitStop left it alone. Look again."); continue; }
            int bar = id.IndexOf('|');
            string kind = id[..bar], key = id[(bar + 1)..];
            try
            {
                if (kind == StartupExtras.TaskKind)
                {
                    var t = Extras.Task(key);
                    if (t is null) { problems.Add($"{seen.name} is gone, so there was nothing to change."); continue; }
                    if (StartupExtras.Print(t) != seen.print) { problems.Add($"{seen.name} changed since PitStop read the list, so PitStop left it alone. Look again to see it as it is now."); continue; }
                    if (StartupExtras.NeedsAdmin(t) is { } why) { problems.Add($"{seen.name}: {why}"); continue; }
                    if (t.Enabled == on) continue;
                    plan.Add(new UndoData(id, seen.name, false, "", "", null, kind, key, PrevOn: t.Enabled));
                }
                else
                {
                    int bang = key.IndexOf('!');   // a package family name never holds "!"; a task id may
                    if (bang <= 0) continue;
                    string family = key[..bang], task = key[(bang + 1)..];
                    var state = Extras.StoreState(family, task);
                    if (StartupExtras.Print(state, OnByDefault(id)) != seen.print) { problems.Add($"{seen.name} changed since PitStop read the list, so PitStop left it alone. Look again to see it as it is now."); continue; }
                    var (isOn, canSwitch, why) = StartupExtras.StoreSwitch(state, OnByDefault(id));
                    if (!canSwitch) { problems.Add($"{seen.name}: {why}"); continue; }
                    if (isOn == on) continue;
                    plan.Add(new UndoData(id, seen.name, false, "", "", null, kind, key, PrevState: state));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.Runtime.InteropServices.COMException)
            { problems.Add($"PitStop couldn't read {seen.name} again, so it left it alone."); }
        }
        return plan;
    }

    bool OnByDefault(string id) { lock (_listed) return _onByDefault.TryGetValue(id, out var d) && d; }

    string? SetExtra(UndoData p, bool on)
    {
        try
        {
            if (p.Extra == StartupExtras.TaskKind) Extras.SetTaskEnabled(p.ExtraKey!, on);
            else { var (f, t) = SplitStore(p.ExtraKey!); Extras.SetStoreState(f, t, StartupExtras.StoreValue(on)); }
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException or System.Security.SecurityException or ArgumentException)
        { return $"Windows didn't let PitStop change {p.Name}, so it stays as it was."; }
    }

    string? PutBack(UndoData d)
    {
        try
        {
            if (d.Extra == StartupExtras.TaskKind) { if (d.PrevOn is { } was) Extras.SetTaskEnabled(d.ExtraKey!, was); }
            else { var (f, t) = SplitStore(d.ExtraKey!); Extras.SetStoreState(f, t, d.PrevState); }
            return null;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Runtime.InteropServices.COMException or IOException or System.Security.SecurityException or ArgumentException)
        { return $"Windows didn't let PitStop put {d.Name} back."; }
    }

    /// <summary>On or off now, or null when it can't be read (then it doesn't count as done).</summary>
    bool? IsOnNow(UndoData p)
    {
        if (p.Extra is null) return IsEnabled(ReadApproved(p.Machine, p.ApprovedKey, p.ValueName));
        try
        {
            if (p.Extra == StartupExtras.TaskKind) return Extras.Task(p.ExtraKey!)?.Enabled;
            var (f, t) = SplitStore(p.ExtraKey!);
            return StartupExtras.StoreSwitch(Extras.StoreState(f, t), OnByDefault(p.Id)).on;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    bool IsBack(UndoData d)
    {
        try
        {
            if (d.Extra == StartupExtras.TaskKind) return Extras.Task(d.ExtraKey!)?.Enabled == d.PrevOn;
            var (f, t) = SplitStore(d.ExtraKey!);
            return Extras.StoreState(f, t) == d.PrevState;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return false; }
    }

    static (string family, string task) SplitStore(string key) { int bang = key.IndexOf('!'); return (key[..bang], key[(bang + 1)..]); }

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
