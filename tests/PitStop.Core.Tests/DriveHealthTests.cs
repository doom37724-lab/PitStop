using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>
/// Job 3, part A: drive health from Windows' storage list, on made-up PCs. The list is only asked when that can't wake a
/// resting drive, it's only used for SSDs, and when it disagrees with the disk's own answer PitStop shows the worse one.
/// </summary>
public class DriveHealthTests
{
    static DiskReading Disk(int n, string letter, StorageBus bus, bool? seek, bool? resting = false, bool? predict = null) =>
        new(n, "Made-up disk " + n, [letter], bus, bus == StorageBus.Usb, resting, seek, predict);
    static DiskReading Nvme(int n = 0, bool? predict = null) => Disk(n, "C:", StorageBus.Nvme, false, predict: predict);
    static DiskReading HardDisk(int n = 1, bool? resting = false) => Disk(n, "D:", StorageBus.Sata, true, resting);
    static StorageListDisk Listed(int n, int? health, int? media = 4) => new(n.ToString(), health, media);
    static (IReadOnlyList<StorageListDisk>?, string?) List(params StorageListDisk[] l) => (l, null);

    static void Calm(CheckResult r)
    {
        foreach (var text in new[] { r.Title, r.Found, r.Why, r.WhatToDo }.Concat(r.Details))
        {
            Assert.False(string.IsNullOrWhiteSpace(text), r.Id);
            foreach (var bad in new[] { "at risk", "danger", "critical", "score", "urgent", "!", "NaN", "-1", "HealthStatus", "MSFT_" })
                Assert.DoesNotContain(bad, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------- when the list may be asked ----------

    [Fact]
    public void The_list_is_asked_only_when_every_disk_is_an_awake_ssd()
    {
        Assert.Null(Checkup.WhyNotAskStorageList([Nvme()]));
        Assert.Null(Checkup.WhyNotAskStorageList([Nvme(0), Disk(1, "D:", StorageBus.Sata, false)]));
        // a hard disk anywhere: Windows doesn't always know when it spun itself down, so the list isn't asked at all
        Assert.Contains("hard disk", Checkup.WhyNotAskStorageList([Nvme(), HardDisk()]));
        // a disk PitStop couldn't see (a missing number in between, or a storage pool or RAID set) might be a hard disk
        Assert.Contains("couldn't see every disk", Checkup.WhyNotAskStorageList([Nvme(0), Nvme(2)]));
        Assert.Contains("couldn't see every disk", Checkup.WhyNotAskStorageList([Nvme(1)]));
        Assert.Contains("storage pool", Checkup.WhyNotAskStorageList([Nvme(0), Disk(1, "E:", StorageBus.Spaces, false)]));
        Assert.Contains("storage pool", Checkup.WhyNotAskStorageList([Nvme(0), Disk(1, "E:", StorageBus.Raid, false)]));
    }

    [Fact]
    public void A_resting_disk_or_a_hard_disk_in_an_unknown_state_means_the_list_is_not_asked()
    {
        Assert.Contains("might wake it", Checkup.WhyNotAskStorageList([Nvme(), HardDisk(resting: true)]));
        Assert.Contains("might wake it", Checkup.WhyNotAskStorageList([Nvme(), HardDisk(resting: null)]));
        Assert.Contains("resting", Checkup.WhyNotAskStorageList([Nvme(0), Disk(1, "D:", StorageBus.Sata, false, resting: true)]));
        // a disk that didn't say what kind it is might be a hard disk too
        Assert.NotNull(Checkup.WhyNotAskStorageList([Nvme(), Disk(2, "E:", StorageBus.Sata, null, resting: null)]));
        // only hard disks: nothing to ask, they're left as they are
        Assert.Contains("no SSD", Checkup.WhyNotAskStorageList([HardDisk()]));
        Assert.NotNull(Checkup.WhyNotAskStorageList([]));
        Assert.NotNull(Checkup.WhyNotAskStorageList(null));
    }

    // ---------- what the list's answer means ----------

    [Fact]
    public void An_nvme_drive_that_doesnt_answer_directly_gets_its_answer_from_the_list()
    {
        var r = Checkup.Health([Nvme()], List(Listed(0, 0)));
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("Windows' storage list", r.Details[0]);
        Assert.Contains("Windows' storage list", r.Why);
        Calm(r);
    }

    [Fact]
    public void A_warning_in_the_list_is_worth_a_look_and_says_where_it_came_from()
    {
        var r = Checkup.Health([Nvme()], List(Listed(0, 1)));
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("warning", r.Found);
        Assert.Contains("marks it with a warning", r.Details[0]);
        Assert.Contains("Back up", r.WhatToDo);
        Calm(r);
    }

    [Fact]
    public void Unhealthy_in_the_list_reads_as_may_be_failing()
    {
        var r = Checkup.Health([Nvme()], List(Listed(0, 2)));
        Assert.Equal(Verdict.WorthALook, r.Verdict);
        Assert.Contains("may be failing", r.Found);
        Calm(r);
    }

    [Fact]
    public void When_the_two_places_disagree_the_worse_one_is_shown_and_the_details_say_so()
    {
        // the disk itself says fine, the list says unhealthy
        var a = Checkup.Health([Nvme(predict: false)], List(Listed(0, 2)));
        Assert.Equal(Verdict.WorthALook, a.Verdict);
        Assert.Contains("the disk itself reports no problem, but Windows' storage list calls it unhealthy", a.Details[0]);
        Assert.Contains("worse of the two", a.Details[0]);
        // the other way round: the disk warns, the list says fine. Still worth a look.
        var b = Checkup.Health([Nvme(predict: true)], List(Listed(0, 0)));
        Assert.Equal(Verdict.WorthALook, b.Verdict);
        Assert.Contains("may be failing", b.Found);
        Assert.Contains("worse of the two", b.Details[0]);
        // both fine
        var c = Checkup.Health([Nvme(predict: false)], List(Listed(0, 0)));
        Assert.Equal(Verdict.Good, c.Verdict);
        Assert.Contains("both report no problem", c.Details[0]);
        foreach (var r in new[] { a, b, c }) Calm(r);
    }

    // ---------- trying to make it pick wrong ----------

    [Fact]
    public void A_hard_disk_is_never_judged_from_the_list_even_if_the_list_says_unhealthy()
    {
        var r = Checkup.Health([Nvme(predict: false), HardDisk()], List(Listed(0, 0), Listed(1, 2, media: 3)));
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Contains("can't tell", r.Details[1]);
        // and a disk Windows calls an SSD isn't trusted from the list if the list calls it a hard disk
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(0, 2, media: 3)]));
        // a disk that didn't say what kind it is is never judged from the list, even if the list calls it an SSD
        var unsure = Disk(2, "E:", StorageBus.Sata, null);
        Assert.Null(Checkup.ListHealthFor(unsure, [Listed(2, 1, media: 4)]));
        Assert.Null(Checkup.ListHealthFor(unsure, [Listed(2, 1, media: 0)]));
    }

    [Fact]
    public void Odd_answers_from_the_list_are_not_used()
    {
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(0, 5)]));            // the list doesn't know either
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(0, 7)]));            // a value that doesn't exist
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(0, null)]));
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(0, 0), Listed(0, 2)])); // two answers for one disk
        Assert.Null(Checkup.ListHealthFor(Nvme(), [Listed(1, 2)]));            // another disk's answer
        Assert.Null(Checkup.ListHealthFor(Nvme(), [new(null, 2, 4), new("disk0", 2, 4), new("00", 2, 4)]));
        Assert.Null(Checkup.ListHealthFor(Nvme(), null));
        Assert.Equal(0, Checkup.ListHealthFor(Nvme(), [new(" 0 ", 0, 4)]));
        var r = Checkup.Health([Nvme()], List(Listed(0, 5)));
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("had no answer", r.Details[0]);
        Calm(r);
    }

    [Fact]
    public void A_resting_disk_is_never_judged_from_the_list()
    {
        var resting = Disk(0, "C:", StorageBus.Nvme, false, resting: true);
        var r = Checkup.Health([resting], List(Listed(0, 2)));
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("resting", r.Details[0]);
    }

    [Fact]
    public void Why_the_list_said_nothing_shows_in_the_details()
    {
        var r = Checkup.Health([Nvme()], (null, "Windows' storage list took too long to answer"));
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("took too long", r.Details[0]);
        Calm(r);
        // the old way of asking still works
        Assert.Equal(Verdict.Good, Checkup.Health([Nvme(predict: false)]).Verdict);
    }

    // ---------- inside the whole checkup ----------

    sealed class MadeUpPc : ICheckupReader
    {
        public Func<IReadOnlyList<DiskReading>?> OnDisks = () => [Nvme()];
        public Func<IReadOnlyList<int>, IReadOnlyList<StorageListDisk>?> OnList = _ => [Listed(0, 0)];
        public int ListReads; public IReadOnlyList<int>? AskedFor;
        public IReadOnlyList<MonitorReading>? Monitors() => [new("Screen", false, 2560, 1440, 60, 60)];
        public IReadOnlyList<MemoryModule>? Memory() => [new("A", 3200, 3200)];
        public IReadOnlyList<DriveSpace>? Drives() => [new(@"C:\", null, 500L << 30, 300L << 30, true)];
        public IReadOnlyList<DiskReading>? Disks() => OnDisks();
        public PowerReading? Power() => new(null, false, false, PowerPlan.Balanced, null, PowerMode.None);
        public RestartReading? Restart() => new(TimeSpan.FromDays(1), true);
        public IReadOnlyList<StorageListDisk>? StorageList(IReadOnlyList<int> n) { Interlocked.Increment(ref ListReads); AskedFor = n; return OnList(n); }
    }

    static CheckResult HealthOf(MadeUpPc pc, int ms = 5000, Action<string, Exception>? log = null) =>
        Checkup.Run(pc, () => [], TimeSpan.FromMilliseconds(ms), log).Single(x => x.Id == "health");

    [Fact]
    public void The_checkup_asks_the_list_only_about_ssds()
    {
        var pc = new MadeUpPc { OnDisks = () => [Nvme(0), Disk(1, "F:", StorageBus.Sata, false)] };
        var r = HealthOf(pc);
        Assert.Equal(Verdict.Good, r.Verdict);
        Assert.Equal([0, 1], pc.AskedFor);
        var withHardDisk = new MadeUpPc { OnDisks = () => [Nvme(0), HardDisk(1)] };
        HealthOf(withHardDisk);
        Assert.Equal(0, withHardDisk.ListReads);
    }

    [Fact]
    public void The_checkup_never_asks_the_list_when_a_disk_is_resting()
    {
        var pc = new MadeUpPc { OnDisks = () => [Nvme(), HardDisk(resting: true)] };
        var r = HealthOf(pc);
        Assert.Equal(0, pc.ListReads);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Contains("might wake it", r.Details[0]);
        Calm(r);
    }

    [Fact]
    public void A_slow_or_broken_list_leaves_the_rest_of_the_health_check_alone()
    {
        using var release = new ManualResetEventSlim();
        var slow = new MadeUpPc { OnDisks = () => [Nvme(predict: false)], OnList = _ => { release.Wait(TimeSpan.FromSeconds(20)); return null; } };
        try
        {
            var r = HealthOf(slow, 400);
            Assert.Equal(Verdict.Good, r.Verdict);   // the disk's own answer still counts
            Assert.Contains("no problem", r.Details[0]);
            var again = HealthOf(slow, 400);
            Assert.Equal(1, slow.ListReads);         // a stuck list isn't asked again
        }
        finally { release.Set(); }

        var logged = new List<string>();
        var broken = new MadeUpPc { OnList = _ => throw new InvalidOperationException("made up") };
        var b = HealthOf(broken, log: (w, _) => { lock (logged) logged.Add(w); });
        Assert.Equal(Verdict.CantTell, b.Verdict);
        Assert.Contains("gave an error", b.Details[0]);
        Assert.Contains(logged, l => l.Contains("storage list"));

        var silent = new MadeUpPc { OnList = _ => null };
        Assert.Contains("didn't answer", HealthOf(silent).Details[0]);
    }

    [Fact]
    public void When_the_disks_reading_fails_the_list_is_not_asked_and_health_is_cant_tell()
    {
        var pc = new MadeUpPc { OnDisks = () => throw new IOException("made up") };
        var r = HealthOf(pc);
        Assert.Equal(Verdict.CantTell, r.Verdict);
        Assert.Equal(0, pc.ListReads);
    }
}
