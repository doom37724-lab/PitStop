using System.Buffers.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PitStop.Core;

/// <summary>
/// How the admin helper answers. The exit code is the ONLY thing it reports back: PitStop's own code never writes a file here, because a
/// file written with admin rights into a folder any program can change could be steered somewhere else.
/// (.NET itself can still be told to write a log before this code runs: see docs/admin-rights.md, gap 2.)
/// Codes start at 101 so they can't be mixed up with the codes Windows or .NET use when a program crashes.
/// </summary>
public enum AdminExit
{
    Done = 0,
    // refused: nothing was changed
    TooLong = 101, Unreadable = 102, UnknownField = 103, UnknownJob = 104, NothingToDo = 105, UnknownItem = 106,
    Duplicate = 107, BadName = 108, BadSwitch = 109, NotAdmin = 110,
    // tried, but it didn't work
    StartupFailed = 120, CleanerMissing = 121, CleanerDidNotStart = 122, CleanerTimedOut = 123, CleanerFailed = 124,
    Unexpected = 199,
}

/// <summary>
/// One job for PitStop's admin helper. The whole job travels on the command line (nothing can change it between the owner's
/// Yes and the work), is decoded once, checked against a fixed list, and only the checked copy is ever used.
/// There are exactly two jobs: all-users startup switches, and Windows leftovers by their known ids.
/// </summary>
public sealed class AdminTask
{
    public const string Flag = "--admin-job";
    /// <summary>Windows' "run as administrator" is only said to carry about 2,048 characters; this leaves room for the flag and the program's path.</summary>
    public const int MaxLength = 1800;
    /// <summary>File names stop at 255 characters, so a longer startup entry isn't a normal one.</summary>
    public const int MaxName = 260;

    public IReadOnlyList<RegWrite> Writes { get; }
    public IReadOnlyList<string> Ids { get; }
    AdminTask(IReadOnlyList<RegWrite> writes, IReadOnlyList<string> ids) { Writes = writes; Ids = ids; }

    // ---------- what travels on the command line ----------

    sealed record Wire(
        [property: JsonPropertyName("v")] int Version,
        [property: JsonPropertyName("job")] string Job,
        [property: JsonPropertyName("switches")] List<WireSwitch>? Switches = null,
        [property: JsonPropertyName("ids")] List<string>? Ids = null);
    /// <summary>List = the short name of one of the three all-users lists, never a registry path. Bytes null = remove the switch.</summary>
    sealed record WireSwitch(
        [property: JsonPropertyName("in")] string List,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("to")] byte[]? Bytes);

    const string StartupJob = "startup", LeftoversJob = "leftovers";
    // Strict: unknown fields, the same field twice, missing fields and wrong capitals are all refused
    static readonly JsonSerializerOptions Strict = new(JsonSerializerOptions.Strict) { MaxDepth = 4 };
    static readonly JsonSerializerOptions AllowExtra = new(Strict) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip };
    static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---------- normal copy: make a job ----------

    public static (AdminExit result, string? code) ForStartup(IReadOnlyList<RegWrite> writes)
    {
        var check = Check(writes);
        return check != AdminExit.Done ? (check, null)
            : Pack(new Wire(1, StartupJob, writes.Select(w => new WireSwitch(Startup.AdminListFor(w.Key)!, w.Name, w.Bytes)).ToList()));
    }

    public static (AdminExit result, string? code) ForLeftovers(IReadOnlyList<string> ids)
    {
        var check = Check(ids);
        return check != AdminExit.Done ? (check, null) : Pack(new Wire(1, LeftoversJob, Ids: ids.ToList()));
    }

    static (AdminExit, string?) Pack(Wire w)
    {
        var code = Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(w, Compact));
        return code.Length > MaxLength ? (AdminExit.TooLong, null) : (AdminExit.Done, code);
    }

    // ---------- admin copy: read and check it ----------

    /// <summary>Decodes a job once and checks it. The task is only returned when everything in it is allowed.</summary>
    public static (AdminExit result, AdminTask? task) Read(string? code)
    {
        if (string.IsNullOrEmpty(code)) return (AdminExit.NothingToDo, null);
        if (code.Length > MaxLength) return (AdminExit.TooLong, null);
        if (!code.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) return (AdminExit.Unreadable, null);

        byte[] json;
        try { json = Base64Url.DecodeFromChars(code); } catch (FormatException) { return (AdminExit.Unreadable, null); }
        Wire? w;
        try { w = JsonSerializer.Deserialize<Wire>(json, Strict); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            // only to give the right reason: if the same text reads fine once extra fields are allowed, an extra field was the problem
            try { return (JsonSerializer.Deserialize<Wire>(json, AllowExtra) is null ? AdminExit.Unreadable : AdminExit.UnknownField, null); }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return (AdminExit.Unreadable, null); }
        }
        if (w is null || w.Version != 1) return (AdminExit.Unreadable, null);

        switch (w.Job)
        {
            case StartupJob:
                if (w.Ids is not null) return (AdminExit.UnknownField, null); // belongs to the other job
                var writes = new List<RegWrite>();
                foreach (var s in w.Switches ?? [])
                {
                    if (s is null) return (AdminExit.Unreadable, null);
                    if (Startup.AdminKeyFor(s.List) is not { } key) return (AdminExit.UnknownItem, null);
                    writes.Add(new RegWrite(true, key, s.Name, s.Bytes));
                }
                var okWrites = Check(writes);
                return okWrites == AdminExit.Done ? (okWrites, new AdminTask(writes, [])) : (okWrites, null);
            case LeftoversJob:
                if (w.Switches is not null) return (AdminExit.UnknownField, null);
                var ids = w.Ids ?? [];
                var okIds = Check(ids);
                return okIds == AdminExit.Done ? (okIds, new AdminTask([], ids)) : (okIds, null);
            default: return (AdminExit.UnknownJob, null);
        }
    }

    static AdminExit Check(IReadOnlyList<RegWrite> writes)
    {
        if (writes.Count == 0) return AdminExit.NothingToDo;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // Windows ignores capitals in these names too
        foreach (var w in writes)
        {
            var one = CheckWrite(w);
            if (one != AdminExit.Done) return one;
            if (!seen.Add(Startup.AdminListFor(w.Key) + "|" + w.Name)) return AdminExit.Duplicate;
        }
        return AdminExit.Done;
    }

    static AdminExit Check(IReadOnlyList<string> ids) =>
        ids.Count == 0 ? AdminExit.NothingToDo
        : !ids.All(i => i is not null && SystemCleanup.IsKnownId(i)) ? AdminExit.UnknownItem
        : ids.Distinct().Count() != ids.Count ? AdminExit.Duplicate : AdminExit.Done;

    /// <summary>One startup switch: an all-users list PitStop knows, a sensible name, and 12 bytes (or none = remove the switch).</summary>
    public static AdminExit CheckWrite(RegWrite w)
    {
        if (!w.Machine || Startup.AdminListFor(w.Key) is null) return AdminExit.UnknownItem;
        if (string.IsNullOrEmpty(w.Name) || w.Name.Length > MaxName || w.Name.Any(char.IsControl) || HasBrokenCharacter(w.Name)) return AdminExit.BadName;
        return w.Bytes is null || w.Bytes.Length == 12 ? AdminExit.Done : AdminExit.BadSwitch; // any 12 bytes: undo puts back whatever was there before
    }

    /// <summary>Half of a two-part character would turn into another character on the way, and so name a different entry.</summary>
    static bool HasBrokenCharacter(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (!char.IsSurrogate(s[i])) continue;
            if (i + 1 >= s.Length || !char.IsSurrogatePair(s[i], s[i + 1])) return true;
            i++;
        }
        return false;
    }

    // ---------- admin copy: do it ----------

    /// <summary>The whole admin helper: read, check, do, answer with an exit code. This code never writes a file and never throws.</summary>
    public static AdminExit RunHelper(string? code) => RunHelper(code, Environment.IsPrivilegedProcess,
        t => t.Writes.Count > 0 ? (Startup.Apply(t.Writes).ok ? AdminExit.Done : AdminExit.StartupFailed) : SystemCleanup.RunCleaner(t.Ids));

    /// <summary>The same, with the "has admin rights?" answer and the work itself handed in, so tests never change the PC.</summary>
    public static AdminExit RunHelper(string? code, bool isAdmin, Func<AdminTask, AdminExit> work)
    {
        try
        {
            var (result, task) = Read(code);
            return task is null ? result : !isAdmin ? AdminExit.NotAdmin : work(task);
        }
        catch { return AdminExit.Unexpected; }
    }

    // ---------- plain words ----------

    /// <summary>What an exit code means, in plain words for the owner.</summary>
    public static string Explain(int exitCode) => (AdminExit)exitCode switch
    {
        AdminExit.Done => "Done.",
        AdminExit.TooLong => "That's too much for one admin step, so nothing was changed. Pick fewer and try again.",
        AdminExit.Unreadable => "The admin step couldn't read what to do, so it changed nothing.",
        AdminExit.UnknownField => "The admin step was given something extra it doesn't know, so it changed nothing.",
        AdminExit.UnknownJob => "The admin step was asked for a job it doesn't do, so it changed nothing.",
        AdminExit.NothingToDo => "The admin step was given nothing to do.",
        AdminExit.UnknownItem => "The admin step was asked to change something that isn't on PitStop's list, so it changed nothing.",
        AdminExit.Duplicate => "The same thing was on the list twice, so the admin step changed nothing.",
        AdminExit.BadName => "One app has a name PitStop can't safely use, so the admin step changed nothing.",
        AdminExit.BadSwitch => "One app's on/off switch looks wrong, so the admin step changed nothing.",
        AdminExit.NotAdmin => "Windows didn't give the admin step admin rights, so it changed nothing.",
        AdminExit.StartupFailed => "Windows didn't let PitStop change every startup app.",
        AdminExit.CleanerMissing => "Windows' cleaner isn't available on this PC.",
        AdminExit.CleanerDidNotStart => "Windows' cleaner didn't start, so nothing was removed.",
        AdminExit.CleanerTimedOut => "Windows' cleaner didn't finish within 45 minutes, so PitStop stopped waiting. Some leftovers may already be gone.",
        AdminExit.CleanerFailed => "Windows' cleaner ran into a problem. Some leftovers may already be gone.",
        _ => "The admin step stopped before it could say how it went. Look again to see how things are now.",
    };
}
