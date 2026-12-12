using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StaySphere.Application.Common;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;

namespace StaySphere.Infrastructure.Push;

/// <summary>Signs VAPID tokens with the server's key, reusing each push service's token until shortly before it expires.</summary>
public sealed class VapidSigner(IOptions<PushOptions> options, TimeProvider clock) : IDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
    private readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Expires)> _tokens = new();
    private readonly Lazy<ECDsa> _key = new(() => WebPushCrypto.VapidKey(options.Value.PublicKey!, options.Value.PrivateKey!));

    public string PublicKey => options.Value.PublicKey!.Trim();

    public string TokenFor(Uri endpoint)
    {
        var audience = endpoint.GetLeftPart(UriPartial.Authority);
        var now = clock.GetUtcNow();
        if (_tokens.TryGetValue(audience, out var cached) && cached.Expires - now > TimeSpan.FromHours(1)) return cached.Token;
        var expires = now + Lifetime;
        var token = WebPushCrypto.VapidToken(audience, options.Value.Subject, expires, _key.Value);
        _tokens[audience] = (token, expires);
        return token;
    }

    public void Dispose()
    {
        if (_key.IsValueCreated) _key.Value.Dispose();
    }
}

/// <summary>Sends encrypted pushes (RFC 8030/8291/8292). Redirects are not followed, so only the validated host is ever contacted.</summary>
public sealed class WebPushSender(HttpClient http, VapidSigner vapid, IOptions<PushOptions> options, ILogger<WebPushSender> logger) : IPushSender
{
    public async Task<PushOutcome> SendAsync(PushTarget target, PushPayload payload, bool urgent, CancellationToken ct)
    {
        try
        {
            var endpoint = new Uri(target.Endpoint);
            var body = WebPushCrypto.Encrypt(WebPushCrypto.FromBase64Url(target.P256dh), WebPushCrypto.FromBase64Url(target.Auth),
                JsonSerializer.SerializeToUtf8Bytes(payload, Json.Options));
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            request.Content.Headers.ContentEncoding.Add("aes128gcm");
            request.Headers.TryAddWithoutValidation("TTL", options.Value.TtlSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            request.Headers.TryAddWithoutValidation("Urgency", urgent ? "high" : "normal");
            request.Headers.TryAddWithoutValidation("Authorization", $"vapid t={vapid.TokenFor(endpoint)}, k={vapid.PublicKey}");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.IsSuccessStatusCode) return PushOutcome.Delivered;
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) return PushOutcome.Gone;
            logger.LogWarning("Push service {Host} answered {Status}", endpoint.Host, (int)response.StatusCode);
            return PushOutcome.Failed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or CryptographicException or UriFormatException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Push delivery failed");
            return PushOutcome.Failed;
        }
    }
}

/// <summary>In-process queue of pushes; when it's full, new pushes are dropped (the notification itself is already saved).</summary>
public sealed class ChannelPushQueue(IOptions<PushOptions> options) : IPushQueue
{
    private readonly Channel<PushRequest> _channel = Channel.CreateBounded<PushRequest>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    public ChannelReader<PushRequest> Reader => _channel.Reader;

    public bool TryEnqueue(PushRequest request) => options.Value.Enabled && _channel.Writer.TryWrite(request);
}

/// <summary>Delivers queued pushes in the background, one scope per message.</summary>
public sealed class PushDeliveryWorker(ChannelPushQueue queue, IServiceScopeFactory scopes, ILogger<PushDeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IPushService>().DeliverAsync(request, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Push delivery to user {UserId} failed", request.UserId);
            }
        }
    }
}
