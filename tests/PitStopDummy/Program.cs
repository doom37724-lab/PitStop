// A harmless test window for PitStop's own tests. "--stubborn" makes it refuse to close (like apps that hide by the clock).
static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        byte[]? ballast = null;
        if (args.Contains("--heavy")) { ballast = new byte[600 * 1024 * 1024]; for (int i = 0; i < ballast.Length; i += 4096) ballast[i] = 1; } // looks like a memory-hungry app
        GC.KeepAlive(ballast);
        var f = new Form { Text = "PitStop test dummy " + string.Join(' ', args), Width = 300, Height = 120, StartPosition = FormStartPosition.Manual, Location = new Point(-2000, -2000), ShowInTaskbar = false };
        if (args.Contains("--stubborn")) f.FormClosing += (_, e) => { if (e.CloseReason != CloseReason.WindowsShutDown) e.Cancel = true; };
        Application.Run(f);
        GC.KeepAlive(ballast);
    }
}
