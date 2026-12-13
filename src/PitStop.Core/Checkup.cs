using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace PitStop.Core;

// ---------- what Windows told PitStop (the "reading" half). Null always means "Windows didn't say". ----------

/// <summary>One screen. CurrentHz is the rate it runs at now; BestHz the highest rate Windows offers at the resolution in use now.</summary>
public sealed record MonitorReading(string? Name, bool BuiltIn, int Width, int Height, double? CurrentHz, double? BestHz);

/// <summary>One memory stick (or soldered memory), as the PC's firmware table describes it. Speeds are in MT/s.</summary>
public sealed record MemoryModule(string? Slot, int? RatedMTs, int? ConfiguredMTs)
{
    /// <summary>DDR4's official speeds stop at 3200: anything faster means a setting like XMP is on.</summary>
    public bool Ddr4 { get; init; }
}

/// <summary>One drive letter: its size and free space. System = Windows is on it.</summary>
public sealed record DriveSpace(string Name, string? Label, long Total, long Free, bool System);

/// <summary>How a disk is connected, as Windows reports it (the values are Windows' own STORAGE_BUS_TYPE numbers).</summary>
public enum StorageBus { Unknown = 0, Scsi = 1, Atapi = 2, Ata = 3, Ieee1394 = 4, Ssa = 5, Fibre = 6, Usb = 7, Raid = 8, IScsi = 9, Sas = 10, Sata = 11,
    Sd = 12, Mmc = 13, Virtual = 14, FileBackedVirtual = 15, Spaces = 16, Nvme = 17, Scm = 18, Ufs = 19 }

/// <summary>
/// One physical disk. Letters = the drive letters that are (partly) on it. Resting = the disk was powered down when PitStop looked
/// (PitStop then asks it nothing more, so it isn't woken). SeekPenalty true = Windows says it's a spinning hard disk, false = an SSD.
/// PredictFailure = the disk's own warning that it may fail; HealthNote = why that wasn't read.
/// </summary>
public sealed record DiskReading(int Number, string? Model, IReadOnlyList<string> Letters, StorageBus Bus, bool Removable, bool? Resting, bool? SeekPenalty,
    bool? PredictFailure, string? HealthNote = null);

/// <summary>
/// One disk in Windows' own storage list (MSFT_PhysicalDisk in root\Microsoft\Windows\Storage), which normal programs can read.
/// DeviceId is the disk's number for a disk that isn't in a drive pool. Health: 0 healthy, 1 warning, 2 unhealthy, 5 unknown.
/// MediaType: 3 hard disk, 4 SSD, 5 SCM, 0 not said. Null = Windows didn't give that value.
/// </summary>
public sealed record StorageListDisk(string? DeviceId, int? Health, int? MediaType);

public enum PowerPlan { Unknown, PowerSaver, Balanced, HighPerformance, Ultimate, Custom }
/// <summary>The power mode slider (Windows 10 laptops, Windows 11). None = Balanced, nothing on top of the plan.</summary>
public enum PowerMode { Unknown, None, BestEfficiency, BetterPerformance, BestPerformance }

public sealed record PowerReading(bool? OnBattery, bool? HasBattery, bool? BatterySaver, PowerPlan Plan, string? PlanName, PowerMode Mode)
{
    /// <summary>The highest processor speed the plan in use allows when plugged in, in percent. Null = Windows didn't say.</summary>
    public int? MaxProcessor { get; init; }
}

/// <summary>Uptime = time since Windows last fully started (time asleep counts too). FastStartup = "Shut down" only half shuts down.</summary>
public sealed record RestartReading(TimeSpan? Uptime, bool? FastStartup);

/// <summary>Reads the PC. The Windows version is Native.CheckupReader; the tests use made-up PCs.</summary>
public interface ICheckupReader
{
    IReadOnlyList<MonitorReading>? Monitors();
    IReadOnlyList<MemoryModule>? Memory();
    IReadOnlyList<DriveSpace>? Drives();
    IReadOnlyList<DiskReading>? Disks();
    PowerReading? Power();
    RestartReading? Restart();
    /// <summary>
    /// Windows' storage list, asked only about these disk numbers (the SSDs). Only asked when no disk that could be a hard disk
    /// is resting (see Checkup.WhyNotAskStorageList). Null when Windows didn't answer.
    /// </summary>
    IReadOnlyList<StorageListDisk>? StorageList(IReadOnlyList<int> diskNumbers) => null;
}

// ---------- what PitStop makes of it (the "judging" half). Pure: no Windows calls, so made-up PCs can test every answer. ----------

public enum Verdict { Good, WorthALook, CantTell }

/// <summary>
/// One result on the Checkup screen, in plain words: what was found, why it matters, what the owner can do.
/// Settings = the label of the Windows settings page PitStop can open for it (from Checkup's own fixed list), or null.
/// Screens = PitStop's own screens that help ("storage", "cleanup").
/// </summary>
public sealed record CheckResult(string Id, string Title, Verdict Verdict, string Found, string Why, string WhatToDo)
{
    public IReadOnlyList<string> Details { get; init; } = [];
    public string? Settings { get; init; }
    public IReadOnlyList<string> Screens { get; init; } = [];
}

/// <summary>
/// The PC checkup: looks only, changes nothing, never asks for admin rights, never wakes a resting drive.
/// Every answer is Good, Worth a look or Can't tell. There's no score and no alarm.
/// </summary>
public static class Checkup
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const long GB = 1L << 30;

    /// <summary>How long one check may take before PitStop stops waiting for it.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(8);

    /// <summary>The checks, in the order they're shown.</summary>
    public static readonly IReadOnlyList<(string Id, string Title)> Checks =
    [
        ("refresh", "Screen refresh rate"), ("memory", "Memory speed"), ("games", "Games on a hard disk"), ("space", "Drive space"),
        ("health", "Drive health"), ("power", "Power saving"), ("restart", "Last restart"),
    ];
    static string TitleOf(string id) => Checks.First(c => c.Id == id).Title;

    /// <summary>
    /// The only Windows pages the Checkup screen can open. The page sends the name of a check, never an address:
    /// a name that isn't here opens nothing.
    /// </summary>
    static readonly Dictionary<string, (string Label, string Uri)> Pages = new(StringComparer.Ordinal)
    {
        ["refresh"] = ("Open display settings", "ms-settings:display-advanced"),
        ["power"] = ("Open power settings", "ms-settings:powersleep"),
        ["health"] = ("Open backup settings", "ms-settings:backup"),
    };
    public static string? SettingsPageFor(string? check) => check is not null && Pages.TryGetValue(check, out var p) ? p.Uri : null;
    static string? Label(string id) => Pages.TryGetValue(id, out var p) ? p.Label : null;

    /// <summary>
    /// Runs every check at once, away from the window. Each reading of the PC runs on a background thread of its own,
    /// and all of them together have until the time limit: one that hasn't answered by then is "Can't tell", so one slow
    /// answer from Windows can't hold up the rest. A reading that throws is "Can't tell" too.
    /// A reading still stuck from an earlier run isn't started again (that would only pile up stuck threads, and ask a struggling
    /// drive again): that check stays "Can't tell" until Windows answers.
    /// </summary>
    public static IReadOnlyList<CheckResult> Run(ICheckupReader reader, Func<IEnumerable<InstalledApp>?> apps, TimeSpan limit, Action<string, Exception>? log = null)
    {
        Dictionary<string, Task> stuck;
        lock (Stuck) stuck = Stuck.GetOrCreateValue(reader);
        var reused = new HashSet<Task>();
        Task<T> Read<T>(string key, Func<T> read)
        {
            lock (stuck)
            {
                if (stuck.TryGetValue(key, out var old) && !old.IsCompleted) { reused.Add(old); return (Task<T>)old; }
                // normal priority: at a lower one, a game using the whole processor kept these small readings waiting past the limit
                var t = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                stuck[key] = t;
                return t;
            }
        }
        var monitors = Read("monitors", reader.Monitors); var memory = Read("memory", reader.Memory); var drives = Read("drives", reader.Drives);
        var disks = Read("disks", reader.Disks); var power = Read("power", reader.Power); var restart = Read("restart", reader.Restart);
        var appList = Read("apps", () => { var a = apps(); return a?.ToList(); });
        // Windows' storage list is asked only after the disks were read, and only when that can't wake a resting hard disk
        var storage = Read("storage", () =>
        {
            var why = WhyNotAskStorageList(disks.Result);   // waits for the disks; fails with them
            return why is null ? (reader.StorageList(disks.Result!.Where(IsSsd).Select(d => d.Number).ToList()), (string?)null)
                : ((IReadOnlyList<StorageListDisk>?)null, why);
        });
        Task[] all = [monitors, memory, drives, disks, power, restart, appList, storage];
        try { Task.WaitAll(all, limit); } catch (AggregateException) { }

        // the power reading only adds a note to the screen and memory checks: they go on without it if it isn't there
        PowerReading? note = power.IsCompletedSuccessfully ? power.Result : null;
        var jobs = new (string id, Task[] needs, Func<CheckResult> judge)[]
        {
            ("refresh", [monitors], () => Refresh(monitors.Result, note)),
            ("memory", [memory], () => Memory(memory.Result, note?.HasBattery)),
            ("games", [appList, disks], () => Games(Games(appList.Result), disks.Result)),
            ("space", [drives], () => Space(drives.Result)),
            ("health", [disks], () => Health(disks.Result, StorageAnswer(storage, reused.Contains(storage), log))),
            ("power", [power], () => Power(power.Result)),
            ("restart", [restart], () => Restart(restart.Result)),
        };
        var results = new List<CheckResult>();
        foreach (var (id, needs, judge) in jobs)
        {
            if (needs.FirstOrDefault(t => t.IsFaulted || t.IsCanceled) is { } failed)
            {
                if (failed.Exception?.InnerException is { } ex) log?.Invoke("the checkup: " + id, ex);
                results.Add(Failed(id));
            }
            else if (!needs.All(t => t.IsCompleted)) results.Add(TooSlow(id, needs.Any(t => !t.IsCompleted && reused.Contains(t))));
            else
            {
                try { results.Add(judge()); }
                catch (Exception ex) { log?.Invoke("the checkup: " + id, ex); results.Add(Failed(id)); }
            }
        }
        return results;
    }

    /// <summary>What Windows' storage list said, or why it said nothing. It only adds to the drive health check, so its own trouble never fails that check.</summary>
    static (IReadOnlyList<StorageListDisk>? list, string? note) StorageAnswer(Task<(IReadOnlyList<StorageListDisk>?, string?)> t, bool fromBefore, Action<string, Exception>? log)
    {
        if (t.IsCompletedSuccessfully) return t.Result.Item1 is null && t.Result.Item2 is null ? (null, "Windows' storage list didn't answer") : t.Result;
        if (!t.IsCompleted) return (null, fromBefore ? "Windows' storage list still hadn't answered from an earlier check" : "Windows' storage list took too long to answer");
        if (t.Exception?.InnerException is { } ex && ex is not AggregateException) log?.Invoke("the checkup: storage list", ex);
        return (null, "Windows' storage list gave an error");
    }

    /// <summary>Readings that were still running when an earlier checkup stopped waiting, by reader.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ICheckupReader, Dictionary<string, Task>> Stuck = new();

    static CheckResult TooSlow(string id, bool fromBefore) => new(id, TitleOf(id), Verdict.CantTell,
        fromBefore ? "Windows still hasn't answered from an earlier check, so PitStop didn't ask again." : "Windows took too long to answer, so PitStop stopped waiting.",
        "PitStop gives each check a few seconds, so one slow answer can't freeze it.", "Press Check again later to try once more.");
    static CheckResult Failed(string id) => new(id, TitleOf(id), Verdict.CantTell, "Windows gave an error when PitStop asked.",
        "PitStop doesn't guess when Windows can't answer.", "Press Check again to try once more.");

    // ---------- 1. screens below their best refresh rate ----------

    static bool SaneHz(double? hz) => hz is > 1 and <= 1000 && double.IsFinite(hz.Value);
    static string Hz(double hz) => Math.Round(hz, MidpointRounding.AwayFromZero).ToString(Inv) + " Hz";

    /// <summary>59 and 60 Hz (and 143.9 and 144) are the same thing: only a real gap counts as lower.</summary>
    public static bool BelowBest(double current, double best) => best - current >= 2 && current < best * 0.97;

    public static CheckResult Refresh(IReadOnlyList<MonitorReading>? monitors, PowerReading? power)
    {
        const string id = "refresh";
        const string why = "A higher refresh rate makes everything that moves (the mouse, scrolling, games) look smoother. Windows sometimes picks a lower rate after a new cable, driver or screen.";
        if (monitors is null)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't say which screens are connected.", why, "You can see the rate yourself in Settings: Display, then Advanced display.") { Settings = Label(id) };
        if (monitors.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop didn't find a screen to look at. This happens over Remote Desktop and on some virtual machines.", why, "Nothing to do.");

        var items = new List<(Verdict v, string name, string line)>();
        int n = 0;
        foreach (var m in monitors)
        {
            n++;
            var name = string.IsNullOrWhiteSpace(m.Name) ? (m.BuiltIn ? "Built-in screen" : $"Screen {n}") : m.Name.Trim();
            if (!SaneHz(m.CurrentHz) || !SaneHz(m.BestHz) || m.Width <= 0 || m.Height <= 0)
            {
                items.Add((Verdict.CantTell, name, $"{name}: Windows didn't give a clear refresh rate."));
                continue;
            }
            double cur = m.CurrentHz!.Value, best = Math.Max(m.BestHz!.Value, cur);
            var res = $"{m.Width}×{m.Height}";
            if (!BelowBest(cur, best)) items.Add((Verdict.Good, name, $"{name}: {Hz(cur)}, the highest it offers at {res}."));
            else if (m.BuiltIn && power?.OnBattery == true)
                items.Add((Verdict.Good, name, $"{name}: {Hz(cur)} of up to {Hz(best)}. The laptop is on battery, and laptops often lower the rate then to save power."));
            else
                items.Add((Verdict.WorthALook, name, $"{name}: {Hz(cur)}, but it can do {Hz(best)} at {res}."
                    + (m.BuiltIn ? " Some laptops lower the rate by themselves to save power, so this may be on purpose." : "")));
        }
        var details = items.Select(i => i.line).ToList();
        var low = items.Where(i => i.v == Verdict.WorthALook).ToList();
        if (low.Count > 0)
            return new(id, TitleOf(id), Verdict.WorthALook,
                low.Count == 1 ? $"{low[0].name} runs below the best rate it offers." : $"{low.Count} of your {items.Count} screens run below the best rate they offer.",
                why, "In Settings, open Display, then Advanced display, and pick the highest refresh rate. If the rate you want isn't listed, the cable or port may not carry it (an older HDMI cable, for example).")
            { Details = details, Settings = Label(id) };
        var unknown = items.Count(i => i.v == Verdict.CantTell);
        if (unknown == items.Count)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop couldn't read the refresh rate. Windows didn't give a clear answer, and PitStop doesn't guess.", why,
                "You can see it yourself in Settings: Display, then Advanced display.") { Details = details, Settings = Label(id) };
        return new(id, TitleOf(id), Verdict.Good,
            (items.Count == 1 ? "Your screen runs at the best rate it offers." : "Your screens run at the best rates they offer.") + CouldntTell(unknown, "screen"),
            why, "Nothing to do.") { Details = details };
    }

    static string CouldntTell(int unknown, string what) =>
        unknown == 0 ? "" : $" PitStop couldn't tell for {(unknown == 1 ? "one " + what : unknown + " " + what + "s")} (see below).";

    // ---------- 2. memory below its rated speed ----------

    static bool SaneMTs(int? s) => s is >= 100 and <= 20000;
    static string MTs(int s) => s.ToString(Inv) + " MT/s";
    const string XmpInfo = "Memory sold as faster usually runs at a standard speed until a setting in the PC's BIOS (the setup screen before Windows starts) is switched on. "
        + "It's called XMP on Intel PCs and EXPO on AMD PCs. Whether to switch it on is your choice: PitStop never changes it, and the PC works fine without it.";

    public static CheckResult Memory(IReadOnlyList<MemoryModule>? modules, bool? laptop)
    {
        const string id = "memory";
        const string why = "Memory that runs slower than it can makes some games and apps a little slower.";
        const string unit = " (MT/s is how memory speed is measured; it's often written as MHz.)";
        if (modules is null)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't share the memory details. Some PCs and virtual machines don't fill them in.", why, "Nothing to do.");
        if (modules.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't list any memory sticks.", why, "Nothing to do.");

        var below = new List<MemoryModule>(); var above = new List<MemoryModule>(); var standard = new List<MemoryModule>(); var details = new List<string>();
        int n = 0, unknown = 0;
        foreach (var m in modules)
        {
            n++;
            var name = string.IsNullOrWhiteSpace(m.Slot) ? $"Memory {n}" : m.Slot.Trim();
            if (!SaneMTs(m.RatedMTs) || !SaneMTs(m.ConfiguredMTs)) { unknown++; details.Add($"{name}: Windows didn't report a usable speed."); continue; }
            int rated = m.RatedMTs!.Value, now = m.ConfiguredMTs!.Value;
            if (Math.Abs(now * 2 - rated) <= rated * 0.03)
            {   // older PCs often give the clock (half the speed) here: the speed may well be right, so PitStop can't tell
                unknown++; details.Add($"{name}: Windows reports {MTs(now)} next to a rated {MTs(rated)}, which is often the same speed written two ways.");
            }
            else if (now < rated * 0.97) { below.Add(m); details.Add($"{name}: runs at {MTs(now)}, reports it can do {MTs(rated)}."); }
            else if (now > rated * 1.03) { above.Add(m); details.Add($"{name}: runs at {MTs(now)}, above its standard {MTs(rated)}."); }
            else if (m.Ddr4 && now > 3200 * 1.03) { above.Add(m); details.Add($"{name}: runs at {MTs(now)}, above DDR4's highest standard speed ({MTs(3200)})."); }
            else { standard.Add(m); details.Add($"{name}: runs at {MTs(now)}, its standard speed."); }
        }
        var laptopNote = laptop == true ? " On most laptops the memory speed is fixed and can't be changed." : "";
        if (below.Count > 0)
        {
            int now = below.Min(m => m.ConfiguredMTs!.Value), can = below.Max(m => m.RatedMTs!.Value);
            if (laptop == true)
                return new(id, TitleOf(id), Verdict.CantTell, $"Your memory runs at {MTs(now)}, and it reports it can do {MTs(can)}." + unit,
                    why + " On most laptops the speed is set by the maker and can't be changed, and the processor may not support a higher one.",
                    "Nothing to do. This is how most laptops come.") { Details = details };
            return new(id, TitleOf(id), Verdict.WorthALook, $"Your memory runs at {MTs(now)}, but it reports it can do {MTs(can)}." + unit,
                why + " Mixed memory sticks, or a setting in the PC's BIOS, can hold it back. Some processors and motherboards can't go faster, and then nothing needs changing.",
                "This is set in the PC's BIOS, not in Windows. " + XmpInfo + " If you're not sure, leave it as it is.") { Details = details };
        }
        if (standard.Count > 0)
        {
            int now = standard.Min(m => m.ConfiguredMTs!.Value);
            return new(id, TitleOf(id), Verdict.CantTell, $"Your memory runs at {MTs(now)}, the standard speed it reports. The speed on its box may be higher, and Windows can't see that." + unit,
                why, XmpInfo + " If the box or the PC's specs say a higher speed, that setting is what runs it at that speed." + laptopNote) { Details = details };
        }
        if (above.Count > 0)
        {
            int now = above.Min(m => m.ConfiguredMTs!.Value);
            return new(id, TitleOf(id), Verdict.Good, $"Your memory runs at {MTs(now)}, faster than its standard speed, so a speed setting like XMP or EXPO is already on." + unit + CouldntTell(unknown, "memory stick"),
                why, "Nothing to do.") { Details = details };
        }
        return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't report a memory speed PitStop can be sure of.", why, "Nothing to do.") { Details = details };
    }

    // ---------- 3. games on a slow hard drive ----------

    public sealed record Game(string Name, string Location);

    /// <summary>
    /// Installed apps that look like games: installed in a Steam library or a Games folder ("Epic Games", "XboxGames", "D:\Games").
    /// Launchers, shared runtimes and PitStop itself aren't games. Null when the list of apps couldn't be read.
    /// </summary>
    public static List<Game>? Games(IEnumerable<InstalledApp>? apps)
    {
        if (apps is null) return null;
        var list = new List<Game>();
        foreach (var a in apps)
        {
            if (a.Location is not { } loc || !LooksLikeGameFolder(loc)) continue;
            var name = a.Name.ToLowerInvariant();
            if (NotGames.Any(name.Contains) || name is "steam" || IsPitStop(a)) continue;
            if (!list.Any(g => string.Equals(g.Location.TrimEnd('\\', '/'), loc.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))) list.Add(new(a.Name, loc));
        }
        return list;
    }

    /// <summary>Things installed next to games that aren't games: launchers, their services, tools and shared parts.</summary>
    static readonly string[] NotGames =
    [
        "launcher", "client", "redistributable", "redist", "directx", "visual c++", ".net", "physx", "online services", "social club", "anti-cheat", "anticheat",
        "battleye", "overlay", "wallpaper engine", "steamvr", "steamworks", "dedicated server", "ea app", "gog galaxy", "ubisoft connect", "battle.net", "uplay",
    ];
    static bool IsPitStop(InstalledApp a) => InstalledApps.IsPitStop(a);

    /// <summary>A program file inside a Steam library or a Games folder (used by the after-game report).</summary>
    public static bool InGamesFolder(string exePath) => LooksLikeGameFolder(exePath);

    static bool LooksLikeGameFolder(string location) =>
        location.Split('\\', '/', StringSplitOptions.RemoveEmptyEntries).SkipLast(1)   // a folder called "Games" holds games; it isn't one itself
            .Any(p => p.Equals("steamapps", StringComparison.OrdinalIgnoreCase) || Letters(p).EndsWith("games") || Letters(p) == "game");
    static string Letters(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>The drive letter a path is on ("D:"), or null for a network path or anything unusual.</summary>
    static string? LetterOf(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' ? char.ToUpperInvariant(path[0]) + ":" : null;

    /// <summary>Hard disk, SSD or can't tell (with the reason). Only a clear answer from Windows counts as a hard disk.</summary>
    public static (bool? hardDisk, string? why) DiskKind(string letter, IReadOnlyList<DiskReading>? disks)
    {
        if (disks is null) return (null, "Windows didn't list the disks");
        var on = disks.Where(d => d.Letters.Contains(letter, StringComparer.OrdinalIgnoreCase)).ToList();
        if (on.Count == 0) return (null, "PitStop couldn't tell which disk it's on");
        if (on.Count > 1) return (null, "it's spread over more than one disk (a drive pool)");
        var d = on[0];
        return d.Bus switch
        {
            StorageBus.Usb => (null, "it's a USB drive, and those don't say clearly what's inside"),
            // only disks inside the PC, connected the usual ways, give an answer PitStop trusts
            not (StorageBus.Sata or StorageBus.Ata or StorageBus.Atapi or StorageBus.Sas or StorageBus.Scsi or StorageBus.Nvme) => (null, "Windows doesn't say clearly what kind of disk is behind it"),
            _ => d.SeekPenalty switch
            {
                true => (true, null),
                false => (false, null),
                null => (null, d.Resting == true ? "the disk was resting, and PitStop doesn't wake drives to ask" : "Windows didn't say what kind of disk it is"),
            },
        };
    }

    public static CheckResult Games(List<Game>? games, IReadOnlyList<DiskReading>? disks)
    {
        const string id = "games";
        const string why = "Hard disks are much slower than SSDs, so games on them take longer to load and can stutter when they load new areas.";
        if (games is null)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop couldn't read the list of installed apps.", why, "Press Check again to try once more.");
        if (games.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop didn't find any games in your installed apps. It looks for apps installed in a Steam library or a Games folder, and some launchers don't list their games in Windows.",
                why, "Nothing to do.");

        var hdd = new List<(Game g, string letter)>(); var ssd = new List<Game>(); var details = new List<string>(); int unknown = 0;
        foreach (var g in games.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var letter = LetterOf(g.Location);
            var (hard, reason) = letter is null ? (null, "it's on a network or unusual location") : DiskKind(letter, disks);
            if (hard == true) { hdd.Add((g, letter!)); details.Add($"{g.Name}: drive {letter}, a hard disk"); }
            else if (hard == false) { ssd.Add(g); details.Add($"{g.Name}: drive {letter}, an SSD"); }
            else { unknown++; details.Add($"{g.Name}: can't tell, {reason}"); }
        }
        if (details.Count > 40) details = [.. details.Take(40), $"…and {details.Count - 40} more"];
        if (hdd.Count > 0)
        {
            var letters = string.Join(", ", hdd.Select(x => x.letter).Distinct());
            return new(id, TitleOf(id), Verdict.WorthALook,
                (hdd.Count == 1 ? $"{hdd[0].g.Name} is on a hard disk" : $"{hdd.Count} games are on a hard disk") + $" (drive {letters}).",
                why, "If you have an SSD with room to spare, you can move a game there from its launcher. In Steam: right-click the game, then Properties, Installed Files, Move install folder. PitStop doesn't move games.")
            { Details = details };
        }
        if (ssd.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop couldn't tell what kind of drive your games are on.", why, "Nothing to do.") { Details = details };
        return new(id, TitleOf(id), Verdict.Good, (ssd.Count == 1 ? "Your game is on an SSD, a fast drive." : $"Your {ssd.Count} games are on SSDs, fast drives.") + CouldntTell(unknown, "game"),
            why, "Nothing to do.") { Details = details };
    }

    // ---------- 4. a nearly full drive ----------

    /// <summary>
    /// Less than 10% free (and under 50 GB, so big drives aren't nagged about). Under 5 GB free also counts on the Windows drive,
    /// and on other drives when less than a quarter is free (so a small, mostly empty partition isn't called full).
    /// </summary>
    public static bool NearlyFull(long total, long free, bool system) =>
        (free < total / 10 && free < 50 * GB) || (free < 5 * GB && (system || free < total / 4));

    public static CheckResult Space(IReadOnlyList<DriveSpace>? drives)
    {
        const string id = "space";
        const string why = "A nearly full drive can slow Windows down. Windows needs free space for updates and temporary files, most of all on the drive it's on, and games and apps may fail to update.";
        if (drives is null || drives.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't list your drives.", why, "PitStop's Storage screen can show them.") { Screens = ["storage"] };

        var full = new List<DriveSpace>(); var details = new List<string>(); int unknown = 0;
        foreach (var d in drives)
        {
            var name = d.Name.TrimEnd('\\') + (d.System ? " (Windows)" : string.IsNullOrWhiteSpace(d.Label) ? "" : $" ({d.Label!.Trim()})");
            if (d.Total <= 0 || d.Free < 0 || d.Free > d.Total) { unknown++; details.Add($"{name}: Windows didn't give a clear answer."); continue; }
            long pct = (long)Math.Round(100.0 * d.Free / d.Total, MidpointRounding.AwayFromZero);
            var share = d.Free == 0 ? "nothing free" : pct == 0 ? "under 1% free" : $"{pct}% free";
            details.Add($"{name}: {Explain.Bytes(d.Free)} free of {Explain.Bytes(d.Total)} ({share})");
            if (NearlyFull(d.Total, d.Free, d.System)) full.Add(d);
        }
        const string what = "PitStop's Storage screen shows what's using the space, and Cleanup finds things you probably don't need. Nothing is removed until you pick it.";
        if (full.Count > 0)
            return new(id, TitleOf(id), Verdict.WorthALook,
                full.Count == 1 ? $"Drive {full[0].Name.TrimEnd('\\')} is nearly full: {Explain.Bytes(full[0].Free)} free of {Explain.Bytes(full[0].Total)}." : $"{full.Count} drives are nearly full.",
                why, what) { Details = details, Screens = ["storage", "cleanup"] };
        if (unknown == drives.Count)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't give clear numbers for your drives.", why, "PitStop's Storage screen can show them.") { Details = details, Screens = ["storage"] };
        return new(id, TitleOf(id), Verdict.Good, (drives.Count == 1 ? "Your drive has room to spare." : "Your drives have room to spare.") + CouldntTell(unknown, "drive"),
            why, "Nothing to do.") { Details = details };
    }

    // ---------- 5. a failing drive (only what Windows itself reports, without admin rights) ----------

    static string DiskName(DiskReading d) =>
        (string.IsNullOrWhiteSpace(d.Model) ? $"Disk {d.Number}" : d.Model.Trim()) + (d.Letters.Count > 0 ? $" ({string.Join(", ", d.Letters)})" : " (no drive letter)");

    /// <summary>A disk PitStop counts as an SSD: Windows says it doesn't spin, or it's NVMe. Only these are asked about their health.</summary>
    public static bool IsSsd(DiskReading d) => d.SeekPenalty == false || d.Bus == StorageBus.Nvme;

    /// <summary>
    /// Why Windows' storage list isn't asked this time, or null when it may be. Microsoft's documentation doesn't say whether reading
    /// that list sends commands to every disk, and Windows doesn't always know when a hard disk has spun itself down, so it's only read
    /// on a PC where every disk PitStop can see is an SSD, none sits in a storage pool or RAID set (whose disks PitStop can't see one by one),
    /// no disk number is missing in between, and no disk was resting. Hard disks are left as they are.
    /// </summary>
    public static string? WhyNotAskStorageList(IReadOnlyList<DiskReading>? disks)
    {
        if (disks is null || disks.Count == 0) return "Windows didn't list your disks";
        if (!disks.Any(IsSsd)) return "there's no SSD to ask about";
        if (disks.Any(d => !IsSsd(d))) return "this PC has a disk that may be a hard disk, and asking Windows' storage list might wake it";
        if (disks.Any(d => d.Bus is StorageBus.Spaces or StorageBus.Raid)) return "some disks are in a storage pool or RAID set PitStop can't see into, and asking Windows' storage list might wake one";
        var numbers = disks.Select(d => d.Number).Distinct().Order().ToList();
        if (numbers[0] != 0 || numbers[^1] != numbers.Count - 1) return "PitStop couldn't see every disk, and asking Windows' storage list might wake one it couldn't see";
        if (disks.Any(d => d.Resting == true)) return "a drive was resting, and asking Windows' storage list might wake it";
        return null;
    }

    /// <summary>Windows' storage list's answer for one disk: 0 no problem, 1 warning, 2 unhealthy, or null when it has none PitStop can use.</summary>
    public static int? ListHealthFor(DiskReading d, IReadOnlyList<StorageListDisk>? list)
    {
        if (list is null || d.Resting == true) return null;
        var key = d.Number.ToString(Inv);
        var match = list.Where(x => x.DeviceId?.Trim() == key).ToList();
        if (match.Count != 1) return null;                      // missing, or two answers for one disk: use neither
        var m = match[0];
        if (m.MediaType == 3) return null;                     // the list calls it a hard disk: hard disks are left as they are
        if (!IsSsd(d)) return null;                             // only SSDs are asked about
        return m.Health is 0 or 1 or 2 ? m.Health : null;      // 5 = the list doesn't know either
    }

    /// <summary>Where a disk's health answer came from, in words. When the two places disagree, it says so.</summary>
    static string Source(int? own, int? listed)
    {
        static string Own(int v) => v == 2 ? "the disk itself warns it may fail" : "the disk itself reports no problem";
        static string List(int v) => v switch { 2 => "Windows' storage list calls it unhealthy", 1 => "Windows' storage list marks it with a warning", _ => "Windows' storage list reports no problem" };
        if (own is int o && listed is int l)
            return o == l ? (o == 0 ? "the disk itself and Windows' storage list both report no problem" : "the disk itself and Windows' storage list agree")
                : $"{Own(o)}, but {List(l)}; PitStop shows the worse of the two";
        return own is int o2 ? Own(o2) : List(listed!.Value);
    }

    public static CheckResult Health(IReadOnlyList<DiskReading>? disks) => Health(disks, (null, null));

    /// <summary>
    /// Drive health from two places: the disk's own "may fail" warning, and Windows' storage list. When both answer and they
    /// disagree, the worse answer is shown, and the details say which place said what.
    /// </summary>
    public static CheckResult Health(IReadOnlyList<DiskReading>? disks, (IReadOnlyList<StorageListDisk>? list, string? note) storage)
    {
        const string id = "health";
        const string goodWhy = "A Good here doesn't promise a drive is fine: drives can also fail without any warning, so keep a backup of what matters.";
        const string unknownWhy = "PitStop only asks SSDs about their health, because asking a hard disk can wake it up when it's resting. "
            + "USB drives, and drives behind RAID or a drive pool, don't report it to normal programs, and PitStop doesn't use admin rights to ask.";
        const string backUp = "Back up what matters on it first (photos, documents, game saves), to another drive or online. Then think about replacing it. PitStop doesn't test or repair drives.";
        if (disks is null || disks.Count == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't list your disks.", unknownWhy, "The drive maker's own app can usually show its health.");

        var failing = new List<string>(); var warned = new List<string>(); var details = new List<string>(); int good = 0, fromList = 0;
        foreach (var d in disks)
        {
            var name = DiskName(d);
            int? own = d.PredictFailure switch { true => 2, false => 0, null => null };
            int? listed = ListHealthFor(d, storage.list);
            if (listed is not null && own is null) fromList++;
            int? worst = own is null ? listed : listed is null ? own : Math.Max(own.Value, listed.Value);
            string source = worst is null ? "" : Source(own, listed);
            switch (worst)
            {
                case 2: failing.Add(name); details.Add($"{name}: may be failing ({source})."); break;
                case 1: warned.Add(name); details.Add($"{name}: worth a look ({source}). A warning can mean the drive is wearing out or has reported a problem; Windows doesn't say which here."); break;
                case 0: good++; details.Add($"{name}: no problem reported ({source})."); break;
                default:
                    var why = d.HealthNote ?? (d.Resting == true ? "it was resting, and PitStop doesn't wake drives to ask" : "Windows didn't say");
                    if (IsSsd(d) && d.Resting != true && storage.list is null && storage.note is not null) why += ", and " + storage.note;
                    else if (IsSsd(d) && d.Resting != true && storage.list is not null) why += ", and Windows' storage list had no answer for it";
                    details.Add($"{name}: can't tell, {why}.");
                    break;
            }
        }
        if (failing.Count > 0 || warned.Count > 0)
        {
            var all = failing.Concat(warned).ToList();
            string found = failing.Count > 0
                ? (failing.Count == 1 ? $"Windows reports that {failing[0]} may be failing." : $"Windows reports that {failing.Count} disks may be failing.")
                : (warned.Count == 1 ? $"Windows marks {warned[0]} with a health warning." : $"Windows marks {warned.Count} disks with a health warning.");
            if (failing.Count > 0 && warned.Count > 0) found += warned.Count == 1 ? $" It also marks {warned[0]} with a warning." : $" It also marks {warned.Count} more with a warning.";
            return new(id, TitleOf(id), Verdict.WorthALook, found,
                "Drives warn like this when their own checks see trouble. The warning doesn't say when, or whether, it might fail. The details say where each answer came from.",
                all.Count == 1 ? backUp : backUp.Replace("on it first", "on them first"))
            { Details = details, Settings = Label(id) };
        }
        if (good == 0)
            return new(id, TitleOf(id), Verdict.CantTell, "PitStop couldn't get a health report from your disks.", unknownWhy,
                "The drive maker's own app can usually show its health.") { Details = details };
        return new(id, TitleOf(id), Verdict.Good, (good == 1 ? "Windows reports no problem with your disk." : "Windows reports no problems with your disks.") + CouldntTell(disks.Count - good, "disk"),
            goodWhy + (fromList > 0 ? " Some answers come from Windows' storage list, because the disk itself didn't say." : ""), "Nothing to do.") { Details = details };
    }

    // ---------- 6. a power-saving mode left on ----------

    public static CheckResult Power(PowerReading? p)
    {
        const string id = "power";
        const string why = "Power saving slows the processor down to use less energy. That helps on battery, but it holds the PC back when it's plugged in.";
        const string what = "In Settings, open Power (Power & battery on Windows 11) and pick Balanced or Best performance. You can switch back any time.";
        if (p is null)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't say how it's saving power.", why, "You can see it yourself in Settings: Power.") { Settings = Label(id) };

        var on = new List<string>();
        if (p.BatterySaver == true) on.Add("Battery saver (Energy saver)");
        if (p.Plan == PowerPlan.PowerSaver) on.Add("the Power saver plan");
        if (p.Mode == PowerMode.BestEfficiency) on.Add("the power mode Best power efficiency");
        var names = on.Count switch { 0 => "", 1 => on[0], _ => string.Join(", ", on.SkipLast(1)) + " and " + on[^1] };
        var name = names.Length > 0 ? char.ToUpperInvariant(names[0]) + names[1..] : "";
        bool laptop = p.HasBattery == true;

        if (p.OnBattery == true)
            return new(id, TitleOf(id), Verdict.Good,
                on.Count > 0 ? $"Your laptop is on battery, and {names} {(on.Count == 1 ? "is" : "are")} on. That's normal: it makes the battery last longer." : "Your laptop is on battery, and no power-saving mode is on.",
                why, "Nothing to do.");
        if (on.Count > 0 && p.OnBattery is null && laptop)
            return new(id, TitleOf(id), Verdict.CantTell, $"{name} {(on.Count == 1 ? "is" : "are")} on, but Windows didn't say whether the laptop is plugged in. On battery that's normal.",
                why, what) { Settings = Label(id) };
        if (on.Count > 0)
            return new(id, TitleOf(id), Verdict.WorthALook, $"{name} {(on.Count == 1 ? "is" : "are")} on" + (laptop ? " while your laptop is plugged in." : "."),
                why, what) { Settings = Label(id) };
        // a copy or a maker's own plan: its name proves nothing, but the limit it puts on the processor does
        if (p.Plan == PowerPlan.Custom && p.MaxProcessor is >= 1 and <= 100 and var max)
        {
            var planCalled = "Your PC uses a power plan of its own" + (string.IsNullOrWhiteSpace(p.PlanName) ? "" : $" ({p.PlanName!.Trim()})");
            return max == 100
                ? new(id, TitleOf(id), Verdict.Good, planCalled + ". It lets the processor run at full speed.", why, "Nothing to do.")
                : new(id, TitleOf(id), Verdict.WorthALook, planCalled + $". It keeps the processor at {max}% of its speed or lower.",
                    why + " Some people set this on purpose, to keep a PC cool and quiet.", "If you didn't set this on purpose, pick another plan, such as Balanced, in Control Panel: Power Options.") { Settings = Label(id) };
        }
        if (p.Plan == PowerPlan.Custom)
            return new(id, TitleOf(id), Verdict.CantTell,
                "Your PC uses a power plan of its own" + (string.IsNullOrWhiteSpace(p.PlanName) ? "" : $" ({p.PlanName!.Trim()})") + ", and PitStop can't tell how much it saves power.",
                why, "You can look at it in Settings: Power.") { Settings = Label(id) };
        if (p.Plan == PowerPlan.Unknown || p.BatterySaver is null)
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't say which power plan is in use.", why, "You can see it yourself in Settings: Power.") { Settings = Label(id) };
        return new(id, TitleOf(id), Verdict.Good, "No power-saving mode is on.", why, "Nothing to do.");
    }

    // ---------- 7. no restart for a long time ----------

    public static readonly TimeSpan LongTime = TimeSpan.FromDays(7);

    static string Ago(TimeSpan t) =>
        t.TotalDays >= 2 ? $"{(int)t.TotalDays} days" : t.TotalDays >= 1 ? "1 day" : t.TotalHours >= 2 ? $"{(int)t.TotalHours} hours" : t.TotalHours >= 1 ? "1 hour" : "less than an hour";

    public static CheckResult Restart(RestartReading? r)
    {
        const string id = "restart";
        const string why = "A restart clears out programs that got stuck or slowly took more and more memory, and finishes installing updates.";
        var fast = r?.FastStartup switch
        {
            true => " Fast Startup is on, so Shut down isn't a full restart: Windows saves part of itself and picks up from there next time. Restart is a full restart.",
            false => "",
            _ => " If Fast Startup is on (it usually is), Shut down isn't a full restart. Restart is.",
        };
        if (r?.Uptime is not { } up || up <= TimeSpan.Zero || up > TimeSpan.FromDays(3650))
            return new(id, TitleOf(id), Verdict.CantTell, "Windows didn't say when the PC last started.", why + fast, "Nothing to do.");
        if (up >= LongTime)
            return new(id, TitleOf(id), Verdict.WorthALook, $"Your PC hasn't fully restarted for {Ago(up)}. Time asleep counts too.", why + fast,
                "Save your work, then pick Restart (Start, then Power, then Restart). With Fast Startup on, Shut down and switching on again isn't the same.");
        return new(id, TitleOf(id), Verdict.Good, $"Your PC last fully restarted {Ago(up)} ago. Time asleep counts too.", why + fast, "Nothing to do.");
    }

    // ---------- reading Windows' raw answers (kept here so made-up bytes can test them) ----------

    /// <summary>
    /// The memory sticks in the PC's firmware table (SMBIOS, as GetSystemFirmwareTable 'RSMB' gives it: an 8-byte header, then the table).
    /// Only type 17 entries with memory in them. Null when the table makes no sense.
    /// </summary>
    public static List<MemoryModule>? ParseSmbiosMemory(ReadOnlySpan<byte> raw)
    {
        if (raw.Length < 8) return null;
        long len = BinaryPrimitives.ReadUInt32LittleEndian(raw[4..]);
        if (len <= 0 || len > raw.Length - 8) return null;
        var t = raw.Slice(8, (int)len);
        var list = new List<MemoryModule>();
        int i = 0;
        while (i + 4 <= t.Length)
        {
            byte type = t[i], flen = t[i + 1];
            if (flen < 4 || i + flen > t.Length) break;
            var f = t.Slice(i, flen);
            // the strings after the formatted part end with two zero bytes
            int s = i + flen, end = s;
            while (end + 1 < t.Length && !(t[end] == 0 && t[end + 1] == 0)) end++;
            if (end + 1 >= t.Length) break;
            var strings = t[s..end];
            if (type == 17 && flen >= 0x17)
            {
                ushort size = BinaryPrimitives.ReadUInt16LittleEndian(f[0x0C..]);
                if (size != 0)   // 0 = an empty slot
                {
                    var slot = SmbiosString(strings, f[0x10]);
                    list.Add(new(slot, SmbiosSpeed(f, 0x15, 0x54), SmbiosSpeed(f, 0x20, 0x58)) { Ddr4 = f[0x12] == 0x1A });
                }
            }
            if (type == 127) break;   // end of table
            i = end + 2;
        }
        return list;
    }

    /// <summary>A speed in a type 17 entry: 0 = unknown, 0xFFFF = "see the 32-bit field further on".</summary>
    static int? SmbiosSpeed(ReadOnlySpan<byte> f, int at, int extAt)
    {
        if (f.Length < at + 2) return null;
        int v = BinaryPrimitives.ReadUInt16LittleEndian(f[at..]);
        if (v == 0xFFFF)
        {
            if (f.Length < extAt + 4) return null;
            v = (int)(BinaryPrimitives.ReadUInt32LittleEndian(f[extAt..]) & 0x7FFFFFFF);
        }
        return v == 0 ? null : v;
    }

    static string? SmbiosString(ReadOnlySpan<byte> strings, byte index)
    {
        if (index == 0) return null;
        int n = 1, start = 0;
        for (int k = 0; k <= strings.Length; k++)
            if (k == strings.Length || strings[k] == 0)
            {
                if (n == index) return Printable(strings[start..k]);
                n++; start = k + 1;
            }
        return null;
    }

    /// <summary>Bytes from a device as plain text: only printable ASCII is kept, the rest becomes "?". Never longer than 64 letters.</summary>
    static string? Printable(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder();
        foreach (var c in b) { if (sb.Length >= 64) break; sb.Append(c is >= 0x20 and < 0x7F ? (char)c : '?'); }
        var s = sb.ToString().Trim();
        return s.Length == 0 ? null : s;
    }

    /// <summary>STORAGE_DEVICE_DESCRIPTOR: how the disk is connected, whether it's removable, and its maker and model.</summary>
    public static (StorageBus bus, bool removable, string? model)? ParseDeviceDescriptor(ReadOnlySpan<byte> b)
    {
        if (b.Length < 32) return null;
        bool removable = b[10] != 0;
        var vendor = DescriptorString(b, 12); var product = DescriptorString(b, 16);
        var bus = (StorageBus)BinaryPrimitives.ReadUInt32LittleEndian(b[28..]);
        if (!Enum.IsDefined(bus)) bus = StorageBus.Unknown;
        // SATA disks give "ATA" (or nothing) as their maker
        var model = vendor is null || vendor.Equals("ATA", StringComparison.OrdinalIgnoreCase) || product?.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) == true ? product : (product is null ? vendor : vendor + " " + product);
        return (bus, removable, model);
    }

    static string? DescriptorString(ReadOnlySpan<byte> b, int at)
    {
        uint off = BinaryPrimitives.ReadUInt32LittleEndian(b[at..]);
        if (off == 0 || off >= b.Length) return null;
        var rest = b[(int)off..];
        int z = rest.IndexOf((byte)0);
        return Printable(z < 0 ? rest : rest[..z]);
    }

    /// <summary>VOLUME_DISK_EXTENTS: the numbers of the disks a drive letter is on.</summary>
    public static List<int>? ParseDiskExtents(ReadOnlySpan<byte> b)
    {
        if (b.Length < 8) return null;
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(b);
        if (n == 0 || n > 64 || b.Length < 8 + 24 * n) return null;
        var disks = new List<int>();
        for (int k = 0; k < n; k++)
        {
            int d = (int)BinaryPrimitives.ReadUInt32LittleEndian(b[(8 + 24 * k)..]);
            if (!disks.Contains(d)) disks.Add(d);
        }
        return disks;
    }

    /// <summary>The power plans Windows ships with, by their fixed ids.</summary>
    public static PowerPlan PlanOf(Guid g) => g.ToString() switch
    {
        "a1841308-3541-4fab-bc81-f71556f20b4a" => PowerPlan.PowerSaver,
        "381b4222-f694-41f0-9685-ff5bb260df2e" => PowerPlan.Balanced,
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => PowerPlan.HighPerformance,
        "e9a42b02-d5df-448d-aa00-03f14749eb61" => PowerPlan.Ultimate,
        _ => PowerPlan.Custom,
    };

    /// <summary>The power mode slider's positions, by their fixed ids (no id = Balanced, nothing on top).</summary>
    public static PowerMode ModeOf(Guid g) => g.ToString() switch
    {
        "00000000-0000-0000-0000-000000000000" or "381b4222-f694-41f0-9685-ff5bb260df2e" => PowerMode.None,
        "961cc777-2547-4f9d-8174-7d86181b8a7a" => PowerMode.BestEfficiency,
        "3af9b8d9-7c97-431d-ad78-34a8bfea439f" => PowerMode.BetterPerformance,
        "ded574b5-45a0-4f42-8737-46345c09c238" => PowerMode.BestPerformance,
        _ => PowerMode.Unknown,
    };
}
