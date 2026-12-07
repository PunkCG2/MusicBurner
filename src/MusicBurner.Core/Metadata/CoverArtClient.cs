using System.Net;

namespace MusicBurner.Core.Metadata;

/// <summary>
/// Downloads front covers from the Cover Art Archive (design §6.4). Failures of any kind give null, never an error.
/// </summary>
public sealed class CoverArtClient
{
    /// <summary>Largest image accepted.</summary>
    public const long MaxImageBytes = 10L * 1024 * 1024;

    private const int MaxRedirects = 5;

    private readonly HttpClient _http;
    private readonly string _userAgent;
    private readonly TimeProvider _time;
    private readonly TimeSpan _timeout;

    /// <param name="http">HTTP client. Not disposed by this class.</param>
    /// <param name="userAgent">Value of the <c>User-Agent</c> header.</param>
    /// <param name="time">Clock for the timeout; <see cref="TimeProvider.System"/> by default.</param>
    /// <param name="timeout">Time allowed for the whole download, redirects included; 10 s by default.</param>
    public CoverArtClient(HttpClient http, string userAgent, TimeProvider? time = null, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(userAgent);
        _http = http;
        _userAgent = userAgent;
        _time = time ?? TimeProvider.System;
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
    }

    /// <summary>URL of the 500 px front image of a release.</summary>
    public static string FrontUrl(Guid releaseId) =>
        $"https://coverartarchive.org/release/{releaseId:D}/front-500";

    /// <summary>
    /// Downloads <c>front-500</c> of <paramref name="releaseId"/>, following HTTPS redirects. Returns null if the ID is
    /// not an MBID, on 404 or any other error status, network error, timeout, or an image larger than
    /// <see cref="MaxImageBytes"/>. Throws <see cref="OperationCanceledException"/> only when <paramref name="ct"/> is
    /// cancelled.
    /// </summary>
    public async Task<byte[]?> GetFrontAsync(string releaseId, CancellationToken ct)
    {
        // Only a well-formed MBID is ever put in the URL.
        if (!Guid.TryParseExact(releaseId, "D", out var id))
        {
            return null;
        }

        using var timeout = new CancellationTokenSource(_timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        try
        {
            var uri = new Uri(FrontUrl(id));
            for (var hop = 0; hop <= MaxRedirects; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
                using var response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, linked.Token)
                    .ConfigureAwait(false);

                if (IsRedirect(response.StatusCode))
                {
                    var location = response.Headers.Location;
                    if (location is null)
                    {
                        return null;
                    }
                    uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                    if (uri.Scheme != Uri.UriSchemeHttps)
                    {
                        return null; // Never downgrade to plain HTTP.
                    }
                    continue;
                }

                if (response.StatusCode != HttpStatusCode.OK)
                {
                    return null;
                }
                return await ReadCappedAsync(response.Content, MaxImageBytes, linked.Token).ConfigureAwait(false);
            }
            return null; // Too many redirects.
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null; // Timed out.
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return null;
        }
    }

    private static bool IsRedirect(HttpStatusCode status) => status is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    /// <summary>
    /// Reads <paramref name="content"/> whole, or returns null if it is (or declares to be) larger than
    /// <paramref name="maxBytes"/>.
    /// </summary>
    internal static async Task<byte[]?> ReadCappedAsync(HttpContent content, long maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is { } declared && declared > maxBytes)
        {
            return null;
        }

        var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                {
                    return null;
                }
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
    }
}
