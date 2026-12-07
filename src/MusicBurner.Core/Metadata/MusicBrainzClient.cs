using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicBurner.Core.Metadata;

/// <summary>
/// MusicBrainz release lookup by Disc ID, then by TOC, plus the Cover Art Archive front cover (design §6.4).
/// At most one MusicBrainz request per second, 10 s per request, <c>User-Agent: MusicBurner/&lt;version&gt;</c> with no
/// contact, and nothing but the Disc ID or the TOC in the query. Responses are untrusted: every string is cleaned.
/// </summary>
/// <param name="http">HTTP client. Not disposed by this class.</param>
/// <param name="appVersion">App version for the <c>User-Agent</c>.</param>
/// <param name="time">Clock for the rate limit and the timeouts; <see cref="TimeProvider.System"/> by default.</param>
public sealed partial class MusicBrainzClient(HttpClient http, string appVersion, TimeProvider? time = null)
    : IReleaseLookup
{
    /// <summary>MBID of the special "Various Artists" artist.</summary>
    public const string VariousArtistsId = "89ad4ac3-39f7-470e-963a-56509c546377";

    /// <summary>Time allowed for one request, response body included.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Minimum time between the starts of two MusicBrainz requests.</summary>
    public static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Wait before the one retry of a request MusicBrainz answered busy (429, 503 or another 5xx) without a
    /// <c>Retry-After</c>; a <c>Retry-After</c> is honoured up to <see cref="MaxBusyRetryDelay"/>.
    /// </summary>
    public static readonly TimeSpan BusyRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Longest wait before the retry, whatever <c>Retry-After</c> says.</summary>
    public static readonly TimeSpan MaxBusyRetryDelay = TimeSpan.FromSeconds(5);

    private const string BaseUrl = "https://musicbrainz.org/ws/2/discid/";
    private const string Includes = "inc=artist-credits+recordings+labels&fmt=json";

    /// <summary>Largest MusicBrainz response accepted (a large box set is well under 1 MB).</summary>
    private const long MaxResponseBytes = 8L * 1024 * 1024;

    private readonly HttpClient _http = http ?? throw new ArgumentNullException(nameof(http));
    private readonly string _userAgent = UserAgent(appVersion ?? throw new ArgumentNullException(nameof(appVersion)));
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long? _lastRequest;

    /// <summary>
    /// Handler for the one <see cref="HttpClient"/> shared by MusicBrainz and the Cover Art Archive. No cookie jar: they
    /// need none, and nothing is kept between requests. No automatic redirects: <see cref="CoverArtClient"/> follows the
    /// archive's redirects itself (at most 5, never to plain HTTP), and MusicBrainz's fixed HTTPS URLs do not redirect.
    /// </summary>
    public static SocketsHttpHandler CreateHandler() => new() { UseCookies = false, AllowAutoRedirect = false };

    /// <summary>
    /// The one place the <c>User-Agent</c> is built. No contact on purpose (design §6.4): when the project has a public
    /// URL, it is added here as <c>MusicBurner/&lt;version&gt; ( &lt;url&gt; )</c>. Build metadata (the
    /// <c>+&lt;commit&gt;</c> suffix of the informational version) is dropped: MusicBrainz only gets the version.
    /// </summary>
    public static string UserAgent(string appVersion)
    {
        ArgumentNullException.ThrowIfNull(appVersion);
        var plus = appVersion.IndexOf('+', StringComparison.Ordinal);
        return $"MusicBurner/{(plus >= 0 ? appVersion[..plus] : appVersion)}";
    }

    /// <inheritdoc />
    public async Task<LookupResult> LookupAsync(string discId, string tocQuery, CancellationToken ct)
    {
        var toc = NormalizeToc(tocQuery);
        var trackCount = toc is null ? (int?)null : TocTrackCount(toc);

        if (discId is not null && DiscIdPattern().IsMatch(discId))
        {
            var (outcome, doc) = await GetJsonRetryingAsync(
                $"{BaseUrl}{Uri.EscapeDataString(discId)}?{Includes}", ct).ConfigureAwait(false);
            if (outcome is Outcome.Offline or Outcome.Busy)
            {
                return new LookupResult(outcome == Outcome.Busy ? LookupStatus.Busy : LookupStatus.Offline, []);
            }
            using (doc)
            {
                List<MbRelease> releases = doc is null ? [] : ParseReleases(doc.RootElement, discId, trackCount);
                if (releases.Count > 0)
                {
                    return new LookupResult(LookupStatus.Found, releases);
                }
            }
        }

        if (toc is null)
        {
            return new LookupResult(LookupStatus.NoMatch, []);
        }

        var (tocOutcome, tocDoc) = await GetJsonRetryingAsync($"{BaseUrl}-?toc={toc}&{Includes}", ct).ConfigureAwait(false);
        if (tocOutcome is Outcome.Offline or Outcome.Busy)
        {
            return new LookupResult(tocOutcome == Outcome.Busy ? LookupStatus.Busy : LookupStatus.Offline, []);
        }
        using (tocDoc)
        {
            List<MbRelease> suggestions = tocDoc is null ? [] : ParseReleases(tocDoc.RootElement, null, trackCount);
            return suggestions.Count > 0
                ? new LookupResult(LookupStatus.Suggestions, suggestions)
                : new LookupResult(LookupStatus.NoMatch, []);
        }
    }

    /// <inheritdoc />
    public Task<byte[]?> GetFrontCoverAsync(string releaseId, CancellationToken ct) =>
        new CoverArtClient(_http, _userAgent, _time, RequestTimeout).GetFrontAsync(releaseId, ct);

    // ---- HTTP -----------------------------------------------------------------------------------------------------

    private enum Outcome
    {
        Ok,
        NotFound,
        Offline,
        Busy,
    }

    /// <summary><see cref="GetJsonAsync"/>, asked once more after a busy answer (MusicBrainz's rate limit is 503).</summary>
    private async Task<(Outcome, JsonDocument?)> GetJsonRetryingAsync(string url, CancellationToken ct)
    {
        var (outcome, doc, retryAfter) = await GetJsonAsync(url, ct).ConfigureAwait(false);
        if (outcome != Outcome.Busy)
        {
            return (outcome, doc);
        }

        var wait = retryAfter is { } r && r > TimeSpan.Zero ? r : BusyRetryDelay;
        await Task.Delay(wait < MaxBusyRetryDelay ? wait : MaxBusyRetryDelay, _time, ct).ConfigureAwait(false);
        (outcome, doc, _) = await GetJsonAsync(url, ct).ConfigureAwait(false);
        return (outcome, doc);
    }

    /// <summary>One rate-limited GET. <c>Ok</c> comes with the parsed document; <c>Busy</c> with the server's
    /// <c>Retry-After</c>, when it sent one.</summary>
    private async Task<(Outcome, JsonDocument?, TimeSpan?)> GetJsonAsync(string url, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_lastRequest is { } last)
            {
                var wait = MinInterval - _time.GetElapsedTime(last);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _time, ct).ConfigureAwait(false);
                }
            }
            _lastRequest = _time.GetTimestamp();

            using var timeout = new CancellationTokenSource(RequestTimeout, _time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(url));
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                    .ConfigureAwait(false);

                var status = (int)response.StatusCode;
                if (response.StatusCode == HttpStatusCode.OK)
                {
                    var body = await CoverArtClient.ReadCappedAsync(response.Content, MaxResponseBytes, linked.Token)
                        .ConfigureAwait(false);
                    if (body is null)
                    {
                        return (Outcome.Offline, null, null);
                    }
                    var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    {
                        doc.Dispose();
                        return (Outcome.Offline, null, null);
                    }
                    return (Outcome.Ok, doc, null);
                }

                // 503 is MusicBrainz's rate limit; 429 and every 5xx mean the service is there but cannot answer now.
                // Other 4xx (404 unknown Disc ID, 400 rejected query) mean "nothing for this disc".
                if (status is 429 or >= 500)
                {
                    var retry = response.Headers.RetryAfter;
                    var after = retry?.Delta ?? (retry?.Date is { } date ? date - _time.GetUtcNow() : null);
                    return (Outcome.Busy, null, after);
                }
                return status is >= 400 and < 500
                    ? (Outcome.NotFound, null, null)
                    : (Outcome.Offline, null, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (Outcome.Offline, null, null); // Timed out.
            }
            catch (Exception e) when (e is HttpRequestException or IOException or JsonException)
            {
                return (Outcome.Offline, null, null);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // ---- TOC ------------------------------------------------------------------------------------------------------

    /// <summary>Returns the TOC with '+' separators, or null if it is not 4 to 102 numbers.</summary>
    private static string? NormalizeToc(string? tocQuery)
    {
        if (string.IsNullOrWhiteSpace(tocQuery))
        {
            return null;
        }
        var parts = tocQuery.Trim().Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 4 or > 102 || !parts.All(p => p.Length <= 7 && p.All(char.IsAsciiDigit)))
        {
            return null;
        }
        return string.Join('+', parts);
    }

    /// <summary>Number of tracks in a normalized TOC (last track - first track + 1).</summary>
    private static int? TocTrackCount(string toc)
    {
        var parts = toc.Split('+');
        var first = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var last = int.Parse(parts[1], CultureInfo.InvariantCulture);
        return last >= first ? last - first + 1 : null;
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex DiscIdPattern();

    // ---- JSON -----------------------------------------------------------------------------------------------------

    /// <summary>Parses <c>releases[]</c> of a <c>discid</c> response.</summary>
    /// <param name="root">Response root.</param>
    /// <param name="discId">Disc ID whose medium is the disc, or null for a TOC search.</param>
    /// <param name="trackCount">Track count of the disc, used when no medium carries <paramref name="discId"/>.</param>
    private static List<MbRelease> ParseReleases(JsonElement root, string? discId, int? trackCount)
    {
        var result = new List<MbRelease>();
        foreach (var rel in Items(root, "releases"))
        {
            var id = MbText.CleanOrNull(Str(rel, "id"));
            if (id is null)
            {
                continue;
            }

            var credit = Prop(rel, "artist-credit");
            var artist = JoinCredit(credit) ?? "";
            var isVarious = Items(credit).Any(c => Str(Prop(c, "artist"), "id") == VariousArtistsId);

            var label = Items(rel, "label-info")
                .Select(li => MbText.CleanOrNull(Str(Prop(li, "label"), "name")))
                .FirstOrDefault(n => n is not null);

            var hasFront = Prop(Prop(rel, "cover-art-archive"), "front").ValueKind == JsonValueKind.True;

            // Only CD media count as discs ("Disc N of M"): a CD + DVD or Blu-ray edition is still one CD.
            var media = Items(rel, "media").Where(m => IsCdFormat(Str(m, "format"))).ToList();
            var index = ChooseMedium(media, discId, trackCount);
            var medium = index >= 0 ? media[index] : default;
            var discNumber = index >= 0 ? index + 1 : 1;

            result.Add(new MbRelease(
                id,
                MbText.Clean(Str(rel, "title")) ?? "",
                artist,
                isVarious,
                MbText.CleanOrNull(Str(rel, "country")),
                MbText.CleanOrNull(Str(rel, "date")),
                MbText.CleanOrNull(Str(medium, "format")),
                label,
                discNumber,
                Math.Max(media.Count, 1),
                hasFront,
                ParseTracks(medium, artist)));
        }
        return result;
    }

    /// <summary>
    /// A CD medium (CD, Enhanced CD, HDCD, SHM-CD, CD-R, 8cm CD...), or a medium of unknown format. Video CDs, CD-ROMs
    /// and non-CD formats (DVD, Blu-ray, vinyl, digital...) are not.
    /// </summary>
    private static bool IsCdFormat(string? format)
    {
        if (string.IsNullOrWhiteSpace(format))
        {
            return true;
        }
        var f = format.Trim();
        if (!f.Contains("CD", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return !(f.Contains("Video", StringComparison.OrdinalIgnoreCase)
                 || f.Contains("CD-ROM", StringComparison.OrdinalIgnoreCase)
                 || f.Equals("VCD", StringComparison.OrdinalIgnoreCase)
                 || f.Equals("SVCD", StringComparison.OrdinalIgnoreCase)
                 || f.Equals("CDV", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Index of the medium whose <c>discs[].id</c> is <paramref name="discId"/>; otherwise the first medium
    /// with <paramref name="trackCount"/> tracks; otherwise the first medium; -1 if there are none.</summary>
    private static int ChooseMedium(List<JsonElement> media, string? discId, int? trackCount)
    {
        if (discId is not null)
        {
            var byId = media.FindIndex(m => Items(m, "discs").Any(d => Str(d, "id") == discId));
            if (byId >= 0)
            {
                return byId;
            }
        }
        if (trackCount is { } count)
        {
            var byCount = media.FindIndex(m => (Int(m, "track-count") ?? Items(m, "tracks").Count()) == count);
            if (byCount >= 0)
            {
                return byCount;
            }
        }
        return media.Count > 0 ? 0 : -1;
    }

    private static List<MbTrack> ParseTracks(JsonElement medium, string releaseArtist)
    {
        var tracks = new List<MbTrack>();
        var i = 0;
        foreach (var t in Items(medium, "tracks"))
        {
            i++;
            var recording = Prop(t, "recording");
            var artist = JoinCredit(Prop(t, "artist-credit"))
                         ?? JoinCredit(Prop(recording, "artist-credit"))
                         ?? releaseArtist;
            tracks.Add(new MbTrack(
                Int(t, "position") ?? i,
                MbText.Clean(Str(t, "title") ?? Str(recording, "title")) ?? "",
                artist,
                MbText.CleanOrNull(Str(recording, "id"))));
        }
        return tracks;
    }

    /// <summary>Credited names joined with their join phrases, or null if the credit is empty.</summary>
    private static string? JoinCredit(JsonElement credit)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in Items(credit))
        {
            sb.Append(MbText.Clean(Str(c, "name") ?? Str(Prop(c, "artist"), "name")));
            sb.Append(MbText.Clean(Str(c, "joinphrase")));
        }
        return MbText.CleanOrNull(sb.ToString());
    }

    private static JsonElement Prop(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static string? Str(JsonElement obj, string name)
    {
        var value = Prop(obj, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static int? Int(JsonElement obj, string name)
    {
        var value = Prop(obj, name);
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;
    }

    private static IEnumerable<JsonElement> Items(JsonElement obj, string name) => Items(Prop(obj, name));

    private static IEnumerable<JsonElement> Items(JsonElement array) =>
        array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object)
            : [];
}
