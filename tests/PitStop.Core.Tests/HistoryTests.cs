using PitStop.Core;

namespace PitStop.Core.Tests;

public class HistoryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "PitStopTest-" + Guid.NewGuid().ToString("N")[..8]);
    string File => Path.Combine(_dir, "history.json");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    sealed class FakeUndoer(bool works = true) : IUndoer
    {
        public string Kind => "fake";
        public List<string> Undone { get; } = [];
        public (bool ok, string note) Undo(Change c) { Undone.Add(History.Read<Payload>(c).Name); return (works, works ? "Put back." : "Couldn't."); }
    }
    sealed record Payload(string Name);

    [Fact]
    public void Change_is_saved_before_it_is_made_and_survives_a_restart()
    {
        var h = new History(File);
        var c = h.Begin("fake", "Turned off Steam at startup", ["Steam"], new Payload("steam"));
        // simulate a crash right here: a fresh History must still see it, and it must still be undoable
        var again = new History(File);
        var saved = Assert.Single(again.Items);
        Assert.Equal(c.Id, saved.Id);
        Assert.Equal(ChangeState.InProgress, saved.State);
        Assert.True(saved.CanUndo);
    }

    [Fact]
    public void Undo_puts_back_and_marks_it_undone_once()
    {
        var h = new History(File); var u = new FakeUndoer(); h.Register(u);
        var c = h.Begin("fake", "t", [], new Payload("a"));
        h.Finish(c.Id, ChangeState.Done);
        Assert.True(h.Undo(c.Id).ok);
        Assert.Equal(ChangeState.Undone, h.Get(c.Id)!.State);
        Assert.False(h.Undo(c.Id).ok);            // second time: already put back
        Assert.Equal(["a"], u.Undone);
    }

    [Fact]
    public void Failed_undo_stays_undoable_with_a_note()
    {
        var h = new History(File); h.Register(new FakeUndoer(works: false));
        var c = h.Begin("fake", "t", [], new Payload("a"));
        h.Finish(c.Id, ChangeState.Done);
        var (ok, note) = h.Undo(c.Id);
        Assert.False(ok);
        Assert.Equal("Couldn't.", note);
        Assert.True(h.Get(c.Id)!.CanUndo);
    }

    [Fact]
    public void Undo_all_goes_newest_first_and_skips_what_is_already_undone()
    {
        var h = new History(File); var u = new FakeUndoer(); h.Register(u);
        var a = h.Begin("fake", "a", [], new Payload("a")); h.Finish(a.Id, ChangeState.Done);
        Thread.Sleep(5);
        var b = h.Begin("fake", "b", [], new Payload("b")); h.Finish(b.Id, ChangeState.Done);
        Thread.Sleep(5);
        var c = h.Begin("fake", "c", [], new Payload("c")); h.Finish(c.Id, ChangeState.Done);
        h.Undo(b.Id);
        h.UndoAll();
        Assert.Equal(["b", "c", "a"], u.Undone);
    }

    [Fact]
    public void Damaged_history_file_is_kept_aside_not_lost()
    {
        Directory.CreateDirectory(_dir);
        System.IO.File.WriteAllText(File, "{ not json");
        var h = new History(File);
        Assert.Empty(h.Items);
        Assert.Single(Directory.GetFiles(_dir, "history.json.damaged-*"));
    }
}
