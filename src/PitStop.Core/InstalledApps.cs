using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

[assembly: InternalsVisibleTo("PitStop.Core.Tests")]

namespace PitStop.Core;

public sealed record InstalledApp(string Id, string Name, string? Publisher, string? Version, DateTime? Installed, long? Bytes,
    string? Uninstall, bool PerUser, string Group)
{
    /// <summary>The app's own quiet-uninstall command, when the app gives one.</summary>
    public string? QuietUninstall { get; init; }
    /// <summary>The folder the app is installed in, when PitStop can tell (null when it can't).</summary>
    public string? Location { get; init; }
    /// <summary>An all-users entry that normal programs are allowed to change, so it can't be trusted with admin rights.</summary>
    public bool EntryChangeable { get; init; }
}

/// <summary>How PitStop will remove an app: quietly (no clicking), or by opening its normal uninstaller when it can't be done quietly.</summary>
public sealed record UninstallPlan(string Exe, string Args, bool Quiet, string How)
{
    /// <summary>Why PitStop won't run this one, in plain words. Null when it can.</summary>
    public string? Refusal { get; init; }
    /// <summary>PitStop asks Windows to start it as admin. Never for an app installed only for one person.</summary>
    public bool Admin { get; init; }
    /// <summary>Steam or Epic does the removing, so watching the program says nothing about the uninstall.</summary>
    public bool ByLauncher { get; init; }
    /// <summary>Installed for everyone, but normal programs could have swapped its uninstaller.</summary>
    public bool Changeable { get; init; }
}

public sealed record UninstallResult(Change Change, bool Ok, bool Removed, string Note);

public sealed record AppGroup(string Name, List<InstalledApp> Apps, bool KeepAll, string Note);

/// <summary>
/// The installed-apps list Windows itself uses (Settings → Apps), read only. Finds apps that look installed twice.
/// Removing one runs that app's own uninstaller; PitStop can't undo an uninstall and says so.
/// </summary>
public sealed partial class InstalledApps(History history) : IUndoer
{
    public const string ChangeKind = "uninstall";
    public string Kind => ChangeKind;

    public const string Removed = "Removed", Opened = "Uninstaller opened", NotFinished = "Not finished";

    /// <summary>How long to wait for uninstallers. "Grace" is how long after the last of its programs ended the app may still be listed.</summary>
    internal sealed record Waits(TimeSpan QuietGrace, TimeSpan OpenLimit, TimeSpan OpenGrace, TimeSpan LauncherLimit, TimeSpan Poll);

    // these can be swapped so the tests never touch the real list of apps or start anything as admin
    internal (RegistryKey root, string path, bool perUser)[] Places { get; init; } = WindowsPlaces;
    internal Func<ProcessStartInfo, Process?> Start { get; init; } = Process.Start;
    internal Func<bool> RunningAsAdmin { get; init; } = () => Native.Elevation.StartedAsAdmin;
    internal Func<bool> ShellChanged { get; init; } = UninstallCommand.ShellChanged;
    internal Func<Launchers> FindLaunchers { get; init; } = Launchers.OnThisPc;
    internal Waits Wait { get; init; } = new(TimeSpan.FromSeconds(90), TimeSpan.FromMinutes(30), TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(10), TimeSpan.FromSeconds(2));

    /// <summary>The background watch changed a History entry (an opened uninstaller finished, for example). Comes from another thread.</summary>
    public event Action<Change>? Updated;

    /// <summary>The commands as the owner last saw them listed: if one changes between looking and confirming, nothing is run.</summary>
    readonly ConcurrentDictionary<string, (string? uninstall, string? quiet)> _shown = new();
    /// <summary>Apps being removed or watched right now, each with the newest attempt.</summary>
    readonly ConcurrentDictionary<string, object> _active = new();
    readonly object _finish = new();

    static readonly (RegistryKey root, string path, bool perUser)[] WindowsPlaces =
    [
        (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", false),
        (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", false),
        (Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Uninstall", true),
    ];

    /// <summary>Runtimes that are meant to be installed side by side: other apps need each version.</summary>
    static readonly string[] SideBySide = ["visual c++", "vcredist", ".net", "dotnet", "directx", "windows sdk", "windows software development kit",
        "webview2", "visual studio", "msvc", "asp.net", "windows desktop runtime", "universal crt", "vs_", "microsoft update health", "python", "java", "node.js",
        // game and graphics runtimes that games install and quietly rely on
        "openjdk", "temurin", "vulkan", "physx", "openal", "xna framework", "redistributable", " runtime"];
    /// <summary>Short names matched as whole words only ("git" must not match "Digital").</summary>
    static readonly string[] SideBySideWords = ["git", "jdk", "jre"];

    /// <summary>PitStop itself. By its id: next to an older copy, the installer lists it as "PitStop (All users)".</summary>
    public static bool IsPitStop(InstalledApp app) =>
        app.Id.EndsWith(@"\" + JustMeCopy.AppId, StringComparison.OrdinalIgnoreCase) || app.Name.Equals("PitStop", StringComparison.OrdinalIgnoreCase);

    public static bool IsSideBySide(string name) =>
        SideBySide.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))
        || SideBySideWords.Any(w => Regex.IsMatch(name, $@"\b{w}\b", RegexOptions.IgnoreCase));

    /// <summary>
    /// Notes the app's folders, shortcuts and startup entries just before its uninstaller runs (so PitStop can later look for
    /// what it left behind). Set by the app; null = nothing is noted.
    /// </summary>
    public Func<InstalledApp, AppSnapshot?>? TakeSnapshot { get; set; }

    /// <summary>The list as it is now, for looking only: unlike <see cref="List"/> it doesn't count as what the owner was shown.</summary>
    public List<InstalledApp> ListOnly() => ReadList();

    /// <summary>
    /// For the checkup: the same list, read from Windows' list of apps only. Each app's folder is taken as that list writes it and
    /// is never looked at, so no drive is touched (a resting hard disk isn't woken). No uninstall details.
    /// </summary>
    public List<InstalledApp> ListFromRegistryOnly() => ReadList(look: false);

    public List<InstalledApp> List()
    {
        var list = ReadList();
        foreach (var a in list) _shown[a.Id] = (a.Uninstall, a.QuietUninstall);
        return list;
    }

    static string IdStart(string path, bool perUser) => $"{(perUser ? "HKCU" : "HKLM")}\\{path}\\";

    List<InstalledApp> ReadList(bool look = true)
    {
        var list = new List<InstalledApp>();
        var launchers = look ? FindLaunchers() : new Launchers(null, null);
        foreach (var (root, path, perUser) in Places)
        {
            using var key = root.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
                if (ReadEntry(key, sub, IdStart(path, perUser) + sub, perUser, launchers, look) is { } app) list.Add(app);
        }
        // the 32-bit and 64-bit lists can mention the same app twice under the same key name
        list = list.DistinctBy(a => (a.Name, a.Version, a.Uninstall)).ToList();
        // only trust a folder if it clearly belongs to this one app (not a shared folder like C:\games)
        var locations = list.Where(a => a.Location is not null).Select(a => a.Location!).ToList();
        list = list.Select(a => a.Location is null || OwnsFolder(a, locations) ? a : a with { Location = null }).ToList();
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>One entry of the list, or null when Windows wouldn't show it either.</summary>
    static InstalledApp? ReadEntry(RegistryKey parent, string sub, string id, bool perUser, Launchers launchers, bool look = true)
    {
        try
        {
            using var k = parent.OpenSubKey(sub);
            if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) return null;
            if (k.GetValue("SystemComponent") is int sc && sc == 1) return null;          // hidden from Settings → Apps too
            if (k.GetValue("ParentKeyName") is string) return null;                       // an update/part of another app
            if (k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) return null;
            // as written: Windows would fill in %names% from a list any program can change (UninstallCommand does it safely)
            var uninstall = k.GetValue("UninstallString", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            if (string.IsNullOrWhiteSpace(uninstall)) return null;
            long? bytes = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
            DateTime? installed = k.GetValue("InstallDate") is string d && DateTime.TryParseExact(d.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;
            return new(id, name.Trim(), (k.GetValue("Publisher") as string)?.Trim(), (k.GetValue("DisplayVersion") as string)?.Trim(),
                installed, bytes, uninstall, perUser, GroupName(name))
            {
                QuietUninstall = k.GetValue("QuietUninstallString", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string,
                Location = look ? FindLocation(k.GetValue("InstallLocation") as string, uninstall, k.GetValue("DisplayIcon") as string, launchers)
                    : WrittenLocation(k.GetValue("InstallLocation") as string),
                EntryChangeable = look && !perUser && UninstallCommand.OthersCanChange(k),
            };
        }
        catch { return null; }
    }

    /// <summary>
    /// A folder belongs to an app only if no other app is installed inside it, and a folder right under a drive
    /// (like C:\games) must also share a word with the app's name.
    /// </summary>
    public static bool OwnsFolder(InstalledApp app, IEnumerable<string> allLocations)
    {
        var loc = app.Location!.TrimEnd('\\') + "\\";
        if (allLocations.Any(o => o.TrimEnd('\\').Length + 1 > loc.Length && (o.TrimEnd('\\') + "\\").StartsWith(loc, StringComparison.OrdinalIgnoreCase))) return false;
        bool underRoot = loc.Count(c => c == '\\') <= 2;   // "C:\games\"
        if (!underRoot) return true;
        var folder = Path.GetFileName(loc.TrimEnd('\\')).ToLowerInvariant();
        var words = GroupName(app.Name).Split(' ', '-', '_').Where(w => w.Length >= 3);
        return words.Any(w => folder.Contains(w)) || folder.Replace(" ", "").Contains(GroupName(app.Name).Replace(" ", ""));
    }

    /// <summary>"Spotify 1.2.3 (x64)" and "Spotify" both become "spotify".</summary>
    public static string GroupName(string name)
    {
        var s = name.ToLowerInvariant();
        s = Brackets().Replace(s, " ");
        s = Versionish().Replace(s, " ");
        s = Bits().Replace(s, " ");
        s = Spaces().Replace(s, " ").Trim(' ', '-', '–', ',', '.');
        return s;
    }

    /// <summary>Apps that look installed more than once. Side-by-side runtimes are listed with "leave these".</summary>
    public static List<AppGroup> Twice(IEnumerable<InstalledApp> apps) =>
        apps.Where(a => a.Group.Length >= 3).GroupBy(a => a.Group).Where(g => g.Count() > 1)
            .Select(g =>
            {
                var items = g.OrderByDescending(a => a.Installed ?? DateTime.MinValue).ToList();
                bool runtime = items.Any(a => IsSideBySide(a.Name));
                // same version installed the same day = the 32-bit and 64-bit parts of one app, put there on purpose
                bool pair = items.Select(a => a.Version).Distinct().Count() == 1 && items.Select(a => a.Installed).Distinct().Count() == 1;
                bool keep = runtime || pair;
                var note = runtime ? "Leave these: other apps and tools can need each version, so they're meant to be installed side by side."
                    : pair ? "Leave these: same version, installed together. They're the parts of one app (for example its 32-bit and 64-bit pieces)."
                    : "Looks installed more than once. Usually the newest one is the one you use. Check the version and date before removing one.";
                return new AppGroup(items[0].Name, items, keep, note);
            })
            .OrderBy(g => g.KeepAll).ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// Removes an app with one click (after the owner confirmed): runs its uninstaller quietly when PitStop knows how
    /// (Windows Installer, Inno Setup, NSIS, Squirrel, or the app's own quiet command), otherwise opens its normal uninstaller.
    /// Apps installed for everyone need admin rights, so Windows asks first. History only says "Removed" once the app is gone.
    /// </summary>
    public UninstallResult Remove(string id, TimeSpan? wait = null)
    {
        var app = ReadList().FirstOrDefault(a => a.Id == id);
        if (app is null) return Refuse("Uninstall an app", [], new { Id = id }, "That app isn't in Windows' list any more. It may already be gone.");
        var title = $"Uninstall {app.Name}";
        string[] lines = [$"{app.Name} {app.Version}".Trim()];
        if (IsSideBySide(app.Name) || IsPitStop(app))
            return Refuse(title, lines, new { app.Id }, $"PitStop doesn't remove {app.Name}: other apps and tools need it.");
        if (_shown.TryGetValue(id, out var shown) && shown != (app.Uninstall, app.QuietUninstall)) return Refuse(title, lines, new { app.Id }, ChangedNote(app.Name));
        var plan = MakePlan(app, FindLaunchers());
        if (plan.Refusal is not null) return Refuse(title, lines, new { app.Id }, $"PitStop didn't uninstall {app.Name}. {plan.Refusal} You can still look for it in Windows: Settings, then Apps.");
        if (!plan.Admin && RunningAsAdmin())       // whatever PitStop starts would get its admin rights too
            return Refuse(title, lines, new { app.Id }, $"PitStop is running as admin right now, and {app.Name}'s uninstaller shouldn't get those rights. Close PitStop, open it normally, and try again.");

        var me = new object();
        _active[id] = me;        // before the History entry exists, so RefreshOpened never mistakes it for an interrupted one
        bool watching = false;
        try
        {
            var others = ReadList().Where(a => a.Group == app.Group).Select(a => a.Id).ToList();
            AppSnapshot? before = null;
            try { before = TakeSnapshot?.Invoke(app); } catch { }   // noting is a help, never a reason not to uninstall
            var change = history.Begin(ChangeKind, title, lines, new { app.Id, app.Name, app.Version, plan.How, app.Group, Others = others, Before = before });
            UninstallResult Failed(string note) => new(history.Finish(change.Id, ChangeState.Failed, note), false, false, note);
            ProcessTree tree;
            try { tree = StartUninstaller(app, plan); }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return Failed($"You said no to admin rights, so {app.Name} was left installed."); }
            catch (StartRefused ex) { return Failed(ex.Message); }
            catch (Exception ex) { return Failed("Couldn't start its uninstaller: " + ex.Message); }

            if (plan.Quiet)
            {
                // Windows Installer only ends when it's done; other uninstallers may still be finishing somewhere else
                var grace = plan.Exe == UninstallCommand.MsiExec ? Min(Wait.QuietGrace, TimeSpan.FromSeconds(5)) : Wait.QuietGrace;
                var end = WaitFor(app.Id, tree, wait ?? TimeSpan.FromMinutes(15), grace, false, me);
                if (end == Outcome.Gone)
                {
                    // it often leaves the list first and deletes its files after
                    for (var sw = Stopwatch.StartNew(); tree.Alive && sw.Elapsed < TimeSpan.FromMinutes(1); tree.Update()) Thread.Sleep(Min(Wait.Poll, TimeSpan.FromSeconds(1)));
                    return new(SayRemoved(change.Id, app.Name, plan.How), true, true, $"{app.Name} is removed.");
                }
                if (end != Outcome.StillOpen)
                {
                    var note = $"{app.Name}'s uninstaller finished, but Windows still lists it. It may need a restart, or it may have stopped.";
                    return new(history.Finish(change.Id, ChangeState.Failed, note, label: NotFinished), false, false, note);
                }
            }
            change = history.Finish(change.Id, ChangeState.CannotUndo, $"Opened {app.Name}'s own uninstaller ({plan.How}). Removing an app can't be undone by PitStop.", label: Opened);
            // on its own thread: the owner can take their time, and PitStop can do other things
            new Thread(() => WatchOpened(change.Id, app, plan, tree, me)) { IsBackground = true, Name = "Uninstaller watch" }.Start();
            watching = true;
            return new(change, true, false, plan.Quiet
                ? $"{app.Name}'s uninstaller is taking a long time. PitStop keeps watching it, and History will say how it ended."
                : $"{app.Name} can't be removed quietly, so its own uninstaller is open. Follow its steps."
                  + (plan.Changeable ? " Any program on this PC could have changed this uninstaller, so PitStop didn't run it as admin. If Windows asks for admin rights, check the name it shows before you say yes." : ""));
        }
        finally { if (!watching) _active.TryRemove(new(id, me)); }
    }

    UninstallResult Refuse(string title, IEnumerable<string> lines, object data, string note) =>
        new(history.Finish(history.Begin(ChangeKind, title, lines, data).Id, ChangeState.Failed, note), false, false, note);

    static string ChangedNote(string name) => $"{name}'s uninstall command changed since PitStop showed it to you, so nothing was run. Open the list of apps again and have another look.";

    sealed class StartRefused(string why) : Exception(why);

    /// <summary>Looks at the entry and the file one last time, then starts exactly that program with its full path.</summary>
    ProcessTree StartUninstaller(InstalledApp app, UninstallPlan plan)
    {
        // while this is open nothing can write to the file or swap it
        using var hold = File.Open(plan.Exe, FileMode.Open, FileAccess.Read, FileShare.Read);
        var now = ReadList().FirstOrDefault(a => a.Id == app.Id);
        if (now is null || (now.Name, now.Uninstall, now.QuietUninstall) != (app.Name, app.Uninstall, app.QuietUninstall) || MakePlan(now, FindLaunchers()) != plan)
            throw new StartRefused(ChangedNote(app.Name));

        var psi = StartInfo(plan);
        if (plan.Admin) { CheckShell(); hold.Dispose(); }     // only admins can change this file, so nothing needs holding while Windows asks
        var before = DateTime.UtcNow;
        try { using var p = Start(psi); return new ProcessTree(p, before); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 740 && !plan.Admin)      // "this program wants admin rights"
        {
            if (app.PerUser) throw new StartRefused($"{app.Name} was installed only for you, but its uninstaller wants admin rights. Any program could have set that up, so PitStop didn't start it. You can remove it in Windows: Settings, then Apps.");
            CheckShell();
            psi.UseShellExecute = true;      // no "runas": the program asks for itself, and Windows shows its name
            using var p = Start(psi);
            return new ProcessTree(p, before);
        }
    }

    /// <summary>Always the full path. Windows' own "open" (which can ask for admin rights) is only used when admin rights are needed.</summary>
    internal static ProcessStartInfo StartInfo(UninstallPlan plan)
    {
        var psi = new ProcessStartInfo(plan.Exe, plan.Args) { UseShellExecute = plan.Admin, WorkingDirectory = Path.GetDirectoryName(plan.Exe)! };
        if (plan.Admin) psi.Verb = "runas";
        if (plan.Quiet) { psi.WindowStyle = ProcessWindowStyle.Hidden; psi.CreateNoWindow = true; }
        return psi;
    }

    /// <summary>Asking for admin rights goes through Windows' "how to open an .exe" setting, which a bad program can replace for this account.</summary>
    void CheckShell()
    {
        if (ShellChanged()) throw new StartRefused("Something changed how Windows starts programs for your account, so PitStop didn't ask for admin rights. Nothing was run.");
    }

    enum Outcome { Gone, Ended, StillOpen, Replaced }

    /// <summary>Waits until the app is gone, its uninstaller (with everything it started) has ended, or time is up.</summary>
    Outcome WaitFor(string id, ProcessTree tree, TimeSpan limit, TimeSpan grace, bool byLauncher, object me)
    {
        var sw = Stopwatch.StartNew();
        TimeSpan? ended = null;
        while (true)
        {
            if (StillInstalled(id) == false) return Outcome.Gone;
            if (!_active.TryGetValue(id, out var newest) || newest != me) return Outcome.Replaced;
            tree.Update();
            if (tree.Alive) ended = null; else ended ??= sw.Elapsed;
            if (!byLauncher && sw.Elapsed - ended >= grace) return Outcome.Ended;
            if (sw.Elapsed >= limit) return byLauncher ? Outcome.Ended : Outcome.StillOpen;
            // often at first, to see an uninstaller hand over to a copy of itself; then rarely
            Thread.Sleep(sw.Elapsed < TimeSpan.FromSeconds(15) ? Min(Wait.Poll, TimeSpan.FromMilliseconds(250)) : Wait.Poll);
        }
    }

    void WatchOpened(string changeId, InstalledApp app, UninstallPlan plan, ProcessTree tree, object me)
    {
        Change? done = null;
        try
        {
            var end = WaitFor(app.Id, tree, plan.ByLauncher ? Wait.LauncherLimit : Wait.OpenLimit, Wait.OpenGrace, plan.ByLauncher, me);
            lock (_finish)
            {
                if (end == Outcome.Gone) done = SayRemoved(changeId, app.Name, plan.How);
                else if (end != Outcome.StillOpen) done = SayNotFinished(changeId, app.Name);
            }
        }
        catch { }        // RefreshOpened has another look later
        finally { _active.TryRemove(new(app.Id, me)); }
        try { if (done is not null) Updated?.Invoke(done); } catch { }
    }

    Change SayRemoved(string changeId, string name, string? how = null) =>
        history.Finish(changeId, ChangeState.CannotUndo, $"{name} was removed{(how is null ? "" : $" ({how})")}. Removing an app can't be undone by PitStop; you'd install it again.", label: Removed, title: $"Removed {name}");

    Change SayNotFinished(string changeId, string name, string? note = null) =>
        history.Finish(changeId, ChangeState.Failed, note ?? $"{name} is still in Windows' list, so it wasn't removed. Its uninstaller may have been closed, or it may need a restart.", label: NotFinished, title: $"Uninstall {name}");

    sealed record Recorded(string? Id, string? Name, string? Group, List<string>? Others);

    /// <summary>
    /// Looks again at uninstalls that weren't finished when PitStop last looked, and corrects what History says about them.
    /// Quick (it only looks in the list of apps), and never fails: at worst an entry keeps its old text.
    /// </summary>
    public void RefreshOpened()
    {
        try
        {
            List<InstalledApp>? list = null;
            var done = new HashSet<string>();        // newest first: only the latest try for an app can be the one that removed it
            foreach (var item in history.Items.Where(c => c.Kind == ChangeKind))
            {
                try
                {
                    lock (_finish)
                    {
                        if (history.Get(item.Id) is not { } c || History.Read<Recorded>(c) is not { Id: { } id, Name: { Length: > 0 } name } data) continue;
                        if (_active.ContainsKey(id)) { done.Add(id); continue; }
                        // before 0.3.2 everything was called "Removed ...", even when the uninstaller had only been opened
                        bool old = c.Label is null && c.Title.StartsWith("Removed ");
                        bool open = c.Label is Opened or NotFinished || c.State == ChangeState.InProgress || old && c.State == ChangeState.CannotUndo && c.Note?.StartsWith("Opened ") == true;
                        if (!open)
                        {
                            if (old && c.State == ChangeState.Failed) history.Finish(c.Id, c.State, c.Note, title: $"Uninstall {name}");
                            else if (c.State == ChangeState.CannotUndo) done.Add(id);
                            continue;
                        }
                        bool newest = done.Add(id);
                        if (StillInstalled(id) is not { } listed) continue;
                        // an update can swap the app's entry for a new one: the old entry is gone, but the app isn't
                        bool swapped = !listed && data.Others is not null && (list ??= ReadList()).Any(a => a.Group == data.Group && !data.Others.Contains(a.Id));
                        if (newest && !listed && !swapped) SayRemoved(c.Id, name);
                        // PitStop wasn't watching, so it can't tell "never removed" from "removed and installed again"
                        else if (c.Label != NotFinished) SayNotFinished(c.Id, name, $"{name} is in Windows' list of apps now. Either it wasn't removed, or it was installed again.");
                    }
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>Is the app still in Windows' list? Null when the id isn't from a place PitStop reads.</summary>
    bool? StillInstalled(string id)
    {
        foreach (var (root, path, perUser) in Places)
        {
            var start = IdStart(path, perUser);
            if (!id.StartsWith(start, StringComparison.OrdinalIgnoreCase) || id.Length == start.Length) continue;
            try { using var k = root.OpenSubKey(path + "\\" + id[start.Length..]); return k?.GetValue("DisplayName") is not null; }
            catch { return true; }       // can't look, so don't claim it's gone
        }
        return null;
    }

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    /// <summary>How the app would be removed, for showing on screen. Worked out from the files as they are now; Remove works it out again itself.</summary>
    public static UninstallPlan PlanFor(InstalledApp app) => MakePlan(app, Launchers.OnThisPc());

    /// <summary>Works out a quiet way to remove the app, or falls back to its normal uninstaller, or refuses.</summary>
    internal static UninstallPlan MakePlan(InstalledApp app, Launchers launchers)
    {
        var main = UninstallCommand.Read(app.Uninstall, launchers);
        if (main.Refusal is not null) return new("", "", false, "PitStop can't remove this one") { Refusal = main.Refusal };
        // Steam and Epic run as the normal user and ask for admin rights themselves when a game needs it
        if (main.Kind is CommandKind.Steam or CommandKind.Epic) return new(main.Exe, main.Args, false, main.Kind == CommandKind.Steam ? "Steam asks you to confirm" : "the game launcher asks you") { ByLauncher = true };

        // admin rights only for an entry that only admins could have written
        bool admin = !app.PerUser && !app.EntryChangeable;
        if (main.Kind == CommandKind.WindowsInstaller) return Msi(main);

        if (!app.PerUser && (!admin || UninstallCommand.OthersCanChange(main.Exe)))
            return new(main.Exe, main.Args, false, "its normal uninstaller, which asks for admin rights itself if it needs them") { Changeable = true };

        if (!string.IsNullOrWhiteSpace(app.QuietUninstall) && UninstallCommand.Read(app.QuietUninstall, launchers) is { Refusal: null } q)
        {
            if (q.Kind == CommandKind.WindowsInstaller) return Msi(q);
            if (q.Kind == CommandKind.Program && (app.PerUser || !UninstallCommand.OthersCanChange(q.Exe))) return new(q.Exe, q.Args, true, "the app's own quiet uninstall") { Admin = admin };
        }
        var (exe, args) = (main.Exe, main.Args);
        var file = Path.GetFileName(exe);
        if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && Looks(exe, "Inno Setup"))
            return new(exe, (args + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim(), true, "quietly") { Admin = admin };
        if (Looks(exe, "Nullsoft"))
            return new(exe, (args + " /S").Trim(), true, "quietly") { Admin = admin };
        if (file.Equals("Update.exe", StringComparison.OrdinalIgnoreCase) && args.Contains("--uninstall", StringComparison.OrdinalIgnoreCase))
            return new(exe, args.Contains(" -s") ? args : args + " -s", true, "quietly") { Admin = admin };
        return new(exe, args, false, "its normal uninstaller") { Admin = admin };

        UninstallPlan Msi(CommandRead r)
        {
            // an entry any program can write could name a different app's product code: then Windows Installer asks first, showing the real name
            bool sure = admin || app.PerUser && app.Id.EndsWith("\\" + r.ProductCode, StringComparison.OrdinalIgnoreCase);
            return sure ? new(r.Exe, r.Args + " /qn /norestart", true, "Windows Installer, quietly") { Admin = admin }
                        : new(r.Exe, r.Args, false, "Windows Installer asks you to confirm") { Changeable = !app.PerUser };
        }
    }

    /// <summary>Does the uninstaller program contain this maker's name (Inno Setup, Nullsoft)? Reads at most 4 MB.
    /// Remembered per file, size and date (the screen asks often); a changed file is read again.</summary>
    static bool Looks(string exe, string marker)
    {
        (string, string, long, DateTime) key;
        try { var f = new FileInfo(exe); key = (exe, marker, f.Length, f.LastWriteTimeUtc); } catch { return false; }
        return Looked.GetOrAdd(key, _ => Contains(exe, marker));
    }
    static readonly ConcurrentDictionary<(string, string, long, DateTime), bool> Looked = new();

    static bool Contains(string exe, string marker)
    {
        try
        {
            using var fs = File.OpenRead(exe);
            var buf = new byte[(int)Math.Min(fs.Length, 4 * 1024 * 1024)];
            int n = fs.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
            return System.Text.Encoding.ASCII.GetString(buf, 0, n).Contains(marker, StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>InstallLocation as Windows' list writes it, tidied up as text only (nothing on the drive is looked at). Only "X:\folder" paths.</summary>
    static string? WrittenLocation(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        try
        {
            dir = Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'));
            if (dir.Length < 4 || !char.IsAsciiLetter(dir[0]) || dir[1] != ':' || dir[2] is not ('\\' or '/')) return null;
            dir = Path.GetFullPath(dir).TrimEnd('\\');
            return dir.Count(c => c == '\\') >= 1 ? dir : null;
        }
        catch { return null; }
    }

    /// <summary>The app's folder: InstallLocation, else where its uninstaller or icon lives. Never a drive root or a shared folder.</summary>
    static string? FindLocation(string? installLocation, string uninstall, string? icon, Launchers launchers)
    {
        static string? Ok(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try
            {
                dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir.Trim().Trim('"'))).TrimEnd('\\');
                if (!Directory.Exists(dir)) return null;
                var shared = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs") };
                if (dir.Count(c => c == '\\') < 1 || shared.Any(sd => sd.TrimEnd('\\').Equals(dir, StringComparison.OrdinalIgnoreCase))) return null;
                if (dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)) return null;
                if (dir.Contains("Package Cache", StringComparison.OrdinalIgnoreCase) || dir.Contains("Installer", StringComparison.OrdinalIgnoreCase)) return null;
                return dir;
            }
            catch { return null; }
        }
        if (Ok(installLocation) is { } a) return a;
        if (UninstallCommand.Read(uninstall, launchers) is { Refusal: null, Kind: CommandKind.Program } cmd && Ok(Path.GetDirectoryName(cmd.Exe)) is { } b) return b;
        if (icon is not null && Ok(Path.GetDirectoryName(icon.Split(',')[0].Trim('"'))) is { } c) return c;
        return null;
    }

    public (bool ok, string note) Undo(Change c) => (false, "Removing an app can't be undone by PitStop. You'd install it again.");

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Brackets();
    [GeneratedRegex(@"\bv?\d+(\.\d+)+\b|\b\d{3,}\b|\bversion\b|\bbuild\b")] private static partial Regex Versionish();
    [GeneratedRegex(@"\b(x64|x86|amd64|arm64|64-bit|32-bit|64 bit|32 bit|win64|win32)\b")] private static partial Regex Bits();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
