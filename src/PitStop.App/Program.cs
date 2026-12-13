using PitStop.Core;

namespace PitStop.App;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Admin helper: started by PitStop itself (Windows asks the owner first). It does two jobs only (all-users startup
        // switches, and Windows' own cleaner on the leftovers that were ticked), refuses anything else, writes no files
        // itself (.NET can be told to, see docs/admin-rights.md), and answers with an exit code.
        // Anything that starts with --admin ends here: it never opens the window with admin rights.
        if (args.Length > 0 && args[0].StartsWith("--admin", StringComparison.OrdinalIgnoreCase))
            return (int)(args.Length == 2 && args[0] == AdminTask.Flag ? AdminTask.RunHelper(args[1]) : AdminExit.UnknownJob);

        // Started by the installer, as the owner and without admin rights, right after installing for everyone.
        if (args.Length > 0 && args[0].Equals("--after-install", StringComparison.OrdinalIgnoreCase))
        {
            var moved = new JustMeCopy().Move();
            if (args.Contains("--startup", StringComparer.OrdinalIgnoreCase)) Bridge.SetStartWithWindows(true);
            return moved switch { MoveResult.NothingToDo or MoveResult.Moved => 0, MoveResult.NotProtected => 2, _ => 1 };
        }
        // Still an old "just for me" copy? Then that didn't work at install time: try again, unless a PitStop is open
        // (its uninstaller would refuse).
        if (Mutex.TryOpenExisting(@"Local\PitStop.SingleInstance", out var open))
        {
            open.Dispose();
            if (!args.Contains("--clock", StringComparer.OrdinalIgnoreCase) && new JustMeCopy().OldOneIsOpen)
            {
                MessageBox.Show("Your old PitStop is still open. Right-click its icon by the clock, choose Quit PitStop, then open PitStop again.\n\nThe new one then takes over, with your undo history and settings.",
                    "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
        }
        else try
        {
            if (new JustMeCopy().Move(again: false) == MoveResult.StillRunning)
            {
                MessageBox.Show("The old PitStop is still being removed. Your undo history is safe. Open PitStop again in a few minutes.", "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
        }
        catch (Exception ex) { ErrorLog.Shared.Add("moving from the just-for-me copy", ex); }

        string name = "PitStop";
#if DEBUG
        // the click-through test has its own data folder: let it run beside the owner's own PitStop
        if (Environment.GetEnvironmentVariable("PITSTOP_DATA_DIR") is { Length: > 0 }) name = "PitStopTest";
#endif
        // Only one PitStop at a time: opening it again just brings the running one to the front.
        bool startHidden = args.Any(a => a.Equals("--clock", StringComparison.OrdinalIgnoreCase)); // used by "start with Windows"
        using var single = new Mutex(true, $@"Local\{name}.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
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
        {
            ErrorLog.Shared.Add("the window", e.Exception);
            MessageBox.Show("Something went wrong in PitStop: " + e.Exception.Message + "\n\nNothing was changed because of it. If it keeps happening, quit PitStop from its icon by the clock and open it again.",
                "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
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
}
