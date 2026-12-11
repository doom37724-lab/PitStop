using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Win32;
using PitStop.Core;

namespace PitStop.App;

/// <summary>
/// Carries the page's requests ("scan", "close these", "undo that") to PitStop's parts and posts answers back.
/// Every change goes through a part that records it in the History first. Slow work runs off the window thread.
/// </summary>
sealed class Bridge
{
    readonly History _history = new();
    readonly GameMode _game;
    readonly Startup _startup;
    readonly Cleanup _cleanup;
    readonly InstalledApps _apps;
    readonly SystemCleanupRecord _system;
    readonly Func<AppSettings> _getSettings;
    readonly Action<AppSettings> _setSettings;
    readonly Action<string> _post;
    readonly Func<nint> _owner;
    readonly Func<Func<string?>, string?> _onUi;
    List<string> _lastSuggested = [];
    readonly StorageMap _storage = new();
    CancellationTokenSource? _storageCts;

    public Bridge(Func<AppSettings> getSettings, Action<AppSettings> setSettings, Action<string> post, Func<nint> owner, Func<Func<string?>, string?> onUi)
    {
        _getSettings = getSettings; _setSettings = setSettings; _post = post; _owner = owner; _onUi = onUi;
        _game = new GameMode(_history);
        _startup = new Startup(_history, RunAsAdmin);
        _cleanup = new Cleanup(_history);
        _apps = new InstalledApps(_history);
        _system = new SystemCleanupRecord(_history);
        _history.Register(_game); _history.Register(_startup); _history.Register(_cleanup); _history.Register(_apps); _history.Register(_system);
    }

    void Send(string type, object payload)
    {
        var dict = JsonSerializer.SerializeToElement(payload, View.Json).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        dict["type"] = type;
        _post(JsonSerializer.Serialize(dict, View.Json));
    }

    public void Handle(string json)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(json).RootElement; } catch { return; }
        var type = m.TryGetProperty("type", out var t) ? t.GetString() : null;
        _ = Task.Run(() =>
        {
            try { Dispatch(type, m); }
            catch (Exception ex) { Send("error", new { text = "Something went wrong: " + ex.Message }); }
        });
    }

    static List<string> Strings(JsonElement m, string name) =>
        m.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s != "").ToList() : [];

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
                Send("gm.state", new { active = ChangeView(active), apps, force = s.GameModeForce });
                break;
            }
            case "gm.start":
            {
                var keys = Strings(m, "keys");
                bool force = m.TryGetProperty("force", out var f) && f.GetBoolean();
                var s = _getSettings();
                // remember the owner's picks for next time
                var ticked = s.GameModeTicked.Except(_lastSuggested, StringComparer.OrdinalIgnoreCase).Concat(keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var unticked = s.GameModeUnticked.Except(keys, StringComparer.OrdinalIgnoreCase)
                    .Concat(_lastSuggested.Except(keys, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                _setSettings(s with { GameModeTicked = ticked, GameModeUnticked = unticked, GameModeForce = force });
                var (change, outcomes) = _game.Start(keys, force);
                Send("gm.done", new { outcomes, active = ChangeView(_game.Active()), change = ChangeView(change) });
                break;
            }
            case "gm.stop":
            {
                var active = _game.Active();
                var (ok, note) = active is null ? (true, "Game mode wasn't on.") : _history.Undo(active.Id);
                Send("gm.stopped", new { ok, note });
                break;
            }

            // ---------- startup ----------
            case "st.load":
                Send("st.list", new { items = _startup.List() });
                break;
            case "st.set":
            {
                var ids = Strings(m, "ids");
                bool on = m.TryGetProperty("on", out var o) && o.GetBoolean();
                var (change, problems) = on ? _startup.TurnOn(ids) : _startup.TurnOff(ids);
                Send("st.done", new { change = ChangeView(change), problems, items = _startup.List() });
                break;
            }

            // ---------- cleanup ----------
            case "cl.scan":
            {
                var s = _getSettings();
                int days = m.TryGetProperty("days", out var d) && d.TryGetInt32(out var dd) ? dd : s.DownloadsAgeDays;
                if (days != s.DownloadsAgeDays) _setSettings(s = s with { DownloadsAgeDays = days });
                var progress = new ThrottledProgress(p => Send("cl.progress", new { pct = p.pct, text = p.text }));
                var (items, folders) = ScanOwnFiles(s, days, progress);
                Send("cl.list", new { items, folders = folders.DuplicateFolders, days, downloads = folders.Downloads, drives = folders.Drives });
                break;
            }
            case "cl.recycle":
            {
                var paths = Strings(m, "paths");
                var (change, moved, bytes, skipped) = _cleanup.Recycle(paths, _owner());
                Send("cl.done", new { change = ChangeView(change), moved, size = Explain.Bytes(bytes), skipped = skipped.Select(x => new { path = x.path, why = x.why }) });
                break;
            }
            case "cl.addFolder":
            {
                var picked = _onUi(() =>
                {
                    using var dlg = new FolderBrowserDialog { Description = "Pick a folder to look for duplicate files in", UseDescriptionForTitle = true };
                    return dlg.ShowDialog() == DialogResult.OK ? dlg.SelectedPath : null;
                });
                var s = _getSettings();
                var list = (s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : CleanupFolders.Default().DuplicateFolders.ToList()).ToList();
                if (picked is not null && !list.Contains(picked, StringComparer.OrdinalIgnoreCase)) list.Add(picked);
                _setSettings(s with { DuplicateFolders = list });
                Send("cl.folders", new { folders = list });
                break;
            }
            case "cl.removeFolder":
            {
                var s = _getSettings();
                var rm = m.TryGetProperty("folder", out var fo) ? fo.GetString() : null;
                var list = (s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : CleanupFolders.Default().DuplicateFolders.ToList())
                    .Where(x => !string.Equals(x, rm, StringComparison.OrdinalIgnoreCase)).ToList();
                _setSettings(s with { DuplicateFolders = list });
                Send("cl.folders", new { folders = list });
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
                var ids = Strings(m, "ids").Where(SystemCleanup.IsKnownId).ToList();
                if (ids.Count == 0) { Send("sy.done", new { ok = false, note = "Nothing was ticked.", items = SystemView() }); break; }
                long freeBefore = FreeSpace();
                var change = _system.Begin(ids);
                var (ok, error) = RunAdmin("--admin-clean", JsonSerializer.Serialize(ids), TimeSpan.FromMinutes(60),
                    "You said no to admin rights, so nothing was removed.");
                long freed = Math.Max(0, FreeSpace() - freeBefore);
                change = _system.Finish(change, ok, error, freed);
                Send("sy.done", new { ok, note = ok ? $"Done. Windows' cleaner finished{(freed > 0 ? $" and about {Explain.Bytes(freed)} is free again" : "")}." : error, change = ChangeView(change), items = SystemView() });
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
                var id = m.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                long freeBefore = FreeSpaceAll();
                var r = _apps.Remove(id);
                long freed = Math.Max(0, FreeSpaceAll() - freeBefore);
                if (r.Removed) _storage.Forget();
                Send("ap.done", new { ok = r.Ok, removed = r.Removed, id, note = r.Note + (r.Removed && freed > 0 ? $" About {Explain.Bytes(freed)} is free again." : ""), change = ChangeView(r.Change) });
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
                    var progress = new ThrottledFiles(v => Send("sx.progress", new { path, files = v.files, where = v.where }));
                    var level = _storage.Open(path, progress, cts.Token);
                    // folders that belong to exactly one installed app get an Uninstall button
                    var byFolder = _apps.List().Where(a => a.Location is not null && !InstalledApps.IsSideBySide(a.Name) && a.Name != "PitStop")
                        .GroupBy(a => a.Location!, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    object? AppFor(string p) => byFolder.TryGetValue(p.TrimEnd('\\'), out var a) ? new { a.Id, a.Name, a.Version, quiet = InstalledApps.PlanFor(a).Quiet, how = InstalledApps.PlanFor(a).How } : null;
                    Send("sx.level", new
                    {
                        level.Path, requested, level.Bytes, size = Explain.Bytes(level.Bytes), level.Files, level.Partial, app = AppFor(level.Path),
                        entries = level.Entries.Take(300).Select(e => new { e.Name, e.Path, folder = e.IsFolder, e.Bytes, size = Explain.Bytes(e.Bytes), e.Files, e.Partial, app = e.IsFolder ? AppFor(e.Path) : null }),
                        more = Math.Max(0, level.Entries.Count - 300),
                    });
                }
                catch (OperationCanceledException) { }
                finally { Thread.CurrentThread.Priority = old; }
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

            // ---------- drive space (Overview) ----------
            case "ov.drives":
                Send("ov.drives", new { drives = DrivesView() });
                break;

            // ---------- history ----------
            case "hi.load":
                Send("hi.list", new { items = _history.Items.Select(ChangeView) });
                break;
            case "hi.undo":
            {
                var id = m.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
                var (ok, note) = _history.Undo(id);
                Send("hi.result", new { ok, note, items = _history.Items.Select(ChangeView) });
                break;
            }
            case "hi.undoAll":
            {
                var results = _history.UndoAll();
                int okCount = results.Count(r => r.ok);
                var notes = results.Where(r => !r.ok).Select(r => $"{r.change.Title}: {r.note}").ToList();
                Send("hi.result", new
                {
                    ok = notes.Count == 0,
                    note = results.Count == 0 ? "There was nothing to undo." : $"Put back {okCount} of {results.Count} changes." + (notes.Count > 0 ? " " + string.Join(" ", notes) : ""),
                    items = _history.Items.Select(ChangeView),
                });
                break;
            }

            // ---------- settings ----------
            case "se.load":
                Send("se.state", SettingsView());
                break;
            case "se.save":
            {
                var s = _getSettings();
                double Num(string n, double def, double min, double max) => m.TryGetProperty(n, out var v) && v.TryGetDouble(out var x) ? Math.Clamp(x, min, max) : def;
                s = s with
                {
                    WarningsOn = m.TryGetProperty("warningsOn", out var w) ? w.GetBoolean() : s.WarningsOn,
                    CpuLimit = Num("cpuLimit", s.CpuLimit, 10, 100),
                    MemoryLimit = Num("memoryLimit", s.MemoryLimit, 10, 95),
                    Minutes = Num("minutes", s.Minutes, 1, 60),
                    DownloadsAgeDays = (int)Num("downloadsAgeDays", s.DownloadsAgeDays, 7, 3650),
                    WeeklyCheckOn = m.TryGetProperty("weeklyCheckOn", out var wc) ? wc.GetBoolean() : s.WeeklyCheckOn,
                };
                _setSettings(s);
                if (m.TryGetProperty("startWithWindows", out var sw)) SetStartWithWindows(sw.GetBoolean());
                Send("se.state", SettingsView());
                break;
            }
        }
    }

    object SettingsView()
    {
        var s = _getSettings();
        return new
        {
            s.WarningsOn, s.CpuLimit, s.MemoryLimit, s.Minutes, s.DownloadsAgeDays, s.WeeklyCheckOn,
            lastWeeklyCheck = s.LastWeeklyCheck?.ToString("ddd d MMM"),
            startWithWindows = StartsWithWindows(),
            dataFolder = AppSettings.Folder,
            version = typeof(Bridge).Assembly.GetName().Version?.ToString(3),
        };
    }

    // ---------- PitStop's own "start with Windows" entry (by the clock) ----------

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string OwnCommand => $"\"{Environment.ProcessPath}\" --clock";

    static bool StartsWithWindows()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        if (k?.GetValue("PitStop") is not string) return false;
        using var a = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        return Startup.IsEnabled(a?.GetValue("PitStop") as byte[]);
    }

    static void SetStartWithWindows(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        using var a = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        if (on) { k.SetValue("PitStop", OwnCommand); a.DeleteValue("PitStop", false); }
        else { k.DeleteValue("PitStop", false); a.DeleteValue("PitStop", false); }
    }

    // ---------- admin helper ----------

    static (bool ok, string? error) RunAsAdmin(List<RegWrite> writes) =>
        RunAdmin("--admin-write", JsonSerializer.Serialize(writes), TimeSpan.FromMinutes(1),
            "You said no to admin rights, so apps for everyone on this PC were left as they were.");

    /// <summary>
    /// Runs PitStop once more with admin rights (Windows asks the owner first) for one fixed kind of job:
    /// flipping all-users startup switches, or running Windows' own cleaner on the Windows leftovers that were ticked.
    /// </summary>
    static (bool ok, string? error) RunAdmin(string flag, string taskJson, TimeSpan timeout, string saidNo)
    {
        var file = Path.Combine(AppSettings.Folder, $"admin-task-{Guid.NewGuid():N}.json");
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(file, taskJson);
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{flag} \"{file}\"") { UseShellExecute = true, Verb = "runas" });
            if (p is null || !p.WaitForExit(timeout)) return (false, "The admin step didn't finish in time.");
            var result = file + ".result";
            return File.Exists(result) && File.ReadAllText(result) == "ok" ? (true, null) : (false, File.Exists(result) ? File.ReadAllText(result) : "The admin step didn't report back.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, saidNo); }
        catch (Exception ex) { return (false, "The admin step failed: " + ex.Message); }
        finally { try { File.Delete(file); File.Delete(file + ".result"); } catch { } }
    }

    // ---------- shared helpers for the bigger cleanup ----------

    /// <summary>Your own files: temp, Downloads, the folders you added, and big old files + duplicates on every drive. Low priority.</summary>
    public (List<CleanupItem> items, CleanupFolders folders) ScanOwnFiles(AppSettings s, int days, IProgress<(int pct, string text)>? progress)
    {
        var folders = CleanupFolders.Default(s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : null) with { Drives = CleanupFolders.FixedDrives() };
        var old = Thread.CurrentThread.Priority;
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        try { return (_cleanup.Scan(folders, days, progress: progress), folders); }
        finally { Thread.CurrentThread.Priority = old; }
    }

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

    static object AppView(InstalledApp a) => new
    {
        a.Id, a.Name, a.Publisher, a.Version, installed = a.Installed?.ToString("d MMM yyyy"), bytes = a.Bytes, size = a.Bytes is long b ? Explain.Bytes(b) : null,
        a.PerUser, sideBySide = InstalledApps.IsSideBySide(a.Name) || a.Name == "PitStop", a.Location,
        quiet = a.Uninstall is not null && InstalledApps.PlanFor(a).Quiet,
    };

    static object? ChangeView(Change? c) => c is null ? null : new
    {
        c.Id, when = c.When.ToString("ddd d MMM, h:mm tt"), c.Kind, c.Title, c.Lines, state = c.State.ToString(), c.Note, c.CanUndo,
        undoneAt = c.UndoneAt?.ToString("ddd d MMM, h:mm tt"),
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
