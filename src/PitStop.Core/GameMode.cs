using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>A running program as game mode sees it: one entry per program file, all its processes together.</summary>
public sealed record GameModeApp(
    string Key, string Name, string Category, string Why, long MemoryBytes, double CpuPercent,
    bool Ticked, string? Note, bool CanClose, string? CantReason);

/// <summary>What happened to one program when game mode started.</summary>
public sealed record GameModeOutcome(string Name, string Result, bool Closed);

/// <summary>What "Back to normal" needs to reopen one program.</summary>
public sealed record ReopenInfo(string Name, string Path, string Args);

/// <summary>
/// Game mode: suggests heavy background programs, closes only the ones the owner ticked (politely, like
/// clicking X; forcing only if the owner asked), and remembers how to reopen them ("Back to normal").
/// </summary>
public sealed class GameMode(History history) : IUndoer
{
    public const string ChangeKind = "game-mode";
    public string Kind => ChangeKind;
    internal Func<bool> RunningAsAdmin { get; init; } = () => Elevation.StartedAsAdmin;

    // Known background programs: category, ticked the first time?, and a plain note.
    static readonly Dictionary<string, (string cat, bool tick, string? note)> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = ("Browser", true, "Your tabs come back only if Chrome is set to continue where you left off."),
        ["msedge"] = ("Browser", true, "Your tabs come back only if Edge is set to restore them."),
        ["firefox"] = ("Browser", true, "Your tabs come back only if Firefox is set to restore them."),
        ["opera"] = ("Browser", true, "Your tabs come back only if Opera is set to restore them."),
        ["brave"] = ("Browser", true, null), ["vivaldi"] = ("Browser", true, null),
        ["epicgameslauncher"] = ("Game launcher", true, "Leave it open if your game is on Epic."),
        ["battle.net"] = ("Game launcher", true, "Leave it open if your game is on Battle.net."),
        ["eadesktop"] = ("Game launcher", true, "Leave it open if your game is from EA."),
        ["upc"] = ("Game launcher", true, "Leave it open if your game is from Ubisoft."),
        ["galaxyclient"] = ("Game launcher", true, null),
        ["steam"] = ("Game launcher", false, "Leave it open if your game is on Steam."),
        ["riotclientservices"] = ("Game launcher", false, "Needed for Riot games."),
        ["discord"] = ("Chat", false, "Leave it open if you use it for voice chat while playing."),
        ["slack"] = ("Chat", true, null), ["ms-teams"] = ("Chat", true, null), ["teams"] = ("Chat", true, null),
        ["zoom"] = ("Chat", true, null), ["whatsapp"] = ("Chat", true, null), ["telegram"] = ("Chat", true, null),
        ["onedrive"] = ("Cloud sync", true, "Syncing pauses until it reopens. Nothing is lost."),
        ["dropbox"] = ("Cloud sync", true, "Syncing pauses until it reopens. Nothing is lost."),
        ["googledrivefs"] = ("Cloud sync", true, "Syncing pauses until it reopens. Nothing is lost."),
        ["megasync"] = ("Cloud sync", true, null), ["icloudservices"] = ("Cloud sync", true, null),
        ["creative cloud"] = ("Updater", true, null), ["adobe desktop service"] = ("Updater", true, null),
        ["spotify"] = ("Music", true, "Leave it open if you play music while gaming."),
        ["icue"] = ("Lighting / RGB", true, "Your lights may go back to their default colour until it reopens."),
        ["lghub"] = ("Lighting / RGB", true, "Mouse/keyboard settings stay; lighting effects may pause."),
        ["razer synapse 3"] = ("Lighting / RGB", true, null), ["razercentral"] = ("Lighting / RGB", true, null),
        ["armourycrate"] = ("Lighting / RGB", true, null), ["signalrgb"] = ("Lighting / RGB", true, null),
        ["wallpaper32"] = ("Live wallpaper", true, null), ["wallpaper64"] = ("Live wallpaper", true, null),
        ["claude"] = ("Assistant", false, "This is Claude. Closing it stops any Claude chats that are running."),
    };

    // Never offered: parts of Windows, drivers, security, and the helpers other apps (and PitStop) rely on.
    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "pitstop", "explorer", "msedgewebview2", "dwm", "ctfmon", "textinputhost", "searchhost", "searchapp",
        "startmenuexperiencehost", "shellexperiencehost", "runtimebroker", "applicationframehost", "sihost",
        "taskhostw", "securityhealthsystray", "securityhealthservice", "msmpeng", "nissrv", "smartscreen",
        "audiodg", "rtkaudueservice64", "rtkauduservice64", "nvcontainer", "nvdisplay.container", "radeonsoftware",
        "amdrsserv", "atieclxx", "igfxem", "conhost", "windowsterminal", "openconsole", "powershell", "pwsh", "cmd",
    };

    /// <summary>Look at what's running right now (two quick readings 1 second apart for CPU). Changes nothing.</summary>
    public List<GameModeApp> Suggest(ISet<string> rememberedTicked, ISet<string> rememberedUnticked)
    {
        var groups = ReadGroups(TimeSpan.FromSeconds(1));
        var list = new List<GameModeApp>();
        foreach (var g in groups)
        {
            bool known = Known.TryGetValue(g.Key, out var k);
            bool heavy = g.Memory >= 500L * 1024 * 1024 || g.Cpu >= 3;
            if (!known && !(heavy && HasWindow(g.Pids))) continue;

            string why = Explain.Bytes(g.Memory) + " of memory" + (g.Cpu >= 1 ? $", {Math.Round(g.Cpu)}% CPU" : "");
            // The owner's own ticks are remembered for every app. Without one, only apps PitStop knows can come pre-ticked.
            bool tick = rememberedTicked.Contains(g.Key) || (!rememberedUnticked.Contains(g.Key) && known && k.tick);
            string? cant = g.Elevated ? "It runs as administrator, so PitStop can't close it." : null;
            list.Add(new GameModeApp(g.Key, g.Name, known ? k.cat : "Using a lot right now", why, g.Memory, g.Cpu,
                tick && cant is null, known ? k.note : "PitStop doesn't know this app. Only tick it if you know you won't need it.", cant is null, cant));
        }
        return list.OrderBy(a => a.Category == "Using a lot right now").ThenByDescending(a => a.MemoryBytes).ToList();
    }

    /// <summary>Close the picked programs. Recorded in the history first, so "Back to normal" always works.</summary>
    public (Change change, List<GameModeOutcome> outcomes) Start(IReadOnlyCollection<string> keys, bool forceIfNeeded, TimeSpan? politeWait = null)
    {
        var picked = ReadGroups(TimeSpan.Zero).Where(g => keys.Contains(g.Key, StringComparer.OrdinalIgnoreCase) && !g.Elevated).ToList();
        var plan = picked.Select(g => new ReopenInfo(g.Name, g.Path, g.Args)).ToList();
        var change = history.Begin(ChangeKind, $"Game mode: closed {Plural(picked.Count, "app")}", picked.Select(g => g.Name), plan);

        foreach (var g in picked) ProcessControl.AskToClose(g.Pids);
        WaitUntilGone(picked, politeWait ?? TimeSpan.FromSeconds(10));

        var outcomes = new List<GameModeOutcome>();
        var closed = new List<ReopenInfo>();
        foreach (var g in picked)
        {
            bool alive = ProcessControl.AnyAlive(g.Pids, g.CreateTimes);
            if (alive && forceIfNeeded)
            {
                ProcessControl.Kill(g.Pids, g.CreateTimes);
                Thread.Sleep(1500);
                alive = ProcessControl.AnyAlive(g.Pids, g.CreateTimes);
                outcomes.Add(new(g.Name, alive ? "Wouldn't close, even when forced." : "Closed (had to force it).", !alive));
            }
            else
                outcomes.Add(new(g.Name, alive ? "Didn't close. It may have hidden itself by the clock instead. Tick \"force\" to close it fully." : "Closed.", !alive));
            if (!alive) closed.Add(new ReopenInfo(g.Name, g.Path, g.Args));
        }

        var state = closed.Count == picked.Count ? ChangeState.Done : closed.Count == 0 ? ChangeState.Failed : ChangeState.PartlyDone;
        change = history.Finish(change.Id, state, $"Closed {closed.Count} of {picked.Count}.", closed);
        return (change, outcomes);
    }

    /// <summary>The game mode that's on right now (closed apps not reopened yet), if any.</summary>
    public Change? Active() => history.Items.FirstOrDefault(c => c.Kind == ChangeKind && c.CanUndo && c.State != ChangeState.Failed);

    /// <summary>"Back to normal": reopen what game mode closed (skipping anything already open again).</summary>
    public (bool ok, string note) Undo(Change c)
    {
        // whatever PitStop starts gets its rights, and any program can edit the list of what to start
        if (RunningAsAdmin()) return (false, "PitStop is running as admin right now, and the apps it reopens shouldn't get those rights. Close PitStop, open it normally, and try again.");
        var apps = History.Read<List<ReopenInfo>>(c);
        var running = new HashSet<string>(ReadGroups(TimeSpan.Zero).Select(g => g.Path), StringComparer.OrdinalIgnoreCase);
        var opened = new List<string>(); var already = new List<string>(); var missing = new List<string>();
        foreach (var a in apps)
        {
            if (running.Contains(a.Path)) { already.Add(a.Name); continue; }
            try { if (ProcessControl.Start(a.Path, a.Args)) opened.Add(a.Name); else missing.Add(a.Name); }
            catch { missing.Add(a.Name); }
        }
        var parts = new List<string>();
        if (opened.Count > 0) parts.Add("Reopened " + string.Join(", ", opened) + ".");
        if (already.Count > 0) parts.Add(string.Join(", ", already) + (already.Count == 1 ? " was" : " were") + " already open.");
        if (missing.Count > 0) parts.Add("Couldn't reopen " + string.Join(", ", missing) + " (it may have been uninstalled or moved).");
        if (parts.Count == 0) parts.Add("Nothing needed reopening.");
        return (missing.Count == 0, string.Join(" ", parts));
    }

    // ---------- reading what's running ----------

    sealed record Group(string Key, string Name, string Path, string Args, List<int> Pids, Dictionary<int, long> CreateTimes, long Memory, double Cpu, bool Elevated);

    static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    static List<Group> ReadGroups(TimeSpan cpuWindow)
    {
        var first = ProcessReader.ReadAll();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (cpuWindow > TimeSpan.Zero) Thread.Sleep(cpuWindow);
        var procs = cpuWindow > TimeSpan.Zero ? ProcessReader.ReadAll() : first;
        long elapsed = (long)((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * (1e7 / System.Diagnostics.Stopwatch.Frequency));

        var user = procs.Where(p => p.SessionId != 0).ToList();
        string KeyOf(ProcSample p) => System.IO.Path.GetFileNameWithoutExtension(p.ExeName).ToLowerInvariant();
        var usage = cpuWindow > TimeSpan.Zero
            ? Aggregate.ByApp(first, user, elapsed, Environment.ProcessorCount, new Dictionary<int, double>(), KeyOf).ToDictionary(a => a.Name, a => a.CpuPercent)
            : new Dictionary<string, double>();
        var names = new AppNames();

        var groups = new List<Group>();
        foreach (var byKey in user.GroupBy(KeyOf))
        {
            if (Never.Contains(byKey.Key)) continue;
            var members = byKey.ToList();
            var pidSet = members.Select(m => m.Pid).ToHashSet();
            // the "main" process: the oldest one not started by another copy of the same program
            var root = members.Where(m => !pidSet.Contains(m.ParentPid)).OrderBy(m => m.CreateTime).FirstOrDefault() ?? members[0];
            var path = AppNames.PathOf(root.Pid);
            if (path is null || path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) continue; // part of Windows, or hidden from us
            groups.Add(new Group(byKey.Key, names.NameOf(root), path, ProcessControl.ArgsOnly(ProcessControl.CommandLineOf(root.Pid)),
                members.Select(m => m.Pid).ToList(), members.ToDictionary(m => m.Pid, m => m.CreateTime),
                members.Sum(m => m.PrivateWorkingSet), usage.GetValueOrDefault(byKey.Key), ProcessControl.IsElevatedOrHidden(root.Pid)));
        }
        return groups;
    }

    static bool HasWindow(List<int> pids) => ProcessControl.HasVisibleWindow(pids);

    static void WaitUntilGone(List<Group> groups, TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until && groups.Any(g => ProcessControl.AnyAlive(g.Pids, g.CreateTimes))) Thread.Sleep(250);
    }

    static string Plural(int n, string word) => n == 1 ? $"1 {word}" : $"{n} {word}s";
}
