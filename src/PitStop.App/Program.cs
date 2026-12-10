namespace PitStop.App;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // Only one PitStop at a time: opening it again just brings the running one to the front.
        using var single = new Mutex(true, @"Local\PitStop.SingleInstance", out bool first);
        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PitStop.Show");
        if (!first) { showSignal.Set(); return; }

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
    }
}
