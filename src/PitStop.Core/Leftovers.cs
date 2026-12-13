using System.Text.RegularExpressions;
using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>What PitStop noted about an app just before its uninstaller ran. Afterwards Windows can't say any of it.</summary>
public sealed record AppSnapshot(string Name, string? Publisher, string? Location, string Group, List<string> Shortcuts, List<SnapStartup> Startup, DateTime Taken);

/// <summary>A startup entry that started the app (its program was inside the app's folder) when PitStop looked.</summary>
public sealed record SnapStartup(string Id, string Name, string? File);

/// <summary>
/// One thing an app seems to have left behind.
/// Kind: "Folder", "Shortcut", "Start menu folder" or "Startup". Bytes is null when PitStop couldn't measure it at all;
/// Partial = some of it couldn't be measured, so Bytes is "at least". Sure = false is shown as "Not sure".
/// Mark: "saves", "files" or "settings" (or null), with MarkNote saying why. Blocked = why it can't be ticked (null = it can).
/// </summary>
public sealed record LeftoverItem(string Id, string Kind, string Name, string Path, long? Bytes, bool Partial, string Why, bool Sure,
    string? Mark, string? MarkNote, string? Blocked);

/// <summary>Something that looked like the app's, but that PitStop won't offer, and why.</summary>
public sealed record LeftAlone(string Name, string Path, string Why);

/// <summary>Refusal = why PitStop didn't look at all (null when it did).</summary>
public sealed record LeftoverScan(string AppName, List<LeftoverItem> Items, List<LeftAlone> LeftAlone, string? Refusal);

/// <summary>Where apps leave things. Swappable so the tests use made-up folders only.</summary>
public sealed record LeftoverPlaces(
    string Roaming, string Local, string LocalLow, string LocalPrograms, string ProgramData,
    string StartMenu, string CommonStartMenu, string Desktop, string PublicDesktop, string Users, string Profile,
    IReadOnlyList<string> NeedAdmin, IReadOnlyList<string> Shared)
{
    public static LeftoverPlaces OnThisPc()
    {
        string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var local = WindowsFolders.LocalAppData;
        var programData = WindowsFolders.ProgramData;
        string pf = F(Environment.SpecialFolder.ProgramFiles), pf86 = F(Environment.SpecialFolder.ProgramFilesX86), win = WindowsFolders.Windows;
        var profile = WindowsFolders.Profile;
        var needAdmin = new[] { pf, pf86, programData, win, F(Environment.SpecialFolder.CommonPrograms), F(Environment.SpecialFolder.CommonDesktopDirectory), WindowsFolders.Public };
        // folders many apps share: never offered, even when an app's name matches
        var shared = new[]
        {
            pf, pf86, F(Environment.SpecialFolder.CommonProgramFiles), F(Environment.SpecialFolder.CommonProgramFilesX86), win, programData, WindowsFolders.Users,
            WindowsFolders.Public, profile, WindowsFolders.AppData, local, Path.Combine(profile, @"AppData\LocalLow"), Path.Combine(profile, "AppData"),
            Path.Combine(local, "Programs"), Path.Combine(local, "Temp"), Path.Combine(local, "Packages"), Path.Combine(local, "Microsoft"),
            Path.Combine(WindowsFolders.AppData, "Microsoft"), Path.Combine(programData, "Microsoft"), Path.Combine(programData, "Package Cache"),
            F(Environment.SpecialFolder.StartMenu), F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonStartMenu), F(Environment.SpecialFolder.CommonPrograms),
            F(Environment.SpecialFolder.Startup), F(Environment.SpecialFolder.CommonStartup),
            F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory), F(Environment.SpecialFolder.MyDocuments),
            F(Environment.SpecialFolder.CommonDocuments), F(Environment.SpecialFolder.MyPictures), F(Environment.SpecialFolder.MyMusic), F(Environment.SpecialFolder.MyVideos),
            Path.Combine(profile, "Downloads"), Path.Combine(profile, "Saved Games"), Path.Combine(F(Environment.SpecialFolder.MyDocuments), "My Games"),
        };
        return new(WindowsFolders.AppData, local, Path.Combine(profile, @"AppData\LocalLow"), Path.Combine(local, "Programs"), programData,
            F(Environment.SpecialFolder.Programs), F(Environment.SpecialFolder.CommonPrograms), F(Environment.SpecialFolder.DesktopDirectory), F(Environment.SpecialFolder.CommonDesktopDirectory),
            WindowsFolders.Users, profile, needAdmin.Where(s => !string.IsNullOrEmpty(s)).ToList(), shared.Where(s => !string.IsNullOrEmpty(s)).ToList());
    }
}

/// <summary>
/// Looks for what an app's uninstaller left behind, after PitStop has seen that the app is really gone: its install folder,
/// its folders in AppData and ProgramData, dead shortcuts and dead startup entries. Only looks; the owner ticks and confirms.
/// Folders and shortcuts go to the Recycle Bin (undoable), startup entries are only switched off (with Startup's own switch).
/// Registry leftovers are left alone on purpose.
/// </summary>
public sealed partial class Leftovers(History history, Startup startup, Func<List<InstalledApp>> installedNow) : IUndoer
{
    public const string ChangeKind = "leftovers";
    public string Kind => ChangeKind;

    public const string KindFolder = "Folder", KindShortcut = "Shortcut", KindMenuFolder = "Start menu folder", KindStartup = "Startup";
    public const string MarkSaves = "saves", MarkFiles = "files", MarkSettings = "settings";

    // swapped by the tests: made-up folders, made-up apps and startup entries, and shortcuts that are plain text files
    LeftoverPlaces? _places;
    internal LeftoverPlaces Places { get => _places ??= LeftoverPlaces.OnThisPc(); init => _places = value; }
    internal Func<List<InstalledApp>> InstalledNow { get; init; } = installedNow;
    internal Func<List<StartupItem>> StartupNow { get; init; } = startup.List;
    internal Func<IReadOnlyCollection<string>, (Change change, List<string> problems)> TurnOffStartup { get; init; } = startup.TurnOff;
    internal Func<string, string?> ShortcutTarget { get; init; } = Startup.ShortcutTarget;
    /// <summary>Moves folders and files to the Recycle Bin. The tests replace this, because Linux has no Recycle Bin.</summary>
    internal Func<IReadOnlyList<string>, IReadOnlyList<string>, nint, IReadOnlyCollection<TrustedRoot>, Func<string, string?>, (List<BinEntry> moved, List<(string path, string why)> skipped)> ToBin { get; init; } = RealToBin;
    internal Func<IReadOnlyList<BinEntry>, (int restored, List<string> problems)> FromBin { get; init; } = e => RecycleBin.Restore(e);
    /// <summary>How big one item the Recycle Bin on a path's drive takes (0 = none; null = can't know, only off Windows).</summary>
    internal Func<string, long?> BinRoom { get; init; } = RecycleBin.RoomFor;

    /// <summary>A walk through one folder stops here and says "at least".</summary>
    const int MaxEntries = 200_000;
    const int MaxShortcuts = 3000;

    // ---------- before the uninstall ----------

    /// <summary>Notes what can't be looked up once the app is gone. Never throws: at worst the lists are empty.</summary>
    public AppSnapshot Snapshot(InstalledApp app)
    {
        var shortcuts = new List<string>();
        var starts = new List<SnapStartup>();
        if (app.Location is { } loc && !IsShared(loc))
        {
            try
            {
                // only shortcuts that still work now: one that breaks during the uninstall is then surely this app's.
                // Reading shortcuts is slow, so the uninstall waits at most a few seconds for this.
                foreach (var (lnk, target) in Shortcuts(DateTime.UtcNow.AddSeconds(3)))
                    if (target is not null && IsIn(target, loc) && (File.Exists(target) || Directory.Exists(target))) shortcuts.Add(lnk);
            }
            catch { }
            try
            {
                foreach (var s in StartupNow())
                    if (s.FilePath is { } f && IsIn(f, loc) && File.Exists(f)) starts.Add(new(s.Id, s.Name, f));
            }
            catch { }
        }
        return new(app.Name, app.Publisher, app.Location, app.Group, shortcuts, starts, DateTime.Now);
    }

    // ---------- after the uninstall: looking ----------

    sealed record UninstallRecord(string? Id, string? Name, string? Group, AppSnapshot? Before);

    /// <summary>Can PitStop look for this uninstall's leftovers? Only once it's really removed, and only if PitStop noted the app first.</summary>
    public static bool CanLook(Change c)
    {
        if (c.Kind != InstalledApps.ChangeKind || c.Label != InstalledApps.Removed || c.State != ChangeState.CannotUndo) return false;
        try { return History.Read<UninstallRecord>(c).Before is { Name.Length: > 0 }; } catch { return false; }
    }

    /// <summary>Look only. Lists what the removed app seems to have left, each with its size and why PitStop thinks it's the app's.</summary>
    public LeftoverScan Find(string changeId)
    {
        var c = history.Get(changeId);
        if (c is null) return new("", [], [], "That change isn't in the history any more.");
        UninstallRecord? rec = null;
        try { if (c.Kind == InstalledApps.ChangeKind) rec = History.Read<UninstallRecord>(c); } catch { }
        var name = rec?.Before?.Name ?? rec?.Name ?? "";
        if (rec is null || c.Kind != InstalledApps.ChangeKind) return new(name, [], [], "PitStop only looks for leftovers of apps it removed.");
        if (!CanLook(c) || rec.Before is not { } before)
            return new(name, [], [], c.Label == InstalledApps.Removed
                ? $"PitStop didn't note {name}'s folders and shortcuts before it was removed (versions before 0.4 didn't), so it can't tell safely what belongs to it."
                : $"PitStop only looks for leftovers once it has seen that {name} is really gone from Windows' list of apps.");

        // the history is an ordinary file: treat missing lists as empty
        before = before with { Group = before.Group ?? "", Shortcuts = before.Shortcuts ?? [], Startup = before.Startup ?? [] };
        var installed = InstalledNow();
        if (rec.Id is { } id && installed.Any(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            return new(name, [], [], $"{name} is in Windows' list of apps again, so PitStop won't look for leftovers.");
        if (installed.FirstOrDefault(a => a.Group == before.Group && before.Group.Length > 0) is { } again)
            return new(name, [], [], $"{again.Name} is installed now, and it has the same name. What PitStop would find could be its files, so it won't look.");

        var others = installed;
        List<StartupItem> startups;
        try { startups = StartupNow(); } catch { startups = []; }
        var items = new List<LeftoverItem>();
        var left = new List<LeftAlone>();

        // ---- folders ----
        var folders = new List<(string path, string why, bool fromLocation, bool weak)>();
        if (before.Location is { } loc && Directory.Exists(loc))
            folders.Add((loc, "It's the folder the app was installed in.", true, false));
        var strong = StrongNames(before);
        var weak = WeakNames(before);
        var makers = MakerNames(before);
        foreach (var (place, label) in new[] { (Places.Roaming, @"AppData\Roaming"), (Places.Local, @"AppData\Local"), (Places.LocalLow, @"AppData\LocalLow"),
                     (Places.LocalPrograms, @"AppData\Local\Programs"), (Places.ProgramData, "ProgramData") })
        {
            foreach (var sub in SubFolders(place))
            {
                var n = Norm(Path.GetFileName(sub));
                if (strong.Contains(n)) folders.Add((sub, $"It's in {label} and has the app's name.", false, false));
                else if (weak.Contains(n)) folders.Add((sub, $"It's in {label} and has part of the app's name.", false, true));
                else if (makers.Contains(n) && !IsLinkEntry(sub))      // never look through a link
                    foreach (var inner in SubFolders(sub))
                        if (Norm(Path.GetFileName(inner)) is var inn && (strong.Contains(inn) || weak.Contains(inn)))
                            folders.Add((inner, $"It's in {label}, in the folder of the app's maker, and has the app's name.", false, false));
            }
        }
        // one entry per folder; a folder inside another one found is part of it
        folders = folders.GroupBy(f => Clean(f.path), StringComparer.OrdinalIgnoreCase).Select(g => g.OrderByDescending(f => f.fromLocation).First()).ToList();
        folders = folders.Where(f => !folders.Any(o => !Same(o.path, f.path) && IsIn(f.path, o.path))).ToList();
        foreach (var (path, why, fromLocation, isWeak) in folders)
        {
            var (item, alone) = LookAtFolder(path, why, fromLocation, isWeak, before, others, startups);
            if (item is not null) items.Add(item);
            if (alone is not null) left.Add(alone);
        }

        // ---- shortcuts ----
        // (a "folder" many apps share, like a whole drive, would make every broken shortcut on the PC look like this app's)
        // shortcuts and startup entries are only "sure" when the install folder really carries the app's name and PitStop saw them work before
        bool locationSure = before.Location is { } lsure && !IsShared(lsure) && LocationNamed(before);
        var notedLinks = before.Shortcuts.Select(Clean).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (before.Location is { } where && !IsShared(where))
        {
            var dead = new List<(string lnk, bool common)>();
            foreach (var (lnk, target) in Shortcuts())
            {
                if (target is null) continue;                      // PitStop can't read where it leads: can't tell, so it's not offered
                if (InStartupFolder(lnk)) continue;                // those are startup entries, handled below
                if (Path.GetPathRoot(target) is not { Length: > 0 } troot || !Directory.Exists(troot)) continue;   // a drive that isn't there now: can't tell
                if (!IsIn(target, where)) continue;               // only shortcuts that lead into the app's own folder
                if (File.Exists(target) || Directory.Exists(target)) continue;   // still leads somewhere real
                dead.Add((lnk, IsIn(lnk, Places.CommonStartMenu) || IsIn(lnk, Places.PublicDesktop)));
            }
            var deadSet = dead.Select(d => Clean(d.lnk)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var asFolder = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // a Start menu folder that holds nothing but this app's dead shortcuts goes as one folder
            foreach (var group in dead.GroupBy(d => Path.GetDirectoryName(Clean(d.lnk))!, StringComparer.OrdinalIgnoreCase))
            {
                var dir = group.Key;
                bool inMenu = (IsIn(dir, Places.StartMenu) && !Same(dir, Places.StartMenu)) || (IsIn(dir, Places.CommonStartMenu) && !Same(dir, Places.CommonStartMenu));
                if (!inMenu || IsShared(dir) || !OnlyDeadShortcuts(dir, deadSet)) continue;
                if (folders.Any(f => IsIn(dir, f.path) || IsIn(f.path, dir))) continue;   // already part of a folder above
                var (bytes, partial, link, _, _, cantTell) = Measure(dir);
                if (link) { left.Add(new(Path.GetFileName(dir), dir, "It holds a link to another place, so PitStop left it alone.")); continue; }
                if (cantTell is not null) { left.Add(new(Path.GetFileName(dir), dir, cantTell)); continue; }
                foreach (var d in group) asFolder.Add(Clean(d.lnk));
                bool allNoted = group.All(d => notedLinks.Contains(Clean(d.lnk)));
                items.Add(new("f:" + Clean(dir), KindMenuFolder, Path.GetFileName(dir), Clean(dir), bytes, partial,
                    $"A Start menu folder that only holds shortcuts to {before.Name}'s old folder, which is gone." + (locationSure && allNoted ? "" : " " + NotSeenWorking),
                    locationSure && allNoted, null, null, group.First().common ? AdminWhy : BinBlock(dir, bytes)));
            }
            foreach (var (lnk, common) in dead.Where(d => !asFolder.Contains(Clean(d.lnk))))
            {
                long? size = null;
                try { size = new FileInfo(lnk).Length; } catch { }
                var place = IsIn(lnk, Places.Desktop) || IsIn(lnk, Places.PublicDesktop) ? "on the desktop" : "in the Start menu";
                bool sureLink = locationSure && notedLinks.Contains(Clean(lnk));
                items.Add(new("f:" + Clean(lnk), KindShortcut, Path.GetFileNameWithoutExtension(lnk), Clean(lnk), size, false,
                    $"A shortcut {place} that leads into {before.Name}'s old folder, which is gone." + (sureLink ? "" : " " + NotSeenWorking),
                    sureLink, null, null, common ? AdminWhy : BinBlock(lnk, size)));
            }
        }

        // ---- startup entries ----
        foreach (var s in startups)
        {
            if (s.FilePath is not { } file || !s.Enabled) continue;
            bool noted = before.Startup.Any(x => x.Id == s.Id && x.File is { } f && Same(f, file));
            bool inside = before.Location is { } l && !IsShared(l) && IsIn(file, l);
            if (!(noted || inside) || File.Exists(file)) continue;
            if (Path.GetPathRoot(file) is not { Length: > 0 } sroot || !Directory.Exists(sroot)) continue;   // a drive that isn't there now: can't tell
            bool sureStart = noted && locationSure;
            items.Add(new("s:" + s.Id, KindStartup, s.Name, file, null, false,
                $"It starts {Path.GetFileName(file)}, which was {before.Name}'s and is gone. It's only switched off, like Task Manager does, so it can be switched back on."
                + (sureStart ? "" : " PitStop didn't see it start the app before it was removed, so it's not sure."), sureStart, null, null,
                s.AllUsers ? "It starts for everyone on this PC, and switching it off needs admin rights, so PitStop leaves it. You can switch it off on the Startup screen." : null));
        }

        // one entry per thing; each id also carries how sure PitStop is and its mark, so a pick made on an older look
        // isn't acted on if that changed (Clean then says "look again")
        var final = items.OrderBy(i => KindOrder(i.Kind)).GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .Select(i => i with { Id = i.Id + FpMark + (i.Sure ? "sure" : "unsure") + "/" + (i.Mark ?? "-") + (i.Blocked is null ? "" : "/blocked") })
            .OrderBy(i => i.Blocked is not null).ThenBy(i => KindOrder(i.Kind)).ThenByDescending(i => i.Bytes ?? 0).ToList();
        return new(before.Name, final, left, null);
    }

    const string FpMark = "|#";
    /// <summary>The id without what was added for the check above: "f:" + path, or "s:" + the startup entry's id.</summary>
    static string BaseId(string id) => id.LastIndexOf(FpMark, StringComparison.Ordinal) is var k and >= 0 ? id[..k] : id;

    const string NotSeenWorking = "PitStop didn't see it work before the app was removed, so it may have been broken already, or belong to something else.";

    /// <summary>Why the Recycle Bin can't take it, or null.</summary>
    string? BinBlock(string path, long? bytes)
    {
        long? room;
        try { room = BinRoom(path); } catch { room = 0; }
        if (room is not { } r) return null;
        if (r <= 0) return "The Recycle Bin on its drive can't take it (it's off there, or set to delete for good), so PitStop leaves it.";
        if (bytes is { } b && b > r) return "It's too big for the Recycle Bin on its drive, and PitStop never deletes anything for good, so it leaves it.";
        return null;
    }

    const string AdminWhy = "Moving it needs admin rights, so PitStop leaves it. You can remove it yourself in File Explorer.";

    static int KindOrder(string k) => k switch { KindFolder => 0, KindMenuFolder => 1, KindShortcut => 2, _ => 3 };

    (LeftoverItem? item, LeftAlone? alone) LookAtFolder(string path, string why, bool fromLocation, bool weak, AppSnapshot before, List<InstalledApp> others, List<StartupItem> startups)
    {
        var full = Clean(path);
        var leaf = Path.GetFileName(full);
        LeftAlone Alone(string reason) => new(leaf, full, reason);

        if (IsShared(full)) return (null, Alone("Many apps share this folder, so PitStop never offers it."));
        if (IsLinkEntry(full)) return (null, Alone("It's a link to another place, so PitStop left it alone."));
        if (LinkAbove(full)) return (null, Alone("PitStop can only reach it through a link to another place, so it left it alone."));
        if (!PathGuard.IsPlain(full)) return (null, Alone("Its name ends in a dot or a space, which Windows handles oddly, so PitStop left it alone."));
        if (!string.IsNullOrEmpty(Places.Users) && IsIn(full, Places.Users) && !IsIn(full, Places.Profile) && !IsIn(full, Places.PublicDesktop) && !IsIn(full, Path.Combine(Places.Users, "Public")))
            return (null, Alone("It's in another person's user folder, so PitStop won't touch it."));

        // another installed app uses it, or has the same or a close name
        var n = Norm(leaf);
        foreach (var o in others)
        {
            if (o.Location is { } ol && (IsIn(ol, full) || IsIn(full, ol))) return (null, Alone($"{o.Name} is installed there, or right next to it."));
            var on = Norm(o.Group);
            if (on.Length > 0 && (on == n || Norm(o.Name) == n || (o.Location is { } l2 && Norm(Path.GetFileName(Clean(l2))) == n)))
                return (null, Alone($"{o.Name} is still installed and has the same name."));
            if (o.Publisher is { } op && n.Length > 0 && (Norm(StripMaker(op)) == n || Norm(op) == n))
                return (null, Alone($"It's named after {op}, which also made {o.Name}, so it may be shared."));
        }
        foreach (var s in startups)
            if (s.FilePath is { } f && IsIn(f, full) && File.Exists(f)) return (null, Alone($"{s.Name} still starts with Windows from there."));

        var (bytes, partial, link, mark, markNote, cantTell) = Measure(full);
        if (link) return (null, Alone("It holds a link to another place inside it, so PitStop left the whole folder alone."));
        if (cantTell is not null) return (null, Alone(cantTell));

        // how sure: the install folder PitStop noted is sure; a name match is sure only if the name is long and nothing else is close
        bool sure = fromLocation;
        string? unsure = null;
        if (fromLocation)
        {
            // the folder Windows gave should carry the app's whole name; if it doesn't, it may be a folder the app only installed into
            if (!LocationNamed(before)) { sure = false; unsure = "Its name isn't the app's name, so it may hold other things too."; }
        }
        else if (weak) unsure = "Its name is only part of the app's name, so it could belong to something else.";
        else if (n.Length < 6) unsure = "The name is short, so it could belong to something else.";
        // an installed app with a close name (a newer version, a beta) could use the same folders
        var gone = Norm(before.Group);
        var close = others.FirstOrDefault(o => { var on = Norm(o.Group); return on.Length >= 3 && (on.StartsWith(n) || n.StartsWith(on) || (gone.Length >= 4 && (on.StartsWith(gone) || gone.StartsWith(on)))); });
        if (close is not null) unsure = $"{close.Name} is installed and has a similar name.";
        sure = unsure is null;
        bool inAppData = IsIn(full, Places.Roaming) || IsIn(full, Places.Local) || IsIn(full, Places.LocalLow);
        if (mark is null && inAppData && !IsIn(full, Places.LocalPrograms))
        {
            if (IsIn(full, Places.LocalLow) || LooksLikeGame(before.Location))
            { mark = MarkSaves; markNote = "Games often keep their saves in a folder like this. Check before you tick it."; }
            else { mark = MarkSettings; markNote = "This is where the app kept its settings. If you install it again, it starts fresh."; }
        }
        // an install folder that isn't clearly this app's own can hold anything (a whole games folder, say): shown, never tickable
        string? blocked = Places.NeedAdmin.Any(a => IsIn(full, a)) ? AdminWhy
            : fromLocation && !LocationNamed(before) ? "It may hold other apps or your own files, so PitStop leaves it. You can look for yourself in File Explorer."
            : BinBlock(full, bytes);
        var shown = unsure is null ? why : why + " " + unsure;
        return (new("f:" + full, KindFolder, leaf, full, bytes, partial, shown, sure, mark, markNote, blocked), null);
    }

    // ---------- after the uninstall: removing what the owner ticked ----------

    sealed record Planned(string App, List<string>? Folders, List<string>? Files);
    sealed record Moved(string App, List<BinEntry>? Entries);

    public sealed record CleanResult(Change? Change, Change? StartupChange, int Moved, long Bytes, List<(string name, string why)> Skipped, LeftoverScan Scan);

    /// <summary>
    /// Moves the ticked folders and shortcuts to the Recycle Bin and switches the ticked startup entries off. Everything is
    /// looked for again first, and only what is still offered now (and can be ticked) is touched. Recorded in History first.
    /// </summary>
    public CleanResult Clean(string changeId, IReadOnlyCollection<string> ids, nint owner = 0)
    {
        var scan = Find(changeId);
        var skipped = new List<(string, string)>();
        if (scan.Refusal is not null) return new(null, null, 0, 0, [(scan.AppName, scan.Refusal)], scan);
        var byId = scan.Items.GroupBy(i => i.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var picked = new List<LeftoverItem>();
        foreach (var id in ids.Distinct())
        {
            if (!byId.TryGetValue(id, out var it))
            {
                var b = BaseId(id);
                skipped.Add((b.Length > 2 ? Path.GetFileName(b[2..]) : b,
                    scan.Items.Any(i => BaseId(i.Id) == b) ? "It changed since you looked (how sure PitStop is, or what it may hold). Look again before you pick it."
                                                           : "PitStop doesn't offer it any more. Look again to see it as it is now."));
            }
            else if (it.Blocked is not null) skipped.Add((it.Name, it.Blocked));
            else picked.Add(it);
        }
        var folders = picked.Where(i => i.Kind is KindFolder or KindMenuFolder).Select(i => i.Path).ToList();
        var files = picked.Where(i => i.Kind == KindShortcut).Select(i => i.Path).ToList();
        var starts = picked.Where(i => i.Kind == KindStartup).Select(i => BaseId(i.Id)[2..]).ToList();

        Change? change = null; int moved = 0; long bytes = 0;
        if (folders.Count + files.Count > 0)
        {
            var lines = picked.Where(i => i.Kind != KindStartup).Select(i => $"{i.Name} ({i.Kind.ToLowerInvariant()})").ToList();
            change = history.Begin(ChangeKind, $"Moved what {scan.AppName} left behind to the Recycle Bin", lines, new Planned(scan.AppName, folders, files));
            var roots = new[] { Places.Roaming, Places.Local, Places.LocalLow, Places.LocalPrograms, Places.StartMenu, Places.Desktop }
                .Where(r => !string.IsNullOrEmpty(r)).Select(r => new TrustedRoot(r)).ToList();
            (List<BinEntry> m, List<(string path, string why)> s) r;
            bool broke = false;
            try { r = ToBin(folders, files, owner, roots, LastLook); }
            catch (Exception ex) { broke = true; r = ([], folders.Concat(files).Select(p => (p, "Something went wrong while moving it: " + ex.Message)).ToList()); }
            moved = r.m.Count;
            // Windows may not note a whole folder's size in the Recycle Bin: then use the size PitStop measured
            bytes = r.m.Sum(e => e.Size > 0 ? e.Size : picked.FirstOrDefault(i => Same(i.Path, e.Original))?.Bytes ?? 0);
            skipped.AddRange(r.s.Select(x => (Path.GetFileName(x.path), x.why)));
            int asked = folders.Count + files.Count;
            var state = moved == 0 ? ChangeState.Failed : moved >= asked && r.s.Count == 0 ? ChangeState.Done : ChangeState.PartlyDone;
            change = history.Finish(change.Id, state,
                r.s.Count == 0 ? $"{Explain.Bytes(bytes)} moved. Space is freed when you empty the Recycle Bin." : $"{moved} moved, {r.s.Count} left alone.",
                // if it broke halfway, PitStop doesn't know what moved: no list, so undo looks in the Recycle Bin for everything planned
                new Moved(scan.AppName, broke ? null : r.m));
        }
        Change? startupChange = null;
        if (starts.Count > 0)
        {
            var (sc, problems) = TurnOffStartup(starts);
            startupChange = sc;
            skipped.AddRange(problems.Select(p => ("Startup", p)));
        }
        return new(change, startupChange, moved, bytes, skipped, Find(changeId));
    }

    /// <summary>The last look, right before a folder moves (its parent folder is held, so the folder itself can't be swapped now).</summary>
    string? LastLook(string real)
    {
        if (IsShared(real)) return "Many apps share this folder, so PitStop left it alone.";
        if (IsLinkEntry(real)) return "It's now a link to another place, so PitStop left it alone.";
        if (!Directory.Exists(real)) return null;
        var m = Measure(real);
        if (m.link) return "Something put a link to another place inside it, so PitStop left it alone.";
        if (m.cantTell is not null) return m.cantTell;
        return BinBlock(real, m.bytes);
    }

    static (List<BinEntry>, List<(string, string)>) RealToBin(IReadOnlyList<string> folders, IReadOnlyList<string> files, nint owner, IReadOnlyCollection<TrustedRoot> roots, Func<string, string?> lastLook)
    {
        var (m1, s1) = folders.Count > 0 ? RecycleBin.RecycleFolders(folders, owner, roots, lastLook) : ([], []);
        var (m2, s2) = files.Count > 0 ? RecycleBin.Recycle(files, owner, roots) : ([], []);
        return ([.. m1, .. m2], [.. s1, .. s2]);
    }

    public (bool ok, string note) Undo(Change c)
    {
        var data = History.Read<Moved>(c);
        if (data.Entries is null)
        {
            // PitStop stopped before it noted what moved: find what was planned in the Recycle Bin instead
            var plan = History.Read<Planned>(c);
            var all = (plan.Folders ?? []).Concat(plan.Files ?? []).Where(p => !File.Exists(p) && !Directory.Exists(p));
            data = data with { Entries = RecycleBin.FindInBin(all, c.When.ToUniversalTime().AddSeconds(-2)).Values.ToList() };
            if (data.Entries.Count == 0) return (true, "Nothing from this change was in the Recycle Bin, so there was nothing to put back.");
        }
        var (n, problems) = FromBin(data.Entries);
        return problems.Count == 0
            ? (true, $"Put back {n} of {data.App}'s leftover{(n == 1 ? "" : "s")} where they were.")
            : (false, $"Put back {n} of {data.Entries.Count}. " + string.Join(" ", problems.Take(5)) + (problems.Count > 5 ? $" (+{problems.Count - 5} more)" : ""));
    }

    // ---------- looking at folders ----------

    static readonly HashSet<string> SaveNames = new(StringComparer.OrdinalIgnoreCase)
        { "save", "saves", "savegame", "savegames", "saved", "savedata", "save data", "saved games", "profiles", "userdata", "user data", "worlds", "backups", "replays", "recordings", "screenshots" };
    static readonly HashSet<string> SaveExt = new(StringComparer.OrdinalIgnoreCase) { ".sav", ".save", ".sl2", ".ess", ".rpgsave", ".savegame" };
    static readonly HashSet<string> OwnFileExt = new(StringComparer.OrdinalIgnoreCase)
        { ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp", ".pdf", ".psd", ".kra", ".xcf", ".blend", ".mp4", ".mov", ".mkv", ".wav", ".flac", ".mp3", ".obsidian" };

    /// <summary>Code projects and Obsidian vaults are never offered, whatever folder they're in.</summary>
    static readonly HashSet<string> ProjectDirs = new(StringComparer.OrdinalIgnoreCase) { ".git", ".obsidian", ".godot" };

    /// <summary>
    /// Size, without ever following a link. link = something inside is a link (then the folder isn't offered).
    /// partial = part of it couldn't be read. mark = it may hold saves or the owner's own files.
    /// </summary>
    internal static (long? bytes, bool partial, bool link, string? mark, string? note, string? cantTell) Measure(string dir)
    {
        long bytes = 0; bool partial = false; int seen = 0; string? mark = null, note = null;
        var opts = new EnumerationOptions { RecurseSubdirectories = false, IgnoreInaccessible = false, AttributesToSkip = 0, ReturnSpecialDirectories = false };
        var stack = new Stack<string>();
        stack.Push(dir);
        bool readTop = false;
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(d).EnumerateFileSystemInfos("*", opts).ToList(); }
            catch
            {
                // can't look inside: can't tell whether there's a link in there either
                return (null, true, false, mark, note, d == dir ? "PitStop couldn't look inside it, so it can't tell what's there and left it alone."
                    : "PitStop couldn't look inside part of it, so it can't tell what's there and left it alone.");
            }
            if (d == dir) readTop = true;
            foreach (var e in entries)
            {
                if (++seen > MaxEntries) return (null, true, false, mark, note, "It holds too many files for PitStop to check them all, so it left it alone.");
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && IsLinkEntry(e.FullName)) return (bytes, partial, true, mark, note, null);
                if (e is DirectoryInfo ? ProjectDirs.Contains(e.Name) : e.Name.Equals("project.godot", StringComparison.OrdinalIgnoreCase))
                    return (bytes, partial, false, MarkFiles, note, $"It holds a project or notes of yours ({e.Name}), so PitStop left it alone.");
                if (e is DirectoryInfo sub)
                {
                    if (mark != MarkSaves && SaveNames.Contains(sub.Name)) { mark = MarkSaves; note = $"May hold game saves or your own files: it has a folder named {sub.Name}. Check before you tick it."; }
                    stack.Push(sub.FullName);
                }
                else if (e is FileInfo f)
                {
                    try { bytes += f.Length; } catch { partial = true; }
                    if (mark is null && SaveExt.Contains(f.Extension)) { mark = MarkSaves; note = $"May hold game saves: it has a file named {f.Name}. Check before you tick it."; }
                    else if (mark is null && OwnFileExt.Contains(f.Extension)) { mark = MarkFiles; note = $"May hold your own files: it has a file named {f.Name}. Check before you tick it."; }
                }
            }
        }
        return (readTop ? bytes : null, partial, false, mark, note, readTop ? null : "PitStop couldn't look inside it, so it can't tell what's there and left it alone.");
    }

    /// <summary>A link (junction, symbolic link, mount point). OneDrive files and other marked files that aren't links don't count.</summary>
    static bool IsLinkEntry(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) == 0) return false;
            return !OperatingSystem.IsWindows() || FileIdentity.IsLink(path);
        }
        catch { return true; }      // can't tell: treat it as a link, so nothing is offered
    }

    /// <summary>Is any folder above it (up to the drive) a link? Then it's really somewhere else.</summary>
    static bool LinkAbove(string path)
    {
        for (var d = Path.GetDirectoryName(Clean(path)); !string.IsNullOrEmpty(d) && Path.GetPathRoot(d) is { } root && !Same(d, root); d = Path.GetDirectoryName(d))
            if (IsLinkEntry(d)) return true;
        return false;
    }

    /// <summary>Was the app installed where games go (a Steam library, a Games folder)?</summary>
    static bool LooksLikeGame(string? location) =>
        location is not null && Clean(location).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Any(p => p.Equals("steamapps", StringComparison.OrdinalIgnoreCase) || Norm(p).EndsWith("games") || Norm(p) == "game");

    bool IsShared(string path)
    {
        var full = Clean(path);
        if (Path.GetPathRoot(full) is { } root && Same(full, root)) return true;
        // the shared folder itself, or a folder that holds one
        return Places.Shared.Any(s => IsIn(s, full))
            || new[] { Places.Roaming, Places.Local, Places.LocalLow, Places.LocalPrograms, Places.ProgramData, Places.StartMenu, Places.CommonStartMenu, Places.Desktop, Places.PublicDesktop }
                .Where(s => !string.IsNullOrEmpty(s)).Any(s => IsIn(s, full))
            || SharedNames.Contains(Path.GetFileName(full));
    }

    static readonly HashSet<string> SharedNames = new(StringComparer.OrdinalIgnoreCase)
        { "Common Files", "Microsoft", "Windows", "Temp", "Packages", "Programs", "Microsoft Shared", "Package Cache", "Installer", "Downloaded Installations", "Desktop", "Documents", "Startup" };

    bool InStartupFolder(string lnk) =>
        new[] { Places.StartMenu, Places.CommonStartMenu }.Where(s => !string.IsNullOrEmpty(s)).Any(s => IsIn(lnk, Path.Combine(s, "Startup")));

    bool OnlyDeadShortcuts(string dir, HashSet<string> dead)
    {
        try
        {
            foreach (var e in Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = 0 }))
            {
                if (Directory.Exists(e)) continue;
                if (Path.GetFileName(e).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                if (!dead.Contains(Clean(e))) return false;
            }
            return true;
        }
        catch { return false; }
    }

    IEnumerable<(string lnk, string? target)> Shortcuts(DateTime? stopAt = null)
    {
        int n = 0;
        foreach (var (place, deep) in new[] { (Places.StartMenu, true), (Places.CommonStartMenu, true), (Places.Desktop, false), (Places.PublicDesktop, false) })
        {
            if (string.IsNullOrEmpty(place) || !Directory.Exists(place)) continue;
            List<string> found;
            try
            {
                found = Directory.EnumerateFiles(place, "*.lnk", new EnumerationOptions
                { RecurseSubdirectories = deep, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, MaxRecursionDepth = 4 }).ToList();
            }
            catch { continue; }
            foreach (var lnk in found)
            {
                if (++n > MaxShortcuts || (stopAt is { } t && DateTime.UtcNow > t)) yield break;
                string? target = null;
                try { target = ShortcutTarget(lnk); } catch { }
                yield return (Clean(lnk), target);
            }
        }
    }

    static IEnumerable<string> SubFolders(string place)
    {
        if (string.IsNullOrEmpty(place) || !Directory.Exists(place)) return [];
        // a name ending in a dot or space would turn into another folder's name: such folders are skipped
        try { return Directory.EnumerateDirectories(place, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }).Where(PathGuard.IsPlain).Select(Clean).ToList(); }
        catch { return []; }
    }

    // ---------- names ----------

    /// <summary>Words that are too common to say a folder is one app's.</summary>
    static readonly HashSet<string> CommonWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "update", "updater", "updates", "temp", "cache", "data", "logs", "log", "config", "settings", "common", "shared", "microsoft", "windows", "app", "apps",
        "games", "game", "program", "programs", "launcher", "driver", "drivers", "tools", "tool", "user", "users", "packages", "crashdumps", "downloads", "setup",
        "installer", "client", "service", "helper", "plugin", "plugins", "runtime", "system", "default", "local", "roaming", "locallow", "backup", "profile",
        "desktop", "documents", "music", "video", "videos", "pictures", "player", "browser", "editor", "studio", "manager", "assistant", "support", "software",
        // folder names an install folder often has that say nothing about which app it is
        "application", "current", "bin", "win64", "win32", "x64", "x86", "release", "latest", "main", "binaries", "files", "install", "installed",
    };

    /// <summary>The app's own names, squashed ("Some App 2" → "someapp2"). Short and common names are left out.</summary>
    static HashSet<string> StrongNames(AppSnapshot s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Norm(s.Group), Norm(s.Name) };
        set.RemoveWhere(n => n.Length < 4 || CommonWords.Contains(n));
        return set;
    }

    /// <summary>
    /// Names that are only part of the app's: the app's name without its maker's ("Maker App" → "App"), and its install folder's
    /// name. A folder found by one of these is only "not sure", unless it's inside the maker's own folder.
    /// </summary>
    static HashSet<string> WeakNames(AppSnapshot s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (s.Location is { } l) set.Add(Norm(Path.GetFileName(Clean(l))));
        if (s.Publisher is { } p && Norm(StripMaker(p)) is { Length: > 0 } pn && Norm(s.Group) is var g && g.StartsWith(pn) && g.Length > pn.Length)
            set.Add(g[pn.Length..]);
        set.RemoveWhere(n => n.Length < 4 || CommonWords.Contains(n));
        set.ExceptWith(StrongNames(s));
        return set;
    }

    /// <summary>
    /// Does the install folder carry the app's whole name ("Orbit Paint" for "Orbit Paint 2.1")? A part of it ("Paint") counts only
    /// when the folder sits in the maker's own folder (Acme\Paint). A folder named after the maker, or something general ("Tools",
    /// "Application"), doesn't.
    /// </summary>
    static bool LocationNamed(AppSnapshot s)
    {
        if (s.Location is not { } l) return false;
        var full = Clean(l);
        var n = Norm(Path.GetFileName(full));
        if (n.Length == 0) return false;
        // the app's name must be most of the folder's name: "Nova" doesn't make "Nova Entertainment Games" its own folder
        if (StrongNames(s).Any(a => n.Contains(a) && a.Length * 3 >= n.Length * 2)) return true;
        var part = WeakNames(s);
        part.Remove(n);       // the folder's own name says nothing about itself
        var parent = Norm(Path.GetFileName(Path.GetDirectoryName(full) ?? ""));
        var maker = s.Publisher is { } p ? new[] { Norm(StripMaker(p)), Norm(p), Norm(p.Split(',')[0]) } : [];
        return part.Any(a => n.Contains(a)) && parent.Length >= 3 && maker.Contains(parent);
    }

    static HashSet<string> MakerNames(AppSnapshot s)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (s.Publisher is { } p) { set.Add(Norm(StripMaker(p))); set.Add(Norm(p)); set.Add(Norm(p.Split(',')[0])); }
        if (s.Location is { } l && Path.GetDirectoryName(Clean(l)) is { } parent) set.Add(Norm(Path.GetFileName(parent)));
        set.RemoveWhere(n => n.Length < 3 || CommonWords.Contains(n));
        return set;
    }

    /// <summary>"Some Maker, Inc." → "Some Maker".</summary>
    internal static string StripMaker(string publisher) => MakerEnd().Replace(publisher, "").Trim(' ', ',', '.', '-');

    /// <summary>Letters and digits only, lower case.</summary>
    internal static string Norm(string? s) => s is null ? "" : new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    [GeneratedRegex(@"([,.\s]+(inc|incorporated|llc|ltd|limited|corp|corporation|co|gmbh|ag|sa|s\.a|bv|b\.v|ab|oy|plc|pty|srl|kk|software|technologies|technology|studios|games|entertainment|interactive)\.?)+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex MakerEnd();

    // ---------- paths ----------

    static string Clean(string p)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)); } catch { return p; }
    }
    static bool Same(string a, string b) => string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
    /// <summary>Is path the folder itself or inside it?</summary>
    internal static bool IsIn(string path, string folder)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder)) return false;
        string p = Clean(path), f = Clean(folder);
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase)
            && (p.Length == f.Length || f.EndsWith(Path.DirectorySeparatorChar) || p[f.Length] == Path.DirectorySeparatorChar || p[f.Length] == Path.AltDirectorySeparatorChar);
    }
}
