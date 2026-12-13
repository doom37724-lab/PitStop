using System.Diagnostics;
using PitStop.Core.Native;

namespace PitStop.Core;

/// <summary>
/// Follows a program and everything it starts. Many uninstallers start a copy of themselves and exit straight away,
/// so "the program I started has ended" doesn't mean the uninstall has ended. Look only: it never touches the programs.
/// </summary>
public sealed class ProcessTree
{
    sealed class Seen { public long Created; public long? Died; }
    readonly Dictionary<int, Seen> _seen = new();

    /// <param name="root">The program just started; null when Windows handed it to one that was already open.</param>
    /// <param name="startedAfter">Taken just before it was started: process numbers get reused, times don't.</param>
    public ProcessTree(Process? root, DateTime startedAfter)
    {
        try { if (root is not null) _seen[root.Id] = new() { Created = startedAfter.AddSeconds(-1).ToFileTimeUtc() }; }
        catch (InvalidOperationException) { }
        Update();
    }

    /// <summary>Is the program, or anything it started, still running? (as of the last Update)</summary>
    public bool Alive { get; private set; }

    public void Update()
    {
        if (_seen.Count == 0) return;
        List<ProcSample> now;
        try { now = ProcessReader.ReadAll(); } catch { return; }
        long time = DateTime.UtcNow.ToFileTimeUtc();
        var created = now.ToDictionary(p => p.Pid, p => p.CreateTime);
        foreach (var (pid, s) in _seen)
            if (s.Died is null && !(created.TryGetValue(pid, out var at) && at >= s.Created)) s.Died = time;
        for (bool added = true; added;)
        {
            added = false;
            foreach (var p in now)
            {
                if (_seen.TryGetValue(p.Pid, out var known) && (known.Died is null || p.CreateTime <= known.Created)) continue;
                if (!_seen.TryGetValue(p.ParentPid, out var parent) || p.CreateTime < parent.Created || p.CreateTime > (parent.Died ?? long.MaxValue)) continue;
                _seen[p.Pid] = new() { Created = p.CreateTime };
                added = true;
            }
        }
        Alive = _seen.Values.Any(s => s.Died is null);
    }
}
