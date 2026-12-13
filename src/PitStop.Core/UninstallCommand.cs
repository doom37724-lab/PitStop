using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PitStop.Core;

public enum CommandKind { Program, WindowsInstaller, Steam, Epic }

/// <summary>What an uninstall command really means: one checked program and its arguments, or a plain sentence saying why PitStop won't run it.</summary>
public sealed record CommandRead(CommandKind Kind, string Exe, string Args, string? Refusal = null)
{
    /// <summary>Windows Installer only: the app's product code, like {1234...}.</summary>
    public string? ProductCode { get; init; }
}

/// <summary>
/// Where the real game launchers are: from the all-users part of the registry (which needs admin rights to change), or for
/// Epic its own standard folders, because it can be installed for one person only. Launchers are never started as admin.
/// </summary>
public sealed record Launchers(string? Steam, string? Epic)
{
    public static Launchers OnThisPc()
    {
        string? steam = null, epic = null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            if (k?.GetValue("InstallPath") is string dir) steam = UninstallCommand.CheckProgram(dir.TrimEnd('\\') + @"\steam.exe").path;
        }
        catch { }
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Classes\com.epicgames.launcher\shell\open\command");
            if (k?.GetValue(null) is string cmd && UninstallCommand.Read(cmd, new(null, null)) is { Refusal: null, Kind: CommandKind.Program } r
                && Path.GetFileName(r.Exe).Equals("EpicGamesLauncher.exe", StringComparison.OrdinalIgnoreCase)) epic = r.Exe;
        }
        catch { }
        epic ??= new[] { (Environment.SpecialFolder.LocalApplicationData, ""), (Environment.SpecialFolder.ProgramFilesX86, @"Portal\Binaries\Win64\"), (Environment.SpecialFolder.ProgramFilesX86, @"Portal\Binaries\Win32\") }
            .Select(p => UninstallCommand.CheckProgram(Path.Combine(Environment.GetFolderPath(p.Item1), @"Epic Games\Launcher", p.Item2 + "EpicGamesLauncher.exe")).path).FirstOrDefault(p => p is not null);
        return new(steam, epic);
    }
}

/// <summary>
/// Reads the uninstall commands apps leave in the registry. Any program can write some of those, so nothing is guessed:
/// either the command clearly names one existing program on this PC, or PitStop refuses and says why.
/// </summary>
public static partial class UninstallCommand
{
    const string NoGuess = "Its uninstall command could mean more than one program, so PitStop won't guess.",
        NotThere = "Its uninstaller isn't there any more, so there's nothing to run.",
        NotAProgram = "Its uninstaller is a script or shortcut, not a program. PitStop won't run those.",
        NotHere = "Its uninstaller isn't on a drive in this PC, so PitStop won't run it.";

    static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    static string System32 => Folder(Environment.SpecialFolder.System);
    static string WindowsDir => Folder(Environment.SpecialFolder.Windows);
    public static string MsiExec => Path.Combine(System32, "msiexec.exe");

    /// <summary>Programs that run other programs or scripts: the real command is hidden in their arguments, so PitStop can't check it.</summary>
    static readonly HashSet<string> RunsOtherThings = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "powershell_ise", "pwsh", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "msiexec", "explorer", "conhost", "openconsole", "wt",
        "forfiles", "pcalua", "schtasks", "at", "wmic", "msbuild", "installutil", "regasm", "regsvcs", "certutil", "bitsadmin", "control", "hh", "reg", "regedit",
        "sc", "net", "net1", "start", "runas", "psexec", "bash", "wsl", "wslhost", "sh", "python", "pythonw", "py", "pyw", "node", "java", "javaw", "perl", "ruby",
        "autohotkey", "curl", "ftp", "dotnet", "winget", "scriptrunner", "cmstp", "odbcconf", "presentationhost", "infdefaultinstall", "msdt", "syncappvpublishingserver",
    };
    /// <summary>The few uninstallers that really live in Windows' own System32 folders.</summary>
    static readonly string[] FineInSystem = ["OneDriveSetup"];

    /// <summary>
    /// Folder names like %ProgramFiles%, asked from Windows itself or worked out in <see cref="WindowsFolders"/>. The normal list
    /// of variables can be changed by any program, so "%ProgramFiles%\App\unins.exe" could be pointed somewhere else.
    /// </summary>
    static string? Variable(string name) => name.ToUpperInvariant() switch
    {
        "PROGRAMFILES" or "PROGRAMW6432" => Folder(Environment.SpecialFolder.ProgramFiles),
        "PROGRAMFILES(X86)" => Folder(Environment.SpecialFolder.ProgramFilesX86),
        "COMMONPROGRAMFILES" or "COMMONPROGRAMW6432" => Folder(Environment.SpecialFolder.CommonProgramFiles),
        "COMMONPROGRAMFILES(X86)" => Folder(Environment.SpecialFolder.CommonProgramFilesX86),
        "SYSTEMROOT" or "WINDIR" => WindowsDir,
        "SYSTEMDRIVE" => WindowsDir[..2],
        "PROGRAMDATA" or "ALLUSERSPROFILE" => WindowsFolders.ProgramData,
        "LOCALAPPDATA" => WindowsFolders.LocalAppData,
        "APPDATA" => WindowsFolders.AppData,
        "USERPROFILE" => WindowsFolders.Profile,
        _ => null,
    };

    static CommandRead No(string why) => new(CommandKind.Program, "", "", why);

    public static CommandRead Read(string? command, Launchers launchers)
    {
        if (string.IsNullOrWhiteSpace(command)) return No("Windows has no uninstall command for this app.");
        if (command.Length > 8000 || command.Trim().Any(char.IsControl)) return No("Its uninstall command looks damaged, so PitStop won't run it.");
        var cmd = VariableName().Replace(command.Trim(), m => Variable(m.Groups[1].Value) is { Length: > 0 } v ? v : m.Value);

        if (cmd.Contains("steam://", StringComparison.OrdinalIgnoreCase)) return ReadLauncher(cmd, SteamLink(), CommandKind.Steam, launchers.Steam, "Steam");
        if (cmd.Contains("com.epicgames.launcher:", StringComparison.OrdinalIgnoreCase)) return ReadLauncher(cmd, EpicLink(), CommandKind.Epic, launchers.Epic, "the Epic Games Launcher");
        if (ReadWindowsInstaller(cmd) is { } msi) return msi;

        var (written, args, why) = SplitProgram(cmd);
        if (written is null) return No(why!);
        var (exe, bad) = CheckProgram(written);
        return exe is null ? No(bad!) : new(CommandKind.Program, exe, args);
    }

    /// <summary>Steam and Epic remove their own games: only "uninstall this game" is let through, and only to the real launcher.</summary>
    static CommandRead ReadLauncher(string cmd, Regex link, CommandKind kind, string? real, string name)
    {
        var parts = LastPart().Match(cmd);                              // "C:\...\steam.exe" steam://uninstall/123, or just the link
        var target = parts.Groups["link"].Value.Trim('"');
        if (!link.IsMatch(target)) return No($"This entry asks {name} for something other than a plain uninstall, so PitStop won't run it.");
        if (real is null) return No($"PitStop can't find {name} on this PC, and only {name} can remove this one.");
        var program = parts.Groups["exe"].Value.Trim();
        if (program.Length > 0)
        {
            var (written, args, why) = SplitProgram(program);
            if (written is null) return No(why!);
            var (exe, bad) = CheckProgram(written);
            if (exe is null) return No(bad!);
            if (args.Length > 0 || !exe.Equals(real, StringComparison.OrdinalIgnoreCase)) return No($"This entry says it uses {name}, but it points to a different program. PitStop won't run it.");
        }
        return new(kind, real, target);
    }

    /// <summary>Windows Installer: only the product code is taken from the entry. PitStop writes the rest of the command itself.</summary>
    static CommandRead? ReadWindowsInstaller(string cmd)
    {
        var m = MsiCommand().Match(cmd);
        if (!m.Success) return null;
        var dir = m.Groups["dir"].Value.TrimEnd('\\');
        if (dir.Length > 0 && !dir.Equals(System32, StringComparison.OrdinalIgnoreCase) && !dir.Equals(Path.Combine(WindowsDir, "SysWOW64"), StringComparison.OrdinalIgnoreCase))
            return No("This entry uses a Windows Installer that isn't Windows' own, so PitStop won't run it.");
        var a = MsiPlainRemove().Match(m.Groups["args"].Value);
        if (!a.Success) return No("This entry asks Windows Installer for more than a plain uninstall, so PitStop won't run it.");
        var code = a.Groups["code"].Value;
        return new(CommandKind.WindowsInstaller, MsiExec, "/X" + code) { ProductCode = code };
    }

    /// <summary>
    /// Finds where the program's name ends and its arguments begin. Without quotes, "C:\Program Files\App\unins" could also
    /// mean C:\Program.exe: every reading Windows would try is tested, and only one clear match is accepted.
    /// </summary>
    static (string? program, string args, string? why) SplitProgram(string cmd)
    {
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            if (end > 0)
            {
                if (end + 1 < cmd.Length && cmd[end + 1] != ' ') return (null, "", "Its uninstall command is written in an unclear way, so PitStop won't guess.");
                var inside = cmd[1..end];
                return (Path.HasExtension(inside) ? inside : inside + ".exe", cmd[(end + 1)..].Trim(), null);
            }
            cmd = cmd[1..].TrimStart();     // a quote that never closes: read it as if it had no quotes
        }
        if (StartProblem(cmd) is { } start) return (null, "", start);
        if (!IsLocalDrive(cmd)) return (null, "", NotHere);

        var readings = new List<(string path, string args, bool written)>();
        for (int i = 1; i <= cmd.Length; i++)
        {
            if (i < cmd.Length && cmd[i] != ' ' || cmd[i - 1] == ' ') continue;
            var head = cmd[..i];
            bool written = head.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
            var path = written ? head : head + ".exe";
            if (ShapeProblem(path) is null) readings.Add((path, cmd[i..].Trim(), written));
        }
        var found = readings.Where(r => File.Exists(r.path)).ToList();
        if (found.Count == 0)
            return (null, "", readings.Count == 0 ? ShapeProblem(cmd) ?? NotThere : !readings.Any(r => r.written) && readings.Any(r => OtherProgramType().IsMatch(r.path[..^4])) ? NotAProgram : NotThere);
        if (found.Count > 1) return (null, "", NoGuess);
        // C:\Program.exe exists, but the entry clearly meant something inside C:\Program Files: that's not the uninstaller
        var hit = found[0];
        var folder = Path.GetDirectoryName(hit.path)!;
        bool meantAnother = !hit.written && readings.Any(r => r.written)
            || readings.Any(r => r.path.Length > hit.path.Length && FoldersOf(r.path).Any(d => !IsSameOrParent(d, folder) && Directory.Exists(d)));
        return meantAnother ? (null, "", NoGuess) : (hit.path, hit.args, null);
    }

    static IEnumerable<string> FoldersOf(string path)
    {
        for (var d = Path.GetDirectoryName(path); !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d)) yield return d;
    }

    static bool IsSameOrParent(string parent, string folder) =>
        (folder.TrimEnd('\\') + "\\").StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Does it start like a full path on a drive? Not a network, web, device or "somewhere near here" path.</summary>
    static string? StartProblem(string path)
    {
        if (path.StartsWith(@"\\") || path.StartsWith("//")) return "Its uninstaller is on a network or a hidden device path, so PitStop won't run it.";
        if (WebLink().IsMatch(path)) return "Its uninstall command opens a web or app link, not a program on this PC. PitStop won't run it.";
        return FullPath().IsMatch(path) ? null : "Its uninstall command doesn't say exactly where the program is, so PitStop won't guess.";
    }

    static string? ShapeProblem(string path) =>
        StartProblem(path) ?? (path[2..].IndexOfAny([':', '"', '<', '>', '|', '?', '*']) >= 0 || VariableName().IsMatch(path)
            || path[3..].Split('\\', '/').Any(b => b.EndsWith('.') || b.EndsWith(' ') || DeviceName().IsMatch(b))
            ? "The path to its uninstaller is written in an unusual way, so PitStop won't run it." : null);

    /// <summary>Checks one program file and returns its real place (links and short names followed), or why PitStop won't run it.</summary>
    public static (string? path, string? why) CheckProgram(string path)
    {
        if (ShapeProblem(path) is { } shape) return (null, shape);
        if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return (null, NotAProgram);
        // before touching the file: just looking at a mapped network drive would already contact the other computer
        if (!IsLocalDrive(path)) return (null, NotHere);
        if (!File.Exists(path)) return (null, NotThere);
        string? real;
        try { using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); real = RealPath(h); }
        catch { real = null; }
        if (real is null && Native.FileIdentity.IsAppAlias(path)) return (null, "Its uninstaller is a Windows app shortcut that PitStop can't check, so it won't run it.");
        if (real is null) return (null, "PitStop can't read its uninstaller to check it, so it won't run it.");
        if (ShapeProblem(real) is not null || !real.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !IsLocalDrive(real)) return (null, "Its uninstaller really points somewhere else, so PitStop won't run it.");
        foreach (var p in new[] { Path.GetFullPath(path), real })
        {
            var name = Path.GetFileNameWithoutExtension(p);
            if (RunsOtherThings.Contains(name)) return (null, $"Its uninstall command goes through {name}, which can run anything. PitStop can't check that, so it won't run it.");
            var dir = Path.GetDirectoryName(p)!;
            bool system = new[] { System32, Path.Combine(WindowsDir, "SysWOW64") }.Any(s => s.Equals(dir, StringComparison.OrdinalIgnoreCase));
            if (system && !FineInSystem.Contains(name, StringComparer.OrdinalIgnoreCase)) return (null, "Its uninstall command uses one of Windows' own tools instead of an uninstaller, so PitStop won't run it.");
        }
        return (real, null);
    }

    static bool IsLocalDrive(string path)
    {
        try { return new DriveInfo(path[..1]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram; }
        catch { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint size, uint flags);

    /// <summary>Where an open file really is, after following links and short names.</summary>
    static string? RealPath(SafeFileHandle h)
    {
        var buf = new char[32768];
        uint n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n == 0 || n >= buf.Length) return null;
        var s = new string(buf, 0, (int)n);
        return s.StartsWith(@"\\?\") && !s.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? s[4..] : s;   // "\\?\UNC\" stays, and is then refused as a network path
    }

    // ---------- who can change it? ----------

    /// <summary>
    /// Asking for admin rights goes through Windows' "how to open an .exe" setting. A program can replace that for this account
    /// (the .exe type itself, the "exefile" it stands for, or the account's chosen app for .exe), and then Windows would start
    /// that program instead. Normally an account has none of these, so any of them counts. Unknown counts as yes.
    /// </summary>
    public static bool ShellChanged() => ShellChanged(Registry.CurrentUser);

    internal static bool ShellChanged(RegistryKey account)
    {
        try
        {
            foreach (var path in new[] { @"Software\Classes\.exe", @"Software\Classes\exefile", @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.exe\UserChoice" })
                using (var k = account.OpenSubKey(path)) if (k is not null) return true;
            return false;
        }
        catch { return true; }
    }

    static readonly Lazy<bool> IsTerminalServerUser = new(() =>
    {
        try { using var me = WindowsIdentity.GetCurrent(); return me.Groups?.Any(g => g.Value == "S-1-5-13") ?? true; } catch { return true; }
    });

    const int WriteData = 0x2, AppendData = 0x4, DeleteChild = 0x40, Delete = 0x10000, ChangePermissions = 0x40000, TakeOwnership = 0x80000, GenericAll = 0x10000000, GenericWrite = 0x40000000;
    const int Always = Delete | ChangePermissions | TakeOwnership | GenericAll;

    /// <summary>
    /// Could a normal program (without admin rights) have swapped this file? Looks at the file, the folder it's in (a planted
    /// .dll next to it is as good as a swap), and the folders above (which could be renamed and replaced). Unknown counts as yes.
    /// </summary>
    public static bool OthersCanChange(string file)
    {
        try
        {
            if (Loose(new FileInfo(file).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), Always | GenericWrite | WriteData | AppendData)) return true;
            bool first = true;
            for (var d = new FileInfo(file).Directory; d is not null; d = d.Parent, first = false)
                if (Loose(d.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), Always | DeleteChild | (first ? GenericWrite | WriteData | AppendData : 0))) return true;
            return false;
        }
        catch { return true; }
    }

    /// <summary>The same question for an all-users registry entry: some installers leave theirs open to everyone.</summary>
    public static bool OthersCanChange(RegistryKey key)
    {
        const int SetValue = 0x2, CreateSubKey = 0x4;
        try { return Loose(key.GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner), Always | GenericWrite | SetValue | CreateSubKey); }
        catch { return true; }
    }

    static bool Loose(CommonObjectSecurity s, int rights)
    {
        if (!NeedsAdmin(s.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier)) return true;      // an owner can always give themselves the rest
        foreach (AuthorizationRule rule in s.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)) continue;                   // only about things inside it
            var (allow, mask) = rule switch
            {
                FileSystemAccessRule f => (f.AccessControlType == AccessControlType.Allow, (int)f.FileSystemRights),
                RegistryAccessRule r => (r.AccessControlType == AccessControlType.Allow, (int)r.RegistryRights),
                _ => (true, -1),
            };
            if (allow && (mask & rights) != 0 && !NeedsAdmin(rule.IdentityReference as SecurityIdentifier)) return true;
        }
        return false;
    }

    /// <summary>
    /// Windows itself, administrators, and Windows services (including TrustedInstaller). Everyone else is an ordinary user here.
    /// "Terminal server user" (S-1-5-13) is allowed to write to Windows' own list of apps on every PC, but nobody is one
    /// unless a server is set up that way, so it only counts when this account really has it.
    /// </summary>
    static bool NeedsAdmin(SecurityIdentifier? sid) =>
        sid is not null && (sid.Value == "S-1-5-13" && !IsTerminalServerUser.Value || sid.Value is "S-1-5-18" or "S-1-5-32-544" or "S-1-3-0" or "S-1-3-4" || sid.Value.StartsWith("S-1-5-80-"));

    [GeneratedRegex(@"%([A-Za-z0-9_()]+)%")] private static partial Regex VariableName();
    [GeneratedRegex(@"^(?<exe>.*?)(?<link>\S+)\z")] private static partial Regex LastPart();
    [GeneratedRegex(@"^steam://uninstall/[0-9]{1,20}/?\z", RegexOptions.IgnoreCase)] private static partial Regex SteamLink();
    [GeneratedRegex(@"^com\.epicgames\.launcher://(uninstall/[A-Za-z0-9_.:%-]+|apps/[A-Za-z0-9_.:%-]+\?action=uninstall(&silent=false)?)\z", RegexOptions.IgnoreCase)] private static partial Regex EpicLink();
    [GeneratedRegex(@"^""?(?<dir>[^""]*\\)?msiexec(\.exe)?""?(?<args>[\s/-].*)?\z", RegexOptions.IgnoreCase)] private static partial Regex MsiCommand();
    // the extra switches only choose how much is shown; they're accepted and then left out
    [GeneratedRegex(@"^\s*[/-](x|i|uninstall)\s*(?<code>\{[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}\})(\s+[/-](q[nbrf]?[+!-]{0,2}|quiet|passive|norestart|promptrestart))*\s*\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex MsiPlainRemove();
    [GeneratedRegex(@"^[A-Za-z]:[\\/][^\\/]")] private static partial Regex FullPath();
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.-]+:")] private static partial Regex WebLink();      // two letters or more before the colon, so C: isn't one
    [GeneratedRegex(@"^(con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³])\s*(\.|\z)", RegexOptions.IgnoreCase)] private static partial Regex DeviceName();
    [GeneratedRegex(@"\.(bat|cmd|ps1|vbs|vbe|js|jse|wsf|hta|lnk|com|scr|msi|py)\z", RegexOptions.IgnoreCase)] private static partial Regex OtherProgramType();
}
