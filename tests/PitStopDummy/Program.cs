// A harmless test window for PitStop's own tests. "--stubborn" makes it refuse to close (like apps that hide by the clock).
static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        var f = new Form { Text = "PitStop test dummy " + string.Join(' ', args), Width = 300, Height = 120, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000), ShowInTaskbar = false };
        if (args.Contains("--stubborn")) f.FormClosing += (_, e) => { if (e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true; };
        Application.Run(f);
    }
}
