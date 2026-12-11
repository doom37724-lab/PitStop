using System.Text.Json;
using PitStop.Core;

namespace PitStop.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Admin helper: started by PitStop itself (Windows asks the owner first) only to flip
        // all-users startup switches. It refuses any other kind of change.
        if (args.Length == 2 && args[0] == "--admin-write") return AdminWrite(args[1]);
        // ...and to run Windows' own cleaner on the Windows leftovers the owner ticked (a fixed list; anything else is refused).
        if (args.Length == 2 && args[0] == "--admin-clean") return AdminClean(args[1]);

        // Only one PitStop at a time: opening it again just brings the running one to the front.
        bool startHidden = args.Any(a => a.Equals("--clock", StringComparison.OrdinalIgnoreCase)); // used by "start with Windows"
        using var single = new Mutex(true, @"Local\PitStop.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PitStop.Show");
        if (!first)
        {
            // a second "start with Windows" copy stays quiet; opening PitStop again brings the running one to the front
            if (!startHidden) showSignal.Set();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        // An unexpected error shows a plain PitStop message instead of .NET's crash box, and PitStop keeps running.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
            MessageBox.Show("Something went wrong in PitStop: " + e.Exception.Message + "\n\nNothing was changed because of it. If it keeps happening, quit PitStop from its icon by the clock and open it again.",
                "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        var form = new MainForm(startHidden);

        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                if (form.IsDisposed) return;
                // the window may not be ready yet (signal came very early): wait for it instead of giving up for good
                for (int i = 0; i < 50 && !form.IsHandleCreated && !form.IsDisposed; i++) Thread.Sleep(100);
                try { form.BeginInvoke(form.ShowFromClock); } catch (InvalidOperationException) { if (form.IsDisposed) return; }
            }
        }) { IsBackground = true, Name = "PitStop show listener" };
        listener.Start();

        Application.Run(form);
        return 0;
    }

    /// <summary>
    /// The task file must sit right inside PitStop's own data folder (not a look-alike folder such as "PitStopX")
    /// and be named like the ones PitStop writes. Returns the full path, or null.
    /// </summary>
    static string? TaskFile(string file)
    {
        try
        {
            var full = Path.GetFullPath(file);
            var folder = Path.GetFullPath(AppSettings.Folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            bool inFolder = string.Equals(Path.GetDirectoryName(full) + Path.DirectorySeparatorChar, folder, StringComparison.OrdinalIgnoreCase);
            bool named = Path.GetFileName(full).StartsWith("admin-task-", StringComparison.OrdinalIgnoreCase) && full.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
            return inFolder && named ? full : null;
        }
        catch { return null; }
    }

    /// <summary>Writes the result next to the task file, and only there (never to a path PitStop didn't check).</summary>
    static int Report(string? full, string result)
    {
        if (full is not null) try { File.WriteAllText(full + ".result", result); } catch { }
        return result == "ok" ? 0 : 1;
    }

    static int AdminClean(string file)
    {
        var full = TaskFile(file);
        string result;
        try
        {
            if (full is null) throw new InvalidOperationException("Task file is not in PitStop's folder.");
            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(full)) ?? [];
            var (ok, error) = SystemCleanup.Clean(ids);
            result = ok ? "ok" : error ?? "failed";
        }
        catch (Exception ex) { result = ex.Message; }
        return Report(full, result);
    }

    static int AdminWrite(string file)
    {
        var full = TaskFile(file);
        string result;
        try
        {
            if (full is null) throw new InvalidOperationException("Task file is not in PitStop's folder.");
            var writes = JsonSerializer.Deserialize<List<RegWrite>>(File.ReadAllText(full)) ?? [];
            if (writes.Count == 0 || !writes.All(Startup.IsAllowedAdminWrite)) throw new InvalidOperationException("Refused: the admin helper only changes startup on/off switches.");
            var (ok, error) = Startup.Apply(writes);
            result = ok ? "ok" : error ?? "failed";
        }
        catch (Exception ex) { result = ex.Message; }
        return Report(full, result);
    }
}
