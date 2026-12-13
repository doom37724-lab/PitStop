using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PitStop.Core;

/// <summary>What goes in a test report. Text is still raw here; <see cref="TestReport.Build"/> hides anything personal.</summary>
public sealed record ReportFacts(string Version, string Windows, bool Is64Bit, string Installed, string WebView2, IReadOnlyList<ErrorEntry> Errors);

/// <summary>
/// A short plain-text report a tester can read first and then copy to whoever is helping them. PitStop never sends it.
/// When in doubt something is hidden: a report that says too little can be asked about, one that says too much can't be taken back.
/// </summary>
public static partial class TestReport
{
    public const string HiddenPath = "[path hidden]", HiddenName = "[name hidden]", HiddenEmail = "[email hidden]", HiddenId = "[id hidden]";

    public static string Build(ReportFacts f, IReadOnlyCollection<string> names)
    {
        string Clean(string s) => Scrub(s, names);
        var b = new StringBuilder();
        b.AppendLine("PitStop test report");
        b.AppendLine($"PitStop version: {Clean(f.Version)}");
        b.AppendLine($"Windows: {Clean(f.Windows)}");
        b.AppendLine($"64-bit Windows: {(f.Is64Bit ? "yes" : "no")}");
        b.AppendLine($"Installed for: {Clean(f.Installed)}");
        b.AppendLine($"WebView2: {Clean(f.WebView2)}");
        b.AppendLine();
        b.AppendLine(f.Errors.Count == 0 ? "Errors since PitStop was opened: none" : $"Errors since PitStop was opened (the last {ErrorLog.Max} at most):");
        foreach (var e in f.Errors)
        {
            b.AppendLine($"- {e.When.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} in {Clean(e.Where)}{(e.Times > 1 ? $" ({e.Times} times)" : "")}");
            foreach (var line in Clean(e.What).Split('\n', StringSplitOptions.RemoveEmptyEntries)) b.AppendLine("    " + line);
        }
        return b.ToString();
    }

    /// <summary>The report for this PC. Only looks; nothing is saved or sent.</summary>
    public static string ForThisPc(string version, string webView2, string appFolder, ErrorLog log) =>
        Build(new(version, WindowsVersion(), Environment.Is64BitOperatingSystem, InstallKind(appFolder), webView2, log.Recent), NamesOnThisPc());

    // ---------- facts ----------

    const string WindowsKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    static string WindowsVersion()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(WindowsKey);
            return DescribeWindows(k?.GetValue("ProductName") as string, k?.GetValue("DisplayVersion") as string, Environment.OSVersion.Version.Build, k?.GetValue("UBR") as int?);
        }
        catch { return "build " + Environment.OSVersion.Version.Build; }
    }

    /// <summary>Windows 11 still calls itself "Windows 10" in its own settings; the build number tells them apart.</summary>
    public static string DescribeWindows(string? product, string? display, int build, int? update)
    {
        product = string.IsNullOrWhiteSpace(product) ? "Windows" : product.Trim();
        if (build >= 22000) product = product.Replace("Windows 10", "Windows 11");
        return $"{product}{(string.IsNullOrWhiteSpace(display) ? "" : " " + display.Trim())} (build {build}{(update is int u ? "." + u : "")})";
    }

    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{6E0C1B7A-5D2F-4C1E-9B5A-0F7C2D8E4A31}_is1"; // PitStop's own id, from its installer

    static string InstallKind(string appFolder)
    {
        try
        {
            static string Trim(string? s) => (s ?? "").TrimEnd('\\', '/');
            bool Here(RegistryKey hive)
            {
                using var k = hive.OpenSubKey(UninstallKey);
                return k?.GetValue("InstallLocation") is string at && Trim(at) != "" && string.Equals(Trim(at), Trim(appFolder), StringComparison.OrdinalIgnoreCase);
            }
            return Here(Registry.CurrentUser) ? "just me" : Here(Registry.LocalMachine) ? "everyone on this PC" : "not installed (running from its own folder)";
        }
        catch { return "couldn't tell"; }
    }

    /// <summary>The names to hide: the account, its folder, the PC, and the owner's name typed in when Windows was set up.</summary>
    static List<string> NamesOnThisPc()
    {
        var names = new List<string>();
        void Try(Func<string?> read) { try { if (read() is { } s && s.Trim() != "") names.Add(s.Trim()); } catch { } }
        Try(() => Environment.UserName);
        Try(() => Path.GetFileName(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Try(() => Environment.MachineName);
        Try(System.Net.Dns.GetHostName); // the PC's full name; the one above stops at 15 letters. Asks Windows only, nothing goes online.
        Try(() => Environment.UserDomainName);
        foreach (var value in new[] { "RegisteredOwner", "RegisteredOrganization" })
            Try(() => { using var k = Registry.LocalMachine.OpenSubKey(WindowsKey); return k?.GetValue(value) as string; });
        return names;
    }

    // ---------- hiding personal things ----------

    const string Slash = @"(?:[\\/]|%5C|%2F)", Colon = @"(?::|%3A)";
    /// <summary>The start of a word, also right after a web-style code such as %20.</summary>
    const string WordStart = @"(?:(?<![\p{L}\p{N}])|(?<=%[0-9A-F]{2}))";
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    /// <summary>Anything that looks like the start of a folder path: a drive, a network place, a user folder or Windows' names for one.</summary>
    [GeneratedRegex(
        WordStart + "[A-Z]" + Colon + Slash +                                                    // C:\  d:/  C%3A%5C
        "|file" + Colon + Slash +                                                                // file:///
        @"|(?<![:\w\\/])(?:\\\\|//)[^\s\\/]" +                                                   // \\server\share  \\?\C:\
        @"|\\Device\\" +
        "|" + WordStart + @"(?:Users|USERS~\d|Documents and Settings|DOCUME~\d|AppData|Desktop|Documents|Downloads|Pictures|Videos|Music)" + Slash +
        "|" + WordStart + @"OneDrive[^\\/\n]{0,80}" + Slash +
        @"|%(?:USERPROFILE|HOMEPATH|APPDATA|LOCALAPPDATA|TEMP|TMP|PUBLIC|ONEDRIVE\w*)%" +
        @"|\$env:\w+" + Slash, Opt)]
    private static partial Regex PathStart();

    /// <summary>Windows' own folders and Program Files say what went wrong, not who you are, so they stay readable.</summary>
    [GeneratedRegex(@"\G[A-Z]:[\\/]+(?:Windows[\\/]+(?!Temp)|Program Files(?: \(x86\))?[\\/]|PROGRA~\d[\\/])(?![^\n]*\.\.)", Opt)]
    private static partial Regex SystemFolder();

    [GeneratedRegex(@"(?:""[^""\n]*""|[^\s<>""(),;:=\\/|]+)(?:@|%40)[^\s<>""(),;|]+", Opt)]
    private static partial Regex Email();

    [GeneratedRegex(@"S-1-(?:5-21|12-1)-[\d-]+", Opt)]
    private static partial Regex AccountId();

    /// <summary>Old-style short names such as BOBSMI~1.</summary>
    [GeneratedRegex(@"(?!PROGRA~)[^\s\\/:""'~]{1,8}~\d{1,3}(?:\.\w{1,3})?", Opt)]
    private static partial Regex ShortName();

    /// <summary>Words that are in almost every PC's or account's name and say nothing about the person.</summary>
    static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase) { "windows", "user", "users", "admin", "owner", "home", "desktop", "laptop", "microsoft", "pitstop", "system", "the", "and" };

    /// <summary>Hides names, emails, account ids and folder paths in any text.</summary>
    public static string Scrub(string text, IReadOnlyCollection<string> names)
    {
        text = Tidy(text);
        var hide = names.Select(n => Tidy(n).Trim()).Where(n => n.Length > 0)
            .SelectMany(n => n.Split([' ', '\\'], StringSplitOptions.RemoveEmptyEntries).Where(p => p.Length >= 3).Append(n))
            .Where(n => !Plain.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(n => n.Length)
            // longer names are hidden even inside another word; short ones only as a word, or "Al" would eat half of every sentence
            .Select(n => n.Length >= 5 ? Regex.Escape(n) : WordStart + Regex.Escape(n) + @"(?![\p{L}\p{N}])").ToList();
        var nameRule = hide.Count == 0 ? null : new Regex(string.Join("|", hide), Opt);

        return string.Join("\n", text.Split('\n').Select(line =>
        {
            line = HidePaths(line); // first: the rest of the line after a path may hold pieces of it
            line = Email().Replace(line, HiddenEmail);
            line = AccountId().Replace(line, HiddenId);
            line = ShortName().Replace(line, HiddenName);
            return nameRule?.Replace(line, HiddenName) ?? line;
        }));
    }

    /// <summary>
    /// Everything from the start of a path to the end of the line goes: file names can hold spaces and quotes,
    /// so there's no safe way to tell where a path stops and the sentence carries on.
    /// </summary>
    static string HidePaths(string line)
    {
        for (int from = 0; from < line.Length;)
        {
            var m = PathStart().Match(line, from);
            if (!m.Success) break;
            var ok = SystemFolder().Match(line, m.Index);
            if (!ok.Success) return line[..m.Index] + HiddenPath;
            from = ok.Index + ok.Length;
        }
        return line;
    }

    /// <summary>Invisible characters could split a name so it isn't recognised, and an accent can be written in two ways.</summary>
    static string Tidy(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes()) // broken half-characters come out as a plain replacement mark
        {
            var kind = Rune.GetUnicodeCategory(r);
            if (r.Value is '\n') b.Append('\n');
            else if (r.Value is '\r' || kind == UnicodeCategory.Format) continue;
            else b.Append(kind is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? " " : r.ToString());
        }
        return b.ToString().Normalize(NormalizationForm.FormC);
    }
}
