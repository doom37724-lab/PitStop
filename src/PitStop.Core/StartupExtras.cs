using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using Microsoft.Win32;

namespace PitStop.Core;

/// <summary>A scheduled task as Windows' Task Scheduler gives it. Only what PitStop needs to show and judge it.</summary>
public sealed record RawTask(
    string Path, string Name, bool Enabled, bool AtSignIn, bool AtBoot, string? Author, string? ExePath, string? Arguments,
    bool ComHandler, string? UserId, bool RunHighest, bool IsYours, bool ForGroup, string Xml)
{
    /// <summary>Programs the task runs after the first one (a task can run several, one after the other).</summary>
    public IReadOnlyList<(string? Exe, string? Args)> MoreActions { get; init; } = [];
    /// <summary>For tasks that run a handler instead of a program: the handlers' files, as registered for the whole PC. An empty text = it couldn't be told.</summary>
    public IReadOnlyList<string> HandlerFiles { get; init; } = [];
}

/// <summary>
/// A Store app's startup task: its package family, the task's id from the app's manifest, and the switch Windows keeps for it
/// (State: null = the app never changed it, 0 = the app keeps it off, 1 = turned off by you in Windows Settings or Task Manager,
/// 2 = on, 3 = kept off by your organization, 4 = kept on by your organization).
/// </summary>
public sealed record RawStoreTask(string Family, string TaskId, string Name, string? Publisher, int? State, bool OnByDefault, string? Exe);

/// <summary>What the extra places hold this time, and which of them were read completely.</summary>
public sealed record ExtrasRead(List<RawTask> Tasks, List<RawStoreTask> StoreApps, bool TasksRead, bool StoreAppsRead, bool TimedOut);

/// <summary>
/// The scheduled tasks and Store apps that run at sign-in or start-up. Reading and the two switches are behind this, so the
/// tests use made-up ones and never touch the real Task Scheduler or the registry.
/// </summary>
public interface IStartupExtras
{
    ExtrasRead Read(CancellationToken ct);
    /// <summary>The task as it is now, or null when it's gone.</summary>
    RawTask? Task(string path);
    /// <summary>Uses only the task's own on/off switch. Never deletes or edits the task.</summary>
    void SetTaskEnabled(string path, bool on);
    /// <summary>The Store app's switch as it is now (null = no value).</summary>
    int? StoreState(string family, string taskId);
    /// <summary>Writes the Store app's own switch (null = take the value away, as it was before).</summary>
    void SetStoreState(string family, string taskId, int? state);
}

/// <summary>The rules for the extra entries: what's Windows' own, what needs admin rights, what each Store state means.</summary>
public static class StartupExtras
{
    public const string TaskKind = "Task", StoreKind = "StoreApp";
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(8);

    public static string TaskId(RawTask t) => $"{TaskKind}|{t.Path}";
    public static string StoreId(RawStoreTask s) => $"{StoreKind}|{s.Family}!{s.TaskId}";

    /// <summary>
    /// Windows' own tasks are hidden, with one count line. The folder alone doesn't decide it (anything can put a task in
    /// \Microsoft\Windows\): the task must be in Microsoft's folder, not be written by someone else, and EVERY program it runs
    /// must be a Windows part: a built-in handler, or a program in Windows' System32 or SysWOW64 folder or Windows' own security
    /// folders (not the whole Windows folder: some folders in it, like Temp, can be written by anyone), with nothing in its
    /// arguments that points elsewhere. A script host (cmd, PowerShell, rundll32 and the like) told to run something counts as
    /// not Windows' own. When in doubt the task is shown, never hidden.
    /// </summary>
    public static bool IsWindowsOwn(RawTask t, string windowsDir, string programFiles)
    {
        if (!t.Path.StartsWith(@"\Microsoft\Windows\", StringComparison.OrdinalIgnoreCase)) return false;
        if (t.Author is { Length: > 0 } a && !LooksMicrosoft(a)) return false;
        string[] own = [Slash(windowsDir) + "System32\\", Slash(windowsDir) + "SysWOW64\\",
            Slash(programFiles) + "Windows Defender\\", Slash(programFiles) + "Windows Defender Advanced Threat Protection\\"];
        var actions = new List<(string? Exe, string? Args)>();
        if (t.ExePath is not null) actions.Add((t.ExePath, t.Arguments));
        actions.AddRange(t.MoreActions);
        // a handler's file decides when it's known; many of Windows' own tasks don't name an author
        if (t.HandlerFiles.Any(h => h.Length > 0 && !OwnFile(h, own, windowsDir, programFiles))) return false;
        bool handlersOwn = t.HandlerFiles.Count > 0 && t.HandlerFiles.All(h => h.Length > 0);
        if (t.ComHandler && !handlersOwn && t.Author is not { Length: > 0 }) return false;
        if (actions.Count == 0) return t.ComHandler;
        return actions.All(x => OwnAction(x.Exe, x.Args, own, windowsDir, programFiles));
    }

    static bool OwnFile(string file, string[] own, string windowsDir, string programFiles) =>
        Expand(file, windowsDir, programFiles) is { } f && !f.Contains("..", StringComparison.Ordinal) && !f.Contains('%') && !UserWritable(f) && own.Any(o => f.StartsWith(o, StringComparison.OrdinalIgnoreCase));

    static bool OwnAction(string? exePath, string? args, string[] own, string windowsDir, string programFiles)
    {
        var exe = Expand(exePath, windowsDir, programFiles);
        if (exe is null || exe.Contains("..", StringComparison.Ordinal) || exe.Contains('%')) return false;
        var name = ProgramName(exe);
        // a bare program name counts only for Windows' own well-known programs (another name could be found in a folder anyone can write to)
        bool ownExe = !exe.Contains('\\') && !exe.Contains('/')
            ? BareWindowsPrograms.Contains(name)
            : !UserWritable(exe) && own.Any(o => exe.StartsWith(o, StringComparison.OrdinalIgnoreCase));
        if (!ownExe) return false;
        if (ScriptHosts.Contains(name) && !OnlySwitches(args) && !OneWindowsFile(name, args, windowsDir, programFiles)) return false;
        return !ArgumentsReachOut(args, own);
    }

    /// <summary>"C:\\x\\cmd.exe" → "cmd". By hand, so it works the same in the tests off Windows.</summary>
    static string ProgramName(string exe)
    {
        var file = exe.Trim().Trim('"');
        file = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
        return file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".com", StringComparison.OrdinalIgnoreCase) ? file[..^4] : file;
    }

    /// <summary>Is it a program that runs whatever it's told to (cmd, PowerShell, rundll32…)?</summary>
    public static bool IsScriptHost(string exe) => ScriptHosts.Contains(ProgramName(exe));

    static readonly HashSet<string> BareWindowsPrograms = new(StringComparer.OrdinalIgnoreCase)
    { "svchost", "taskhostw", "sc", "schtasks", "wermgr", "compattelrunner", "defrag", "cleanmgr", "sdclt", "dism", "wsqmcons", "lpremove", "bthudtask" };

    /// <summary>Programs that run whatever they're told to. Given anything but switches, the task isn't counted as Windows' own.</summary>
    static readonly HashSet<string> ScriptHosts = new(StringComparer.OrdinalIgnoreCase)
    { "cmd", "powershell", "pwsh", "wscript", "cscript", "mshta", "regsvr32", "rundll32", "msiexec", "conhost", "forfiles", "wmic", "bash", "wsl", "sc", "schtasks" };

    /// <summary>Folders inside System32 that normal users can write to: a program there isn't counted as Windows' own.</summary>
    static bool UserWritable(string path) => new[] { @"\System32\spool\", @"\System32\Tasks\", @"\SysWOW64\Tasks\" }.Any(f => path.Contains(f, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// cmd or rundll32 running exactly one file directly in System32, which only admins can put there, like Windows' own
    /// "cmd /d /c %SystemRoot%\system32\hpatchmonTask.cmd". Anything more on the line, and it doesn't count.
    /// </summary>
    static bool OneWindowsFile(string host, string? args, string windowsDir, string programFiles)
    {
        bool cmd = host.Equals("cmd", StringComparison.OrdinalIgnoreCase);
        if (!cmd && !host.Equals("rundll32", StringComparison.OrdinalIgnoreCase)) return false;
        var m = System.Text.RegularExpressions.Regex.Match(args ?? "", cmd ? @"^\s*(?:/[A-Za-z]\s+)*(?<f>[^\s""&|<>^;,()]+\.cmd)\s*$" : @"^\s*(?:/[A-Za-z]\s+)*(?<f>[^\s""&|<>^;,()]+\.dll),[A-Za-z0-9_]+\s*$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success || Expand(m.Groups["f"].Value, windowsDir, programFiles) is not { } f) return false;
        string sys = Slash(windowsDir) + "System32\\";
        return f.StartsWith(sys, StringComparison.OrdinalIgnoreCase) && !f[sys.Length..].Contains('\\') && !f.Contains('%') && !f.Contains("..", StringComparison.Ordinal);
    }

    static readonly HashSet<string> Interpreters = new(StringComparer.OrdinalIgnoreCase)
    { "python", "pythonw", "py", "pyw", "node", "java", "javaw", "ruby", "perl", "php", "autohotkey", "autohotkey64", "dotnet" };

    /// <summary>Programs that run someone's script: "Python" says nothing about what starts, so the entry's own name is shown.</summary>
    public static bool IsInterpreter(string exe) => Interpreters.Contains(ProgramName(exe));

    /// <summary>A file's description or maker that its author never filled in, like "TODO: &lt;File description&gt;".</summary>
    public static bool NotFilledIn(string? s) => s is not null && (s.StartsWith("TODO", StringComparison.OrdinalIgnoreCase) || (s.Contains('<') && s.Contains('>')));

    /// <summary>Arguments made only of switches like /d or -NoProfile (no file, no command).</summary>
    static bool OnlySwitches(string? args) =>
        string.IsNullOrWhiteSpace(args) || args.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => w.Length <= 24 && (w[0] is '/' or '-') && w.Skip(1).All(char.IsLetter));

    /// <summary>
    /// A Windows program that's told to run something from elsewhere (like a file in a user folder) isn't Windows' own: any full
    /// path in the arguments must be inside Windows' own folders, and any %name% other than %windir% or %SystemRoot% counts as elsewhere.
    /// </summary>
    static bool ArgumentsReachOut(string? args, string[] own)
    {
        if (string.IsNullOrWhiteSpace(args)) return false;
        if (args.Contains(@"\\", StringComparison.Ordinal) || args.Contains("//", StringComparison.Ordinal) || args.Contains("..", StringComparison.Ordinal)) return true;
        foreach (System.Text.RegularExpressions.Match v in System.Text.RegularExpressions.Regex.Matches(args, "%[^%]*%"))
            if (!v.Value.Equals("%windir%", StringComparison.OrdinalIgnoreCase) && !v.Value.Equals("%SystemRoot%", StringComparison.OrdinalIgnoreCase)) return true;
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(args, @"[A-Za-z]:[\\/][^""\s,;]*"))
            if (UserWritable(m.Value.Replace('/', '\\')) || !own.Any(o => m.Value.Replace('/', '\\').StartsWith(o, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    static bool LooksMicrosoft(string author) =>
        author.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) || author.StartsWith("$(@%SystemRoot%", StringComparison.OrdinalIgnoreCase)
        || author.StartsWith("$(@%windir%", StringComparison.OrdinalIgnoreCase);

    static string Slash(string d) => d.TrimEnd('\\', '/') + "\\";

    /// <summary>%windir%, %SystemRoot% and %ProgramFiles% put in by hand (tests give made-up folders), quotes taken off.</summary>
    public static string? Expand(string? path, string windowsDir, string programFiles)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Trim().Trim('"');
        foreach (var (v, to) in new[] { ("%windir%", windowsDir), ("%SystemRoot%", windowsDir), ("%ProgramFiles%", programFiles) })
            if (p.StartsWith(v, StringComparison.OrdinalIgnoreCase)) p = to.TrimEnd('\\') + p[v.Length..];
        return p.Replace('/', '\\');
    }

    /// <summary>Why a task can't be switched without admin rights (PitStop asks for no new admin job), or null when it can.</summary>
    public static string? NeedsAdmin(RawTask t)
    {
        if (t.ForGroup) return "It runs for a group of users, so changing it needs admin rights. PitStop only looks at it.";
        if (!t.IsYours) return "It runs as another account (like the system), so changing it needs admin rights. PitStop only looks at it.";
        if (t.RunHighest) return "It runs with admin rights, so changing it needs admin rights too. PitStop only looks at it.";
        return null;
    }

    /// <summary>On or off, whether PitStop may flip it, and why not, from the switch Windows keeps for a Store app.</summary>
    public static (bool on, bool canSwitch, string? why) StoreSwitch(int? state, bool onByDefault) => state switch
    {
        null => (onByDefault, onByDefault, onByDefault ? null : "The app keeps this off until you turn it on in the app itself."),
        0 => (false, false, "The app keeps this off until you turn it on in the app itself."),
        1 => (false, true, "Switched off by you in Windows Settings or Task Manager."),
        2 => (true, true, null),
        3 => (false, false, "Your organization keeps this off, so it can't be changed here."),
        4 => (true, false, "Your organization keeps this on, so it can't be changed here."),
        _ => (false, false, "Windows marks this in a way PitStop doesn't know, so PitStop leaves it alone."),
    };

    /// <summary>The value Task Manager writes: 1 = off (by you), 2 = on.</summary>
    public static int StoreValue(bool on) => on ? 2 : 1;

    static readonly string[] SecurityWords = ["antivirus", "anti-virus", "defender", "security", "malware", "firewall", "norton", "mcafee", "avast", "avg ", "bitdefender", "kaspersky", "eset", "sophos", "malwarebytes", "trend micro", "webroot", "crowdstrike", "sentinel"];
    static readonly string[] DriverWords = ["driver", "realtek", "nvidia", "amd ", "radeon", "intel", "synaptics", "elan", "audio", "bluetooth", "touchpad", "logitech", "razer", "corsair", "steelseries", "wacom", "hotkey", "fn key"];
    static readonly string[] BackupWords = ["backup", "back up", "onedrive", "dropbox", "google drive", "icloud", "sync", "acronis", "veeam", "carbonite", "backblaze", "macrium", "file history"];

    /// <summary>A plain warning before switching off security, driver-helper and backup programs, or null.</summary>
    public static string? Careful(string? name, string? publisher, string? file)
    {
        var text = $" {name} {publisher} {System.IO.Path.GetFileNameWithoutExtension(file ?? "")} ".ToLowerInvariant();
        // whole words only, so "preset" isn't ESET and "intelligent" isn't Intel
        bool Has(string w) => System.Text.RegularExpressions.Regex.IsMatch(text, @"(?<![a-z0-9])" + System.Text.RegularExpressions.Regex.Escape(w.Trim()) + @"(?![a-z0-9])");
        if (SecurityWords.Any(Has))
            return "This looks like a security program. If it's switched off at startup, it may not protect your PC until you open it.";
        if (BackupWords.Any(Has))
            return "This looks like a backup or sync program. If it's switched off at startup, your files won't be backed up or synced until you open it.";
        if (DriverWords.Any(Has))
            return "This looks like a helper for a driver or device (sound, graphics, touchpad, keys). Some buttons or settings may stop working until you open it.";
        return null;
    }

    /// <summary>A short fingerprint of what was read, to tell when it changed before a switch is flipped.</summary>
    public static string Print(params object?[] parts)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", parts.Select(p => p?.ToString() ?? "\u0000"))));
        return Convert.ToHexString(bytes, 0, 12);
    }

    public static string Print(RawTask t) => Print(t.Enabled, t.Xml);
    public static string Print(RawStoreTask s) => Print(s.State, s.OnByDefault);
}

/// <summary>
/// The real places: Windows' Task Scheduler (through its own scripting interface, late bound, so no package is added) and the
/// registry keys Windows keeps for Store apps' startup tasks (the same ones Task Manager and Windows Settings use).
/// </summary>
public sealed class WindowsStartupExtras : IStartupExtras
{
    const string StoreStates = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData";
    const string Packages = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";
    const int TriggerBoot = 8, TriggerLogon = 9, ActionExec = 0, ActionCom = 5, RunLevelHighest = 1;
    const int MaxTasks = 5000, MaxStore = 500;

    public ExtrasRead Read(CancellationToken ct)
    {
        var tasks = new List<RawTask>(); var store = new List<RawStoreTask>();
        bool tasksRead = false, storeRead = false;
        // not disposed: the reading may still be finishing after the time limit, and the timer is let go when it fires
        var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(StartupExtras.ReadLimit);
        var work = System.Threading.Tasks.Task.Run(() =>
        {
            try { ReadTasks(tasks, limit.Token); tasksRead = !limit.IsCancellationRequested; }
            catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or OperationCanceledException) { }
        });
        try { ReadStore(store, limit.Token); storeRead = !limit.IsCancellationRequested; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or XmlException) { }
        // the time limit: what was read in time is shown, the rest isn't (and never called gone), and the old entries are already on screen
        bool inTime = work.Wait(StartupExtras.ReadLimit + TimeSpan.FromSeconds(1));
        lock (tasks) return new([.. tasks], store, inTime && tasksRead, storeRead, !inTime || limit.IsCancellationRequested && !ct.IsCancellationRequested);
    }

    // ---------- scheduled tasks ----------

    static dynamic Service()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new COMException("Task Scheduler isn't there.");
        dynamic svc = Activator.CreateInstance(type)!;
        svc.Connect();
        return svc;
    }

    void ReadTasks(List<RawTask> into, CancellationToken ct)
    {
        dynamic svc = Service();
        try
        {
            var me = System.Security.Principal.WindowsIdentity.GetCurrent();
            var folders = new Stack<dynamic>();
            folders.Push(svc.GetFolder("\\"));
            while (folders.Count > 0 && !ct.IsCancellationRequested)
            {
                dynamic f = folders.Pop();
                try
                {
                    foreach (dynamic t in f.GetTasks(1))   // 1 = hidden tasks too
                    {
                        if (ct.IsCancellationRequested) return;
                        var raw = Raw(t, me);
                        if (raw is not null) lock (into) { if (into.Count < MaxTasks) into.Add(raw); }
                    }
                    foreach (dynamic sub in f.GetFolders(0)) folders.Push(sub);
                }
                catch (Exception e) when (e is COMException or UnauthorizedAccessException or IOException) { }   // a folder you may not read, or one that went away, is skipped
            }
        }
        finally { Marshal.FinalReleaseComObject(svc); }
    }

    static RawTask? Raw(dynamic t, System.Security.Principal.WindowsIdentity me)
    {
        try
        {
            // most tasks never run at sign-in or start-up: their text tells that in one go, without asking Windows for every part
            string xml = t.Xml;
            if (!xml.Contains("LogonTrigger", StringComparison.Ordinal) && !xml.Contains("BootTrigger", StringComparison.Ordinal)) return null;
            dynamic def = t.Definition;
            bool signIn = false, boot = false;
            foreach (dynamic tr in def.Triggers)
            {
                if (!(bool)tr.Enabled) continue;
                int type = tr.Type;
                if (type == TriggerBoot) boot = true;
                if (type == TriggerLogon)
                {
                    string? who = tr.UserId;
                    // a sign-in trigger for one named user counts only when it's you
                    if (string.IsNullOrEmpty(who) || IsMe(who, me)) signIn = true;
                }
            }
            if (!signIn && !boot) return null;
            string? exe = null, args = null; bool com = false;
            var more = new List<(string?, string?)>(); var handlers = new List<string>();
            foreach (dynamic a in def.Actions)
            {
                int type = a.Type;
                if (type == ActionExec) { string? pa = a.Path, ar = a.Arguments; if (exe is null) { exe = pa; args = ar; } else more.Add((pa, ar)); }
                else if (type == ActionCom) { com = true; handlers.Add(HandlerFile((string?)a.ClassId)); }
                else more.Add((null, null));   // mail or message actions (old kinds): never Windows' own
            }
            dynamic p = def.Principal;
            string? user = p.UserId; string? group = p.GroupId;
            int runLevel = p.RunLevel;
            string? author = def.RegistrationInfo.Author;
            return new RawTask((string)t.Path, (string)t.Name, (bool)t.Enabled, signIn, boot, author, exe, args, com, user,
                runLevel == RunLevelHighest, !string.IsNullOrEmpty(user) && IsMe(user, me), !string.IsNullOrEmpty(group), xml)
            { MoreActions = more, HandlerFiles = handlers };
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or InvalidCastException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return null; }
    }

    /// <summary>The file behind a handler's id, as registered for the whole PC (only admins can change that). Empty when it isn't there; "?" when this account has its own version, which never counts as Windows' own.</summary>
    static string HandlerFile(string? classId)
    {
        if (!Guid.TryParse(classId, out var id)) return "";
        var key = $@"Software\Classes\CLSID\{id:B}";
        try
        {
            using (var mine = Registry.CurrentUser.OpenSubKey(key)) if (mine is not null) return "?";
            using var k = Registry.LocalMachine.OpenSubKey(key + @"\InprocServer32");
            return k?.GetValue(null) as string ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return ""; }
    }

    static bool IsMe(string who, System.Security.Principal.WindowsIdentity me)
    {
        if (string.Equals(who, me.User?.Value, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(who, me.Name, StringComparison.OrdinalIgnoreCase)) return true;
        return !who.Contains('\\') && string.Equals(who, Environment.UserName, StringComparison.OrdinalIgnoreCase);
    }

    public RawTask? Task(string path)
    {
        dynamic svc = Service();
        try
        {
            int cut = path.LastIndexOf('\\');
            dynamic folder = svc.GetFolder(cut <= 0 ? "\\" : path[..cut]);
            dynamic t = folder.GetTask(path[(cut + 1)..]);
            return Raw(t, System.Security.Principal.WindowsIdentity.GetCurrent());
        }
        catch (Exception e) when (e is COMException or FileNotFoundException or DirectoryNotFoundException) { return null; }   // gone
        finally { Marshal.FinalReleaseComObject(svc); }
    }

    public void SetTaskEnabled(string path, bool on)
    {
        dynamic svc = Service();
        try
        {
            int cut = path.LastIndexOf('\\');
            dynamic t = svc.GetFolder(cut <= 0 ? "\\" : path[..cut]).GetTask(path[(cut + 1)..]);
            t.Enabled = on;   // the task's own switch, the same one Task Scheduler's Disable/Enable uses
        }
        finally { Marshal.FinalReleaseComObject(svc); }
    }

    // ---------- Store apps ----------

    void ReadStore(List<RawStoreTask> into, CancellationToken ct)
    {
        using var packages = Registry.CurrentUser.OpenSubKey(Packages);
        if (packages is null) return;
        foreach (var full in packages.GetSubKeyNames())
        {
            if (ct.IsCancellationRequested || into.Count >= MaxStore) return;
            string? root;
            using (var k = packages.OpenSubKey(full)) root = k?.GetValue("PackageRootFolder") as string;
            if (root is null) continue;
            var manifest = Path.Combine(root, "AppxManifest.xml");
            if (!File.Exists(manifest) || new FileInfo(manifest).Length > 2_000_000) continue;
            var parts = full.Split('_');
            if (parts.Length < 5) continue;
            var family = parts[0] + "_" + parts[^1];
            try
            {
                foreach (var (taskId, name, publisher, onByDefault, exe) in StoreManifest.StartupTasks(File.ReadAllText(manifest)))
                {
                    var state = StoreState(family, taskId);
                    into.Add(new RawStoreTask(family, taskId, name, publisher, state, onByDefault, exe is null ? null : Path.Combine(root, exe)));
                }
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException) { }   // one damaged app doesn't stop the rest
        }
    }

    public int? StoreState(string family, string taskId)
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"{StoreStates}\{family}\{taskId}");
        return k?.GetValue("State") is int s ? s : null;
    }

    public void SetStoreState(string family, string taskId, int? state)
    {
        if (family.Contains('\\') || taskId.Contains('\\') || family.Contains("..") || taskId.Contains("..")) throw new ArgumentException("Not a Store app's name.");
        using var k = Registry.CurrentUser.CreateSubKey($@"{StoreStates}\{family}\{taskId}", writable: true);
        if (state is null) k.DeleteValue("State", throwOnMissingValue: false);
        else k.SetValue("State", state.Value, RegistryValueKind.DWord);
    }
}

/// <summary>Reads a Store app's manifest for its startup tasks (uap5:StartupTask or desktop:StartupTask). Names are cleaned.</summary>
public static class StoreManifest
{
    public static List<(string taskId, string name, string? publisher, bool onByDefault, string? exe)> StartupTasks(string xml)
    {
        var doc = new XmlDocument { XmlResolver = null };
        using (var r = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4_000_000 }))
            doc.Load(r);
        var result = new List<(string, string, string?, bool, string?)>();
        var props = doc.GetElementsByTagName("*").Cast<XmlElement>();
        string? appName = props.FirstOrDefault(e => e.LocalName == "DisplayName" && e.ParentNode?.LocalName == "Properties")?.InnerText;
        string? publisher = props.FirstOrDefault(e => e.LocalName == "PublisherDisplayName")?.InnerText;
        string? identity = props.FirstOrDefault(e => e.LocalName == "Identity")?.GetAttribute("Name");
        foreach (var st in props.Where(e => e.LocalName == "StartupTask"))
        {
            var id = st.GetAttribute("TaskId");
            if (string.IsNullOrWhiteSpace(id) || id.Length > 200 || id.Contains('\\')) continue;
            var display = st.GetAttribute("DisplayName");
            string name = Usable(display) ?? Usable(appName) ?? identity ?? id;
            bool on = string.Equals(st.GetAttribute("Enabled"), "true", StringComparison.OrdinalIgnoreCase);
            var ext = st.ParentNode as XmlElement;
            string? exe = ext?.GetAttribute("Executable") is { Length: > 0 } x && !x.Contains("..") ? x : null;
            result.Add((id, StartupWatch.Clean(name), Usable(publisher) is { } p ? StartupWatch.Clean(p) : null, on, exe));
        }
        return result;
    }

    /// <summary>"ms-resource:..." names need Windows to look them up; PitStop uses the next name instead.</summary>
    static string? Usable(string? s) => string.IsNullOrWhiteSpace(s) || s.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : s;
}
