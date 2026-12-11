using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;

namespace StaySphere.Infrastructure.External;

/// <summary>
/// Fetches iCal feeds for calendar sync. The URL comes from a host, so every connection (redirects included) is checked
/// where it is made: port 443 only, and the host name must resolve to a public internet address (<see cref="OutboundUrlPolicy"/>).
/// Checking at connect time, against the address actually dialled, also defeats DNS rebinding. No proxy is used, so the
/// check sees the real destination. Responses are capped at 2 MB and 20 seconds; HTTPS-to-HTTP redirects aren't followed.
/// </summary>
public sealed class HttpCalendarFetcher(HttpClient http, ILogger<HttpCalendarFetcher> logger) : ICalendarFetcher
{
    public const int MaxBytes = 2 * 1024 * 1024;

    public static void Configure(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(20);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("StaySphere-CalendarSync/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/calendar, text/plain;q=0.8, */*;q=0.5");
    }

    public static HttpMessageHandler CreateHandler() => new SocketsHttpHandler
    {
        UseProxy = false,
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = ConnectToPublicAddressAsync,
    };

    private static async ValueTask<Stream> ConnectToPublicAddressAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        if (endpoint.Port != 443) throw new HttpRequestException("Calendar addresses must use HTTPS on the standard port.");
        var addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        var allowed = addresses.Where(OutboundUrlPolicy.IsPublic).ToArray();
        if (allowed.Length == 0 || allowed.Length != addresses.Length)
            throw new HttpRequestException("That address points into a private network, which StaySphere won't connect to.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, endpoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, DateTimeOffset? lastModified, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (!string.IsNullOrEmpty(etag) && EntityTagHeaderValue.TryParse(etag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
        else if (lastModified is not null) request.Headers.IfModifiedSince = lastModified;

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotModified) return new(true, true, null, etag, lastModified, null);
            if (!response.IsSuccessStatusCode)
                return CalendarFetchResult.Fail(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? $"The calendar site said the address isn't valid any more (HTTP {(int)response.StatusCode}). Copy a fresh export link from it."
                    : $"The calendar site returned an error (HTTP {(int)response.StatusCode}).");
            if (response.Content.Headers.ContentLength > MaxBytes) return CalendarFetchResult.Fail("The calendar is larger than 2 MB.");

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxBytes) return CalendarFetchResult.Fail("The calendar is larger than 2 MB.");
                buffer.Write(chunk, 0, read);
            }

            return new(true, false, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length),
                response.Headers.ETag?.ToString(), response.Content.Headers.LastModified, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return CalendarFetchResult.Fail("The calendar site took too long to answer.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogInformation(ex, "Calendar fetch failed. Host={Host}", url.Host);
            return CalendarFetchResult.Fail(ex.InnerException is HttpRequestException inner ? inner.Message
                : ex.Message.Contains("private network", StringComparison.Ordinal) || ex.Message.Contains("standard port", StringComparison.Ordinal) ? ex.Message
                : "The calendar site couldn't be reached.");
        }
    }
}
