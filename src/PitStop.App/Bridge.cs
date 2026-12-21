using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using PitStop.Core;

namespace PitStop.App;

/// <summary>
/// Carries the page's requests ("scan", "close these", "undo that") to PitStop's parts and posts answers back.
/// Every change goes through a part that records it in the History first. Slow work runs off the window thread.
/// </summary>
sealed class Bridge
{
    readonly History _history;
    readonly GameMode _game;
    readonly Startup _startup;
    readonly Cleanup _cleanup;
    readonly InstalledApps _apps;
    readonly Leftovers _leftovers;
    readonly SystemCleanupRecord _system;
    readonly Func<AppSettings> _getSettings;
    readonly Func<Func<AppSettings, AppSettings>, AppSettings> _updateSettings;
    readonly Action<string> _post;
    readonly Func<nint> _owner;
    readonly Func<Func<string?>, string?> _onUi;
    volatile List<string> _lastSuggested = [];
    readonly StorageMap _storage = new();
    CancellationTokenSource? _storageCts, _scanCts;
    /// <summary>The test report the page last showed. Copy uses exactly this, never text sent by the page.</summary>
    volatile string? _shownReport;

    /// <summary>
    /// What the last Cleanup scan offered, with each file's size and change time then. Only these files can be sent to the
    /// Recycle Bin, and only while they're unchanged: the page can't ask for any other file.
    /// Roots = the folders that scan started from; Cleanup checks again that each file is really inside one of them.
    /// </summary>
    volatile LastScan? _lastScan;
    sealed record LastScan(Dictionary<string, ScannedFile> Files, string[] Roots);
    sealed record ScannedFile(long Size, DateTime WrittenUtc, string? DuplicateOf, long KeptSize);

    /// <summary>Changes run one at a time (two at once could undo the same thing twice, or race on the history).</summary>
    readonly SemaphoreSlim _changeGate = new(1, 1);
    /// <summary>Uninstalls and Windows' cleaner can take minutes; they get their own "one at a time" so other changes aren't stuck behind them.</summary>
    readonly SemaphoreSlim _removeGate = new(1, 1), _systemGate = new(1, 1);
    /// <summary>The checkup changes nothing, but two at once would only ask Windows the same things twice.</summary>
    readonly SemaphoreSlim _checkGate = new(1, 1);

    readonly SemaphoreSlim _versionGate = new(1, 1);
    /// <summary>Asks GitHub for the newest version number (the tests give made-up answers).</summary>
    internal VersionCheck Versions { get; init; } = new();

    // these can be swapped so the tests never look through the real drives or touch the real clipboard
    internal Func<AppSettings, CleanupFolders> FoldersToScan { get; init; } =
        s => CleanupFolders.Default(s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : null) with { Drives = CleanupFolders.FixedDrives() };
    internal Action<string> ToClipboard { get; init; } = text => Clipboard.SetDataObject(text, copy: true, retryTimes: 5, retryDelay: 100);

    // and these so the tests never show a real admin prompt
    internal Func<ProcessStartInfo, Process?> StartAdmin { get; init; } = Process.Start;
    internal Func<bool> ShellChanged { get; init; } = UninstallCommand.ShellChanged;

    // and these so the tests use made-up PCs and never open a real settings page
    internal ICheckupReader CheckupReader { get; init; } = new PitStop.Core.Native.CheckupReader();
    internal TimeSpan CheckupTimeLimit { get; init; } = Checkup.TimeLimit;
    /// <summary>The after-game reports, kept next to the settings (the tests give a made-up folder).</summary>
    internal GameReports GameReports { get; init; } = new(AppSettings.Folder);
    Func<IEnumerable<InstalledApp>?> CheckupApps => _apps.ListFromRegistryOnly;
    internal Action<string> OpenUri { get; init; } = uri => Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
    /// <summary>The startup entries PitStop already knows, kept next to the settings, only on this PC (the tests give a made-up folder).</summary>
    internal StartupWatch StartupWatch { get; init; } = new(AppSettings.Folder) { IsOwn = IsPitStopsOwn };
    /// <summary>"What grew?" in Storage: the small summary of the last scan of each drive (the tests give a temporary folder).</summary>
    internal StorageGrowth StorageGrowth { get; init; } = new(AppSettings.Folder);
    /// <summary>Which drive a drive letter is now (the tests give made-up ones).</summary>
    internal Func<string, string?> VolumeIdOf { get; init; } = StorageGrowth.VolumeIdOf;
    /// <summary>Drive letter -> what grew at its last full scan in this session (kept in memory only).</summary>
    readonly Dictionary<string, GrowthResult> _grew = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Reads the startup list (the tests give made-up entries and never touch the registry or Task Scheduler).</summary>
    internal Func<(List<StartupItem> items, List<string> kindsRead)>? ReadStartup { get; init; }
    /// <summary>The whole list with scheduled tasks and Store apps (the tests give made-up ones).</summary>
    internal Func<StartupList>? ReadStartupAll { get; init; }

    /// <summary>history and apps are only given by the tests (made-up ones); PitStop itself uses the real ones.</summary>
    public Bridge(Func<AppSettings> getSettings, Func<Func<AppSettings, AppSettings>, AppSettings> updateSettings, Action<string> post, Func<nint> owner, Func<Func<string?>, string?> onUi,
        History? history = null, Func<History, InstalledApps>? apps = null)
    {
        _history = history ?? new();
        _getSettings = getSettings; _updateSettings = updateSettings; _post = post; _owner = owner; _onUi = onUi;
        _game = new GameMode(_history);
        _startup = new Startup(_history, RunAsAdmin);
        _cleanup = new Cleanup(_history) { OlderFolders = () => _getSettings().DuplicateFolders };
        _apps = apps?.Invoke(_history) ?? new InstalledApps(_history);
        _apps.Updated += UninstallerEnded;
        _leftovers = new Leftovers(_history, _startup, _apps.ListOnly);
        // made-up apps in the tests aren't noted: that would read this PC's real Start menu and startup list
        if (apps is null) _apps.TakeSnapshot = _leftovers.Snapshot;
        _system = new SystemCleanupRecord(_history);
        _history.Register(_game); _history.Register(_startup); _history.Register(_cleanup); _history.Register(_apps); _history.Register(_system); _history.Register(_leftovers);
    }

    /// <summary>An uninstaller the owner was clicking through has ended (this comes from a background thread): bring the screens up to date.</summary>
    void UninstallerEnded(Change c)
    {
        bool removed = c.Label == InstalledApps.Removed;
        if (removed) _storage.Forget();
        Send("hi.list", new { items = HistoryView() });
        if (removed) Send("ap.gone", new { changeId = c.Id, leftovers = Leftovers.CanLook(c) });
    }

    void Send(string type, object payload)
    {
        // one pass: write "type" first, then the payload's own fields (big lists aren't serialised twice)
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("type", type);
            foreach (var p in JsonSerializer.SerializeToElement(payload, View.Json).EnumerateObject())
                if (p.Name != "type") p.WriteTo(w);
            w.WriteEndObject();
        }
        _post(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
    }

    public void Handle(string json)
    {
        JsonElement m;
        try { using var doc = JsonDocument.Parse(json); m = doc.RootElement.Clone(); } catch { return; }
        if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("type", out var t) || t.ValueKind != JsonValueKind.String) return;
        var type = t.GetString();
        _ = Task.Run(() =>
        {
            try { Dispatch(type, m); }
            // "op" tells the page which request failed, so it can stop its spinner for that one
            catch (Exception ex)
            {
                ErrorLog.Shared.Add("the page's request " + type, ex);
                Send("error", new { text = "Something went wrong: " + ex.Message, op = type });
            }
        });
    }

    /// <summary>Run a change with nothing else changing at the same time.</summary>
    int _changes;   // goes up after every change, so a slow reading can tell that it's out of date

    void OneAtATime(SemaphoreSlim gate, Action change, string? busyText = null, string? op = null)
    {
        if (busyText is not null)
        {
            if (!gate.Wait(0)) { Send("error", new { text = busyText, op }); return; }
        }
        else gate.Wait();
        try { change(); } finally { Interlocked.Increment(ref _changes); gate.Release(); }
    }

    /// <summary>Lets go of cached folder sizes and the last scan (when the window closes to the clock).</summary>
    public void ReleaseCaches()
    {
        Interlocked.Exchange(ref _storageCts, null)?.Cancel();
        Interlocked.Exchange(ref _scanCts, null)?.Cancel();
        _storage.Forget();
        _lastScan = null;
        _shownReport = null;
        _lastStartup = null;
    }

    static bool Bool(JsonElement m, string name, bool def = false) =>
        m.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : def;

    static List<string> Strings(JsonElement m, string name) =>
        m.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s != "").ToList() : [];

    static object CheckView(CheckResult r) => new
    {
        id = r.Id, title = r.Title,
        verdict = r.Verdict switch { Verdict.Good => "good", Verdict.WorthALook => "look", _ => "unknown" },
        found = r.Found, why = r.Why, what = r.WhatToDo, details = r.Details, settings = r.Settings, screens = r.Screens,
    };

    void Dispatch(string? type, JsonElement m)
    {
        switch (type)
        {
            // ---------- game mode ----------
            case "gm.load":
            {
                var s = _getSettings();
                var active = _game.Active();
                var apps = active is null ? _game.Suggest(s.GameModeTicked.ToHashSet(StringComparer.OrdinalIgnoreCase), s.GameModeUnticked.ToHashSet(StringComparer.OrdinalIgnoreCase)) : [];
                _lastSuggested = apps.Select(a => a.Key).ToList();
                // "force" is never remembered: it can lose unsaved work, so it starts unticked every time
                Send("gm.state", new { active = ChangeView(active), apps, force = false });
                break;
            }
            case "gm.start":
            {
                var keys = Strings(m, "keys");
                bool force = Bool(m, "force");
                var suggested = _lastSuggested;
                // remember the owner's picks for next time
                _updateSettings(s =>
                {
                    var ticked = s.GameModeTicked.Except(suggested, StringComparer.OrdinalIgnoreCase).Concat(keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var unticked = s.GameModeUnticked.Except(keys, StringComparer.OrdinalIgnoreCase)
                        .Concat(suggested.Except(keys, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    return s with { GameModeTicked = ticked, GameModeUnticked = unticked };
                });
                OneAtATime(_changeGate, () =>
                {
                    var (change, outcomes) = _game.Start(keys, force);
                    Send("gm.done", new { outcomes, active = ChangeView(_game.Active()), change = ChangeView(change) });
                });
                break;
            }
            case "gm.stop":
                OneAtATime(_changeGate, () =>
                {
                    var active = _game.Active();
                    var (ok, note) = active is null ? (true, "Game mode wasn't on.") : _history.Undo(active.Id);
                    Send("gm.stopped", new { ok, note });
                });
                break;

            // ---------- startup ----------
            case "st.load":
            {
                // the old entries show first; scheduled tasks and Store apps follow when they're read (with a time limit)
                int before = Volatile.Read(ref _changes);
                var quick = ReadStartup?.Invoke() ?? _startup.Read();
                // opened before: the tasks and Store apps from last time show straight away, so the list doesn't jump when they're read again
                var shown = LastStartup() is { } last ? _startup.Refresh(last, [], quick).Items : quick.items;
                Send("st.list", new { items = shown, newIds = NewStartupIds(), reading = true });
                var full = LookAtStartupNow(seenOnScreen: true, quick);
                // something was switched while the tasks were being read: that reading is out of date, so read again before showing it
                OneAtATime(_changeGate, () =>
                {
                    if (Volatile.Read(ref _changes) != before) full = LastStartup() ?? FullStartupList();
                    KeepStartup(full);
                    Send("st.list", StartupView(full));
                });
                break;
            }
            case "st.set":
            {
                var ids = Strings(m, "ids");
                bool on = Bool(m, "on");
                OneAtATime(_changeGate, () =>
                {
                    var before = LastStartup();
                    var (change, problems) = on ? _startup.TurnOn(ids) : _startup.TurnOff(ids);
                    if (on && _getSettings().NewStartupNoteOn) StartupWatch.SwitchedOnByOwner(ids);
                    // only what was switched is looked at again: reading every scheduled task each time took a second or more
                    var full = before is null ? FullStartupList() : _startup.Refresh(before, ids, ReadStartup?.Invoke());
                    KeepStartup(full);
                    Send("st.done", new { change = ChangeView(change), problems, items = full.Items, newIds = NewStartupIds(), hidden = full.WindowsTasksHidden, slow = full.TimedOut, missing = !full.ExtrasRead });
                });
                break;
            }

            // ---------- cleanup ----------
            case "cl.scan":
            {
                var s = _getSettings();
                int days = m.TryGetProperty("days", out var d) && d.TryGetInt32(out var dd) ? Math.Clamp(dd, 7, 3650) : s.DownloadsAgeDays;
                if (days != s.DownloadsAgeDays) s = _updateSettings(x => x with { DownloadsAgeDays = days });
                // a new scan replaces one still running ("Look again" clicked twice)
                var cts = new CancellationTokenSource();
                Interlocked.Exchange(ref _scanCts, cts)?.Cancel();
                var progress = new ThrottledProgress(p => { if (!cts.IsCancellationRequested) Send("cl.progress", new { pct = p.pct, text = p.text }); });
                try
                {
                    var (items, folders) = ScanOwnFiles(s, days, progress, cts.Token);
                    var files = items.GroupBy(i => i.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                        .ToDictionary(i => i.Path, i => new ScannedFile(i.Size, WrittenUtc(i.Path), i.DuplicateOf, i.DuplicateOf is null ? 0 : SizeOf(i.DuplicateOf)), StringComparer.OrdinalIgnoreCase);
                    _lastScan = new(files, [folders.Temp, folders.Downloads, .. folders.DuplicateFolders, .. folders.Drives]);
                    Send("cl.list", new { items, folders = folders.DuplicateFolders, days, downloads = folders.Downloads, drives = folders.Drives });
                }
                catch (OperationCanceledException) { }
                finally { Interlocked.CompareExchange(ref _scanCts, null, cts); } // not disposed: another caller may still cancel it, and it holds no timer
                break;
            }
            case "cl.recycle":
            {
                var asked = Strings(m, "paths");
                OneAtATime(_changeGate, () =>
                {
                    // Only files the last scan offered, and only if they haven't changed since (no longer old, no longer a duplicate...).
                    var scan = _lastScan;
                    var allowed = new List<string>();
                    var refused = new List<(string path, string why)>();
                    foreach (var p in asked.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (scan is null || !scan.Files.TryGetValue(p, out var was)) refused.Add((p, "It wasn't in PitStop's last look, so PitStop left it alone."));
                        else if (!File.Exists(p)) refused.Add((p, "It's already gone."));
                        else if (SizeOf(p) != was.Size || WrittenUtc(p) != was.WrittenUtc) refused.Add((p, "It changed since PitStop looked, so PitStop left it alone. Look again to see it as it is now."));
                        else if (was.DuplicateOf is { } keep && (!File.Exists(keep) || SizeOf(keep) != was.KeptSize))
                            refused.Add((p, "The copy PitStop was keeping has changed or gone, so this one stays."));
                        else allowed.Add(p);
                    }
                    if (allowed.Count == 0)
                    {
                        Send("cl.done", new { change = (object?)null, moved = 0, size = Explain.Bytes(0), skipped = refused.Select(x => new { x.path, x.why }) });
                        return;
                    }
                    var (change, moved, bytes, skipped) = _cleanup.Recycle(allowed, _owner(), scan!.Roots); // something is allowed, so there was a scan
                    if (moved > 0) _storage.Forget();
                    Send("cl.done", new { change = ChangeView(change), moved, size = Explain.Bytes(bytes), skipped = skipped.Concat(refused).Select(x => new { path = x.path, why = x.why }) });
                });
                break;
            }
            case "cl.addFolder":
            {
                var picked = _onUi(() =>
                {
                    using var dlg = new FolderBrowserDialog { Description = "Pick a folder to look for duplicate files in", UseDescriptionForTitle = true };
                    return dlg.ShowDialog() == DialogResult.OK ? dlg.SelectedPath : null;
                });
                List<string> Current(AppSettings s) => (s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : CleanupFolders.Default().DuplicateFolders.ToList()).ToList();
                if (picked is null) { Send("cl.folders", new { folders = Current(_getSettings()) }); break; } // cancelled: change nothing
                var saved = _updateSettings(s =>
                {
                    var list = Current(s);
                    if (!list.Contains(picked, StringComparer.OrdinalIgnoreCase)) list.Add(picked);
                    return s with { DuplicateFolders = list };
                });
                Send("cl.folders", new { folders = saved.DuplicateFolders });
                break;
            }
            case "cl.removeFolder":
            {
                var rm = m.TryGetProperty("folder", out var fo) && fo.ValueKind == JsonValueKind.String ? fo.GetString() : null;
                var saved = _updateSettings(s => s with
                {
                    DuplicateFolders = (s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : CleanupFolders.Default().DuplicateFolders.ToList())
                        .Where(x => !string.Equals(x, rm, StringComparison.OrdinalIgnoreCase)).ToList(),
                });
                Send("cl.folders", new { folders = saved.DuplicateFolders });
                break;
            }
            case "cl.show":
            {
                var path = m.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (path is not null && File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
                break;
            }

            // ---------- Windows leftovers (permanent, admin, Windows' own cleaner) ----------
            case "sy.load":
                Send("sy.list", new { items = SystemView() });
                break;
            case "sy.clean":
            {
                var ids = Strings(m, "ids").Where(SystemCleanup.IsKnownId).Distinct().ToList();
                if (ids.Count == 0) { Send("sy.done", new { ok = false, note = "Nothing was ticked.", items = SystemView() }); break; }
                OneAtATime(_systemGate, () =>
                {
                    long freeBefore = FreeSpace();
                    var change = _system.Begin(ids);
                    var (ok, error) = RunAdmin(AdminTask.ForLeftovers(ids), TimeSpan.FromMinutes(60),
                        "You said no to admin rights, so nothing was removed.");
                    long freed = Math.Max(0, FreeSpace() - freeBefore);
                    change = _system.Finish(change, ok, error, freed);
                    Send("sy.done", new { ok, note = ok ? $"Done. Windows' cleaner finished{(freed > 0 ? $" and about {Explain.Bytes(freed)} is free again" : "")}." : error, change = ChangeView(change), items = SystemView() });
                }, "Windows' cleaner is still running. PitStop will tell you when it's done.", type);
                break;
            }

            // ---------- installed apps ----------
            case "ap.load":
            {
                var all = _apps.List();
                Send("ap.list", new
                {
                    twice = InstalledApps.Twice(all).Select(g => new { g.Name, g.KeepAll, g.Note, apps = g.Apps.Select(AppView) }),
                    all = all.OrderByDescending(a => a.Bytes ?? -1).Select(AppView),
                });
                break;
            }
            case "ap.remove":
            {
                var id = m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
                OneAtATime(_removeGate, () =>
                {
                    long freeBefore = FreeSpaceAll();
                    var r = _apps.Remove(id);
                    long freed = Math.Max(0, FreeSpaceAll() - freeBefore);
                    if (r.Removed) _storage.Forget();
                    Send("ap.done", new { ok = r.Ok, removed = r.Removed, id, note = r.Note + (r.Removed && freed > 0 ? $" About {Explain.Bytes(freed)} is free again." : ""), change = ChangeView(r.Change),
                        leftovers = Leftovers.CanLook(r.Change) });
                }, "Another app is still being removed. Try again when it's done.", type);
                break;
            }

            // ---------- storage (folder sizes, look only) ----------
            case "sx.open":
            {
                var path = m.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (m.TryGetProperty("fresh", out var fr) && fr.GetBoolean()) _storage.Forget();
                var requested = path;
                // the folder may have gone (an uninstaller removed it): step up to the nearest folder that still exists
                while (!string.IsNullOrEmpty(path) && !Directory.Exists(path)) path = Path.GetDirectoryName(path.TrimEnd('\\'));
                if (string.IsNullOrEmpty(path)) { Send("sx.drives", new { drives = DrivesView() }); break; }
                var cts = new CancellationTokenSource();
                Interlocked.Exchange(ref _storageCts, cts)?.Cancel();
                var old = Thread.CurrentThread.Priority;
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                try
                {
                    int deletesAtStart = StorageGrowth.Deletes;   // a "Delete" while this scan runs wins
                    var progress = new ThrottledFiles(v => Send("sx.progress", new { path, files = v.files, where = v.where }));
                    var idBefore = StorageGrowth.DriveOf(path) is null ? null : VolumeIdOf(path);
                    var level = _storage.Open(path, progress, cts.Token);
                    // a whole drive measured just now, start to finish: compare it with the last scan of the same drive
                    var drive = StorageGrowth.DriveOf(level.Path);
                    if (drive is not null && (!Directory.Exists(level.Path) || VolumeIdOf(level.Path) != idBefore))
                    {
                        // unplugged or swapped while it was measured: these sizes mean nothing, and the last good scan is kept
                        _storage.Forget();
                        lock (_grew) _grew.Remove(drive);
                    }
                    else if (drive is not null && level.Fresh && !cts.IsCancellationRequested)
                    {
                        var summary = StorageGrowth.Summarize(drive, VolumeIdOf(level.Path), DateTime.UtcNow, level.Bytes, level.Partial,
                            _storage.Measured(level.Path, StorageGrowth.MaxDepth));
                        var grew = StorageGrowth.CompareAndRemember(summary, deletesAtStart, Directory.Exists);
                        lock (_grew) { if (grew is null) _grew.Remove(drive); else _grew[drive] = grew; }
                    }
                    GrowthResult? shown = null;
                    if (drive is not null) lock (_grew) _grew.TryGetValue(drive, out shown);
                    // folders that belong to exactly one installed app get an Uninstall button
                    var byFolder = _apps.List().Where(a => a.Location is not null && !InstalledApps.IsSideBySide(a.Name) && !InstalledApps.IsPitStop(a))
                        .GroupBy(a => a.Location!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    object? AppFor(string p) => byFolder.TryGetValue(p.TrimEnd('\\'), out var a) ? AppView(a) : null;
                    Send("sx.level", new
                    {
                        level.Path, requested, level.Bytes, size = Explain.Bytes(level.Bytes), level.Files, level.Partial, app = AppFor(level.Path),
                        entries = level.Entries.Take(300).Select(e => new { e.Name, e.Path, folder = e.IsFolder, e.Bytes, size = Explain.Bytes(e.Bytes), e.Files, e.Partial, app = e.IsFolder ? AppFor(e.Path) : null }),
                        more = Math.Max(0, level.Entries.Count - 300),
                        grew = shown is null ? null : GrowthView(shown),
                        saved = drive is not null && StorageGrowth.HasSaved,
                    });
                }
                catch (OperationCanceledException) { }
                finally { Thread.CurrentThread.Priority = old; }
                break;
            }
            case "sx.forget":
            {
                // the saved folder sizes for "What grew?" (folder names: the owner can delete them at any time)
                bool ok = StorageGrowth.Delete();
                if (ok) lock (_grew) _grew.Clear();
                Send("sx.forgot", new { ok });
                break;
            }
            case "sx.show":
            {
                var path = m.TryGetProperty("path", out var p) ? p.GetString() : null;
                if (path is null) break;
                if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose();
                else if (Directory.Exists(path)) Process.Start("explorer.exe", $"\"{path}\"")?.Dispose();
                break;
            }

            // ---------- PC checkup (looks only; starts when the owner opens the screen or presses Check again) ----------
            case "ck.run":
            {
                if (!_checkGate.Wait(0)) break;   // already running: its answer is on the way
                try
                {
                    // the reading runs on threads of its own (see Checkup.Run); the app list is read from Windows' list only, so no drive is touched
                    var results = Checkup.Run(CheckupReader, CheckupApps, CheckupTimeLimit, ErrorLog.Shared.Add);
                    Send("ck.list", new { items = results.Select(CheckView), when = DateTime.Now.ToString("t") });
                }
                finally { _checkGate.Release(); }
                break;
            }
            case "ck.open":
            {
                // the page sends the name of a check, never an address: only Checkup's own fixed list can be opened
                var check = m.TryGetProperty("check", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                if (Checkup.SettingsPageFor(check) is { } uri)
                {
                    try { OpenUri(uri); }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                    {
                        ErrorLog.Shared.Add("opening Windows settings", ex);
                        Send("error", new { text = "Windows couldn't open that settings page. You can find it in the Settings app.", op = "ck.open" });
                    }
                }
                break;
            }

            case "ver.check":
            {
                // "Check now" in Settings: asks once, only because the owner pressed it. A second press while it asks is ignored.
                if (!_versionGate.Wait(0)) break;
                try
                {
                    var answer = Versions.AskAsync(MyVersion).GetAwaiter().GetResult();
                    // with the daily note on, this counts as today's question, and a version shown here isn't told again by the clock
                    if (_getSettings().VersionCheckOn)
                        _updateSettings(s => !s.VersionCheckOn ? s : VersionCheck.After(s, answer, DateTime.UtcNow) with
                        {
                            VersionToldFor = answer.Kind == VersionAnswerKind.Newer ? answer.Newest.ToString() : s.VersionToldFor,
                        });
                    Send("ver.answer", new
                    {
                        kind = answer.Kind switch { VersionAnswerKind.Newer => "newer", VersionAnswerKind.NotNewer => "newest", _ => "unknown" },
                        newest = answer.Kind == VersionAnswerKind.Newer ? answer.Newest.ToString() : null,
                    });
                }
                finally { _versionGate.Release(); }
                break;
            }

            case "ver.open":
                // the page sends nothing else: only the fixed releases page can be opened, never an address from GitHub's answer
                try { OpenUri(VersionCheck.ReleasesPage); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    ErrorLog.Shared.Add("opening the releases page", ex);
                    Send("error", new { text = "Windows couldn't open your web browser. The releases page is on PitStop's GitHub page.", op = "ver.open" });
                }
                break;

            // ---------- after-game reports (made by the clock; the page only lists and deletes them) ----------
            case "gr.list":
                Send("gr.list", GameReportsView());
                break;
            case "gr.delete":
            {
                // one report by its id, or all of them; nothing else can be named
                string? id = m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
                if (Bool(m, "all")) GameReports.Delete(null);
                else if (id is { Length: > 0 }) GameReports.Delete(id);
                Send("gr.list", GameReportsView());
                break;
            }

            // ---------- drive space (Overview) ----------
            case "ov.drives":
                Send("ov.drives", new { drives = DrivesView() });
                break;

            // ---------- history ----------
            case "hi.load":
                Send("hi.list", new { items = HistoryView() });
                break;
            // ---------- what a removed app left behind (look first; only what the owner ticks, after a confirm box) ----------
            case "lf.find":
            {
                var id = m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
                Send("lf.list", new { id, scan = LeftoversView(_leftovers.Find(id)) });
                break;
            }
            case "lf.clean":
            {
                var id = m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
                var ids = Strings(m, "ids");
                OneAtATime(_changeGate, () =>
                {
                    // Leftovers looks again first and only touches what it still offers now: the page can't name any other path
                    var r = _leftovers.Clean(id, ids, _owner());
                    if (r.Moved > 0) _storage.Forget();
                    Send("lf.done", new { id, moved = r.Moved, size = Explain.Bytes(r.Bytes), startupOff = r.StartupChange is not null,
                        skipped = r.Skipped.Select(x => new { name = x.name, why = x.why }), scan = LeftoversView(r.Scan) });
                });
                break;
            }
            case "hi.undo":
            {
                var id = m.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() ?? "" : "";
                OneAtATime(_changeGate, () =>
                {
                    var (ok, note) = _history.Undo(id);
                    if (ok) _storage.Forget();
                    Send("hi.result", new { ok, note, items = HistoryView() });
                });
                break;
            }
            case "hi.undoAll":
            {
                _changeGate.Wait();
                List<(Change change, bool ok, string note)> results;
                try { results = _history.UndoAll(); } finally { Interlocked.Increment(ref _changes); _changeGate.Release(); }
                if (results.Any(r => r.ok)) _storage.Forget();
                int okCount = results.Count(r => r.ok);
                var notes = results.Where(r => !r.ok).Select(r => $"{r.change.Title}: {r.note}").ToList();
                Send("hi.result", new
                {
                    ok = notes.Count == 0,
                    note = results.Count == 0 ? "There was nothing to undo." : $"Put back {okCount} of {results.Count} changes." + (notes.Count > 0 ? " " + string.Join(" ", notes) : ""),
                    items = HistoryView(),
                });
                break;
            }

            // ---------- test report (shown first, copied only when the owner asks, never sent) ----------
            case "rp.load":
            {
                string web;
                try { web = CoreWebView2Environment.GetAvailableBrowserVersionString() ?? "not found"; } catch { web = "not found"; }
                var text = TestReport.ForThisPc(typeof(Bridge).Assembly.GetName().Version?.ToString(3) ?? "unknown", web, AppContext.BaseDirectory, ErrorLog.Shared);
                _shownReport = text;
                Send("rp.show", new { text });
                break;
            }
            case "rp.copy":
            {
                // the clipboard only works from the window's own thread, and another program can be holding it for a moment: try a few times
                bool ok = _shownReport is { } report && _onUi(() =>
                {
                    try { ToClipboard(report); return "ok"; }
                    catch (ExternalException ex) { ErrorLog.Shared.Add("copying the test report", ex); return null; }
                }) == "ok";
                Send("rp.copied", new { ok });
                break;
            }

            // ---------- settings ----------
            case "se.load":
                Send("se.state", SettingsView());
                break;
            case "se.save":
            {
                double Num(string n, double def, double min, double max) => m.TryGetProperty(n, out var v) && v.TryGetDouble(out var x) ? Math.Clamp(x, min, max) : def;
                var was = _getSettings();
                var now = _updateSettings(s => s with
                {
                    WarningsOn = Bool(m, "warningsOn", s.WarningsOn),
                    CpuLimit = Num("cpuLimit", s.CpuLimit, 10, 100),
                    MemoryLimit = Num("memoryLimit", s.MemoryLimit, 10, 95),
                    Minutes = Num("minutes", s.Minutes, 1, 60),
                    DownloadsAgeDays = (int)Num("downloadsAgeDays", s.DownloadsAgeDays, 7, 3650),
                    WeeklyCheckOn = Bool(m, "weeklyCheckOn", s.WeeklyCheckOn),
                    AfterGameReportOn = Bool(m, "afterGameOn", s.AfterGameReportOn),
                    BackAfterGameOn = Bool(m, "backAfterGameOn", s.BackAfterGameOn),
                    NewStartupNoteOn = Bool(m, "newStartupOn", s.NewStartupNoteOn),
                    VersionCheckOn = Bool(m, "versionCheckOn", s.VersionCheckOn),
                });
                // switched off: forget the newer version it found, so Settings doesn't show an old answer later
                if (was.VersionCheckOn && !now.VersionCheckOn) now = _updateSettings(s => s with { NewestVersion = null });
                // turned on again: start over quietly, so what was added while it was off doesn't arrive as one big note
                if (!was.NewStartupNoteOn && now.NewStartupNoteOn) StartupWatch.Forget();
                // only touch Windows' startup list when the switch really changed (a slider move must not rewrite it)
                if (m.TryGetProperty("startWithWindows", out var sw) && sw.ValueKind is JsonValueKind.True or JsonValueKind.False && sw.GetBoolean() != StartsWithWindows())
                    SetStartWithWindows(sw.GetBoolean());
                Send("se.state", SettingsView());
                break;
            }
        }
    }

    /// <summary>
    /// "Back to normal" without a click, after the last game closed (only when the owner switched that on). The same undo as the
    /// button, so it's in History too. Null when Game mode isn't on.
    /// </summary>
    public string? BackToNormalAfterGame()
    {
        string? said = null;
        OneAtATime(_changeGate, () =>
        {
            if (_game.Active() is not { } active) return;
            var (ok, note) = _history.Undo(active.Id);
            said = note;
            Send("gm.stopped", new { ok, note });
        });
        return said;
    }

    /// <summary>A new after-game report was kept (from the reading loop): bring the list on the page up to date.</summary>
    public void GameReportsChanged() => Send("gr.list", GameReportsView());

    /// <summary>Newest first. Every text is plain text; the page shows it as such.</summary>
    internal object GameReportsView() => new
    {
        on = _getSettings().AfterGameReportOn,
        reports = GameReports.Load().Select(r => new
        {
            r.Id, r.Game, r.Minutes, r.Answer, r.Headline, r.Explain, r.Numbers, r.Unsure,
            when = r.Started.ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture),
        }),
    };

    /// <summary>"What grew?" for the page. Folder names go only to the page on this PC, never to the error list or a report.</summary>
    static object GrowthView(GrowthResult g) => new
    {
        g.State,
        since = g.SinceUtc?.ToLocalTime().ToString("ddd d MMM, h:mm tt", CultureInfo.InvariantCulture),
        total = g.TotalChange is long t ? new { up = t > 0, same = Math.Abs(t) < StorageGrowth.Small, text = Explain.Bytes(Math.Abs(t)) } : null,
        small = g.SmallChanges,
        smallText = Explain.Bytes(StorageGrowth.Small),
        items = g.Items.Select(i => new { i.Path, i.Name, i.Kind, i.MovedFrom, now = Explain.Bytes(i.Now), before = Explain.Bytes(i.Before), change = Explain.Bytes(Math.Abs(i.Change)) }),
    };

    object SettingsView()
    {
        var s = _getSettings();
        return new
        {
            s.WarningsOn, s.CpuLimit, s.MemoryLimit, s.Minutes, s.DownloadsAgeDays, s.WeeklyCheckOn,
            afterGameOn = s.AfterGameReportOn,
            backAfterGameOn = s.BackAfterGameOn,
            newStartupOn = s.NewStartupNoteOn,
            versionCheckOn = s.VersionCheckOn,
            newestVersion = NewerThanMe(s),
            storageSaved = StorageGrowth.HasSaved,
            lastWeeklyCheck = s.LastWeeklyCheck?.ToString("ddd d MMM"),
            startWithWindows = StartsWithWindows(),
            dataFolder = AppSettings.Folder,
            version = MyVersion.ToString(),
        };
    }

    /// <summary>PitStop's own version (0.6.0).</summary>
    internal AppVersionNumber MyVersion { get; init; } = AppVersionNumber.From(typeof(Bridge).Assembly.GetName().Version);

    /// <summary>The newer version GitHub named, only while the switch is on and it really is newer than this PitStop.</summary>
    string? NewerThanMe(AppSettings s) =>
        s.VersionCheckOn && AppVersionNumber.TryParse(s.NewestVersion, out var v) && v > MyVersion ? v.ToString() : null;

    // ---------- new at startup ----------

    StartupList? _lastStartup;
    int _lastStartupAt;

    /// <summary>The full startup list as last shown, or null when something was changed after it was read (then it's read again).</summary>
    StartupList? LastStartup() => Volatile.Read(ref _lastStartupAt) == Volatile.Read(ref _changes) ? _lastStartup : null;
    /// <summary>Only inside OneAtATime(_changeGate): that counts one more change when it ends, and this list already holds it.</summary>
    void KeepStartup(StartupList full) { _lastStartup = full.ExtrasRead ? full : null; _lastStartupAt = Volatile.Read(ref _changes) + 1; }

    StartupList FullStartupList(bool remember = true, bool extras = true, (List<StartupItem> items, List<string> kindsRead)? classic = null)
    {
        if (ReadStartupAll is { } all) return all();
        if (ReadStartup is { } quick) { var (items, kinds) = quick(); return new(items, kinds, 0, false, true); }
        return _startup.ReadAll(remember: remember, extras: extras, classic: classic);
    }

    object StartupView(StartupList l) => new { items = l.Items, newIds = NewStartupIds(), reading = false, hidden = l.WindowsTasksHidden, slow = l.TimedOut, missing = !l.ExtrasRead };

    /// <summary>
    /// Reads the startup list and compares it with the known one. Opening the Startup screen counts as seeing what's new there,
    /// so a note waiting about those entries isn't shown afterwards. Only looks: nothing is switched off.
    /// </summary>
    StartupList LookAtStartupNow(bool seenOnScreen, (List<StartupItem> items, List<string> kindsRead)? classic = null)
    {
        var list = FullStartupList(classic: classic);
        if (!_getSettings().NewStartupNoteOn) return list;
        try
        {
            StartupWatch.Check(list.Items.Select(Startup.Seen), list.KindsRead);
            if (seenOnScreen) StartupWatch.MarkTold(StartupWatch.Untold().Select(u => u.Id));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Shared.Add("the new-at-startup list", ex); }
        return list;
    }

    /// <summary>
    /// The look by the clock (from MainForm's loop, off the window's thread). The entries the owner hasn't been told about yet,
    /// or null when the known list was busy (look again later). Never shows anything itself.
    /// </summary>
    /// <param name="withExtras">false: only the Run lists and Startup folders this time (tasks and Store apps are read less often by the clock).</param>
    public List<StartupSeen>? LookAtStartup(bool withExtras = true)
    {
        // remember: false, so a switch on the Startup screen is still checked against what the owner saw there
        var list = FullStartupList(remember: false, extras: withExtras);
        var check = StartupWatch.Check(list.Items.Select(Startup.Seen), list.KindsRead);
        return check.Busy ? null : StartupWatch.Untold();
    }

    string[] NewStartupIds() => _getSettings().NewStartupNoteOn ? [.. StartupWatch.NewIds()] : [];

    /// <summary>PitStop's own "start with Windows" entry never counts as new (its value, or anything that starts PitStop itself).</summary>
    static bool IsPitStopsOwn(StartupSeen s) =>
        (s.Kind == nameof(StartupSource.UserRun) && string.Equals(s.ValueName, "PitStop", StringComparison.OrdinalIgnoreCase))
        || (Environment.ProcessPath is { } me && s.Path is { } p && SamePath(p, me));

    static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    // ---------- PitStop's own "start with Windows" entry (by the clock) ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string OwnCommand => JustMeCopy.StartCommand(Environment.ProcessPath!);

    static bool StartsWithWindows()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue("PitStop") is not string) return false;
        using var a = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        return Startup.IsEnabled(a?.GetValue("PitStop") as byte[]);
    }

    internal static void SetStartWithWindows(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        using var a = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        if (on) { k.SetValue("PitStop", OwnCommand); a.DeleteValue("PitStop", false); }
        else { k.DeleteValue("PitStop", false); a.DeleteValue("PitStop", false); }
    }

    // ---------- admin helper ----------

    (bool ok, string? error) RunAsAdmin(List<RegWrite> writes) =>
        RunAdmin(AdminTask.ForStartup(writes), TimeSpan.FromMinutes(1),
            "You said no to admin rights, so apps for everyone on this PC were left as they were.");

    /// <summary>
    /// Runs PitStop once more with admin rights (Windows asks the owner first) for one of its two fixed jobs. The whole job is
    /// on the command line and the answer is the exit code, so no file is ever shared with the copy that has admin rights.
    /// </summary>
    (bool ok, string? error) RunAdmin((AdminExit result, string? code) job, TimeSpan timeout, string saidNo)
    {
        if (job.code is null) return (false, AdminTask.Explain((int)job.result)); // refused before Windows even asks
        if (ShellChanged()) return (false, "Something changed how Windows starts programs for your account, so PitStop didn't ask for admin rights. Nothing was changed.");
        try
        {
            using var p = StartAdmin(new ProcessStartInfo(Environment.ProcessPath!, $"{AdminTask.Flag} {job.code}") { UseShellExecute = true, Verb = "runas" });
            if (p is null || !p.WaitForExit(timeout)) return (false, "The admin step didn't finish in time.");
            return p.ExitCode == (int)AdminExit.Done ? (true, null) : (false, AdminTask.Explain(p.ExitCode));
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, saidNo); }
        catch (Exception ex) { ErrorLog.Shared.Add("the admin step", ex); return (false, "The admin step failed: " + ex.Message); }
    }

    // ---------- shared helpers for the bigger cleanup ----------

    /// <summary>Your own files: temp, Downloads, the folders you added, and big old files + duplicates on every drive. Low priority.</summary>
    public (List<CleanupItem> items, CleanupFolders folders) ScanOwnFiles(AppSettings s, int days, IProgress<(int pct, string text)>? progress, CancellationToken ct = default)
    {
        var folders = FoldersToScan(s);
        var old = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try { return (_cleanup.Scan(folders, days, progress: progress, ct: ct), folders); }
        finally { Thread.CurrentThread.Priority = old; }
    }

    static long SizeOf(string path) { try { return new FileInfo(path).Length; } catch { return -1; } }
    static DateTime WrittenUtc(string path) { try { return File.GetLastWriteTimeUtc(path); } catch { return DateTime.MinValue; } }

    static object[] SystemView()
    {
        var sizes = SystemCleanup.Measure().ToDictionary(x => x.Id);
        return SystemCleanup.Items.Select(i =>
        {
            var z = sizes[i.Id];
            return (object)new { i.Id, i.Name, i.What, i.Warning, z.Present, bytes = z.Bytes, z.Partial,
                size = z.Bytes is null ? "Windows works out the size when it cleans" : z.Bytes == 0 ? "Nothing to remove" : (z.Partial ? "at least " : "") + Explain.Bytes(z.Bytes.Value) };
        }).ToArray();
    }

    static long FreeSpaceAll() =>
        DriveInfo.GetDrives().Sum(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady ? d.AvailableFreeSpace : 0; } catch { return 0; } });

    static long FreeSpace() { try { return new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!).AvailableFreeSpace; } catch { return 0; } }

    static object[] DrivesView() =>
        DriveInfo.GetDrives().Where(d => { try { return d.DriveType == DriveType.Fixed && d.IsReady; } catch { return false; } })
            .Select(d => (object)new { name = d.Name.TrimEnd('\\'), label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Local disk" : d.VolumeLabel, total = d.TotalSize, free = d.AvailableFreeSpace,
                totalText = Explain.Bytes(d.TotalSize), freeText = Explain.Bytes(d.AvailableFreeSpace) }).ToArray();

    /// <summary>refusal = why PitStop won't uninstall it (null when it can); admin = Windows will ask for admin rights first.</summary>
    static object AppView(InstalledApp a)
    {
        var plan = InstalledApps.PlanFor(a);   // worked out once: it looks at the uninstaller file
        return new
        {
            a.Id, a.Name, a.Publisher, a.Version, installed = a.Installed?.ToString("d MMM yyyy"), bytes = a.Bytes, size = a.Bytes is long b ? Explain.Bytes(b) : null,
            a.PerUser, sideBySide = InstalledApps.IsSideBySide(a.Name) || InstalledApps.IsPitStop(a), a.Location,
            quiet = plan.Quiet, how = plan.How, refusal = plan.Refusal, admin = plan.Admin,
        };
    }

    /// <summary>The history as the page shows it. An uninstaller that was only opened may have finished since the last look, so that's checked first.</summary>
    IEnumerable<object?> HistoryView()
    {
        _apps.RefreshOpened();
        return _history.Items.Select(ChangeView);
    }

    static object? ChangeView(Change? c) => c is null ? null : new
    {
        c.Id, when = c.When.ToString("ddd d MMM, h:mm tt"), c.Kind, c.Title, c.Lines, state = c.State.ToString(), c.Label, c.Note, c.CanUndo,
        undoneAt = c.UndoneAt?.ToString("ddd d MMM, h:mm tt"), leftovers = Leftovers.CanLook(c),
    };

    static object LeftoversView(LeftoverScan s) => new
    {
        app = s.AppName, refusal = s.Refusal,
        items = s.Items.Select(i => new { i.Id, kind = i.Kind, name = i.Name, path = i.Path, size = i.Bytes is { } b ? (i.Partial ? "at least " : "") + Explain.Bytes(b) : "size unknown",
            why = i.Why, sure = i.Sure, mark = i.Mark, markNote = i.MarkNote, blocked = i.Blocked }),
        leftAlone = s.LeftAlone.Select(a => new { name = a.Name, path = a.Path, why = a.Why }),
    };

    sealed class ThrottledFiles(Action<(long files, string where)> send) : IProgress<(long files, string where)>
    {
        long _last;
        public void Report((long files, string where) v)
        {
            long now = Environment.TickCount64;
            if (now - _last > 150) { _last = now; send(v); }
        }
    }

    /// <summary>Sends at most ~8 progress updates a second, so the page isn't flooded.</summary>
    sealed class ThrottledProgress(Action<(int pct, string text)> send) : IProgress<(int pct, string text)>
    {
        long _last;
        public void Report((int pct, string text) v)
        {
            long now = Environment.TickCount64;
            if (v.pct >= 100 || now - _last > 120) { _last = now; send(v); }
        }
    }
}
