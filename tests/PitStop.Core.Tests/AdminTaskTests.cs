using System.Buffers.Text;
using System.Text;
using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>Checks what PitStop's admin helper accepts and refuses. Nothing here has admin rights or changes the PC: the "work" is a stand-in.</summary>
public class AdminTaskTests
{
    const string Run = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    static byte[] On() => Startup.EnabledBytes();
    static string Code(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));
    static AdminExit Refusal(string json) { var (r, task) = AdminTask.Read(Code(json)); Assert.Null(task); return r; }
    static string Switch(string list = "Run", string name = "Steam", string to = "\"AgAAAAAAAAAAAAAA\"") => $$"""{"in":"{{list}}","name":"{{name}}","to":{{to}}}""";
    static string Job(params string[] switches) => $$"""{"v":1,"job":"startup","switches":[{{string.Join(",", switches)}}]}""";

    [Fact]
    public void Startup_switches_arrive_exactly_as_sent()
    {
        RegWrite[] sent = [new(true, Run, "Müsic \"Player\" 音 🎵", Startup.DisabledBytes(DateTime.Now)), new(true, Run + "32", "Steam", null), new(true, Run.Replace(@"\Run", @"\StartupFolder"), "Tool.lnk", On())];
        var (made, code) = AdminTask.ForStartup(sent);
        Assert.Equal(AdminExit.Done, made);
        Assert.Matches("^[A-Za-z0-9_-]+$", code); // nothing that needs quotes on a command line
        var (read, task) = AdminTask.Read(code);
        Assert.Equal(AdminExit.Done, read);
        Assert.Empty(task!.Ids);
        Assert.Equal(sent.Select(w => (w.Machine, w.Key, w.Name)), task.Writes.Select(w => (w.Machine, w.Key, w.Name)));
        for (int i = 0; i < sent.Length; i++) Assert.Equal(sent[i].Bytes, task.Writes[i].Bytes);
    }

    [Fact]
    public void Every_known_leftover_fits_in_one_job()
    {
        var all = SystemCleanup.Items.Select(i => i.Id).ToList();
        var (_, code) = AdminTask.ForLeftovers(all);
        var (read, task) = AdminTask.Read(code);
        Assert.Equal(AdminExit.Done, read);
        Assert.Equal(all, task!.Ids);
        Assert.Empty(task.Writes);
    }

    [Fact]
    public void A_job_written_by_hand_in_the_right_form_is_accepted() => Assert.Equal(AdminExit.Done, AdminTask.Read(Code(Job(Switch()))).result); // so the refusals below are about the one thing that's wrong

    [Theory]
    [InlineData(null, AdminExit.NothingToDo)]
    [InlineData("", AdminExit.NothingToDo)]
    [InlineData("not a code!", AdminExit.Unreadable)]
    [InlineData("eyJ2IjoxfQ==", AdminExit.Unreadable)]                    // other characters than PitStop writes
    [InlineData("A", AdminExit.Unreadable)]                               // half a code
    [InlineData(@"C:\somewhere\admin-task-1.json", AdminExit.Unreadable)] // the old way: a file name
    public void Garbage_is_refused(string? code, AdminExit why) => Assert.Equal((why, null), AdminTask.Read(code));

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs"]""")]                        // cut short
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs"]} {}""")]                    // something after it
    [InlineData("""{"v":2,"job":"leftovers","ids":["logs"]}""")]                       // another version
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs"],"ids":["windows-old"]}""")] // the same field twice
    [InlineData("""{"v":1,"job":"leftovers","ids":"logs"}""")]
    [InlineData("""{"v":1,"job":"startup","switches":[null]}""")]
    [InlineData("""{"v":1,"job":"startup","switches":[{"in":"Run","name":"Steam"}]}""")] // doesn't say on, off or remove
    [InlineData("""{"v":1,"job":"startup","switches":[{"in":"Run","name":null,"to":null}]}""")]
    [InlineData("""{"v":1,"job":"startup","switches":[{"in":"Run","name":"Steam","to":"***"}]}""")]
    public void Wrong_form_is_refused(string json) => Assert.Equal(AdminExit.Unreadable, Refusal(json));

    [Theory]
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs"],"run":"cmd.exe"}""")]
    [InlineData("""{"v":1,"job":"startup","switches":[{"in":"Run","name":"Steam","to":null,"key":"Software\\Evil"}]}""")]
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs"],"switches":[]}""")] // belongs to the other job
    [InlineData("""{"v":1,"job":"startup","ids":["logs"]}""")]
    public void Unknown_fields_are_refused(string json) => Assert.Equal(AdminExit.UnknownField, Refusal(json));

    [Theory]
    [InlineData("""{"v":1,"job":"run","ids":["logs"]}""", AdminExit.UnknownJob)]
    [InlineData("""{"v":1,"job":"Startup","switches":[]}""", AdminExit.UnknownJob)]
    [InlineData("""{"v":1,"job":"startup"}""", AdminExit.NothingToDo)]
    [InlineData("""{"v":1,"job":"startup","switches":[]}""", AdminExit.NothingToDo)]
    [InlineData("""{"v":1,"job":"leftovers","ids":[]}""", AdminExit.NothingToDo)]
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs","registry"]}""", AdminExit.UnknownItem)]
    [InlineData("""{"v":1,"job":"leftovers","ids":["LOGS"]}""", AdminExit.UnknownItem)]
    [InlineData("""{"v":1,"job":"leftovers","ids":[null]}""", AdminExit.UnknownItem)]
    [InlineData("""{"v":1,"job":"leftovers","ids":["logs","logs"]}""", AdminExit.Duplicate)]
    public void Unknown_jobs_ids_and_repeats_are_refused(string json, AdminExit why) => Assert.Equal(why, Refusal(json));

    [Theory]
    [InlineData("RunOnce")]
    [InlineData("run")]
    [InlineData("")]
    [InlineData(@"Run\\..\\..\\Evil")]
    [InlineData(@"Software\\Microsoft\\Windows\\CurrentVersion\\Run")]
    public void Only_the_three_startup_lists_are_accepted(string list) => Assert.Equal(AdminExit.UnknownItem, Refusal(Job(Switch(list))));

    [Fact]
    public void Bad_names_bytes_and_repeats_are_refused_with_their_own_reason()
    {
        Assert.Equal(AdminExit.BadName, Refusal(Job(Switch(name: ""))));
        Assert.Equal(AdminExit.BadName, Refusal(Job(Switch(name: @"Ste\u0000am"))));
        Assert.Equal(AdminExit.BadName, Refusal(Job(Switch(name: @"Ste\nam"))));
        Assert.Equal(AdminExit.BadName, Refusal(Job(Switch(name: @"Ste\u0085am"))));
        Assert.Equal(AdminExit.BadName, Refusal(Job(Switch(name: new string('x', AdminTask.MaxName + 1)))));
        Assert.Equal(AdminExit.Done, AdminTask.Read(Code(Job(Switch(name: new string('x', AdminTask.MaxName))))).result);
        Assert.Equal(AdminExit.BadSwitch, Refusal(Job(Switch(to: "\"\""))));
        Assert.Equal(AdminExit.BadSwitch, Refusal(Job(Switch(to: "\"AgAAAAAAAAAAAAA=\"")))); // 11 bytes
        Assert.Equal(AdminExit.BadSwitch, Refusal(Job(Switch(to: "\"AgAAAAAAAAAAAAAAAA==\"")))); // 13 bytes
        Assert.Equal(AdminExit.Duplicate, Refusal(Job(Switch(name: "Steam"), Switch(name: "STEAM")))); // Windows sees these as one
        Assert.Equal(AdminExit.Done, AdminTask.Read(Code(Job(Switch("Run"), Switch("Run32")))).result); // the same name in two lists is fine
    }

    [Theory] // the same check the old version had, which let these names through
    [InlineData("Ste\nam")]
    [InlineData("Ste\0am")]
    public void Startup_names_with_hidden_characters_are_not_allowed(string name)
    {
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(true, Run, name, On())));
        Assert.False(Startup.IsAllowedAdminWrite(new RegWrite(true, Run, new string('x', 300), On())));
    }

    [Fact]
    public void The_normal_copy_refuses_a_bad_job_before_windows_asks_for_admin()
    {
        Assert.Equal((AdminExit.NothingToDo, null), AdminTask.ForStartup([]));
        Assert.Equal((AdminExit.UnknownItem, null), AdminTask.ForStartup([new(false, Run, "Steam", On())]));   // your own account never needs admin
        Assert.Equal((AdminExit.UnknownItem, null), AdminTask.ForStartup([new(true, @"Software\Microsoft\Windows\CurrentVersion\Run", "Steam", On())]));
        Assert.Equal((AdminExit.BadName, null), AdminTask.ForStartup([new(true, Run, "half \uD83C character", On())]));
        Assert.Equal((AdminExit.UnknownItem, null), AdminTask.ForLeftovers(["everything"]));
    }

    [Fact]
    public void Too_long_is_refused_on_both_sides()
    {
        Assert.Equal((AdminExit.TooLong, null), AdminTask.ForStartup(Enumerable.Range(0, 100).Select(i => new RegWrite(true, Run, "App number " + i, On())).ToList()));
        Assert.Equal((AdminExit.TooLong, null), AdminTask.Read(new string('A', AdminTask.MaxLength + 1)));
        var (ok, code) = AdminTask.ForStartup(Enumerable.Range(0, 15).Select(i => new RegWrite(true, Run, "Some Launcher " + i, On())).ToList()); // an ordinary busy PC still fits
        Assert.Equal(AdminExit.Done, ok);
        Assert.True(code!.Length <= AdminTask.MaxLength);
    }

    [Fact]
    public void Nothing_is_done_without_admin_rights_or_with_a_refused_job()
    {
        int worked = 0;
        AdminExit Work(AdminTask _) { worked++; return AdminExit.Done; }
        var good = AdminTask.ForLeftovers(["logs"]).code;
        Assert.Equal(AdminExit.NotAdmin, AdminTask.RunHelper(good, isAdmin: false, Work));
        Assert.Equal(AdminExit.UnknownItem, AdminTask.RunHelper(Code("""{"v":1,"job":"leftovers","ids":["everything"]}"""), isAdmin: true, Work));
        Assert.Equal(0, worked);
        Assert.Equal(AdminExit.Done, AdminTask.RunHelper(good, isAdmin: true, Work));
        Assert.Equal(1, worked);
        Assert.Equal(AdminExit.Unexpected, AdminTask.RunHelper(good, isAdmin: true, _ => throw new IOException("test")));
    }

    [Fact]
    public void Every_exit_code_has_its_own_plain_sentence()
    {
        var all = Enum.GetValues<AdminExit>().Where(e => e != AdminExit.Unexpected).Select(e => AdminTask.Explain((int)e)).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        var unknown = AdminTask.Explain(unchecked((int)0xE0434352)); // what .NET answers when it crashes
        Assert.DoesNotContain(unknown, all);
        Assert.Equal(unknown, AdminTask.Explain((int)AdminExit.Unexpected));
        Assert.DoesNotContain("changed nothing", unknown); // PitStop can't know that, so it mustn't say it
    }

    [Fact]
    public void The_test_folder_setting_only_works_in_developer_builds()
    {
        var before = Environment.GetEnvironmentVariable("PITSTOP_DATA_DIR");
        var elsewhere = Path.Combine(Path.GetTempPath(), "PitStopTest-elsewhere"); // only named, never made
        try
        {
            Environment.SetEnvironmentVariable("PITSTOP_DATA_DIR", elsewhere);
#if DEBUG
            Assert.Equal(elsewhere, AppSettings.Folder);
#else
            Assert.NotEqual(elsewhere, AppSettings.Folder);
#endif
        }
        finally { Environment.SetEnvironmentVariable("PITSTOP_DATA_DIR", before); }
    }
}
