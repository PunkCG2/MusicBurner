using System.Net;
using System.Text;
using System.Text.Json;
using MusicBurner.Core.Metadata;

namespace MusicBurner.Core.Tests.Metadata;

public class MusicBrainzClientTests
{
    private const string DiscId = "I5l9cCSFccLKFEKS.7wqSZAorPU-";
    private const string Toc = "1+3+95462+150+15363+32314";

    private const string DiscIdUrl =
        "https://musicbrainz.org/ws/2/discid/I5l9cCSFccLKFEKS.7wqSZAorPU-?inc=artist-credits+recordings+labels&fmt=json";

    private const string TocUrl =
        "https://musicbrainz.org/ws/2/discid/-?toc=1+3+95462+150+15363+32314&inc=artist-credits+recordings+labels&fmt=json";

    // ---- Disc ID lookup -------------------------------------------------------------------------------------------

    [Fact]
    public async Task Found_by_disc_id_parses_release()
    {
        var (client, handler, time) = Create(_ => Json(Fixture("discid-found.json")));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Found);
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Url.Should().Be(DiscIdUrl);
        handler.Requests[0].Method.Should().Be(HttpMethod.Get);

        var release = result.Releases.Should().ContainSingle().Subject;
        release.Id.Should().Be("6a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d");
        release.Title.Should().Be("Double Album");
        release.Artist.Should().Be("Artist A & Artist B");
        release.IsVariousArtists.Should().BeFalse();
        release.Country.Should().Be("GB");
        release.Date.Should().Be("1994-03-01");
        release.Format.Should().Be("CD");
        release.Label.Should().Be("Label A");
        release.DiscNumber.Should().Be(2);
        release.DiscCount.Should().Be(2);
        release.HasFrontCover.Should().BeTrue();
        release.Tracks.Should().Equal(
            new MbTrack(1, "First Song", "Artist A feat. Guest", "b0000000-0000-4000-8000-000000000011"),
            new MbTrack(2, "Second Song", "Artist B", "b0000000-0000-4000-8000-000000000012"),
            // No track credit: falls back to the release credit.
            new MbTrack(3, "Third Song", "Artist A & Artist B", "b0000000-0000-4000-8000-000000000013"));
    }

    [Fact]
    public async Task Various_artists_flag()
    {
        var (va, _, vaTime) = Create(_ => Json(Fixture("discid-various.json")));
        var vaResult = await Pump(vaTime, va.LookupAsync(DiscId, Toc, CancellationToken.None));

        var compilation = vaResult.Releases.Should().ContainSingle().Subject;
        compilation.IsVariousArtists.Should().BeTrue();
        compilation.Artist.Should().Be("Various Artists");
        compilation.Label.Should().BeNull();
        compilation.HasFrontCover.Should().BeFalse();
        compilation.Tracks.Select(t => t.Artist).Should().Equal("Band One", "Band Two");

        var (feat, _, featTime) = Create(_ => Json(Fixture("discid-feat.json")));
        var featResult = await Pump(featTime, feat.LookupAsync(DiscId, Toc, CancellationToken.None));

        var single = featResult.Releases.Should().ContainSingle().Subject;
        single.IsVariousArtists.Should().BeFalse();
        single.Artist.Should().Be("A feat. B");
        single.Label.Should().BeNull();
        single.DiscNumber.Should().Be(1);
        single.DiscCount.Should().Be(1);
    }

    [Fact]
    public async Task No_match_then_toc_gives_suggestions()
    {
        var (client, handler, time) = Create(
            _ => Json(Fixture("not-found.json"), HttpStatusCode.NotFound),
            _ => Json(Fixture("toc-suggestions.json")));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Suggestions);
        handler.Requests.Should().HaveCount(2);
        handler.Requests[0].Url.Should().Be(DiscIdUrl);
        handler.Requests[1].Url.Should().Contain("discid/-?toc=");
        handler.Requests[1].Url.Should().Be(TocUrl);
        (handler.Requests[1].At - handler.Requests[0].At).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));

        result.Releases.Select(r => r.Title).Should().Equal("Fuzzy Match One", "Fuzzy Match Two");
        // The TOC has 3 tracks: the first medium with 3 tracks is the disc.
        result.Releases[0].DiscNumber.Should().Be(2);
        result.Releases[0].DiscCount.Should().Be(2);
        result.Releases[0].Format.Should().Be("Enhanced CD");
        result.Releases[0].Tracks.Select(t => t.Title).Should().Equal("Fuzzy 1", "Fuzzy 2", "Fuzzy 3");
        result.Releases[1].DiscNumber.Should().Be(1);
        result.Releases[1].Country.Should().BeNull();
        result.Releases[1].Date.Should().BeNull();
        result.Releases[1].HasFrontCover.Should().BeFalse();
    }

    [Fact]
    public async Task Empty_disc_id_list_falls_back_to_toc()
    {
        var (client, handler, time) = Create(
            _ => Json(Fixture("toc-empty.json")),
            _ => Json(Fixture("toc-suggestions.json")));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Suggestions);
        handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Nothing_found_is_NoMatch()
    {
        var (client, handler, time) = Create(
            _ => Json(Fixture("not-found.json"), HttpStatusCode.NotFound),
            _ => Json(Fixture("toc-empty.json")));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.NoMatch);
        result.Releases.Should().BeEmpty();
        handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Busy_server_is_asked_once_more_then_Busy()
    {
        var (client, handler, time) = Create(_ => Json("", HttpStatusCode.ServiceUnavailable));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Busy);
        result.Releases.Should().BeEmpty();
        handler.Requests.Select(r => r.Url).Should().HaveCount(2, "one retry of the Disc ID, and a busy server is not asked for the TOC")
            .And.OnlyContain(u => u.Contains("/discid/" + DiscId, StringComparison.Ordinal));
        (handler.Requests[1].At - handler.Requests[0].At).Should().BeGreaterThanOrEqualTo(MusicBrainzClient.BusyRetryDelay);
    }

    [Fact]
    public async Task Busy_then_answer_on_the_retry_is_used()
    {
        var (client, handler, time) = Create(
            _ => Json("", HttpStatusCode.ServiceUnavailable),
            _ => Json(Fixture("discid-found.json")));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Found);
        handler.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task Busy_on_the_toc_search_after_no_disc_id_match_is_Busy()
    {
        // The case seen on 2026-12-07: the Disc ID is unknown (404) and the TOC search answers 503 twice.
        var (client, handler, time) = Create(
            _ => Json(Fixture("not-found.json"), HttpStatusCode.NotFound),
            _ => Json("", HttpStatusCode.ServiceUnavailable));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Busy);
        handler.Requests.Should().HaveCount(3);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Rate_limit_and_server_errors_are_Busy(HttpStatusCode status)
    {
        var (client, _, time) = Create(_ => Json("", status));

        (await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None))).Status
            .Should().Be(LookupStatus.Busy);
    }

    [Theory]
    [InlineData(4, 4)]
    [InlineData(60, 5)]
    public async Task Retry_waits_for_Retry_After_capped(int retryAfterSeconds, int expectedSeconds)
    {
        var (client, handler, time) = Create(_ =>
        {
            var busy = Json("", HttpStatusCode.ServiceUnavailable);
            busy.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfterSeconds));
            return busy;
        });

        await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        var gap = handler.Requests[1].At - handler.Requests[0].At;
        gap.Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(expectedSeconds))
            .And.BeLessThan(TimeSpan.FromSeconds(expectedSeconds + 1));
    }

    [Fact]
    public async Task Timeout_is_Offline()
    {
        var (client, _, time) = Create(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Json("{}");
        });
        var start = time.GetUtcNow();

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Offline);
        (time.GetUtcNow() - start).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Network_error_is_Offline()
    {
        var (client, _, time) = Create((_, _) => throw new HttpRequestException("no route to host"));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Offline);
    }

    [Fact]
    public async Task Malformed_json_is_Offline()
    {
        var (client, _, time) = Create(_ => Json("<html>captive portal</html>"));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        result.Status.Should().Be(LookupStatus.Offline);
    }

    [Fact]
    public async Task Caller_cancellation_is_not_swallowed()
    {
        using var cts = new CancellationTokenSource();
        var (client, _, time) = Create(async (_, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return Json("{}");
        });

        var act = () => Pump(time, client.LookupAsync(DiscId, Toc, cts.Token));

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task Invalid_toc_is_not_sent()
    {
        var (client, handler, time) = Create(_ => Json(Fixture("not-found.json"), HttpStatusCode.NotFound));

        var result = await Pump(time, client.LookupAsync(DiscId, "1+3&email=x", CancellationToken.None));

        result.Status.Should().Be(LookupStatus.NoMatch);
        handler.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task User_agent_has_no_contact()
    {
        var (client, handler, time) = Create(_ => Json(Fixture("discid-found.json")));

        await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        MusicBrainzClient.UserAgent("1.2.3").Should().Be("MusicBurner/1.2.3");
        handler.Requests[0].UserAgent.Should().Be("MusicBurner/1.2.3");
    }

    [Fact]
    public void User_agent_drops_the_build_metadata()
    {
        // The informational version carries "+<commit>" (SourceLink): MusicBrainz only gets the version.
        MusicBrainzClient.UserAgent("1.2.3+0123abcd").Should().Be("MusicBurner/1.2.3");
        MusicBrainzClient.UserAgent("1.2.3-beta.1+0123abcd").Should().Be("MusicBurner/1.2.3-beta.1");
        MusicBrainzClient.UserAgent("1.2.3").Should().Be("MusicBurner/1.2.3");
    }

    [Fact]
    public async Task Disc_count_counts_only_cd_media()
    {
        // A CD + DVD + Blu-ray edition: DVD-Video (position 1), CD (2), CD with this Disc ID (3), Blu-ray (4).
        var doc = System.Text.Json.Nodes.JsonNode.Parse(Fixture("discid-found.json"))!;
        var media = doc["releases"]![0]!["media"]!.AsArray();
        var dvd = media[0]!.DeepClone();
        dvd["format"] = "DVD-Video";
        dvd["discs"] = new System.Text.Json.Nodes.JsonArray();
        var bluRay = dvd.DeepClone();
        bluRay["format"] = "Blu-ray";
        media.Insert(0, dvd);
        media.Add(bluRay);
        for (var i = 0; i < media.Count; i++)
        {
            media[i]!["position"] = i + 1;
        }

        var (client, _, time) = Create(_ => Json(doc.ToJsonString()));
        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        var release = result.Releases.Should().ContainSingle().Subject;
        release.DiscCount.Should().Be(2, "only the CD media of the release are discs this app can rip");
        release.DiscNumber.Should().Be(2, "the disc is the second CD, whatever its medium position");
        release.Tracks.Select(t => t.Title).Should().Equal("First Song", "Second Song", "Third Song");
    }

    [Fact]
    public async Task Rate_limited_to_one_per_second()
    {
        var (client, handler, time) = Create(_ => Json(Fixture("discid-found.json")));

        await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));
        await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        handler.Requests.Should().HaveCount(2);
        (handler.Requests[1].At - handler.Requests[0].At).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Hostile_strings_are_trimmed_and_cleaned()
    {
        var hostile = "\u0001" + new string('x', 499) + "\u0001\u001b[31m" + new string('y', 500);
        var json = Fixture("discid-feat.json")
            .Replace("\"Single Song\"", JsonSerializer.Serialize(hostile), StringComparison.Ordinal)
            .Replace("\"Single\"", JsonSerializer.Serialize(hostile), StringComparison.Ordinal)
            .Replace("\"US\"", JsonSerializer.Serialize("U\u0000S\u0085"), StringComparison.Ordinal);
        var (client, _, time) = Create(_ => Json(json));

        var result = await Pump(time, client.LookupAsync(DiscId, Toc, CancellationToken.None));

        var release = result.Releases.Should().ContainSingle().Subject;
        foreach (var s in new[] { release.Title, release.Tracks[0].Title })
        {
            s.Should().HaveLength(200);
            s.Any(char.IsControl).Should().BeFalse();
            s.Should().StartWith("xxx");
        }
        release.Country.Should().Be("US");
    }

    // ---- Cover Art Archive ----------------------------------------------------------------------------------------

    private const string ReleaseId = "6a8b9c0d-1e2f-4a3b-8c4d-5e6f7a8b9c0d";

    [Fact]
    public async Task Cover_404_is_null()
    {
        var (client, handler, time) = Create(_ => Json("", HttpStatusCode.NotFound));

        var cover = await Pump(time, client.GetFrontCoverAsync(ReleaseId, CancellationToken.None));

        cover.Should().BeNull();
        handler.Requests.Should().ContainSingle();
        handler.Requests[0].Url.Should().Be($"https://coverartarchive.org/release/{ReleaseId}/front-500");
        handler.Requests[0].UserAgent.Should().Be("MusicBurner/1.2.3");
    }

    [Fact]
    public async Task Cover_follows_redirects()
    {
        var image = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        var (client, handler, time) = Create(
            _ => Redirect("https://archive.org/download/mbid-x/mbid-x-1_thumb500.jpg"),
            _ => Bytes(image));

        var cover = await Pump(time, client.GetFrontCoverAsync(ReleaseId, CancellationToken.None));

        cover.Should().Equal(image);
        handler.Requests.Select(r => r.Url).Should().Equal(
            $"https://coverartarchive.org/release/{ReleaseId}/front-500",
            "https://archive.org/download/mbid-x/mbid-x-1_thumb500.jpg");
    }

    [Fact]
    public async Task Cover_gives_up_after_five_redirects()
    {
        var (client, handler, time) = Create(_ => Redirect("https://archive.org/loop.jpg"));

        (await Pump(time, client.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();
        handler.Requests.Should().HaveCount(6, "the first request and 5 redirects");
    }

    [Fact]
    public void Shared_handler_follows_no_redirects_and_keeps_no_cookies()
    {
        // The cover client's own loop (5 hops, HTTPS only) only runs when the handler does not follow redirects itself.
        using var handler = MusicBrainzClient.CreateHandler();

        handler.AllowAutoRedirect.Should().BeFalse();
        handler.UseCookies.Should().BeFalse();
    }

    [Fact]
    public async Task Cover_errors_are_null()
    {
        var (net, _, netTime) = Create((_, _) => throw new HttpRequestException("offline"));
        (await Pump(netTime, net.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();

        var (insecure, _, insecureTime) = Create(_ => Redirect("http://archive.org/x.jpg"));
        (await Pump(insecureTime, insecure.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();

        var (slow, _, slowTime) = Create(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return Bytes([1]);
        });
        (await Pump(slowTime, slow.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();

        var (bad, badHandler, badTime) = Create(_ => Bytes([1]));
        (await Pump(badTime, bad.GetFrontCoverAsync("../../admin", CancellationToken.None))).Should().BeNull();
        badHandler.Requests.Should().BeEmpty("a release ID that is not an MBID is never sent");
    }

    [Fact]
    public async Task Cover_larger_than_10_MB_is_null()
    {
        var big = new byte[(10 * 1024 * 1024) + 1];
        var (declared, _, declaredTime) = Create(_ => Bytes(big));
        (await Pump(declaredTime, declared.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();

        var (chunked, _, chunkedTime) = Create(_ => Bytes(big, withLength: false));
        (await Pump(chunkedTime, chunked.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().BeNull();

        var exact = new byte[10 * 1024 * 1024];
        var (ok, _, okTime) = Create(_ => Bytes(exact, withLength: false));
        (await Pump(okTime, ok.GetFrontCoverAsync(ReleaseId, CancellationToken.None))).Should().HaveCount(exact.Length);
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------

    private static (MusicBrainzClient Client, FakeHandler Handler, ManualTimeProvider Time) Create(
        params Func<HttpRequestMessage, HttpResponseMessage>[] responses) =>
        Create(responses.Select(r => (Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>)
            ((req, _) => Task.FromResult(r(req)))).ToArray());

    private static (MusicBrainzClient Client, FakeHandler Handler, ManualTimeProvider Time) Create(
        params Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] responses)
    {
        var time = new ManualTimeProvider();
        var handler = new FakeHandler(time, responses);
        var client = new MusicBrainzClient(new HttpClient(handler), "1.2.3", time);
        return (client, handler, time);
    }

    /// <summary>Advances the fake clock in 250 ms steps until <paramref name="task"/> completes.</summary>
    private static async Task<T> Pump<T>(ManualTimeProvider time, Task<T> task)
    {
        for (var i = 0; i < 2000 && !task.IsCompleted; i++)
        {
            await Task.Delay(1);
            time.Advance(TimeSpan.FromMilliseconds(250));
        }
        return await task;
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private static HttpResponseMessage Bytes(byte[] body, bool withLength = true)
    {
        HttpContent content = withLength
            ? new ByteArrayContent(body)
            : new StreamContent(new UnknownLengthStream(body));
        content.Headers.ContentType = new("image/jpeg");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static string Fixture(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "tests", "MusicBurner.Core.Tests", "Metadata", "fixtures", name);
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        throw new FileNotFoundException($"Fixture not found: {name}");
    }

    private sealed record RecordedRequest(string Url, HttpMethod Method, string UserAgent, DateTimeOffset At);

    /// <summary>Serves the responses in order (the last one repeats) and records every request.</summary>
    private sealed class FakeHandler(
        TimeProvider time,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>[] responses) : HttpMessageHandler
    {
        private int _next;

        public List<RecordedRequest> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests)
            {
                Requests.Add(new RecordedRequest(
                    request.RequestUri!.OriginalString,
                    request.Method,
                    request.Headers.UserAgent.ToString(),
                    time.GetUtcNow()));
            }
            var responder = responses[Math.Min(_next++, responses.Length - 1)];
            return responder(request, ct);
        }
    }

    /// <summary>A stream whose length is unknown, so the content has no Content-Length header.</summary>
    private sealed class UnknownLengthStream(byte[] data) : MemoryStream(data)
    {
        public override bool CanSeek => false;
    }
}

/// <summary>Deterministic <see cref="TimeProvider"/>: time only moves on <see cref="Advance"/>.</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override long GetTimestamp() => GetUtcNow().UtcTicks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due;
        lock (_gate)
        {
            _now += delta;
            due = _timers.Where(t => t.Due <= _now).ToList();
            foreach (var t in due)
            {
                t.Reschedule();
            }
        }
        foreach (var t in due)
        {
            t.Fire();
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public DateTimeOffset Due { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
                _period = period;
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    Due = owner._now + dueTime;
                    owner._timers.Add(this);
                }
            }
            return true;
        }

        /// <summary>Called under the owner's lock when the timer is due.</summary>
        public void Reschedule()
        {
            owner._timers.Remove(this);
            if (_period != Timeout.InfiniteTimeSpan && _period > TimeSpan.Zero)
            {
                Due += _period;
                owner._timers.Add(this);
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (owner._gate)
            {
                owner._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
