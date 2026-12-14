using System.Net;
using System.Text.Json;

namespace PitStop.Core;

/// <summary>
/// A version number like 0.7.0, read strictly: three numbers with dots, an optional "v" in front, nothing else.
/// Compared as numbers, so 0.10.0 is newer than 0.9.0.
/// </summary>
public readonly record struct AppVersionNumber(int Major, int Minor, int Patch) : IComparable<AppVersionNumber>
{
    public static bool TryParse(string? text, out AppVersionNumber v)
    {
        v = default;
        if (text is null || text.Length is 0 or > 20) return false;
        var s = text[0] is 'v' or 'V' ? text.AsSpan(1) : text.AsSpan();
        Span<int> n = stackalloc int[3];
        int part = 0, digits = 0, value = 0;
        foreach (var c in s)
        {
            if (c == '.')
            {
                if (digits == 0 || part == 2) return false;
                n[part++] = value; digits = 0; value = 0;
            }
            else if (c is >= '0' and <= '9')   // only plain ASCII digits; no signs, spaces, letters or other scripts' digits
            {
                if (++digits > 6) return false;
                value = value * 10 + (c - '0');
            }
            else return false;
        }
        if (digits == 0 || part != 2) return false;
        n[2] = value;
        v = new(n[0], n[1], n[2]);
        return true;
    }

    /// <summary>PitStop's own version, from its program file (0.6.0.0 → 0.6.0).</summary>
    public static AppVersionNumber From(Version? v) => v is null ? default : new(Math.Max(0, v.Major), Math.Max(0, v.Minor), Math.Max(0, v.Build));

    public int CompareTo(AppVersionNumber o) =>
        Major != o.Major ? Major.CompareTo(o.Major) : Minor != o.Minor ? Minor.CompareTo(o.Minor) : Patch.CompareTo(o.Patch);

    public static bool operator >(AppVersionNumber a, AppVersionNumber b) => a.CompareTo(b) > 0;
    public static bool operator <(AppVersionNumber a, AppVersionNumber b) => a.CompareTo(b) < 0;
    public static bool operator >=(AppVersionNumber a, AppVersionNumber b) => a.CompareTo(b) >= 0;
    public static bool operator <=(AppVersionNumber a, AppVersionNumber b) => a.CompareTo(b) <= 0;

    public override string ToString() => $"{Major}.{Minor}.{Patch}";
}

/// <summary>Quiet = offline, blocked, too many questions, a time-out or a strange answer: say nothing, try again another day.</summary>
public enum VersionAnswerKind { Quiet, NotNewer, Newer }

public sealed record VersionAnswer(VersionAnswerKind Kind, AppVersionNumber? Newest = null)
{
    public static readonly VersionAnswer Quiet = new(VersionAnswerKind.Quiet);
}

/// <summary>
/// The "new version available" note (off until the owner switches it on). Asks GitHub's public address for the latest
/// release of PitStop, over https, at most once a day, with a short time limit. It sends nothing but the question itself
/// and a plain "PitStop" as the program name (GitHub requires one): no name, PC details or id, no cookies.
/// Only the version number is used from the answer; everything else in it is ignored and never shown.
/// It never downloads or installs anything, and the only address it ever opens is the fixed releases page.
/// </summary>
public sealed class VersionCheck
{
    public const string LatestAddress = "https://api.github.com/repos/doom37724-lab/PitStop/releases/latest";
    /// <summary>The one address the note's button opens. Never an address from the answer.</summary>
    public const string ReleasesPage = "https://github.com/doom37724-lab/PitStop/releases";
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(10);
    /// <summary>Not before PitStop has run this long, so it doesn't add to the busy minutes after signing in.</summary>
    public static readonly TimeSpan FirstWait = TimeSpan.FromMinutes(5);
    /// <summary>A real answer is a few kilobytes; anything over this is read no further and counts as strange.</summary>
    public const int MaxAnswerBytes = 256 * 1024;

    readonly Func<HttpMessageHandler> _handler;
    /// <summary>The time limit for the whole question; tests use a shorter one.</summary>
    internal TimeSpan Limit { get; init; } = TimeLimit;

    /// <summary><paramref name="handler"/> is for tests (made-up answers); PitStop itself uses a plain https handler.</summary>
    public VersionCheck(Func<HttpMessageHandler>? handler = null) => _handler = handler ?? Plain;

    static HttpMessageHandler Plain() => new SocketsHttpHandler
    {
        AllowAutoRedirect = false,   // only the one fixed address is asked; a redirect counts as a strange answer
        UseCookies = false,
        ConnectTimeout = TimeLimit,
        AutomaticDecompression = DecompressionMethods.None,
        MaxResponseHeadersLength = 64,   // kilobytes
    };

    /// <summary>Is it time to ask? Once a day at most. A clock set back by more than a day asks again instead of waiting for ever.</summary>
    public static bool Due(DateTime? lastUtc, DateTime utcNow) =>
        lastUtc is not DateTime last || utcNow - last >= Every || last - utcNow > Every;

    /// <summary>Asks GitHub once. Never throws: anything unexpected is Quiet.</summary>
    public async Task<VersionAnswer> AskAsync(AppVersionNumber current, CancellationToken stop = default)
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
            limit.CancelAfter(Limit);
            using var client = new HttpClient(_handler(), disposeHandler: true) { Timeout = Limit, MaxResponseContentBufferSize = MaxAnswerBytes };
            using var ask = new HttpRequestMessage(HttpMethod.Get, LatestAddress) { Version = HttpVersion.Version11 };
            ask.Headers.TryAddWithoutValidation("User-Agent", "PitStop");
            ask.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var answer = await client.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (answer.StatusCode != HttpStatusCode.OK) return VersionAnswer.Quiet;   // 403/429 = too many questions, 404, redirects…
            if (answer.Content.Headers.ContentLength is long told && told > MaxAnswerBytes) return VersionAnswer.Quiet;
            var bytes = await ReadAtMost(answer.Content, MaxAnswerBytes, limit.Token).ConfigureAwait(false);
            return bytes is null ? VersionAnswer.Quiet : Read(bytes, current);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return VersionAnswer.Quiet; }
    }

    static async Task<byte[]?> ReadAtMost(HttpContent content, int max, CancellationToken stop)
    {
        await using var s = await content.ReadAsStreamAsync(stop).ConfigureAwait(false);
        var buf = new byte[max + 1];
        int got = 0;
        while (got < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(got), stop).ConfigureAwait(false);
            if (n == 0) break;
            got += n;
        }
        return got > max ? null : buf[..got];
    }

    /// <summary>Only "tag_name" is read. A draft or pre-release, a missing or odd number, or anything not JSON is Quiet.</summary>
    internal static VersionAnswer Read(ReadOnlySpan<byte> json, AppVersionNumber current)
    {
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 32 });
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return VersionAnswer.Quiet;
            if (root.TryGetProperty("draft", out var d) && d.ValueKind != JsonValueKind.False) return VersionAnswer.Quiet;
            if (root.TryGetProperty("prerelease", out var p) && p.ValueKind != JsonValueKind.False) return VersionAnswer.Quiet;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return VersionAnswer.Quiet;
            if (!AppVersionNumber.TryParse(tag.GetString(), out var v)) return VersionAnswer.Quiet;
            return v > current ? new(VersionAnswerKind.Newer, v) : new(VersionAnswerKind.NotNewer, v);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException) { return VersionAnswer.Quiet; }
    }

    /// <summary>
    /// The settings after an answer. Every answer, Quiet too, counts as today's question (so a failure waits a day).
    /// A newer version is kept to show in Settings; "not newer" clears it (it was taken back, or PitStop was updated).
    /// </summary>
    public static AppSettings After(AppSettings s, VersionAnswer a, DateTime utcNow) => s with
    {
        LastVersionCheck = utcNow,
        NewestVersion = a.Kind switch
        {
            VersionAnswerKind.Newer => a.Newest!.Value.ToString(),
            VersionAnswerKind.NotNewer => null,
            _ => s.NewestVersion,
        },
    };

    /// <summary>The note for an answer, or null: only a version newer than this one, and only once per version.</summary>
    public static ClockNote? NoteFor(VersionAnswer a, AppVersionNumber current, string? toldFor)
    {
        if (a.Kind != VersionAnswerKind.Newer || a.Newest is not AppVersionNumber v || v <= current) return null;
        if (AppVersionNumber.TryParse(toldFor, out var told) && told >= v) return null;
        return new ClockNote(ClockNote.Version, $"PitStop {v} is out",
            $"You have {current}. Click to see where to get it. PitStop never downloads or installs anything by itself.", "settings", Seconds: 10)
        { Ids = [v.ToString()] };
    }

    /// <summary>
    /// Just before the note shows: still on, still newer than this PitStop, and not told already (another note of the same
    /// version can't sneak in). Returns the version to mark as told, or null to drop the note.
    /// </summary>
    public static AppVersionNumber? StillWanted(ClockNote n, AppSettings s, AppVersionNumber current)
    {
        if (!s.VersionCheckOn || n.Ids.Count != 1 || !AppVersionNumber.TryParse(n.Ids[0], out var v) || v <= current) return null;
        if (AppVersionNumber.TryParse(s.VersionToldFor, out var told) && told >= v) return null;
        return v;
    }
}
