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
    readonly Func<AppSettings> _getSettings;
    readonly Action<AppSettings> _setSettings;
    readonly Action<string> _post;
    readonly Func<nint> _owner;
    readonly Func<Func<string?>, string?> _onUi;
    List<string> _lastSuggested = [];

    public Bridge(Func<AppSettings> getSettings, Action<AppSettings> setSettings, Action<string> post, Func<nint> owner, Func<Func<string?>, string?> onUi)
    {
        _getSettings = getSettings; _setSettings = setSettings; _post = post; _owner = owner; _onUi = onUi;
        _game = new GameMode(_history);
        _startup = new Startup(_history, RunAsAdmin);
        _cleanup = new Cleanup(_history);
        _history.Register(_game); _history.Register(_startup); _history.Register(_cleanup);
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
                var folders = CleanupFolders.Default(s.DuplicateFolders.Count > 0 ? s.DuplicateFolders : null);
                var progress = new ThrottledProgress(p => Send("cl.progress", new { pct = p.pct, text = p.text }));
                var items = _cleanup.Scan(folders, days, progress: progress);
                Send("cl.list", new { items, folders = folders.DuplicateFolders, days, downloads = folders.Downloads });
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
            s.WarningsOn, s.CpuLimit, s.MemoryLimit, s.Minutes, s.DownloadsAgeDays,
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

    /// <summary>Runs PitStop once more with admin rights (Windows asks the owner) just to flip all-users startup switches.</summary>
    static (bool ok, string? error) RunAsAdmin(List<RegWrite> writes)
    {
        var file = Path.Combine(AppSettings.Folder, $"admin-task-{Guid.NewGuid():N}.json");
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(file, JsonSerializer.Serialize(writes));
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"--admin-write \"{file}\"") { UseShellExecute = true, Verb = "runas" });
            if (p is null || !p.WaitForExit(60_000)) return (false, "The admin step didn't finish.");
            var result = file + ".result";
            return File.Exists(result) && File.ReadAllText(result) == "ok" ? (true, null) : (false, File.Exists(result) ? File.ReadAllText(result) : "The admin step didn't report back.");
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { return (false, "You said no to admin rights, so apps for everyone on this PC were left as they were."); }
        catch (Exception ex) { return (false, "The admin step failed: " + ex.Message); }
        finally { try { File.Delete(file); File.Delete(file + ".result"); } catch { } }
    }

    static object? ChangeView(Change? c) => c is null ? null : new
    {
        c.Id, when = c.When.ToString("ddd d MMM, h:mm tt"), c.Kind, c.Title, c.Lines, state = c.State.ToString(), c.Note, c.CanUndo,
        undoneAt = c.UndoneAt?.ToString("ddd d MMM, h:mm tt"),
    };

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
