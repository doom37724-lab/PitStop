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
        using var single = new Mutex(true, @"Local\PitStop.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PitStop.Show");
        if (!first) { showSignal.Set(); return 0; }

        ApplicationConfiguration.Initialize();
        bool startHidden = args.Any(a => a.Equals("--clock", StringComparison.OrdinalIgnoreCase)); // used by "start with Windows"
        var form = new MainForm(startHidden);

        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                try { form.BeginInvoke(form.ShowFromClock); } catch (InvalidOperationException) { return; }
            }
        }) { IsBackground = true, Name = "PitStop show listener" };
        listener.Start();

        Application.Run(form);
        return 0;
    }

    static int AdminClean(string file)
    {
        string result;
        try
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(AppSettings.Folder, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Task file is not in PitStop's folder.");
            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(full)) ?? [];
            var (ok, error) = SystemCleanup.Clean(ids);
            result = ok ? "ok" : error ?? "failed";
        }
        catch (Exception ex) { result = ex.Message; }
        try { File.WriteAllText(file + ".result", result); } catch { }
        return result == "ok" ? 0 : 1;
    }

    static int AdminWrite(string file)
    {
        string result;
        try
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(AppSettings.Folder, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Task file is not in PitStop's folder.");
            var writes = JsonSerializer.Deserialize<List<RegWrite>>(File.ReadAllText(full)) ?? [];
            if (writes.Count == 0 || !writes.All(Startup.IsAllowedAdminWrite)) throw new InvalidOperationException("Refused: the admin helper only changes startup on/off switches.");
            var (ok, error) = Startup.Apply(writes);
            result = ok ? "ok" : error ?? "failed";
        }
        catch (Exception ex) { result = ex.Message; }
        try { File.WriteAllText(file + ".result", result); } catch { }
        return result == "ok" ? 0 : 1;
    }
}
