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
