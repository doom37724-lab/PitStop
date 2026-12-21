using System.Globalization;
using System.Text.Json;

namespace PitStop.Core;

/// <summary>
/// The window in front, as far as the after-game report cares: which process owns it, and whether it covers its whole screen
/// (full-screen or borderless). ExePath is the program's file, which PitStop already asks Windows for to name apps.
/// </summary>
public sealed record ForegroundApp(int Pid, long CreateTime, string Name, string? ExePath, bool CoversScreen);

/// <summary>
/// One reading for the after-game report. Everything here is read anyway for the screens and the warnings by the clock, except
/// the graphics card numbers (read only while a game is in front) and the game's busiest part (one look at numbers that are
/// already in the same Windows answer). Null = Windows didn't give it.
/// </summary>
public sealed record GameTick(
    DateTime Utc,
    ForegroundApp? Foreground,
    IReadOnlyCollection<(int pid, long created)>? Running,
    double? Cpu,
    double? Gpu,
    double? MemPercent,
    double? VramPercent,
    double? BusiestThread,
    IReadOnlyList<AppUsage> Apps);

/// <summary>One after-game report, as kept on this PC and shown on the page. Every text in it is plain text.</summary>
public sealed record GameReport
{
    public string Id { get; init; } = "";
    public string Game { get; init; } = "";
    public DateTime Started { get; init; }
    public DateTime Ended { get; init; }
    public int Minutes { get; init; }
    /// <summary>processor, core, graphics, vram, memory, otherApp, nothing or cantTell.</summary>
    public string Answer { get; init; } = "cantTell";
    public string Headline { get; init; } = "";
    public string Explain { get; init; } = "";
    public List<string> Numbers { get; init; } = [];
    public List<string> Unsure { get; init; } = [];
}

/// <summary>
/// Follows games while they're played and, when one closes, works out what probably held it back. Pure logic on made-up or
/// real readings: it never looks inside a game, never draws over it and never changes anything. Only totals are kept in memory.
/// The limits are in docs/design.md ("The after-game report").
/// </summary>
public sealed class GameWatch
{
    // ---- the limits (also in docs/design.md) ----
    public static readonly TimeSpan MinPlayed = TimeSpan.FromMinutes(10);
    /// <summary>A reading further from the last one than this (the PC slept, or PitStop was stuck) isn't counted.</summary>
    public static readonly TimeSpan MaxStep = TimeSpan.FromSeconds(15);
    public const double CpuBusy = 90, GpuBusy = 95, GpuIdle = 60, MemFull = 90, VramFull = 95, CoreBusy = 90, OtherApp = 20;
    public const double ShareCpu = 0.40, ShareCore = 0.40, ShareGpu = 0.50, ShareMem = 0.25, ShareVram = 0.25, ShareOther = 0.25, KnownEnough = 0.50;
    /// <summary>A game being played always uses more of the graphics card than this. An average below it means Windows gave the wrong number, as it did for whole evenings of one real game.</summary>
    public const double GpuTooLow = 5;
    const int MaxSessions = 8, MaxOtherApps = 24;

    /// <summary>Programs that can cover the screen from a games folder but aren't games: browsers, players, calls, launchers, tools. Whole file names.</summary>
    static readonly HashSet<string> NotGameFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "iexplore", "vlc", "mpc-hc", "mpc-hc64", "mpc-be", "mpc-be64",
        "potplayer", "potplayermini", "potplayermini64", "wmplayer", "video.ui", "netflix", "zoom", "teams", "ms-teams", "discord", "skype", "slack",
        "webex", "obs32", "obs64", "streamlabs obs", "steam", "steamwebhelper", "epicgameslauncher", "galaxyclient", "battle.net", "ubisoftconnect",
        "upc", "eadesktop", "origin", "leagueclient", "leagueclientux", "riotclientservices", "riotclientux", "wallpaper32", "wallpaper64", "pitstop",
    };
    /// <summary>Parts of a file name that mean a helper, not the game.</summary>
    static readonly string[] NotGameParts = ["launcher", "crashreport", "crashhandler", "anticheat", "anti-cheat", "unins", "setup", "updater"];

    sealed class Metric
    {
        public double Known, Sum, High, Low, Peak;
        public void Add(double? v, double secs, double high, double low = -1)
        {
            if (v is not double x || double.IsNaN(x) || double.IsInfinity(x)) return;
            x = Math.Clamp(x, 0, 100);
            Known += secs; Sum += x * secs; Peak = Math.Max(Peak, x);
            if (x >= high) High += secs;
            if (x < low) Low += secs;
        }
        public double? Avg => Known > 0 ? Sum / Known : null;
    }

    sealed class Session(string name, DateTime started)
    {
        public readonly string Name = name;
        public readonly DateTime Started = started;
        public DateTime? Last;
        public double Played;
        public int Gaps;
        public readonly Metric Cpu = new(), Gpu = new(), Mem = new(), Vram = new(), Core = new();
        public readonly Dictionary<string, double> Others = new(StringComparer.OrdinalIgnoreCase);
    }

    readonly Dictionary<(int, long), Session> _sessions = [];
    readonly Func<DateTime, DateTime> _toLocal;

    public GameWatch(Func<DateTime, DateTime>? toLocal = null) => _toLocal = toLocal ?? (u => u.ToLocalTime());

    /// <summary>True while a game is being followed (so the graphics card is worth reading by the clock).</summary>
    public bool Following => _sessions.Count > 0;
    /// <summary>How many games closed at the last reading, however short they were played.</summary>
    public int JustClosed { get; private set; }
    (int, long)? _front;   // the game that was in front at the last reading

    /// <summary>A game: covers its whole screen, runs from a Steam library or a Games folder, and isn't a browser, player, call app or launcher.</summary>
    public static bool IsGame(ForegroundApp? f)
    {
        if (f is null || !f.CoversScreen || f.ExePath is not { Length: > 0 } path) return false;
        if (!Checkup.InGamesFolder(path)) return false;
        var file = Path.GetFileNameWithoutExtension(path.Replace('/', '\\').Split('\\')[^1]).ToLowerInvariant();
        var name = (f.Name ?? "").ToLowerInvariant();
        return !NotGameFiles.Contains(file) && !NotGameParts.Any(file.Contains) && !name.Contains("media player") && !name.Contains("web browser");
    }

    /// <summary>Take one reading. Returns the reports of games that closed since the last reading (usually none).</summary>
    public List<GameReport> Feed(GameTick t)
    {
        var done = new List<GameReport>();
        JustClosed = 0;
        // a game ends when its process is gone; alt-tab, a loading screen or a window in front don't end it
        if (t.Running is { } running)
        {
            var alive = running as ISet<(int, long)> ?? new HashSet<(int, long)>(running);
            foreach (var key in _sessions.Keys.Where(k => !alive.Contains(k)).ToList())
            {
                var s = _sessions[key];
                _sessions.Remove(key); JustClosed++;
                if (Judge(s) is { } r) done.Add(r);
            }
        }

        var f = t.Foreground;
        var frontBefore = _front;
        _front = null;
        if (!IsGame(f)) return done;
        var key2 = (f!.Pid, f.CreateTime);
        if (!_sessions.TryGetValue(key2, out var se))
        {
            if (_sessions.Count >= MaxSessions) return done;   // never grows without end
            se = new Session(Clean(f.Name), t.Utc);
            _sessions[key2] = se;
        }
        _front = key2;
        var step = se.Last is { } last ? t.Utc - last : TimeSpan.Zero;
        se.Last = t.Utc;
        if (frontBefore != key2)
        {
            // just came (back) to the front: the time before wasn't play, and the graphics card and busiest part weren't read for it
            if (step > TimeSpan.Zero) se.Gaps++;
            return done;
        }
        if (step <= TimeSpan.Zero) return done;
        if (step > MaxStep) { se.Gaps++; return done; }   // slept, alt-tabbed for a while, or a stuck reading: not counted

        double secs = step.TotalSeconds;
        se.Played += secs;
        se.Cpu.Add(t.Cpu, secs, CpuBusy);
        se.Gpu.Add(t.Gpu, secs, GpuBusy, GpuIdle);
        se.Mem.Add(t.MemPercent, secs, MemFull);
        se.Vram.Add(t.VramPercent, secs, VramFull);
        se.Core.Add(t.BusiestThread, secs, CoreBusy);

        foreach (var a in t.Apps)
        {
            if (string.Equals(a.Name, f.Name, StringComparison.OrdinalIgnoreCase) || IsPartOfShowingTheGame(a.Name)) continue;
            if (a.CpuPercent < OtherApp && (a.GpuDrawPercent ?? a.GpuPercent) < OtherApp) continue;   // recording or playing video uses a separate part of the card
            var n = Clean(a.Name);
            if (!se.Others.ContainsKey(n) && se.Others.Count >= MaxOtherApps) continue;
            se.Others[n] = se.Others.GetValueOrDefault(n) + secs;
        }
        return done;
    }

    /// <summary>Windows' own desktop drawing works to show the game; PitStop itself is tiny. Neither counts as another app.</summary>
    static bool IsPartOfShowingTheGame(string name) => name is "Windows (desktop drawing)" or "PitStop" or "System Idle Process";

    /// <summary>The names PitStop gives to Windows' own parts (see AppNames). Never suggest closing these.</summary>
    static bool IsWindows(string name) => name.StartsWith("Windows (", StringComparison.Ordinal) || name is "Windows services" or "Windows Explorer" or "Windows Security (antivirus)";

    /// <summary>Names come from the game's own file: cut to 64 letters, no line breaks or control characters.</summary>
    public static string Clean(string? s)
    {
        // no control characters, line breaks or hidden direction marks that could make a name read as something else
        var t = new string((s ?? "").Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate)).ToArray()).Trim();
        if (t.Length > 64) t = t[..64].TrimEnd() + "\u2026";
        return t.Length == 0 ? "A game" : t;
    }

    static string Mins(double secs)
    {
        var m = (int)Math.Round(secs / 60, MidpointRounding.AwayFromZero);
        return m <= 1 ? "about a minute" : $"{m.ToString(CultureInfo.InvariantCulture)} minutes";
    }
    static string Pct(double v) => Math.Round(v, MidpointRounding.AwayFromZero).ToString(CultureInfo.InvariantCulture) + "%";
    static string Share(double part, double whole) => whole <= 0 ? "" : Pct(100 * part / whole) + " of the time";

    /// <summary>What probably held the game back, with the numbers. Null when it wasn't played long enough for a report.</summary>
    GameReport? Judge(Session s)
    {
        if (s.Played < MinPlayed.TotalSeconds) return null;
        double p = s.Played;
        bool cpuKnown = s.Cpu.Known >= p * KnownEnough, gpuKnown = s.Gpu.Known >= p * KnownEnough, coreKnown = s.Core.Known >= p * KnownEnough;
        bool memKnown = s.Mem.Known >= p * KnownEnough, vramKnown = s.Vram.Known >= p * KnownEnough;
        // a game on screen with the graphics card at 1% doesn't add up: say so, instead of explaining a wrong number
        bool gpuOdd = gpuKnown && s.Gpu.Avg < GpuTooLow;
        if (gpuOdd) gpuKnown = false;
        bool gpuMaxed = gpuKnown && s.Gpu.High >= s.Gpu.Known * ShareGpu;

        var numbers = new List<string> { $"Played: {Mins(p)} with the game in front" };
        numbers.Add(cpuKnown ? $"Processor, whole: average {Pct(s.Cpu.Avg!.Value)}, at {Pct(CpuBusy)} or more {Share(s.Cpu.High, s.Cpu.Known)}" : "Processor: can't tell, Windows didn't give enough readings");
        numbers.Add(coreKnown ? $"Busiest part of the game: average {Pct(s.Core.Avg!.Value)} of one core, at {Pct(CoreBusy)} or more {Share(s.Core.High, s.Core.Known)}" : "Busiest part of the game: can't tell");
        numbers.Add(gpuKnown ? $"Graphics card: average {Pct(s.Gpu.Avg!.Value)}, at {Pct(GpuBusy)} or more {Share(s.Gpu.High, s.Gpu.Known)}"
            : gpuOdd ? $"Graphics card: can't tell, Windows said {Pct(s.Gpu.Avg!.Value)}, which is too low for a game being played" : "Graphics card: can't tell, Windows didn't give its numbers");
        numbers.Add(vramKnown ? $"Graphics memory: average {Pct(s.Vram.Avg!.Value)} full, highest {Pct(s.Vram.Peak)}" : "Graphics memory: can't tell");
        numbers.Add(memKnown ? $"Memory: average {Pct(s.Mem.Avg!.Value)} in use, highest {Pct(s.Mem.Peak)}{(s.Mem.High >= 60 ? $", nearly full for {Mins(s.Mem.High)}" : "")}" : "Memory: can't tell");
        var other = s.Others.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).FirstOrDefault();
        if (other.Key is not null) numbers.Add($"Busiest other app: {other.Key}, using {Pct(OtherApp)} or more of the processor or graphics card for {Mins(other.Value)}");

        var unsure = new List<string>();
        if (s.Gaps > 0) unsure.Add("Some time wasn't counted: the PC slept, the game was in the background, or PitStop missed readings.");

        string answer, head, why;
        if (!cpuKnown)
        {
            answer = "cantTell"; head = $"PitStop couldn't tell what held {s.Name} back.";
            why = "Windows didn't give enough processor readings while you played.";
        }
        else if (vramKnown && s.Vram.High >= s.Vram.Known * ShareVram)
        {
            answer = "vram"; head = $"Your graphics card's memory was full for {Mins(s.Vram.High)}.";
            why = "When it's full, the game has to swap pictures and textures in and out, which can cause stutters. Some games fill it on purpose, so this matters most if the game stuttered. Lowering texture quality in the game's settings usually helps most.";
        }
        else if (memKnown && s.Mem.High >= s.Mem.Known * ShareMem)
        {
            answer = "memory"; head = $"Your PC's memory was nearly full for {Mins(s.Mem.High)}.";
            why = "When memory runs out, Windows uses the disk instead, which is much slower and can cause stutters. Closing other apps before you play helps, and PitStop's Game mode can do that for you.";
        }
        else if (other.Key is not null && other.Value >= p * ShareOther)
        {
            answer = "otherApp"; head = $"{other.Key} was using a lot of your PC for {Mins(other.Value)} while you played.";
            why = IsWindows(other.Key)
                ? "This is part of Windows doing its own work, like updates or a virus scan. Leave it on: it usually finishes by itself. Waiting until it's done before you play can help."
                : "It took processor or graphics card time the game could have used. Closing it before you play, or PitStop's Game mode, frees that up.";
        }
        else if (coreKnown && s.Core.High >= s.Core.Known * ShareCore && !gpuMaxed && !(cpuKnown && s.Cpu.High >= s.Cpu.Known * ShareCpu))
        {
            answer = "core"; head = $"One part of {s.Name} kept one processor core maxed out for {Mins(s.Core.High)}, while the processor as a whole had room to spare.";
            why = "Many games do most of their work in one main part, so one core can hold them back even when the total looks low. That's how the game is made, not a fault on your PC. Settings that lower the processor's work, like view distance or crowd size, can help.";
            if (!gpuKnown) unsure.Add("PitStop couldn't see the graphics card, so it may have been busy too.");
        }
        else if (s.Cpu.High >= s.Cpu.Known * ShareCpu && !gpuMaxed)
        {
            answer = "processor";
            string gpuSays = !gpuKnown ? "" : s.Gpu.Low >= s.Gpu.Known * ShareGpu ? ", but your graphics card was mostly idle" : ", while your graphics card had room to spare";
            head = $"Your processor was maxed out for {Mins(s.Cpu.High)}{gpuSays}.";
            why = "When the processor is the limit, the graphics card waits for it. Closing background apps, and lowering settings that use the processor (like view distance or crowd size), can help.";
            if (!gpuKnown) unsure.Add("PitStop couldn't see the graphics card, so it may have been busy too.");
        }
        else if (gpuMaxed)
        {
            answer = "graphics"; head = $"Your graphics card was working flat out for {Mins(s.Gpu.High)}. That's normal, and usually good: the game used it fully.";
            why = "A busy graphics card means it, not the rest of the PC, set the frame rate. If you want more frames, lowering the resolution or graphics settings helps.";
        }
        else if (!gpuKnown)
        {
            answer = "cantTell"; head = $"PitStop couldn't tell what held {s.Name} back.";
            why = gpuOdd
                ? "The processor wasn't maxed out for long. Windows' number for the graphics card can't be right, so PitStop can't say if that was the limit."
                : "The processor wasn't maxed out, but Windows didn't give the graphics card's numbers, so PitStop can't say more.";
        }
        else
        {
            answer = "nothing"; head = "Nothing stood out: neither the processor nor the graphics card was maxed out for long.";
            why = s.Gpu.Low >= s.Gpu.Known * ShareGpu
                ? $"Your graphics card was mostly idle (average {Pct(s.Gpu.Avg!.Value)}). That often means the game is held to a frame limit or V-Sync, which is fine if it ran smoothly."
                : "The game had room on both the processor and the graphics card.";
        }
        if (answer is "nothing" or "graphics" or "processor" && !coreKnown)
            unsure.Add("PitStop couldn't see the game's busiest part, so it can't rule out one processor core holding it back.");
        if ((answer is "nothing" || answer is "cantTell" && cpuKnown) && coreKnown && s.Core.High > 0 && s.Core.High < s.Core.Known * ShareCore)
            unsure.Add($"One processor core was maxed out for {Mins(s.Core.High)} ({Share(s.Core.High, s.Core.Known)}), which is too little to call.");
        if (memKnown && s.Mem.High >= 60 && answer != "memory")
            unsure.Add($"Memory was nearly full for {Mins(s.Mem.High)}, up to {Pct(s.Mem.Peak)}. If the game stuttered now and then, that may be why: closing other apps first helps.");

        return new GameReport
        {
            Id = Guid.NewGuid().ToString("N"),
            Game = s.Name,
            Started = _toLocal(s.Started),
            Ended = _toLocal(s.Last ?? s.Started),
            Minutes = (int)Math.Round(p / 60, MidpointRounding.AwayFromZero),
            Answer = answer, Headline = head, Explain = why, Numbers = numbers, Unsure = unsure,
        };
    }
}

/// <summary>
/// The last 10 after-game reports, kept only on this PC in game-reports.json next to the settings. A damaged file is
/// treated as empty. Not part of the undo history: deleting a report is final, and the page asks first.
/// </summary>
public sealed class GameReports(string folder)
{
    public const int Keep = 10;
    static readonly object Lock = new();
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    string FilePath => Path.Combine(folder, "game-reports.json");

    sealed record FileShape(int Version, List<GameReport>? Reports);

    public List<GameReport> Load()
    {
        lock (Lock) return Read();
    }

    /// <param name="toWrite">True when the list will be written back: then a file that can't be opened right now is an error, not an empty list, so older reports aren't lost.</param>
    List<GameReport> Read(bool toWrite = false)
    {
        try
        {
            if (!File.Exists(FilePath)) return [];
            var info = new FileInfo(FilePath);
            if (info.Length > 1 << 20) return [];   // far bigger than 10 reports: not ours
            var f = JsonSerializer.Deserialize<FileShape>(File.ReadAllText(FilePath));
            return (f?.Reports ?? []).Where(Sane).Take(Keep).Select(Tidy).ToList();
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException || (!toWrite && e is (IOException or UnauthorizedAccessException)))
        {
            return [];
        }
    }

    static bool Sane(GameReport? r) => r is { Id.Length: > 0 and <= 64, Game: not null, Headline: not null, Explain: not null } && r.Id.All(char.IsAsciiLetterOrDigit);
    static readonly HashSet<string> Answers = ["processor", "core", "graphics", "vram", "memory", "otherApp", "nothing", "cantTell"];
    static string Cut(string? s, int n) => (s ?? "").Length <= n ? s ?? "" : s![..n];
    static GameReport Tidy(GameReport r) => r with
    {
        Game = GameWatch.Clean(r.Game),
        Answer = Answers.Contains(r.Answer ?? "") ? r.Answer! : "cantTell",
        Headline = Cut(r.Headline, 400), Explain = Cut(r.Explain, 800),
        Minutes = Math.Clamp(r.Minutes, 0, 100000),
        Numbers = (r.Numbers ?? []).Where(x => x is not null).Take(12).Select(x => Cut(x, 300)).ToList(),
        Unsure = (r.Unsure ?? []).Where(x => x is not null).Take(6).Select(x => Cut(x, 300)).ToList(),
    };

    void Write(List<GameReport> list)
    {
        Directory.CreateDirectory(folder);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new FileShape(1, list), Json));
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>Newest first; only the last 10 are kept.</summary>
    public void Add(GameReport r)
    {
        lock (Lock)
        {
            List<GameReport> list;
            for (int tries = 1; ; tries++)   // a backup or sync program may have the file open for a moment
            {
                try { list = Read(toWrite: true); break; }
                catch (Exception e) when (tries < 4 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(100); }
            }
            list.Insert(0, Tidy(r));
            Write(list.Take(Keep).ToList());
        }
    }

    /// <summary>Deletes one report, or all of them with null. Returns whether anything was removed.</summary>
    public bool Delete(string? id)
    {
        lock (Lock)
        {
            var list = Read();
            var keep = id is null ? [] : list.Where(r => r.Id != id).ToList();
            if (keep.Count == list.Count && !(id is null && File.Exists(FilePath))) return false;
            Write(keep);
            return keep.Count != list.Count;
        }
    }
}

/// <summary>
/// When to show the small note by the clock after a game. Only once no game is in front and nothing is full-screen, one note
/// for each batch of finished games (the latest, plus how many more), and nothing when the switch is off.
/// </summary>
public sealed class GameNotes
{
    GameReport? _latest;
    int _waiting;

    public void Add(GameReport r) { _latest = r; _waiting++; }
    public void Clear() { _latest = null; _waiting = 0; }

    /// <summary>The report to show a note for, and how many more are waiting; null when there's none or now isn't the time.</summary>
    public (GameReport report, int more)? Take(bool gameInFront, bool fullScreenBusy)
    {
        if (_latest is not { } r || gameInFront || fullScreenBusy) return null;
        var answer = (r, _waiting - 1);
        Clear();
        return answer;
    }
}

/// <summary>
/// "Back to normal" by itself, when the owner switched it on: some time after the last game closed, so a game that restarts
/// itself, or a quick second round, doesn't bring the background apps back in the middle.
/// </summary>
public sealed class BackAfterGame
{
    public static readonly TimeSpan Wait = TimeSpan.FromMinutes(2);
    DateTime? _closedAt;

    /// <summary>True once, when it's time to reopen what Game mode closed.</summary>
    public bool Now(DateTime utc, bool on, bool lastGameClosed, bool gameOpen)
    {
        if (!on || gameOpen) { _closedAt = null; return false; }
        if (lastGameClosed) _closedAt = utc;
        if (_closedAt is not { } at) return false;
        if (utc < at) { _closedAt = utc; return false; }   // the clock was set back
        if (utc - at < Wait) return false;
        _closedAt = null; return true;
    }
}

/// <summary>
/// Joins the readings PitStop takes anyway to the after-game report: works out the game in front from the window, asks for the
/// program's file only once per process (the same question PitStop asks to name apps), and says what to read next time
/// (the graphics card and the game's busiest part only while a game is in front).
/// </summary>
public sealed class GameFollower(Func<int, string?> pathOf, Func<DateTime, DateTime>? toLocal = null)
{
    GameWatch _watch = new(toLocal);
    (int pid, long created) _pathFor = (-1, -1);
    string? _path;
    bool _on = true;

    /// <summary>The switch in Settings. Off: nothing is followed or kept, and games being followed are forgotten.</summary>
    public bool Enabled
    {
        get => _on;
        set { if (_on && !value) { _watch = new(toLocal); GameInFront = default; } _on = value; }
    }

    /// <summary>The game in front after the last reading, or default when none: read its busiest part and the graphics card next time.</summary>
    public (int pid, long created) GameInFront { get; private set; }
    /// <summary>A game closed at the last reading and no other game is still open.</summary>
    public bool LastGameClosed { get; private set; }

    /// <summary>A game is open, in front or not.</summary>
    public bool GameOpen => _watch.Following;

    public List<GameReport> Feed(Snapshot s, (int pid, bool coversScreen)? front, DateTime utc, Func<ProcSample, string> nameOf)
    {
        LastGameClosed = false;
        if (!_on) return [];
        ForegroundApp? fg = null;
        if (front is { } f && s.Processes?.FirstOrDefault(p => p.Pid == f.pid) is { } proc)
        {
            var key = (proc.Pid, proc.CreateTime);
            string? path = null;
            if (f.coversScreen)
            {
                if (_pathFor != key) { _pathFor = key; _path = pathOf(proc.Pid); }
                path = _path;
            }
            fg = new ForegroundApp(proc.Pid, proc.CreateTime, nameOf(proc), path, f.coversScreen);
        }
        var running = s.Processes is { } list ? list.Select(p => (p.Pid, p.CreateTime)).ToHashSet() : null;
        // the busiest part is only measured for the game that was in front last time; a reading for any other process is dropped
        double? busiest = fg is not null && (fg.Pid, fg.CreateTime) == GameInFront ? s.BusiestThread : null;
        var done = _watch.Feed(new GameTick(utc, fg, running, s.CpuPercent, s.GpuDrawPercent ?? s.GpuPercent, s.MemPercent, s.VramPercent, busiest, s.Apps));
        LastGameClosed = _watch.JustClosed > 0 && !_watch.Following;
        GameInFront = GameWatch.IsGame(fg) ? (fg!.Pid, fg.CreateTime) : default;
        return done;
    }
}
