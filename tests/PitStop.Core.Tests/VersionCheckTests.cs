using System.Net;
using System.Text;
using System.Text.Json;

namespace PitStop.Core.Tests;

/// <summary>
/// The new version note. Never the real internet: every answer here is made up by a stand-in that also writes down
/// exactly what PitStop asked.
/// </summary>
public class VersionCheckTests
{
    static readonly AppVersionNumber Me = new(0, 6, 0);

    sealed class MadeUp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        public readonly List<HttpRequestMessage> Asked = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) { lock (Asked) Asked.Add(r); return answer(r, ct); }
    }

    static MadeUp Answer(HttpStatusCode code, string body, string type = "application/json") =>
        new((_, _) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, type) }));

    static MadeUp Release(string tag, string extra = "") => Answer(HttpStatusCode.OK,
        $"{{\"tag_name\":{JsonSerializer.Serialize(tag)},\"draft\":false,\"prerelease\":false{extra}}}");

    static VersionAnswer Ask(MadeUp h, AppVersionNumber? me = null, TimeSpan? limit = null) =>
        new VersionCheck(() => h) { Limit = limit ?? TimeSpan.FromSeconds(5) }.AskAsync(me ?? Me).GetAwaiter().GetResult();

    [Theory]
    [InlineData("0.7.0", 0, 7, 0)]
    [InlineData("v0.7.0", 0, 7, 0)]
    [InlineData("V1.20.300", 1, 20, 300)]
    [InlineData("0.10.0", 0, 10, 0)]
    public void Plain_version_numbers_are_read(string text, int a, int b, int c)
    {
        Assert.True(AppVersionNumber.TryParse(text, out var v));
        Assert.Equal(new AppVersionNumber(a, b, c), v);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0.7")]
    [InlineData("0.7.0.1")]
    [InlineData("0.7.0-beta")]
    [InlineData(" 0.7.0")]
    [InlineData("0.7.0 ")]
    [InlineData("+1.0.0")]
    [InlineData("-1.0.0")]
    [InlineData("1..0")]
    [InlineData(".1.0")]
    [InlineData("1.0.")]
    [InlineData("vv1.0.0")]
    [InlineData("1.0.0\n")]
    [InlineData("1234567.0.0")]
    [InlineData("١.٢.٣")]                   // digits of another script
    [InlineData("１.２.３")]                   // full-width digits
    [InlineData("0.7.0<script>")]
    [InlineData("https://example.invalid/0.7.0")]
    [InlineData("99999999999999999999")]
    public void Anything_else_is_not_a_version_number(string? text) => Assert.False(AppVersionNumber.TryParse(text, out _));

    [Fact]
    public void Versions_are_compared_as_numbers_not_text()
    {
        Assert.True(new AppVersionNumber(0, 10, 0) > new AppVersionNumber(0, 9, 0));
        Assert.True(new AppVersionNumber(1, 0, 0) > new AppVersionNumber(0, 99, 99));
        Assert.True(new AppVersionNumber(0, 6, 10) > new AppVersionNumber(0, 6, 9));
        Assert.Equal(new AppVersionNumber(0, 6, 0), AppVersionNumber.From(new Version(0, 6, 0, 0)));
        Assert.Equal(default, AppVersionNumber.From(null));
    }

    [Fact]
    public void It_asks_one_fixed_address_and_sends_nothing_about_the_PC()
    {
        var h = Release("v0.7.0");
        var a = Ask(h);
        Assert.Equal(VersionAnswerKind.Newer, a.Kind);
        Assert.Equal(new AppVersionNumber(0, 7, 0), a.Newest);
        var r = Assert.Single(h.Asked);
        Assert.Equal(HttpMethod.Get, r.Method);
        Assert.Equal(new Uri(VersionCheck.LatestAddress), r.RequestUri);
        Assert.Equal("https", r.RequestUri!.Scheme);
        Assert.Null(r.Content);
        Assert.Equal("PitStop", string.Join(" ", r.Headers.GetValues("User-Agent")));
        // only the program name and what kind of answer it wants: no name, PC, id, version or cookie
        Assert.Equal(["Accept", "User-Agent"], r.Headers.Select(x => x.Key).Order());
        Assert.DoesNotContain(Environment.MachineName, r.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, r.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0.6", r.ToString());
    }

    [Fact]
    public void The_releases_page_is_a_fixed_https_address_on_GitHub()
    {
        var u = new Uri(VersionCheck.ReleasesPage);
        Assert.Equal("https", u.Scheme);
        Assert.Equal("github.com", u.Host);
        Assert.EndsWith("/releases", u.AbsolutePath);
        Assert.Equal("api.github.com", new Uri(VersionCheck.LatestAddress).Host);
    }

    [Theory]
    [InlineData("v0.6.0")]   // the same
    [InlineData("0.5.9")]    // older
    [InlineData("0.0.1")]
    public void The_same_or_an_older_version_is_never_called_new(string tag)
    {
        var a = Ask(Release(tag));
        Assert.Equal(VersionAnswerKind.NotNewer, a.Kind);
        Assert.Null(VersionCheck.NoteFor(a, Me, null));
    }

    [Fact]
    public void Ten_is_newer_than_nine()
    {
        var a = Ask(Release("0.10.0"), new AppVersionNumber(0, 9, 0));
        Assert.Equal(VersionAnswerKind.Newer, a.Kind);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]          // too many questions
    [InlineData((HttpStatusCode)429)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.MovedPermanently)]   // a redirect isn't followed
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.NoContent)]
    public void Anything_but_a_plain_answer_is_quiet(HttpStatusCode code) =>
        Assert.Equal(VersionAnswerKind.Quiet, Ask(Answer(code, "{\"tag_name\":\"v9.9.9\"}")).Kind);

    [Theory]
    [InlineData("not json at all")]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("\"v0.7.0\"")]
    [InlineData("{}")]
    [InlineData("{\"tag_name\":7}")]
    [InlineData("{\"tag_name\":null}")]
    [InlineData("{\"tag_name\":\"v0.7.0-rc1\"}")]
    [InlineData("{\"tag_name\":\"latest\"}")]
    [InlineData("{\"tag_name\":\"v0.7.0\",\"draft\":true}")]
    [InlineData("{\"tag_name\":\"v0.7.0\",\"prerelease\":true}")]
    [InlineData("{\"tag_name\":\"v0.7.0\",\"prerelease\":\"no\"}")]
    [InlineData("{\"tag_name\":\"v0.7.0\"")]                // cut off
    [InlineData("<html>Sign in to the network</html>")]      // a hotel or school sign-in page
    public void A_strange_answer_is_quiet(string body) => Assert.Equal(VersionAnswerKind.Quiet, Ask(Answer(HttpStatusCode.OK, body)).Kind);

    [Fact]
    public void A_very_deep_answer_is_quiet() =>
        Assert.Equal(VersionAnswerKind.Quiet, Ask(Answer(HttpStatusCode.OK, new string('[', 5000) + new string(']', 5000))).Kind);

    [Fact]
    public void A_too_big_answer_is_quiet_whether_or_not_it_says_its_size()
    {
        string big = "{\"tag_name\":\"v0.7.0\",\"body\":\"" + new string('x', VersionCheck.MaxAnswerBytes) + "\"}";
        Assert.Equal(VersionAnswerKind.Quiet, Ask(Answer(HttpStatusCode.OK, big)).Kind);
        // an answer that doesn't say its size and just keeps coming
        var endless = new MadeUp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Endless()) }));
        Assert.Equal(VersionAnswerKind.Quiet, Ask(endless).Kind);
    }

    sealed class Endless : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)' ', offset, count); return count; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public void Offline_is_quiet()
    {
        var h = new MadeUp((_, _) => throw new HttpRequestException("No such host is known."));
        Assert.Equal(VersionAnswerKind.Quiet, Ask(h).Kind);
        var odd = new MadeUp((_, _) => throw new InvalidOperationException("something odd"));
        Assert.Equal(VersionAnswerKind.Quiet, Ask(odd).Kind);
    }

    [Fact]
    public void Time_running_out_is_quiet_and_quick()
    {
        var h = new MadeUp(async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return new HttpResponseMessage(HttpStatusCode.OK); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(VersionAnswerKind.Quiet, Ask(h, limit: TimeSpan.FromMilliseconds(300)).Kind);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        // an answer that starts and then stops coming
        var slow = new MadeUp((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Stuck()) }));
        sw.Restart();
        Assert.Equal(VersionAnswerKind.Quiet, Ask(slow, limit: TimeSpan.FromMilliseconds(300)).Kind);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    sealed class Stuck : Stream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.Infinite, ct); return 0; }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => 0; set => throw new NotSupportedException(); }
        public override void Flush() { } public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
        public override void SetLength(long v) => throw new NotSupportedException(); public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    [Fact]
    public void Nothing_else_from_the_answer_reaches_the_note()
    {
        var a = Ask(Release("v0.7.0", ",\"name\":\"<b>Click here</b>\",\"html_url\":\"https://example.invalid/evil\",\"body\":\"Download https://example.invalid/x.exe now\",\"assets\":[{\"browser_download_url\":\"https://example.invalid/x.exe\"}]"));
        var n = VersionCheck.NoteFor(a, Me, null)!;
        Assert.Equal(ClockNote.Version, n.Kind);
        Assert.Equal("settings", n.View);
        Assert.True(n.WaitForQuiet);                                    // never during a game or anything full-screen
        Assert.Equal(["0.7.0"], n.Ids);
        foreach (var t in new[] { n.Title, n.Text })
        {
            Assert.DoesNotContain("example.invalid", t);
            Assert.DoesNotContain("Click here", t);
            Assert.DoesNotContain("http", t);
        }
        Assert.Contains("0.7.0", n.Title);
        Assert.Contains("0.6.0", n.Text);
    }

    [Fact]
    public void Once_a_day_at_most()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(VersionCheck.Due(null, now));
        Assert.False(VersionCheck.Due(now.AddHours(-23), now));
        Assert.True(VersionCheck.Due(now.AddHours(-24), now));
        Assert.False(VersionCheck.Due(now.AddHours(5), now));      // a small clock change doesn't ask again
        Assert.True(VersionCheck.Due(now.AddDays(3), now));        // a clock set back days doesn't wait for ever
    }

    [Fact]
    public void Every_answer_counts_as_todays_question_and_quiet_keeps_what_was_known()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        var s = new AppSettings { VersionCheckOn = true, NewestVersion = "0.7.0" };
        var quiet = VersionCheck.After(s, VersionAnswer.Quiet, now);
        Assert.Equal(now, quiet.LastVersionCheck);
        Assert.Equal("0.7.0", quiet.NewestVersion);
        Assert.Null(VersionCheck.After(s, new(VersionAnswerKind.NotNewer, Me), now).NewestVersion);
        Assert.Equal("0.8.0", VersionCheck.After(s, new(VersionAnswerKind.Newer, new(0, 8, 0)), now).NewestVersion);
    }

    [Fact]
    public void One_note_per_version()
    {
        var a = new VersionAnswer(VersionAnswerKind.Newer, new(0, 7, 0));
        Assert.NotNull(VersionCheck.NoteFor(a, Me, null));
        Assert.NotNull(VersionCheck.NoteFor(a, Me, "0.6.5"));
        Assert.NotNull(VersionCheck.NoteFor(a, Me, "rubbish"));
        Assert.Null(VersionCheck.NoteFor(a, Me, "0.7.0"));
        Assert.Null(VersionCheck.NoteFor(a, Me, "0.8.0"));
        Assert.Null(VersionCheck.NoteFor(a, new(0, 7, 0), null));      // already running it
        Assert.Null(VersionCheck.NoteFor(new(VersionAnswerKind.Newer, null), Me, null));
    }

    [Fact]
    public void Just_before_showing_it_checks_again()
    {
        var n = VersionCheck.NoteFor(new(VersionAnswerKind.Newer, new(0, 7, 0)), Me, null)!;
        var on = new AppSettings { VersionCheckOn = true };
        Assert.Equal(new AppVersionNumber(0, 7, 0), VersionCheck.StillWanted(n, on, Me));
        Assert.Null(VersionCheck.StillWanted(n, on with { VersionCheckOn = false }, Me));   // switched off while it waited
        Assert.Null(VersionCheck.StillWanted(n, on with { VersionToldFor = "0.7.0" }, Me)); // told already
        Assert.Null(VersionCheck.StillWanted(n, on, new(0, 7, 0)));                         // updated while it waited
        Assert.Null(VersionCheck.StillWanted(n with { Ids = [] }, on, Me));
        Assert.Null(VersionCheck.StillWanted(n with { Ids = ["0.7.0", "0.8.0"] }, on, Me));
        Assert.Null(VersionCheck.StillWanted(n with { Ids = ["https://example.invalid"] }, on, Me));
    }

    [Fact]
    public void Settings_from_0_6_0_load_with_the_note_off()
    {
        const string old = "{\"WarningsOn\":true,\"CpuLimit\":70,\"MemoryLimit\":40,\"Minutes\":3,\"CooldownMinutes\":30,\"ClockTipShown\":true," +
                           "\"GameModeTicked\":[],\"GameModeUnticked\":[],\"GameModeForce\":false,\"DownloadsAgeDays\":90,\"DuplicateFolders\":[]," +
                           "\"WeeklyCheckOn\":true,\"LastWeeklyCheck\":null,\"AfterGameReportOn\":true}";
        var s = JsonSerializer.Deserialize<AppSettings>(old)!.Normalized();
        Assert.False(s.VersionCheckOn);
        Assert.Null(s.LastVersionCheck);
        Assert.Null(s.NewestVersion);
        Assert.Null(s.VersionToldFor);
        Assert.True(s.NewStartupNoteOn);                                // job 4's switch starts on
        Assert.True(s.AfterGameReportOn);
    }

    [Fact]
    public void A_hand_edited_version_in_the_settings_never_reaches_the_screen()
    {
        var s = new AppSettings { NewestVersion = "<img src=x>", VersionToldFor = "v0.7.0" }.Normalized();
        Assert.Null(s.NewestVersion);
        Assert.Equal("0.7.0", s.VersionToldFor);
    }

    [Fact]
    public void The_version_note_waits_its_turn_and_waits_for_quiet()
    {
        var q = new ClockNotes();
        var t = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        q.Add(VersionCheck.NoteFor(new(VersionAnswerKind.Newer, new(0, 7, 0)), Me, null)!);
        q.Add(new ClockNote(ClockNote.Weekly, "w", "w", "cleanup"));
        Assert.Null(q.Next(t, gameInFront: true, fullScreenBusy: false));     // a game: nothing that waits for quiet
        Assert.Null(q.Next(t, gameInFront: false, fullScreenBusy: true));
        q.Add(new ClockNote(ClockNote.Hog, "h", "h", "overview", WaitForQuiet: false));
        Assert.Equal(ClockNote.Hog, q.Next(t, false, false)!.Kind);             // warnings first
        Assert.Null(q.Next(t.AddSeconds(5), false, false));                     // one at a time
        Assert.Equal(ClockNote.Version, q.Next(t.AddSeconds(63), false, false)!.Kind);
        Assert.Equal("settings", q.Clicked()!.View);                           // a click opens Settings
        Assert.Equal(ClockNote.Weekly, q.Next(t.AddSeconds(126), false, false)!.Kind);   // nothing was pushed away
        Assert.Equal(0, q.WaitingCount);
    }
}
