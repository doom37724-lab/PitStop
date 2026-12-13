using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PitStop.Core;

public enum MoveResult { NothingToDo, Moved, OpenedAsAdmin, HistoryInUse, OldCopyStayed }

/// <summary>
/// When PitStop was installed "just for me" and is now installed for everyone (in Program Files), there would be two of them.
/// The new one removes the old one with the old one's own uninstaller, and keeps the undo history, the settings and
/// "start with Windows". This runs as the owner, never with admin rights: the old copy is in a folder any program can change.
/// </summary>
public sealed partial class JustMeCopy
{
    public const string AppId = "{6E0C1B7A-5D2F-4C1E-9B5A-0F7C2D8E4A31}_is1";
    const string Windows = @"Software\Microsoft\Windows\CurrentVersion\";

    public RegistryKey Account { get; init; } = Registry.CurrentUser;
    public string UninstallKey { get; init; } = Windows + @"Uninstall\" + AppId;
    public string RunKey { get; init; } = Windows + "Run";
    public string ApprovedKey { get; init; } = Windows + @"Explorer\StartupApproved\Run";
    public string RunName { get; init; } = "PitStop";
    public string Data { get; init; } = AppSettings.Folder;
    public string Exe { get; init; } = Environment.ProcessPath ?? "";
    public Func<string, bool> OthersCanChange { get; init; } = UninstallCommand.OthersCanChange;
    public Func<bool> StartedAsAdmin { get; init; } = () => Native.Elevation.StartedAsAdmin;
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(2);

    public static string StartCommand(string exe) => $"\"{exe}\" --clock";

    public MoveResult Move()
    {
        // two at once (say, the installer and "start with Windows") would fight over the history
        using var one = new Mutex(false, @"Local\PitStop.Moving." + RunName);
        try { if (!one.WaitOne(Patience)) return MoveResult.OldCopyStayed; } catch (AbandonedMutexException) { }
        try { return MoveAlone(); }
        finally { one.ReleaseMutex(); }
    }

    MoveResult MoveAlone()
    {
        if (Find() is not var (uninstaller, folder)) { PutBackLeftovers(); return MoveResult.NothingToDo; }
        if (Same(folder, Path.GetDirectoryName(Exe) ?? "")) { PutBackLeftovers(); return MoveResult.NothingToDo; }   // this IS the just-me copy
        if (OthersCanChange(Exe)) return MoveResult.NothingToDo;                                                     // only ever move to a protected place
        if (StartedAsAdmin()) return MoveResult.OpenedAsAdmin;
        PutBackLeftovers();

        object? run = Read(RunKey), approved = Read(ApprovedKey);
        // PitStop 0.3.1 and older delete the whole data folder when they're uninstalled. The installer knows this folder name
        // too, so if the PC stops halfway, the next start or install puts the history back.
        var aside = Data + ".kept-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        if (!MoveItems(Data, aside)) { PutBack(aside); return MoveResult.HistoryInUse; }
        bool gone = false;
        try { gone = Uninstall(uninstaller); }
        finally
        {
            PutBack(aside);
            // the old uninstaller also removes the startup entry: give it back, for whichever copy is left
            if (run is string old)
            {
                Write(RunKey, gone ? StartCommand(Exe) : old, RegistryValueKind.String);
                if (approved is byte[] b) Write(ApprovedKey, b, RegistryValueKind.Binary);
            }
        }
        return gone ? MoveResult.Moved : MoveResult.OldCopyStayed;
    }

    /// <summary>The old copy's own uninstaller, only when it really sits in the old copy's folder.</summary>
    (string uninstaller, string folder)? Find()
    {
        using var k = Account.OpenSubKey(UninstallKey);
        if (k?.GetValue("UninstallString") is not string s || k.GetValue("InstallLocation") is not string place || place.Length == 0) return null;
        var file = s.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(file) || !UninstallerName().IsMatch(Path.GetFileName(file))) return null;
        var folder = Path.GetDirectoryName(Path.GetFullPath(file)) ?? "";
        return Same(folder, place) && File.Exists(file) ? (file, folder) : null;
    }

    bool Uninstall(string uninstaller)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var p = Process.Start(new ProcessStartInfo(uninstaller, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            if (p is null || !p.WaitForExit(Patience) || p.ExitCode != 0) return false;
        }
        catch (Exception ex) { ErrorLog.Shared.Add("removing the old just-for-me copy", ex); return false; }
        // it finishes its work in a second copy of itself, which deletes the uninstaller last
        while (Listed() || File.Exists(uninstaller))
        {
            if (watch.Elapsed > Patience) return !Listed();
            Thread.Sleep(100);
        }
        return true;
    }

    bool Listed() { using var k = Account.OpenSubKey(UninstallKey); return k is not null; }

    // ---------- keeping the history and settings safe ----------

    /// <summary>Moves everything except the screen's cache, and never over something that's already there.</summary>
    static bool MoveItems(string from, string to)
    {
        if (!Directory.Exists(from)) return true;
        bool all = true;
        foreach (var item in Directory.GetFileSystemEntries(from))
        {
            var name = Path.GetFileName(item);
            if (name.Equals("WebView2", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(to, name);
            try
            {
                Directory.CreateDirectory(to);
                if (Path.Exists(target)) { all = false; continue; }
                if (Directory.Exists(item)) Directory.Move(item, target); else File.Move(item, target);
            }
            catch (Exception ex) { ErrorLog.Shared.Add("keeping your history safe", ex); all = false; }
        }
        return all;
    }

    void PutBack(string aside)
    {
        if (!Directory.Exists(aside)) return;
        for (int i = 0; i < 20 && !MoveItems(aside, Data); i++) Thread.Sleep(100); // a virus scanner can hold a file for a moment
        try { Directory.Delete(aside); } catch { }                                 // only goes when it's empty
    }

    /// <summary>From a move or an uninstall that was cut off halfway. The newest one wins.</summary>
    void PutBackLeftovers()
    {
        try
        {
            foreach (var d in Directory.GetDirectories(Path.GetDirectoryName(Data)!, Path.GetFileName(Data) + ".kept-*").OrderDescending(StringComparer.Ordinal))
            {
                MoveItems(d, Data);
                try { Directory.Delete(d); } catch { }
            }
        }
        catch (Exception ex) { ErrorLog.Shared.Add("looking for kept history", ex); }
    }

    object? Read(string key) { using var k = Account.OpenSubKey(key); return k?.GetValue(RunName); }
    void Write(string key, object value, RegistryValueKind kind) { using var k = Account.CreateSubKey(key); k.SetValue(RunName, value, kind); }

    static bool Same(string a, string b)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    [GeneratedRegex(@"^unins\d{3}\.exe\z", RegexOptions.IgnoreCase)] private static partial Regex UninstallerName();
}
