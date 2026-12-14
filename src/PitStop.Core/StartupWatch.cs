using System.Globalization;
using System.Text;
using System.Text.Json;

namespace PitStop.Core;

/// <summary>One startup entry as the watch sees it. Path is only used to spot PitStop's own entry; it is never saved.</summary>
public sealed record StartupSeen(string Id, string Kind, string ValueName, string Name, string? Path = null, bool On = true);

/// <summary>What one look found. Busy = the known list couldn't be read or saved right now (another program had it open): try later.</summary>
public sealed record StartupCheck(bool Busy, bool FirstTime, List<StartupSeen> New);

/// <summary>
/// "New at startup": remembers which startup entries PitStop already knows, so it can tell the owner once when a program adds
/// itself. It only looks and remembers; it never switches anything off (the owner does that on the Startup screen).
/// The known list is a small file next to the settings, kept only on this PC.
///
/// How it decides (also in docs/design.md):
/// - An entry is known by where it is and its name in that place (the Run value's name or the Startup folder file's name),
///   the same id the Startup screen uses. Its file path and version are not part of it, so an update that moves the program is never "new".
/// - An entry that's off doesn't start, so it's remembered quietly, and told only if something switches it on later. Once it has
///   been on, switching it off and on again (in PitStop, in Task Manager, or with undo) is never "new".
/// - Some updaters put their version or a fresh number in the name: the same name with another number is the same entry.
/// - The same name moving to another place of the same sort (your account → everyone, or the other way) is the same entry.
/// - The first time, everything already there is known. The same goes for a sort of entry PitStop couldn't read before.
/// - An entry that went away and comes back within 30 days is quiet (installers often remove and add it again while
///   updating). After 30 days away it's forgotten, so coming back after that counts as new.
/// - PitStop's own entry never counts.
/// - A damaged known list means starting over quietly (everything there now is known). A busy one is left alone and read later.
/// </summary>
public sealed class StartupWatch(string folder, Func<DateTime>? utcNow = null)
{
    public const string FileName = "startup-known.json";
    public static readonly TimeSpan ForgetGoneAfter = TimeSpan.FromDays(30);
    /// <summary>How long an entry is marked "New" on the Startup screen.</summary>
    public static readonly TimeSpan NewFor = TimeSpan.FromDays(7);
    public const int MaxEntries = 1000;
    const int MaxFileBytes = 512 * 1024;
    const int MaxName = 80;

    /// <summary>The sorts of startup entry PitStop reads. The owner's own account and everyone's count as one sort for moves.</summary>
    public static string FamilyOf(string kind) => kind switch
    {
        "UserRun" or "MachineRun" or "MachineRun32" => "run",
        "UserFolder" or "CommonFolder" => "folder",
        _ => kind,
    };

    internal sealed record Entry
    {
        public string Id { get; init; } = "";
        public string Kind { get; init; } = "";
        public string ValueName { get; init; } = "";
        public string Name { get; init; } = "";
        public DateTime FirstSeen { get; init; }
        public DateTime? GoneSince { get; init; }
        /// <summary>The owner has been told (a note by the clock, or seen on the Startup screen).</summary>
        public bool Told { get; init; }
        /// <summary>Already there when PitStop first looked (or its sort was first read): never "new".</summary>
        public bool Known { get; init; }
        /// <summary>It has been on at least once since PitStop knows it. An entry that never was is told when it's switched on.</summary>
        public bool EverOn { get; init; } = true;
        /// <summary>On at the last look: nobody is told "now starts with Windows" about an entry that's off.</summary>
        public bool On { get; init; } = true;
    }

    /// <summary>
    /// A name without the parts an updater changes each time: {ids}, version numbers and long numbers. Null when it has none,
    /// so ordinary names are only ever compared whole.
    /// </summary>
    internal static string? Stem(string valueName)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(valueName, @"\{[0-9A-Fa-f-]{8,}\}|\d+(?:\.\d+){1,4}|\d{6,}", "#");
        return t == valueName || t.Split('\\')[^1].Count(char.IsLetter) < 4 ? null : t;
    }

    internal sealed record FileShape(int Version, List<string>? Kinds, List<Entry>? Entries);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    static readonly object Lock = new();
    string FilePath => System.IO.Path.Combine(folder, FileName);
    DateTime Now => (utcNow ?? (() => DateTime.UtcNow))();

    /// <summary>Spots PitStop's own entry (set by PitStop; the tests give a made-up one).</summary>
    public Func<StartupSeen, bool> IsOwn { get; init; } = _ => false;

    // swapped by the tests to act out a busy or damaged file without a real lock
    internal Func<string, string> ReadText { get; init; } = File.ReadAllText;
    internal Action<string, string> WriteText { get; init; } = (path, text) =>
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    };

    enum ReadState { Missing, Damaged, Ok }

    (ReadState state, List<string> kinds, List<Entry> entries) Read()
    {
        if (!File.Exists(FilePath)) return (ReadState.Missing, [], []);
        if (new FileInfo(FilePath).Length > MaxFileBytes) return (ReadState.Damaged, [], []);   // far bigger than PitStop writes: not ours
        string text = ReadText(FilePath);   // a busy file throws IOException: the caller leaves it alone
        try
        {
            var f = JsonSerializer.Deserialize<FileShape>(text, Json);
            if (f is null || f.Version != 1 || f.Kinds is null || f.Entries is null) return (ReadState.Damaged, [], []);
            var entries = f.Entries.Where(e => e is { Id.Length: > 0 and <= 600, Kind.Length: > 0 and <= 40 } && e.ValueName is not null)
                .Select(e => e with { Name = Clean(e.Name), ValueName = Cut(e.ValueName, 400) })
                .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).Take(MaxEntries).ToList();
            return (ReadState.Ok, f.Kinds.Where(k => k is { Length: > 0 and <= 40 }).Distinct().ToList(), entries);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException) { return (ReadState.Damaged, [], []); }
    }

    void Write(List<string> kinds, List<Entry> entries)
    {
        Directory.CreateDirectory(folder);
        WriteText(FilePath, JsonSerializer.Serialize(new FileShape(1, kinds, entries), Json));
    }

    /// <summary>
    /// Compare what's there now with the known list and remember it. <paramref name="kindsRead"/> = the sorts of entry that were
    /// read completely this time: entries of a sort that couldn't be read are never called gone.
    /// </summary>
    public StartupCheck Check(IEnumerable<StartupSeen> seenNow, IReadOnlyCollection<string> kindsRead)
    {
        lock (Lock)
        {
            ReadState state; List<string> kinds; List<Entry> known;
            try { (state, kinds, known) = Read(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(true, false, []); }

            var now = Now;
            bool firstTime = state != ReadState.Ok;
            var current = seenNow.Where(s => !IsOwn(s)).GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
            var byId = known.ToDictionary(e => e.Id, StringComparer.OrdinalIgnoreCase);
            var news = new List<StartupSeen>();
            var stillThere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var s in current)
            {
                string name = Clean(s.Name);
                if (byId.TryGetValue(s.Id, out var e))
                {
                    // known: the name may have changed with an update; back from being away is quiet
                    byId[s.Id] = e with { Name = name, Kind = s.Kind, GoneSince = null, On = s.On, EverOn = e.EverOn || s.On };
                    if (!e.EverOn && s.On)   // it was there but off until now: this is when it starts to matter
                    {
                        byId[s.Id] = byId[s.Id] with { Known = false, Told = false, FirstSeen = now };
                        news.Add(s with { Name = name });
                    }
                }
                else if (!firstTime && known.FirstOrDefault(k => !stillThere.Contains(k.Id) && FamilyOf(k.Kind) == FamilyOf(s.Kind)
                             && string.Equals(k.ValueName, s.ValueName, StringComparison.OrdinalIgnoreCase)
                             && !current.Any(c => string.Equals(c.Id, k.Id, StringComparison.OrdinalIgnoreCase))) is { } moved)
                {
                    // same name, moved from your account to everyone's (or back): the same entry
                    byId.Remove(moved.Id);
                    byId[s.Id] = moved with { Id = s.Id, Kind = s.Kind, Name = name, GoneSince = null, On = s.On };
                }
                else if (!firstTime && Stem(s.ValueName) is { } stem && known.FirstOrDefault(k => k.Kind == s.Kind && k.EverOn
                             && string.Equals(Stem(k.ValueName), stem, StringComparison.OrdinalIgnoreCase)) is { } older)
                {
                    // an updater's entry with a new number in its name. The old one can still be there for a while.
                    byId[s.Id] = older with { Id = s.Id, ValueName = Cut(s.ValueName, 400), Name = name, GoneSince = null, On = s.On };
                }
                else
                {
                    // a sort PitStop couldn't read before is all "known" the first time, so nobody gets a pile of notes
                    bool quiet = firstTime || !kinds.Contains(s.Kind) || !s.On;
                    byId[s.Id] = new Entry { Id = s.Id, Kind = s.Kind, ValueName = Cut(s.ValueName, 400), Name = name, FirstSeen = now, Known = quiet, Told = quiet, On = s.On, EverOn = s.On };
                    if (!quiet) news.Add(s with { Name = name });
                }
                stillThere.Add(s.Id);
            }

            foreach (var e in byId.Values.ToList())
            {
                if (stillThere.Contains(e.Id) || !kindsRead.Contains(e.Kind)) continue;
                var gone = e.GoneSince ?? now;
                if (now - gone > ForgetGoneAfter) byId.Remove(e.Id);
                else byId[e.Id] = e with { GoneSince = gone };
            }

            // keep the file small: what's there now first, then the most recently gone
            var keep = byId.Values.OrderBy(e => e.GoneSince is null ? 0 : 1).ThenByDescending(e => e.GoneSince ?? e.FirstSeen).Take(MaxEntries).ToList();
            var allKinds = kinds.Union(kindsRead).ToList();
            try { Write(allKinds, keep); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new(true, firstTime, []); }
            return new(false, firstTime, news);
        }
    }

    /// <summary>New entries still there that the owner hasn't been told about yet, oldest first.</summary>
    public List<StartupSeen> Untold()
    {
        lock (Lock)
        {
            try
            {
                var (state, _, entries) = Read();
                if (state != ReadState.Ok) return [];
                return entries.Where(e => !e.Told && !e.Known && e.On && e.GoneSince is null).OrderBy(e => e.FirstSeen)
                    .Select(e => new StartupSeen(e.Id, e.Kind, e.ValueName, e.Name)).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    /// <summary>Remember that the owner was told about these (false when the list was busy: they'll be told again later).</summary>
    public bool MarkTold(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (set.Count == 0) return true;
        lock (Lock)
        {
            try
            {
                var (state, kinds, entries) = Read();
                if (state != ReadState.Ok) return false;
                Write(kinds, entries.Select(e => set.Contains(e.Id) ? e with { Told = true } : e).ToList());
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The owner switched these on in PitStop: that's no news to them.</summary>
    public void SwitchedOnByOwner(IEnumerable<string> ids)
    {
        var set = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (Lock)
        {
            try
            {
                var (state, kinds, entries) = Read();
                if (state == ReadState.Ok && entries.Any(e => set.Contains(e.Id) && !e.EverOn))
                    Write(kinds, entries.Select(e => set.Contains(e.Id) ? e with { EverOn = true, On = true, Told = true } : e).ToList());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>The ids to mark "New" on the Startup screen: added in the last 7 days, after PitStop first looked.</summary>
    public HashSet<string> NewIds()
    {
        lock (Lock)
        {
            try
            {
                var (state, _, entries) = Read();
                var now = Now;
                return state != ReadState.Ok ? [] : entries.Where(e => !e.Known && e.GoneSince is null && now - e.FirstSeen <= NewFor)
                    .Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }
    }

    /// <summary>Forget the known list (when the switch is turned on again): the next look starts over quietly.</summary>
    public void Forget()
    {
        lock (Lock) { try { File.Delete(FilePath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>The note by the clock: one note however many were added.</summary>
    public static (string title, string text) NoteFor(IReadOnlyList<StartupSeen> news)
    {
        if (news.Count == 1)
            return (Cut($"{news[0].Name} now starts with Windows", 63),
                "Click to look at it on the Startup screen. PitStop hasn't switched anything off: you decide.");
        var names = news.Take(2).Select(n => n.Name).ToList();
        string list = news.Count == 2 ? $"{names[0]} and {names[1]}" : $"{names[0]}, {names[1]} and {(news.Count - 2).ToString(CultureInfo.InvariantCulture)} more";
        return (Cut($"{news.Count.ToString(CultureInfo.InvariantCulture)} apps now start with Windows", 63),
            Cut($"{list}. Click to look at them on the Startup screen. PitStop hasn't switched anything off: you decide.", 250));
    }

    /// <summary>Names come from other programs: no control characters, line breaks or hidden direction marks, and not too long.</summary>
    public static string Clean(string? s)
    {
        var t = NoteText.Cut(NoteText.Plain(s), MaxName);
        return t.Length == 0 ? "An app" : t;
    }

    static string Cut(string? s, int max) => NoteText.Cut(s ?? "", max);
}

/// <summary>Text from other programs, made safe to show in a note by the clock.</summary>
public static class NoteText
{
    /// <summary>Takes out control characters, line breaks, hidden marks and direction changers (they can make "gpj.exe" read as "exe.jpg").</summary>
    public static string Plain(string? s)
    {
        var b = new System.Text.StringBuilder();
        foreach (var r in (s ?? "").EnumerateRunes())   // a broken half of a pair comes out as U+FFFD: shown, not hidden
            if (Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse)) b.Append(r.ToString());
        return b.ToString().Trim();
    }

    /// <summary>At most <paramref name="max"/> characters, ending in "…" when cut, never in the middle of a letter made of two halves.</summary>
    public static string Cut(string s, int max)
    {
        if (s.Length <= max) return s;
        int n = max - 1;
        if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
        return s[..n].TrimEnd() + "\u2026";
    }
}
