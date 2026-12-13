using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PitStop.Core;

public enum MoveResult { NothingToDo, Moved, OpenedAsAdmin, HistoryInUse, OldCopyStayed, StillRunning, NotProtected, TriedBefore }

/// <summary>
/// When PitStop was installed "just for me" and is now installed for everyone (in Program Files), there would be two of them.
/// The new one removes the old one with the old one's own uninstaller, and keeps the undo history, the settings and
/// "start with Windows". This runs as the owner, without admin rights: the old copy is in a folder any program can change.
/// (An old copy whose own installer was started with "Run as administrator" asks Windows for them itself. That can't be
/// prevented from here, so after a No it isn't tried again by itself, only by running the installer again.)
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
    /// <summary>Only a stuck uninstaller takes this long. A Windows admin prompt gives up by itself after two minutes.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(10);
    string Tried => Path.Combine(Data, "old-copy-stayed.txt");

    public static string StartCommand(string exe) => $"\"{exe}\" --clock";

    /// <summary>Is the PitStop that's open right now the old one? Then opening the new one would only bring the old one to the front.</summary>
    public bool OldOneIsOpen => Find() is var (_, folder) && !Same(folder, Path.GetDirectoryName(Exe) ?? "") && Running("PitStop", Path.Combine(folder, "PitStop.exe"), unknown: false);

    /// <param name="again">Also when it failed before (the installer does; an ordinary start doesn't keep asking).</param>
    public MoveResult Move(bool again = true)
    {
        // two at once (say, the installer and "start with Windows") would fight over the history
        using var one = new Mutex(false, @"Local\PitStop.Moving." + RunName);
        try { if (!one.WaitOne(Patience)) return MoveResult.StillRunning; } catch (AbandonedMutexException) { }
        try { return MoveAlone(again); }
        finally { one.ReleaseMutex(); }
    }

    MoveResult MoveAlone(bool again)
    {
        if (Find() is not var (uninstaller, folder)) { PutBackLeftovers(); return MoveResult.NothingToDo; }
        if (Same(folder, Path.GetDirectoryName(Exe) ?? "")) { PutBackLeftovers(); return MoveResult.NothingToDo; }   // this IS the just-me copy
        if (OthersCanChange(Exe)) return MoveResult.NotProtected;                                                    // only ever move to a protected place
        // still busy from an earlier try: putting the history back now would let it delete the history after all
        if (Running(Path.GetFileNameWithoutExtension(uninstaller), uninstaller, unknown: true)) return MoveResult.StillRunning;
        PutBackLeftovers();

        // From now on Windows starts the new copy, even if the rest doesn't work: otherwise the old one would open first
        // every time, and the new one could never finish this.
        object? run = Read(RunKey), approved = Read(ApprovedKey);
        if (run is not null) Write(RunKey, StartCommand(Exe), RegistryValueKind.String);
        if (StartedAsAdmin()) return MoveResult.OpenedAsAdmin;
        if (!again && File.Exists(Tried)) return MoveResult.TriedBefore;

        // PitStop 0.3.1 and older delete the whole data folder when they're uninstalled. The installer knows this folder name
        // too, so if the PC stops halfway, the next start or install puts the history back.
        var aside = Data + ".kept-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        if (!MoveItems(Data, aside)) { PutBack(aside); return MoveResult.HistoryInUse; }
        bool? gone = Uninstall(uninstaller);
        if (run is not null) // the old uninstaller also removes the startup entry: give it back
        {
            Write(RunKey, StartCommand(Exe), RegistryValueKind.String);
            if (approved is byte[] b) Write(ApprovedKey, b, RegistryValueKind.Binary);
        }
        if (gone is null) return MoveResult.StillRunning; // the history waits next door until that uninstaller has stopped
        PutBack(aside);
        try
        {
            if (gone == true) File.Delete(Tried);
            else { Directory.CreateDirectory(Data); File.WriteAllText(Tried, "The old just-for-me PitStop couldn't be removed. Run the PitStop installer again to retry."); }
        }
        catch { }
        return gone == true ? MoveResult.Moved : MoveResult.OldCopyStayed;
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

    /// <summary>true = gone, false = it stopped and the old copy is still there, null = still busy.</summary>
    bool? Uninstall(string uninstaller)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            using var p = Process.Start(new ProcessStartInfo(uninstaller, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
            if (p is null) return false;
            if (!p.WaitForExit(Patience)) return null;
            if (p.ExitCode != 0) return false;
        }
        catch (Exception ex) { ErrorLog.Shared.Add("removing the old just-for-me copy", ex); return false; }
        // it finishes its work in a second copy of itself, which deletes the uninstaller last
        while (Listed() || File.Exists(uninstaller))
        {
            if (watch.Elapsed > Patience) return Listed() ? null : true;
            Thread.Sleep(100);
        }
        return true;
    }

    /// <param name="unknown">The answer when Windows won't say where a program with this name runs from.</param>
    static bool Running(string name, string file, bool unknown)
    {
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
                try { if (p.MainModule?.FileName is { } f ? Same(f, file) : unknown) return true; }
                catch (InvalidOperationException) { } // it just closed
                catch { if (unknown) return true; }
        return false;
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
