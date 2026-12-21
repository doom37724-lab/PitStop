using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PitStop.Core;

namespace PitStop.App;

/// <summary>
/// The PitStop window plus its icon by the clock.
/// - Window open: reads the PC once a second and shows it in a WebView2 page (wwwroot/).
/// - Window closed with X: PitStop keeps running by the clock, does a cheap reading every 5 seconds
///   and warns when one program hogs the CPU or memory. The WebView is released to save memory.
/// Reading the PC is look-only. Changes are only made from the page, after the owner picked them, through the Bridge.
/// </summary>
public sealed class MainForm : Form
{
    static readonly Color Bg = Color.FromArgb(0x0D, 0x0F, 0x13);
    static readonly TimeSpan OpenInterval = TimeSpan.FromSeconds(1), ClockInterval = TimeSpan.FromSeconds(5);

    readonly Sampler _sampler = new();
    readonly HogWatch _hogs;
    readonly NotifyIcon _tray;
    readonly ToolStripMenuItem _warnItem;
    readonly CancellationTokenSource _stop = new();
    readonly PeriodicTimer _timer = new(OpenInterval);
    readonly Bridge _bridge;
    AppSettings _settings = AppSettings.Load();
    readonly object _settingsLock = new();

    WebView2? _web;
    volatile bool _pageReady, _showing;
    bool _allowVisible, _quitting, _loopStarted;
    readonly DateTime _startedAt = DateTime.Now;
    int _weeklyRunning;
    volatile string? _pendingView;   // a screen to open when the owner clicks the note by the clock
    volatile string? _pendingReport; // with "game": the after-game report to open
    readonly GameFollower _games = new(AppNames.PathOf);
    readonly GameNotes _notes = new(); // after-game reports waiting for their note (loop thread only)
    readonly ClockNotes _clock = new(); // every note by the clock waits its turn here, so none pushes another away
    DateTime _nextStartupLook = DateTime.UtcNow + StartupFirstLook;
    int _startupLooking;
    readonly VersionCheck _versions = new();
    int _versionAsking;
    DateTime _nextVersionTry;   // only when full-screen held it back; the daily rule itself is kept in the settings
    DateTime _nextExtrasLook = DateTime.UtcNow + StartupFirstLook;
    static readonly TimeSpan StartupExtrasEvery = TimeSpan.FromHours(6);
    static readonly TimeSpan StartupFirstLook = TimeSpan.FromMinutes(2), StartupLookEvery = TimeSpan.FromMinutes(30), StartupBusyRetry = TimeSpan.FromMinutes(5);

    public MainForm(bool startHidden)
    {
        Text = "PitStop";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "pitstop.ico"));
        BackColor = Bg;
        ClientSize = new Size(1180, 760);
        MinimumSize = new Size(980, 680);
        StartPosition = FormStartPosition.CenterScreen;
        _allowVisible = !startHidden;
        _showing = !startHidden;
        if (startHidden) _timer.Period = ClockInterval;

        _hogs = new HogWatch(_settings.ToLimits()) { Enabled = _settings.WarningsOn };
        _bridge = new Bridge(() => _settings, UpdateSettings, PostToPage, () => IsHandleCreated ? Handle : 0,
            f => IsHandleCreated ? (string?)Invoke(() => f()) : null);

        _warnItem = new ToolStripMenuItem("Warn me when an app hogs the PC") { Checked = _settings.WarningsOn, CheckOnClick = true };
        _warnItem.CheckedChanged += (_, _) => SetWarnings(_warnItem.Checked);
        var menu = new ContextMenuStrip { Renderer = new DarkMenu(), Font = new Font("Segoe UI", 9.5f) };
        menu.Items.Add(new ToolStripMenuItem("Open PitStop", null, (_, _) => ShowFromClock()) { Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) });
        menu.Items.Add(_warnItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Quit PitStop", null, (_, _) => Quit()));
        _tray = new NotifyIcon { Icon = Icon, Text = "PitStop: watching your PC", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowFromClock(); };
        // a click opens the screen of the note that was clicked (notes come one at a time, so it's the last one shown)
        _tray.BalloonTipClicked += (_, _) => { var n = _clock.Clicked(); _pendingView = n?.View; _pendingReport = n?.Report; ShowFromClock(); };
        _tray.BalloonTipClosed += (_, _) => _clock.Closed(DateTime.UtcNow);

        Resize += (_, _) =>
        {
            _showing = Visible && WindowState != FormWindowState.Minimized;
            // minimised: read as cheaply as by the clock, and let the page use less memory
            if (Visible) _timer.Period = _showing ? OpenInterval : ClockInterval;
            try
            {
                if (_web?.CoreWebView2 is { } cw)
                    cw.MemoryUsageTargetLevel = _showing ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
            }
            catch { /* older WebView2 runtimes don't have this; it's only a memory hint */ }
        };
        FormClosing += OnClosing;
    }

    // ---------- window <-> clock ----------

    protected override void SetVisibleCore(bool value)
    {
        if (!_allowVisible) { value = false; if (!IsHandleCreated) CreateHandle(); }
        base.SetVisibleCore(value);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int on = 1; // dark title bar (Windows 10 20H1+ and 11)
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int));
        int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16); // title bar colour (Windows 11 only; ignored on 10)
        DwmSetWindowAttribute(Handle, 35, ref caption, sizeof(int));
        if (!_loopStarted) { _loopStarted = true; _ = Task.Run(() => LoopAsync(_stop.Token)); }
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        await EnsureWebAsync();
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(nint hwnd, int attr, ref int value, int size);

    /// <summary>Open the window (from the clock icon, a warning, or a second launch of PitStop).</summary>
    public async void ShowFromClock()
    {
        _allowVisible = true;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        _showing = true;
        _timer.Period = OpenInterval;
        await EnsureWebAsync();
        GoToPendingView();
    }

    void GoToPendingView()
    {
        if (_pendingView is not { } view || !_pageReady) return;
        _pendingView = null;
        var report = view == "game" ? _pendingReport : null;
        _pendingReport = null;
        PostNow(JsonSerializer.Serialize(new { type = "goto", view, report }, View.Json));
    }

    void HideToClock()
    {
        Hide();
        _showing = false;
        _timer.Period = ClockInterval;
        // Let go of the web page and its helper processes, and of cached folder sizes: by the clock PitStop needs far less memory.
        ReleaseWeb();
        _bridge.ReleaseCaches();

        if (!_settings.ClockTipShown)
        {
            _clock.Add(new ClockNote(ClockNote.Tip, "PitStop is still running by the clock",
                "It will tell you if an app hogs your PC. Right-click its icon to turn warnings off or quit.", null, Seconds: 8));   // waits for quiet like the others, so it never covers a game
            UpdateSettings(s => s with { ClockTipShown = true });
        }
    }

    void ReleaseWeb()
    {
        _pageReady = false;
        if (_web is not null) { var w = _web; _web = null; Controls.Remove(w); w.Dispose(); }
    }

    void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !_quitting)
        {
            e.Cancel = true;   // X = keep running by the clock
            HideToClock();
            return;
        }
        _stop.Cancel();
        _tray.Visible = false;
    }

    void Quit()
    {
        _quitting = true;
        _tray.Visible = false;
        Close();
    }

    void SetWarnings(bool on)
    {
        if (_settings.WarningsOn == on) return;
        UpdateSettings(s => s with { WarningsOn = on });
    }

    /// <summary>
    /// Change settings (from the Settings page, the clock menu or background work): one change at a time, so two changes
    /// made at once can't lose each other. Saved and used straight away.
    /// </summary>
    AppSettings UpdateSettings(Func<AppSettings, AppSettings> change)
    {
        AppSettings s;
        lock (_settingsLock)
        {
            s = change(_settings);
            _settings = s;
            _hogs.Enabled = s.WarningsOn;
            _hogs.Limits = s.ToLimits();
            TrySave(s);
        }
        if (IsHandleCreated) try { BeginInvoke(() => { if (_warnItem.Checked != s.WarningsOn) _warnItem.Checked = s.WarningsOn; }); } catch (InvalidOperationException) { }
        return s;
    }

    void PostToPage(string json)
    {
        if (!IsHandleCreated) return;
        try { BeginInvoke(() => PostNow(json)); } catch (InvalidOperationException) { }
    }

    /// <summary>On the window thread. The page's browser process can die (Windows update, low memory): never crash over a message.</summary>
    void PostNow(string json)
    {
        if (!_pageReady) return;
        try { _web?.CoreWebView2?.PostWebMessageAsJson(json); } catch (Exception ex) when (ex is InvalidOperationException or COMException or ObjectDisposedException) { }
    }

    static void TrySave(AppSettings s) { try { s.Save(); } catch { /* settings are nice-to-have; never crash over them */ } }

    // ---------- the page ----------

    async Task EnsureWebAsync()
    {
        if (_web is not null) return;
        try { await StartWebAsync(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Shared.Add("opening the window", ex);
            // e.g. the WebView2 folder is locked or damaged (StartWebAsync has already let go of the half-made page)
            if (_showing)
                MessageBox.Show(this, "PitStop couldn't open its window: " + ex.Message + "\n\nClose PitStop from its icon by the clock and open it again.",
                    "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    /// <summary>Only PitStop's own page, from its own folder, may talk to PitStop.</summary>
    const string PageOrigin = "https://app.pitstop/";

    async Task StartWebAsync()
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this,
                "PitStop needs Microsoft Edge WebView2, a free part of Windows that's missing on this PC.\n\n" +
                "Get the 'Evergreen Bootstrapper' from https://go.microsoft.com/fwlink/p/?LinkId=2124703, run it, then open PitStop again.",
                "PitStop", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

#if !DEBUG
        // Windows lets these variables change how the page's browser starts (like opening a debugging door that other programs
        // can use to drive the page). They're only for developers, so this copy of PitStop forgets them.
        foreach (var name in new[] { "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", "WEBVIEW2_USER_DATA_FOLDER",
            "WEBVIEW2_RELEASE_CHANNEL_PREFERENCE", "WEBVIEW2_WAIT_FOR_SCRIPT_DEBUGGER", "WEBVIEW2_PIPE_FOR_SCRIPT_DEBUGGER" })
            Environment.SetEnvironmentVariable(name, null);
#endif
        var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Bg };
        _web = web;
        Controls.Add(web);
        try
        {
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppSettings.Folder, "WebView2"));
            await web.EnsureCoreWebView2Async(env);
        }
        catch when (_web != web) { return; } // hidden again while starting: that page is gone already, nothing went wrong
        catch { ReleaseWeb(); throw; }
        if (_web != web) return; // hidden again while starting
        var cw = web.CoreWebView2;
        cw.Settings.AreDefaultContextMenusEnabled = false;
        cw.Settings.IsStatusBarEnabled = false;
        cw.Settings.IsZoomControlEnabled = false;
#if !DEBUG
        cw.Settings.AreDevToolsEnabled = false;
        cw.Settings.AreBrowserAcceleratorKeysEnabled = false;
#endif
        cw.SetVirtualHostNameToFolderMapping("app.pitstop", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.DenyCors);
        // PitStop's page can ask for changes, so nothing else may ever load in this window:
        // no dropped files, no links to the web, no pop-up windows, and messages only from PitStop's own page.
        web.AllowExternalDrop = false;
        cw.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(PageOrigin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        cw.FrameNavigationStarting += (_, e) => { if (!e.Uri.StartsWith(PageOrigin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        cw.NewWindowRequested += (_, e) => e.Handled = true;
        cw.NavigationCompleted += (_, e) => { if (e.IsSuccess) { _pageReady = true; GoToPendingView(); } };
        cw.WebMessageReceived += (_, e) => { if (e.Source.StartsWith(PageOrigin, StringComparison.OrdinalIgnoreCase)) _bridge.Handle(e.WebMessageAsJson); };
        // if the page's browser process dies, start a fresh page instead of leaving a blank or frozen window
        cw.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
            BeginInvoke(async () => { ReleaseWeb(); if (_showing) await EnsureWebAsync(); });
        };
#if DEBUG
        // Developer-only test driver: runs a script that clicks through the screens and asks for page screenshots.
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_JS") is { Length: > 0 } testJs && File.Exists(testJs))
        {
            cw.NavigationCompleted += async (_, _) => await cw.ExecuteScriptAsync(File.ReadAllText(testJs));
            cw.WebMessageReceived += async (_, e) =>
            {
                using var doc = System.Text.Json.JsonDocument.Parse(e.WebMessageAsJson);
                var t = doc.RootElement.GetProperty("type").GetString();
                if (t == "test.shot")
                {
                    var dir = Environment.GetEnvironmentVariable("PITSTOP_SHOTS") ?? AppSettings.Folder;
                    Directory.CreateDirectory(dir);
                    await using (var fs = File.Create(Path.Combine(dir, doc.RootElement.GetProperty("name").GetString() + ".png")))
                        await cw.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, fs);
                    cw.PostWebMessageAsJson("{\"type\":\"test.shotDone\"}");
                }
                else if (t == "test.log") File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("PITSTOP_SHOTS") ?? AppSettings.Folder, "test-log.txt"), doc.RootElement.GetProperty("text").GetString() + Environment.NewLine);
                else if (t == "test.quit") Quit();
            };
        }
#endif
        cw.Navigate("https://app.pitstop/index.html");
    }

    // ---------- reading loop ----------

    async Task LoopAsync(CancellationToken ct)
    {
        bool primed = false;
        try
        {
            do
            {
                bool showing = _showing;
                string? json = null;
                try
                {
                    // while a game is in front, also read the graphics card and the game's busiest part (see FollowGames)
                    var game = _games.GameInFront;
                    _sampler.ThreadsOf = game;
                    _sampler.WantVram = game != default;
                    var snap = _sampler.Sample(full: showing || game != default);
                    // UTC: a clock change (daylight saving, time sync) must not stretch or shorten the 3 minutes
                    if (primed)
                    {
                        var warnings = _hogs.Feed(snap, DateTime.UtcNow); MaybeWeeklyCheck(snap); FollowGames(snap); MaybeLookAtStartup(); MaybeCheckVersion();
                        if (warnings.Count > 0) Warn(warnings);
                        ShowNextNote();
                    }
                    if (showing && _pageReady)
                        json = primed
                            ? JsonSerializer.Serialize(View.From(snap), View.Json)
                            : JsonSerializer.Serialize(new { type = "progress", step = 1, of = 2, text = "Measuring CPU, disk and graphics card…" }, View.Json);
                    primed = true;
                }
                catch (Exception ex)
                {
                    ErrorLog.Shared.Add("reading the PC's numbers", ex);
                    if (showing && _pageReady)
                        json = JsonSerializer.Serialize(new { type = "error", text = "PitStop couldn't read your PC's numbers: " + ex.Message }, View.Json);
                }

                if (ct.IsCancellationRequested) break;
                if (json is not null) BeginInvoke(() => PostNow(json));
            }
            while (await _timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
        catch (InvalidOperationException) { /* window already gone */ }
    }

    // ---------- after-game report ----------

    /// <summary>
    /// Feeds the after-game report (loop thread). When a game closes, its report is kept on this PC, and a small note by the clock
    /// says so: never while a game is in front or something is full-screen, and at most one note per game.
    /// </summary>
    void FollowGames(Snapshot snap)
    {
        try
        {
            _games.Enabled = _settings.AfterGameReportOn || _settings.BackAfterGameOn;
            if (!_settings.AfterGameReportOn) _notes.Clear();
            if (!_games.Enabled) { _backAfterGame.Now(DateTime.UtcNow, false, false, false); return; }
            var done = _games.Feed(snap, PitStop.Core.Native.ForegroundWindow.Read(), DateTime.UtcNow, _sampler.NameOf);
            if (_backAfterGame.Now(DateTime.UtcNow, _settings.BackAfterGameOn, _games.LastGameClosed, _games.GameOpen)) BackToNormal();
            if (!_settings.AfterGameReportOn) return;
            foreach (var r in done)
            {
                // each one is kept on its own, so one that can't be saved doesn't lose the others
                try { _bridge.GameReports.Add(r); _notes.Add(r); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Shared.Add("the after-game report: saving it", ex); }
            }
            if (done.Count > 0 && _showing) _bridge.GameReportsChanged();   // the Game mode screen shows it straight away
            // GameNotes counts the reports while the note waits; the queue only gets it once it may show
            if (!_clock.IsWaiting(ClockNote.Game) && _notes.Take(_games.GameInFront != default, _games.GameInFront == default && FullScreenBusy()) is var (show, more))
            {
                string title = NoteText.Cut($"After-game report: {NoteText.Plain(show.Game)}", 63);
                string text = NoteText.Cut(show.Headline + (more > 0 ? $" ({more} more on the Game mode screen.)" : "") + " Click to see the numbers.", 250);
                _clock.Add(new ClockNote(ClockNote.Game, title, text, "game", show.Id));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Shared.Add("the after-game report", ex); }   // never stop the readings over it
    }

    readonly BackAfterGame _backAfterGame = new();

    /// <summary>Reopens what Game mode closed, off the reading loop: starting apps can take a while.</summary>
    void BackToNormal() => _ = Task.Run(() =>
    {
        try
        {
            if (_bridge.BackToNormalAfterGame() is { } said) _clock.Add(new ClockNote(ClockNote.Back, "Back to normal", NoteText.Cut(said, 250), "game"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Shared.Add("back to normal after a game", ex); }
    });

    // ---------- notes by the clock ----------

    /// <summary>
    /// Shows the next waiting note when it's its turn (loop thread). A note that waits for quiet never shows while a game or
    /// anything full-screen is in front. Windows is only asked about full-screen when a note is waiting.
    /// </summary>
    void ShowNextNote()
    {
        if (_clock.WaitingCount == 0) return;
        var n = _clock.Next(DateTime.UtcNow, _games.GameInFront != default, FullScreenBusy(), StillWanted);
        if (n is null) return;
        BeginInvoke(() => _tray.ShowBalloonTip(n.Seconds * 1000, n.Title, n.Text, ToolTipIcon.None));
    }

    /// <summary>A "new at startup" note is written again just before it shows: entries already seen on the Startup screen, or gone again, are left out.</summary>
    ClockNote? StillWanted(ClockNote n)
    {
        if (n.Kind == ClockNote.Version)
        {
            // once per version: marked as told just before it shows
            if (VersionCheck.StillWanted(n, _settings, _bridge.MyVersion) is not AppVersionNumber v) return null;
            UpdateSettings(s => s with { VersionToldFor = v.ToString() });
            return n;
        }
        // a note whose switch was turned off while it waited is dropped
        if (n.Kind == ClockNote.Weekly && !_settings.WeeklyCheckOn) return null;
        if (n.Kind == ClockNote.Game && !_settings.AfterGameReportOn) return null;
        if (n.Kind == ClockNote.Hog && !_settings.WarningsOn) return null;
        if (n.Kind != ClockNote.Startup) return n;
        if (!_settings.NewStartupNoteOn) return null;
        var untold = _bridge.StartupWatch.Untold();
        if (untold.Count == 0) return null;
        // told = the note is about to show; if the list is busy now, it's told again next time rather than never
        _bridge.StartupWatch.MarkTold(untold.Select(u => u.Id));
        var (title, text) = StartupWatch.NoteFor(untold);
        return n with { Title = title, Text = text, Ids = untold.Select(u => u.Id).ToList() };
    }

    // ---------- new at startup ----------

    /// <summary>
    /// Looks at the startup list 2 minutes after PitStop starts and then every 30 minutes (never while a game or anything
    /// full-screen is in front): the Run lists and Startup folders each time, scheduled tasks and Store apps every 6 hours.
    /// Looks only: nothing is switched off.
    /// </summary>
    void MaybeLookAtStartup()
    {
        var now = DateTime.UtcNow;
        if (!_settings.NewStartupNoteOn || now < _nextStartupLook || _games.GameInFront != default) return;
        if (Interlocked.Exchange(ref _startupLooking, 1) == 1) return;
        _nextStartupLook = now + StartupLookEvery;
        _ = Task.Run(() =>
        {
            bool readExtras = false;
            try
            {
                if (FullScreenBusy()) { _nextStartupLook = DateTime.UtcNow + StartupBusyRetry; return; }
                // scheduled tasks and Store apps take longer to read than the Run lists: by the clock they're read every 6 hours
                bool extras = readExtras = DateTime.UtcNow >= _nextExtrasLook;
                var untold = _bridge.LookAtStartup(extras);
                if (extras && untold is not null) _nextExtrasLook = DateTime.UtcNow + StartupExtrasEvery;
                if (untold is null) _nextStartupLook = DateTime.UtcNow + StartupBusyRetry;   // the known list was busy: look again soon
                else if (untold.Count > 0)
                {
                    var (title, text) = StartupWatch.NoteFor(untold);
                    _clock.Add(new ClockNote(ClockNote.Startup, title, text, "startup") { Ids = untold.Select(u => u.Id).ToList() });
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Shared.Add("the new-at-startup look", ex); }
            finally { _startupLooking = 0; if (readExtras) GiveMemoryBack(); }
        });
    }

    /// <summary>After a big look that only happens now and then: .NET would otherwise keep that memory for hours while PitStop waits by the clock.</summary>
    static void GiveMemoryBack() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);

    // ---------- new version note (off until the owner switches it on) ----------

    /// <summary>
    /// Once a day at most, 5 minutes or more after PitStop starts, never while a game or anything full-screen is in front:
    /// asks GitHub for the newest version number. Offline or any odd answer: nothing is shown, and it asks again the next day.
    /// It never downloads or installs anything.
    /// </summary>
    void MaybeCheckVersion()
    {
        var s = _settings;
        var now = DateTime.UtcNow;
        if (!s.VersionCheckOn || DateTime.Now - _startedAt < VersionCheck.FirstWait || now < _nextVersionTry) return;
        if (!VersionCheck.Due(s.LastVersionCheck, now) || _games.GameInFront != default) return;
        if (Interlocked.Exchange(ref _versionAsking, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                if (FullScreenBusy()) { _nextVersionTry = DateTime.UtcNow + StartupBusyRetry; return; }
                var me = _bridge.MyVersion;
                var answer = await _versions.AskAsync(me, _stop.Token);
                if (_stop.IsCancellationRequested) return;
                var after = UpdateSettings(x => x.VersionCheckOn ? VersionCheck.After(x, answer, DateTime.UtcNow) : x);
                if (after.VersionCheckOn && VersionCheck.NoteFor(answer, me, after.VersionToldFor) is { } note) _clock.Add(note);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Shared.Add("the new version check", ex); }   // never a note about it
            finally { _versionAsking = 0; }
        });
    }

    // ---------- weekly look for files to clean ----------

    /// <summary>
    /// Once a week, when the PC is idle (CPU under 30%, nothing full-screen, PitStop running 3+ minutes), look for files
    /// to clean at low priority. Looks only; shows a note by the clock if 2 GB or more could be freed.
    /// </summary>
    void MaybeWeeklyCheck(Snapshot snap)
    {
        var s = _settings;
        if (!s.WeeklyCheckOn || DateTime.Now - _startedAt < TimeSpan.FromMinutes(3)) return;
        if (s.LastWeeklyCheck is DateTime last && DateTime.Now - last < TimeSpan.FromDays(7)) return;
        if (snap.CpuPercent is not double cpu || cpu > 30 || FullScreenBusy()) return;
        if (Interlocked.Exchange(ref _weeklyRunning, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try
            {
                var (items, _) = _bridge.ScanOwnFiles(s, s.DownloadsAgeDays, null);
                long total = items.Sum(i => i.Size);
                UpdateSettings(x => x with { LastWeeklyCheck = DateTime.Now });
                if (total >= 2L * 1024 * 1024 * 1024)
                    _clock.Add(new ClockNote(ClockNote.Weekly, $"You could free up {Explain.Bytes(total)}",
                        "PitStop's weekly check found old and duplicate files. Click to look. Nothing is removed until you pick it.", "cleanup", Seconds: 12));
            }
            catch (Exception ex) { ErrorLog.Shared.Add("the weekly check", ex); } // nice-to-have; never crash over it
            finally { _weeklyRunning = 0; GiveMemoryBack(); }
        });
    }

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    /// <summary>A full-screen game, a presentation, or "busy": don't do background work then.</summary>
    static bool FullScreenBusy()
    {
#if DEBUG
        // test builds only: lets the looks by the clock be tried while the owner has something full-screen on another desktop
        if (Environment.GetEnvironmentVariable("PITSTOP_TEST_NOT_BUSY") == "1") return false;
#endif
        return SHQueryUserNotificationState(out var st) == 0 && st is 2 or 3 or 4;
    }

    readonly List<HogWarning> _hogWaiting = [];   // warnings in the note that's still waiting (loop thread only)

    /// <summary>Too-much-use warnings go first in the queue, and don't wait for a game to end (they are about now).</summary>
    void Warn(List<HogWarning> fresh)
    {
        // a note that hasn't shown yet is replaced by this one, so its warnings go along: each app is only warned about once in a while
        if (!_clock.NotShownYet(ClockNote.Hog)) _hogWaiting.Clear();
        _hogWaiting.RemoveAll(w => fresh.Any(f => f.App == w.App));
        _hogWaiting.AddRange(fresh);
        var warnings = _hogWaiting;
        string title = warnings.Count == 1 ? $"{NoteText.Plain(warnings[0].App)} is hogging your PC" : $"{warnings.Count} apps are hogging your PC";
        string text = string.Join("\n", warnings.Select(w => NoteText.Plain(w.Text))) + "\nClick to see what's using your PC.";
        _clock.Add(new ClockNote(ClockNote.Hog, NoteText.Cut(title, 63), NoteText.Cut(text, 250), "overview", WaitForQuiet: false));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _stop.Cancel();
            _timer.Dispose();
            _tray.Dispose();
            _sampler.Dispose();
            _web?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Dark right-click menu for the clock icon, matching the app.</summary>
    sealed class DarkMenu() : ToolStripProfessionalRenderer(new Colors())
    {
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { e.TextColor = Color.FromArgb(0xEC, 0xEE, 0xF2); base.OnRenderItemText(e); }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using var pen = new Pen(Color.FromArgb(0xFF, 0x7A, 0x2F), 2f);
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, [new(r.Left + 3, r.Top + r.Height / 2), new(r.Left + r.Width / 2 - 1, r.Bottom - 4), new(r.Right - 3, r.Top + 4)]);
        }
        sealed class Colors : ProfessionalColorTable
        {
            static readonly Color Panel = Color.FromArgb(0x1A, 0x1F, 0x27), Hover = Color.FromArgb(0x26, 0x2C, 0x37), Line = Color.FromArgb(0x2C, 0x33, 0x40);
            public override Color ToolStripDropDownBackground => Panel;
            public override Color ImageMarginGradientBegin => Panel;
            public override Color ImageMarginGradientMiddle => Panel;
            public override Color ImageMarginGradientEnd => Panel;
            public override Color MenuBorder => Line;
            public override Color MenuItemBorder => Hover;
            public override Color MenuItemSelected => Hover;
            public override Color MenuItemSelectedGradientBegin => Hover;
            public override Color MenuItemSelectedGradientEnd => Hover;
            public override Color SeparatorDark => Line;
            public override Color SeparatorLight => Line;
            public override Color CheckBackground => Panel;
            public override Color CheckSelectedBackground => Hover;
            public override Color CheckPressedBackground => Hover;
        }
    }
}
