using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PitStop.Core;

namespace PitStop.App;

/// <summary>
/// The PitStop window: a native window holding a WebView2 that shows wwwroot/.
/// C# measures (read-only) and posts one snapshot a second; the page only displays.
/// </summary>
public sealed class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(0x0D, 0x0F, 0x13);
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PitStop");

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
    readonly Sampler _sampler = new();
    readonly CancellationTokenSource _stop = new();
    volatile bool _visible = true;
    bool _pageReady;

    public MainForm()
    {
        Text = "PitStop";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "pitstop.ico")); // approved wheel-nut logo, all sizes (16 px one is simplified)
        BackColor = Bg;
        ClientSize = new Size(1180, 760);
        MinimumSize = new Size(980, 680);
        StartPosition = FormStartPosition.CenterScreen;
        Controls.Add(_web);
        Resize += (_, _) => _visible = WindowState != FormWindowState.Minimized;
        Load += async (_, _) => await StartAsync();
        FormClosing += (_, _) => _stop.Cancel();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1; // dark title bar (Windows 10 20H1+ and 11)
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16); // title bar colour (Windows 11 only; ignored on 10)
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    async Task StartAsync()
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "PitStop needs Microsoft Edge WebView2, a free part of Windows that's missing on this PC.\n\n" +
                "Get the 'Evergreen Bootstrapper' from https://go.microsoft.com/fwlink/p/?LinkId=2124703, run it, then open PitStop again.",
                "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
            return;
        }

        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "WebView2"));
        await _web.EnsureCoreWebView2Async(env);
        var cw = _web.CoreWebView2;
        cw.Settings.AreDefaultContextMenusEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.IsZoomControlEnabled = false;
#if !DEBUG
        cw.Settings.AreDevToolsEnabled = false;
        cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
#endif
        cw.SetVirtualHostNameToFolderMapping("app.pitstop", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
        cw.NavigationCompleted += (_, _) => _pageReady = true;
        cw.Navigate("https://app.pitstop/index.html");

        _ = Task.Run(() => LoopAsync(_stop.Token));
    }

    async Task LoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        bool primed = false;
        do
        {
            if (!_visible || !_pageReady) continue; // no measuring while minimised: PitStop stays cheap
            string json;
            try
            {
                var snap = _sampler.Sample();
                json = primed
                    ? JsonSerializer.Serialize(View.From(snap), View.Json)
                    : JsonSerializer.Serialize(new { type = "progress", step = 1, of = 2, text = "Measuring CPU, disk and graphics card…" }, View.Json);
                primed = true;
            }
            catch (Exception ex)
            {
                json = JsonSerializer.Serialize(new { type = "error", text = "PitStop couldn't read your PC's numbers: " + ex.Message }, View.Json);
            }
            if (ct.IsCancellationRequested) break;
            try { BeginInvoke(() => _web.CoreWebView2?.PostWebMessageAsJson(json)); } catch (InvalidOperationException) { break; }
        }
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _stop.Cancel(); _sampler.Dispose(); _web.Dispose(); }
        base.Dispose(disposing);
    }
}
