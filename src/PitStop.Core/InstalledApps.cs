using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PitStop.Core;

public sealed record InstalledApp(string Id, string Name, string? Publisher, string? Version, DateTime? Installed, long? Bytes,
    string? Uninstall, bool PerUser, string Group)
{
    /// <summary>The app's own quiet-uninstall command, when the app gives one.</summary>
    public string? QuietUninstall { get; init; }
    /// <summary>The folder the app is installed in, when PitStop can tell (null when it can't).</summary>
    public string? Location { get; init; }
}

/// <summary>How PitStop will remove an app: quietly (no clicking), or by opening its normal uninstaller when it can't be done quietly.</summary>
public sealed record UninstallPlan(string Exe, string Args, bool Quiet, string How);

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

    static readonly (RegistryKey root, string path, bool perUser)[] Places =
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

    public static bool IsSideBySide(string name) =>
        SideBySide.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))
        || SideBySideWords.Any(w => Regex.IsMatch(name, $@"\b{w}\b", RegexOptions.IgnoreCase));

    public List<InstalledApp> List()
    {
        var list = new List<InstalledApp>();
        foreach (var (root, path, perUser) in Places)
        {
            using var key = root.OpenSubKey(path);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                try
                {
                    using var k = key.OpenSubKey(sub);
                    if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    if (k.GetValue("SystemComponent") is int sc && sc == 1) continue;          // hidden from Settings → Apps too
                    if (k.GetValue("ParentKeyName") is string) continue;                       // an update/part of another app
                    if (k.GetValue("ReleaseType") is string rt && rt.Contains("Update", StringComparison.OrdinalIgnoreCase)) continue;
                    var uninstall = k.GetValue("UninstallString") as string;
                    if (string.IsNullOrWhiteSpace(uninstall)) continue;
                    long? bytes = k.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : null;
                    DateTime? installed = k.GetValue("InstallDate") is string d && DateTime.TryParseExact(d.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt) ? dt : null;
                    var id = $"{(perUser ? "HKCU" : "HKLM")}\\{path}\\{sub}";
                    list.Add(new(id, name.Trim(), (k.GetValue("Publisher") as string)?.Trim(), (k.GetValue("DisplayVersion") as string)?.Trim(),
                        installed, bytes, uninstall, perUser, GroupName(name))
                    {
                        QuietUninstall = k.GetValue("QuietUninstallString") as string,
                        Location = FindLocation(k.GetValue("InstallLocation") as string, uninstall, k.GetValue("DisplayIcon") as string),
                    });
                }
                catch { }
            }
        }
        // the 32-bit and 64-bit lists can mention the same app twice under the same key name
        list = list.DistinctBy(a => (a.Name, a.Version, a.Uninstall)).ToList();
        // only trust a folder if it clearly belongs to this one app (not a shared folder like C:\games)
        var locations = list.Where(a => a.Location is not null).Select(a => a.Location!).ToList();
        list = list.Select(a => a.Location is null || OwnsFolder(a, locations) ? a : a with { Location = null }).ToList();
        return list.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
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
    /// Apps installed for everyone need admin rights, so Windows asks first. Recorded in History as "can't be undone".
    /// </summary>
    public UninstallResult Remove(string id, TimeSpan? wait = null)
    {
        var app = List().FirstOrDefault(a => a.Id == id);
        if (app?.Uninstall is null)
        {
            var missing = history.Begin(ChangeKind, "Remove an app", [], new { id });
            return new(history.Finish(missing.Id, ChangeState.Failed, "That app isn't in Windows' list any more."), false, false, "That app isn't in Windows' list any more. It may already be gone.");
        }
        if (IsSideBySide(app.Name) || app.Name.Equals("PitStop", StringComparison.OrdinalIgnoreCase))
        {
            var refused = history.Begin(ChangeKind, $"Remove {app.Name}", [app.Name], new { app.Id });
            return new(history.Finish(refused.Id, ChangeState.Failed, "PitStop doesn't remove this one: other apps need it."), false, false, $"PitStop doesn't remove {app.Name}: other apps and tools need it.");
        }
        var plan = PlanFor(app);
        var change = history.Begin(ChangeKind, $"Removed {app.Name}", [$"{app.Name} {app.Version}".Trim()], new { app.Id, app.Name, app.Version, plan.How });
        try
        {
            var psi = new ProcessStartInfo(plan.Exe, plan.Args) { UseShellExecute = true };
            if (!app.PerUser) psi.Verb = "runas";          // installed for everyone: Windows asks for admin rights
            if (plan.Quiet) psi.WindowStyle = ProcessWindowStyle.Hidden;
            using var p = Process.Start(psi);
            if (!plan.Quiet)
                return new(history.Finish(change.Id, ChangeState.CannotUndo, $"Opened {app.Name}'s own uninstaller ({plan.How}). Removing an app can't be undone by PitStop."),
                    true, false, $"{app.Name} can't be removed quietly, so its own uninstaller is open. Follow its steps.");
            p?.WaitForExit(wait ?? TimeSpan.FromMinutes(15));
            // some uninstallers hand the work to a copy of themselves and exit early: give them a little while
            bool gone = false;
            for (int i = 0; i < 45 && !(gone = !StillInstalled(app.Id)); i++) Thread.Sleep(2000);
            var note = gone ? $"{app.Name} was removed ({plan.How}). Removing an app can't be undone by PitStop; you'd install it again."
                            : $"{app.Name}'s uninstaller finished, but Windows still lists it. It may need a restart, or it may have stopped.";
            return new(history.Finish(change.Id, gone ? ChangeState.CannotUndo : ChangeState.Failed, note), gone, gone,
                gone ? $"{app.Name} is removed." : note);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(history.Finish(change.Id, ChangeState.Failed, "You said no to admin rights, so nothing was removed."), false, false, $"You said no to admin rights, so {app.Name} was left installed.");
        }
        catch (Exception ex)
        {
            return new(history.Finish(change.Id, ChangeState.Failed, "Couldn't start its uninstaller: " + ex.Message), false, false, "Couldn't start its uninstaller: " + ex.Message);
        }
    }

    static bool StillInstalled(string id)
    {
        var hive = id.StartsWith("HKCU\\") ? Registry.CurrentUser : Registry.LocalMachine;
        using var k = hive.OpenSubKey(id[5..]);
        return k is not null;
    }

    /// <summary>Works out a quiet way to remove the app, or falls back to its normal uninstaller.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, UninstallPlan> Plans = new();

    public static UninstallPlan PlanFor(InstalledApp app) =>
        Plans.GetOrAdd(app.Uninstall + "|" + app.QuietUninstall, _ => MakePlan(app));

    static UninstallPlan MakePlan(InstalledApp app)
    {
        var (exe, args) = SplitCommand(app.Uninstall!);
        var file = Path.GetFileName(exe);
        if (app.Uninstall!.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) || app.Uninstall.StartsWith("com.epicgames", StringComparison.OrdinalIgnoreCase))
            return new(app.Uninstall, "", false, "the game launcher asks you");
        if (args.Contains("steam://uninstall", StringComparison.OrdinalIgnoreCase)) return new(exe, args, false, "Steam asks you to confirm");
        if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var guid = MsiGuid().Match(args);
            if (guid.Success) return new(exe, $"/X{guid.Value} /qn /norestart", true, "Windows Installer, quietly");
        }
        if (!string.IsNullOrWhiteSpace(app.QuietUninstall))
        {
            var (qe, qa) = SplitCommand(app.QuietUninstall);
            return new(qe, qa, true, "the app's own quiet uninstall");
        }
        if (File.Exists(exe))
        {
            if (file.StartsWith("unins", StringComparison.OrdinalIgnoreCase) && Looks(exe, "Inno Setup"))
                return new(exe, (args + " /VERYSILENT /SUPPRESSMSGBOXES /NORESTART").Trim(), true, "quietly");
            if (Looks(exe, "Nullsoft"))
                return new(exe, (args + " /S").Trim(), true, "quietly");
            if (file.Equals("Update.exe", StringComparison.OrdinalIgnoreCase) && args.Contains("--uninstall", StringComparison.OrdinalIgnoreCase))
                return new(exe, args.Contains(" -s") ? args : args + " -s", true, "quietly");
        }
        return new(exe, args, false, "its normal uninstaller");
    }

    /// <summary>Does the uninstaller program contain this maker's name (Inno Setup, Nullsoft)? Reads at most 4 MB.</summary>
    static bool Looks(string exe, string marker)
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

    /// <summary>The app's folder: InstallLocation, else where its uninstaller or icon lives. Never a drive root or a shared folder.</summary>
    static string? FindLocation(string? installLocation, string uninstall, string? icon)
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
        var (exe, _) = SplitCommand(uninstall);
        if (!Path.GetFileName(exe).StartsWith("msiexec", StringComparison.OrdinalIgnoreCase) && Ok(Path.GetDirectoryName(exe)) is { } b) return b;
        if (icon is not null && Ok(Path.GetDirectoryName(icon.Split(',')[0].Trim('"'))) is { } c) return c;
        return null;
    }

    public (bool ok, string note) Undo(Change c) => (false, "Removing an app can't be undone by PitStop. You'd install it again.");

    /// <summary>Splits an UninstallString into program + arguments. MsiExec "/I" (repair) is turned into "/X" (remove).</summary>
    public static (string exe, string args) SplitCommand(string cmd)
    {
        cmd = cmd.Trim();
        string exe, args;
        if (cmd.StartsWith('"') && cmd.IndexOf('"', 1) is int end and > 0) { exe = cmd[1..end]; args = cmd[(end + 1)..].Trim(); }
        else
        {
            cmd = cmd.TrimStart('"'); // a quote that never closes: read the rest as an unquoted command instead of failing
            int i = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (i > 0) { exe = cmd[..(i + 4)]; args = cmd[(i + 4)..].Trim(); }
            else { int sp = cmd.IndexOf(' '); exe = sp < 0 ? cmd : cmd[..sp]; args = sp < 0 ? "" : cmd[(sp + 1)..].Trim(); }
        }
        if (Path.GetFileName(exe).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) || exe.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            args = MsiInstall().Replace(args, "/X");
        return (Environment.ExpandEnvironmentVariables(exe), args);
    }

    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]")] private static partial Regex Brackets();
    [GeneratedRegex(@"\bv?\d+(\.\d+)+\b|\b\d{3,}\b|\bversion\b|\bbuild\b")] private static partial Regex Versionish();
    [GeneratedRegex(@"\b(x64|x86|amd64|arm64|64-bit|32-bit|64 bit|32 bit|win64|win32)\b")] private static partial Regex Bits();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"/I(?=\{)", RegexOptions.IgnoreCase)] private static partial Regex MsiInstall();
    [GeneratedRegex(@"\{[0-9A-Fa-f\-]{36}\}")] private static partial Regex MsiGuid();
}
