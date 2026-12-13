using PitStop.Core;

namespace PitStop.Core.Tests;

/// <summary>The test report must never give away who someone is. All names here are made up.</summary>
public class TestReportTests
{
    static readonly string[] Names = ["Zoë Quillfeather", "zoeq", "QUILL-PC"];
    static string Scrub(string s) => TestReport.Scrub(s, Names);

    [Theory]
    [InlineData(@"Could not find file 'C:\Users\zoeq\Documents\secret plan.txt'.")]
    [InlineData(@"Access to the path 'D:\Users\ZoeQ\secret\a.txt' is denied.")]
    [InlineData(@"c:/users/zoeq/Desktop/secret.txt")]
    [InlineData(@"C:\\Users\\zoeq\\secret.json")]                             // written twice, as in saved files
    [InlineData(@"C:\Users\ZOEQUI~1\AppData\Local\Temp\secret.tmp")]
    [InlineData(@"C:\DOCUME~1\ZOEQUI~1\secret.tmp")]
    [InlineData(@"E:\USERS~1\ZOEQUI~1\secret.tmp")]
    [InlineData(@"\\?\C:\Users\zoeq\secret.txt")]
    [InlineData(@"\\QUILL-PC\Users\zoeq\secret.txt")]
    [InlineData(@"\\SOME-OTHER-PC\secret\file.txt")]
    [InlineData(@"\Device\HarddiskVolume3\secret\x.txt")]
    [InlineData("file:///C:/Users/zoeq/secret%20plan.txt")]
    [InlineData("file%3A%2F%2F%2FC%3A%5CUsers%5Czoeq%5Csecret.txt")]
    [InlineData(@"x=C%3A%5CUsers%5Czoeq%5Csecret.txt")]
    [InlineData(@"C:Users\zoeq\secret.txt")]
    [InlineData(@"Users\zoeq\secret.txt is missing")]
    [InlineData(@"C:\Users\zoeq\Zoë's secret 'list' (copy).txt is in use")]    // quotes inside the name
    [InlineData("\"C:\\Users\\zoeq\\my letters\\someone@example.com secret.txt\"")]
    [InlineData(@"C:\Windows\..\Users\zoeq\secret.txt")]
    [InlineData(@"C:\Windows\..\secret\secret.txt")]
    [InlineData(@"C:\Windows\System32\x.dll and C:\Users\zoeq\secret.txt")]
    [InlineData(@"C:\Windows\Temp\secret letter.docx")]
    [InlineData(@"D:\secret things\tax.pdf")]
    [InlineData(@"%USERPROFILE%\secret.txt")]
    [InlineData(@"$env:OneDrive\secret.txt")]
    [InlineData(@"OneDrive - Secret Company\x.docx")]
    [InlineData("C:\\Users\\zoeq\\secret\u2028still secret.txt")]             // Windows allows this odd line break in file names
    public void Paths_are_hidden_to_the_end_of_the_line(string text)
    {
        var s = Scrub(text);
        Assert.DoesNotContain("secret", s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zoe", s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SOME-OTHER-PC", s);
        Assert.Contains(TestReport.HiddenPath, s);
    }

    [Theory]
    [InlineData("Zoë Quillfeather is signed in")]
    [InlineData("ZOË QUILLFEATHER")]
    [InlineData("Zoe\u0308 Quillfeather")]         // the dots written as a separate character
    [InlineData("Quill\u200Bfeather")]             // an invisible character in the middle
    [InlineData("Quillfeather, Zoë")]
    [InlineData("myquillfeatherbackup")]
    [InlineData("Zoë%20Quillfeather")]
    [InlineData(@"QUILL-PC\zoeq can't open it")]
    [InlineData("quill-pc.local")]
    [InlineData("ZOEQUI~1")]
    [InlineData("task_zoeq_1")]
    [InlineData("zoe.q+pc@mail.example.co.uk")]
    [InlineData("<zoeq@example.com>")]
    [InlineData("zoeq%40example.com")]
    [InlineData("\"zoe quill\"@example.com")]
    public void Names_and_emails_are_hidden(string text)
    {
        var s = Scrub(text);
        foreach (var bad in new[] { "zo", "quill", "example", "feather" }) Assert.DoesNotContain(bad, s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Account_numbers_are_hidden() =>
        Assert.Equal("HKEY_USERS " + TestReport.HiddenId, Scrub("HKEY_USERS S-1-5-21-1111111111-2222222222-3333333333-1001"));

    [Theory]
    [InlineData(@"Couldn't start C:\Windows\System32\cleanmgr.exe")]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe has stopped")]
    [InlineData("UnauthorizedAccessException (0x80070005): Attempted to perform an unauthorized operation.")]
    [InlineData("See https://app.pitstop/index.html at 10:42:07")]
    public void Useful_things_stay_readable(string text) => Assert.Equal(text, Scrub(text));

    [Fact]
    public void Short_names_dont_eat_other_words()
    {
        Assert.Equal("All of it failed for " + TestReport.HiddenName + ".", TestReport.Scrub("All of it failed for al.", ["Al"]));
        Assert.Equal("Windows 11 Home", TestReport.Scrub("Windows 11 Home", ["Windows User", "Home"]));
        Assert.Equal("(a+b)", TestReport.Scrub("(a+b)", ["[", "a.b", " "])); // names are never read as patterns
    }

    [Fact]
    public void Report_has_the_facts_and_scrubs_every_part()
    {
        var when = new DateTime(2026, 12, 13, 9, 5, 7);
        var text = TestReport.Build(new("0.3.2", "Windows 11 Home 25H2 (build 26200.1)", true, "just me", "143.0.1", [new(when, "the page's request zoeq", "IOException: 'C:\\Users\\zoeq\\a.txt'\nCaused by zoeq@example.com", 3)]), Names);
        foreach (var part in new[] { "0.3.2", "Windows 11 Home 25H2 (build 26200.1)", "64-bit Windows: yes", "Installed for: just me", "WebView2: 143.0.1", "09:05:07", "(3 times)", "IOException" }) Assert.Contains(part, text);
        Assert.DoesNotContain("zoeq", text);
        Assert.DoesNotContain("a.txt", text);
        Assert.Contains("none", TestReport.Build(new("0.3.2", "Windows", true, "just me", "not found", []), Names));
    }

    [Fact]
    public void Report_for_this_pc_doesnt_name_this_pc_or_account()
    {
        var log = new ErrorLog();
        log.Add("test", new IOException($"{Environment.UserName} on {Environment.MachineName}: {Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}\\private.txt"));
        var text = TestReport.ForThisPc("0.3.2", "1.0", AppContext.BaseDirectory, log);
        Assert.Contains("IOException", text);
        Assert.Contains("not installed", text);
        Assert.DoesNotContain("private.txt", text);
        Assert.DoesNotContain(Environment.MachineName, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain($"{Environment.UserName} on", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Windows 10 Home", "25H2", 26200, 7, "Windows 11 Home 25H2 (build 26200.7)")] // Windows 11 calls itself 10
    [InlineData("Windows 10 Pro", "22H2", 19045, null, "Windows 10 Pro 22H2 (build 19045)")]
    [InlineData(null, null, 17763, null, "Windows (build 17763)")]
    public void Windows_version_is_named_right(string? product, string? display, int build, int? update, string expected) =>
        Assert.Equal(expected, TestReport.DescribeWindows(product, display, build, update));

    [Fact]
    public void Error_list_keeps_the_last_20_and_counts_repeats()
    {
        var log = new ErrorLog();
        for (int i = 1; i <= 25; i++) log.Add("here", new InvalidOperationException("number " + i));
        for (int i = 0; i < 100; i++) log.Add("loop", new IOException("again"));
        Assert.Equal(ErrorLog.Max, log.Recent.Count);
        Assert.Equal(100, log.Recent[^1].Times);
        Assert.EndsWith("number 7", log.Recent[0].What);
        log.Add("long", new Exception(new string('x', 100_000)));
        Assert.True(log.Recent[^1].What.Length <= 2000);
    }
}
