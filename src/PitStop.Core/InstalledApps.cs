using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PitStop.Core;

public sealed record InstalledApp(string Id, string Name, string? Publisher, string? Version, DateTime? Installed, long? Bytes,
    string? Uninstall, bool PerUser, string Group);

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
        "webview2", "visual studio", "msvc", "asp.net", "windows desktop runtime", "universal crt", "vs_", "microsoft update health", "python", "java", "node.js", "git"];

    public static bool IsSideBySide(string name) => SideBySide.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase));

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
                        installed, bytes, uninstall, perUser, GroupName(name)));
                }
                catch { }
            }
        }
        // the 32-bit and 64-bit lists can mention the same app twice under the same key name
        return list.DistinctBy(a => (a.Name, a.Version, a.Uninstall)).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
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

    /// <summary>Opens the app's own uninstaller (the same one Settings → Apps uses). Recorded as "can't be undone".</summary>
    public (Change change, bool ok, string note) Uninstall(string id)
    {
        var app = List().FirstOrDefault(a => a.Id == id);
        if (app?.Uninstall is null)
        {
            var missing = history.Begin(ChangeKind, "Remove an app", [], new { id });
            return (history.Finish(missing.Id, ChangeState.Failed, "That app isn't in Windows' list any more."), false, "That app isn't in Windows' list any more.");
        }
        var change = history.Begin(ChangeKind, $"Opened the uninstaller for {app.Name}", [$"{app.Name} {app.Version}".Trim()], new { app.Id, app.Name, app.Version });
        try
        {
            var (exe, args) = SplitCommand(app.Uninstall);
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
            var note = "PitStop can't undo removing an app: you'd install it again. The app's own uninstaller is open now; follow its steps.";
            return (history.Finish(change.Id, ChangeState.CannotUndo, note), true, "The uninstaller for " + app.Name + " is open. Follow its steps.");
        }
        catch (Exception ex)
        {
            return (history.Finish(change.Id, ChangeState.Failed, "Couldn't open its uninstaller: " + ex.Message), false, "Couldn't open its uninstaller: " + ex.Message);
        }
    }

    public (bool ok, string note) Undo(Change c) => (false, "Removing an app can't be undone by PitStop. You'd install it again.");

    /// <summary>Splits an UninstallString into program + arguments. MsiExec "/I" (repair) is turned into "/X" (remove).</summary>
    public static (string exe, string args) SplitCommand(string cmd)
    {
        cmd = cmd.Trim();
        string exe, args;
        if (cmd.StartsWith('"')) { int end = cmd.IndexOf('"', 1); exe = cmd[1..end]; args = cmd[(end + 1)..].Trim(); }
        else
        {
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
}
