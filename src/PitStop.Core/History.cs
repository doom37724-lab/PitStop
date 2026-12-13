using System.Text.Json;
using System.Text.Json.Serialization;

namespace PitStop.Core;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ChangeState { InProgress, Done, PartlyDone, Failed, Undone, CannotUndo }

/// <summary>
/// One change PitStop made, in plain words, plus what's needed to put it back.
/// <see cref="Data"/> is JSON owned by the part of PitStop that made the change.
/// </summary>
public sealed record Change
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..12];
    public DateTime When { get; init; } = DateTime.Now;
    public string Kind { get; init; } = "";
    public string Title { get; init; } = "";
    public List<string> Lines { get; init; } = [];
    public string Data { get; init; } = "{}";
    public ChangeState State { get; init; } = ChangeState.InProgress;
    public string? Note { get; init; }
    public DateTime? UndoneAt { get; init; }
    /// <summary>A short status shown instead of the normal one, like "Uninstaller opened". Plain text, not a new
    /// <see cref="ChangeState"/>: an older PitStop can't read a history with a state it doesn't know.</summary>
    public string? Label { get; init; }

    public bool CanUndo => State is ChangeState.Done or ChangeState.PartlyDone or ChangeState.InProgress;
}

/// <summary>Knows how to put back one kind of change.</summary>
public interface IUndoer
{
    string Kind { get; }
    /// <summary>Returns (fully put back?, a plain note for the owner).</summary>
    (bool ok, string note) Undo(Change c);
}

/// <summary>
/// The undo history. Every change is written here BEFORE it's made (so even a crash midway can be
/// undone), then updated with how it went. Stored as readable JSON in %LOCALAPPDATA%\PitStop\history.json.
/// </summary>
public sealed class History
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    readonly string _path;
    readonly Dictionary<string, IUndoer> _undoers = new();
    readonly object _lock = new();
    List<Change> _items;

    public History(string? path = null)
    {
        _path = path ?? Path.Combine(AppSettings.Folder, "history.json");
        _items = Load(_path);
    }

    public void Register(IUndoer u) => _undoers[u.Kind] = u;

    public IReadOnlyList<Change> Items { get { lock (_lock) return _items.OrderByDescending(c => c.When).ToList(); } }

    public Change? Get(string id) { lock (_lock) return _items.FirstOrDefault(c => c.Id == id); }

    /// <summary>Record a change before making it.</summary>
    public Change Begin(string kind, string title, IEnumerable<string> lines, object data)
    {
        var c = new Change { Kind = kind, Title = title, Lines = lines.ToList(), Data = JsonSerializer.Serialize(data) };
        lock (_lock) { _items.Add(c); Save(); }
        return c;
    }

    /// <summary>Say how the change went. Data can be replaced with what really happened (e.g. only the files that moved).
    /// The title can be replaced too, for changes where only the end shows what really happened.</summary>
    public Change Finish(string id, ChangeState state, string? note = null, object? data = null, string? label = null, string? title = null) =>
        Update(id, c => c with { State = state, Note = note, Data = data is null ? c.Data : JsonSerializer.Serialize(data), Label = label ?? c.Label, Title = title ?? c.Title });

    public (bool ok, string note) Undo(string id)
    {
        var c = Get(id);
        if (c is null) return (false, "That change isn't in the history any more.");
        if (!c.CanUndo) return (false, c.State == ChangeState.Undone ? "That change was already put back." : "That change can't be undone.");
        if (!_undoers.TryGetValue(c.Kind, out var u)) return (false, "PitStop doesn't know how to undo this kind of change.");

        (bool ok, string note) r;
        try { r = u.Undo(c); }
        catch (Exception ex) { r = (false, "Undo failed: " + ex.Message); }
        Update(id, x => r.ok ? x with { State = ChangeState.Undone, Note = r.note, UndoneAt = DateTime.Now, Label = null } : x with { Note = r.note });
        return r;
    }

    /// <summary>Undo everything that can be undone, newest first.</summary>
    public List<(Change change, bool ok, string note)> UndoAll()
    {
        var list = new List<(Change, bool, string)>();
        foreach (var c in Items.Where(c => c.CanUndo))
        {
            var (ok, note) = Undo(c.Id);
            list.Add((c, ok, note));
        }
        return list;
    }

    public static T Read<T>(Change c) => JsonSerializer.Deserialize<T>(c.Data)!;

    Change Update(string id, Func<Change, Change> f)
    {
        lock (_lock)
        {
            int i = _items.FindIndex(c => c.Id == id);
            if (i < 0) throw new KeyNotFoundException(id);
            _items[i] = f(_items[i]);
            Save();
            return _items[i];
        }
    }

    void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, _items, Json);
            fs.Flush(flushToDisk: true); // on disk before it replaces the old file, so a power cut can't leave an empty history
        }
        File.Move(tmp, _path, overwrite: true);
    }

    static List<Change> Load(string path)
    {
        if (!File.Exists(path)) return [];
        // The file can be busy for a moment (an antivirus scan, a backup): try again before giving up on it,
        // because giving up means the next save writes over the owner's undo list.
        for (int attempt = 1; ; attempt++)
        {
            try { return JsonSerializer.Deserialize<List<Change>>(File.ReadAllText(path), Json) ?? []; }
            catch (IOException) when (attempt < 5) { Thread.Sleep(200 * attempt); }
            catch { break; }
        }
        // Keep a damaged history file aside instead of throwing the owner's undo list away.
        try { File.Copy(path, path + ".damaged-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
        return [];
    }
}
