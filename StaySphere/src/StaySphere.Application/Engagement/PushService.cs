using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Contracts.Engagement;
using StaySphere.Domain.Common;
using StaySphere.Domain.Engagement;

namespace StaySphere.Application.Engagement;

/// <summary>Browser push notifications: which devices a user has turned them on for, and delivery to those devices.</summary>
public interface IPushService
{
    PushConfigDto Config();
    Task<Result> SaveAsync(SavePushSubscriptionRequest request, CancellationToken ct);
    Task RemoveAsync(RemovePushSubscriptionRequest request, CancellationToken ct);
    Task<Result> RenewAsync(RenewPushSubscriptionRequest request, CancellationToken ct);
    /// <returns>How many devices accepted the message.</returns>
    Task<int> DeliverAsync(PushRequest request, CancellationToken ct);
}

public static class PushRules
{
    public const int MaxEndpointLength = 1000;
    public const int MaxDeviceLength = 60;

    /// <summary>
    /// Endpoints must be https URLs at a known browser push service: the server sends requests to them, so anything else
    /// (internal hosts, other ports, credentials in the URL) is refused.
    /// </summary>
    public static Error? Validate(string? endpoint, string? p256dh, string? auth, IReadOnlyList<string> allowedHosts)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || endpoint.Length > MaxEndpointLength
            || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || !string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.Fragment))
            return Error.Validation("push.endpoint", "This isn't a browser push subscription.");
        if (!IsAllowedHost(uri.IdnHost, allowedHosts))
            return Error.Validation("push.endpoint", "Push notifications aren't supported for this browser's push service.");
        if (string.IsNullOrWhiteSpace(p256dh) || string.IsNullOrWhiteSpace(auth) || !WebPushCrypto.AreValidKeys(p256dh, auth))
            return Error.Validation("push.keys", "The subscription's encryption keys are invalid.");
        return null;
    }

    public static bool IsAllowedHost(string host, IReadOnlyList<string> allowedHosts)
    {
        host = host.ToLowerInvariant();
        foreach (var allowed in allowedHosts)
        {
            var a = allowed.Trim().ToLowerInvariant();
            if (a.StartsWith("*.", StringComparison.Ordinal) ? host.EndsWith(a[1..], StringComparison.Ordinal) && host.Length > a.Length - 1 : host == a)
                return true;
        }
        return false;
    }

    public static string Hash(string endpoint) => TokenHasher.Hash(endpoint);

    public static string? CleanDevice(string? device)
    {
        if (string.IsNullOrWhiteSpace(device)) return null;
        var clean = new StringBuilder();
        foreach (var c in device.Trim()) if (!char.IsControl(c)) clean.Append(c);
        var s = clean.ToString();
        return s.Length > MaxDeviceLength ? s[..MaxDeviceLength] : s;
    }

    /// <summary>Keeps the payload under the push size limit by shortening the body.</summary>
    public static PushPayload Fit(PushPayload payload)
    {
        static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
        return payload with { Title = Cut(payload.Title, 120), Body = Cut(payload.Body, 600) };
    }
}

public sealed class PushService(
    IAppDbContext db,
    ICurrentUser currentUser,
    IPushSender sender,
    IOptions<PushOptions> options,
    TimeProvider clock,
    ILogger<PushService> logger) : IPushService
{
    private PushOptions Options => options.Value;

    public PushConfigDto Config() => Options.Enabled ? new PushConfigDto(true, Options.PublicKey!.Trim()) : new PushConfigDto(false, null);

    public async Task<Result> SaveAsync(SavePushSubscriptionRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        if (!Options.Enabled) return new Error("push.disabled", "Push notifications aren't set up on this server.", ErrorType.Unavailable);
        if (PushRules.Validate(request.Endpoint, request.P256dh, request.Auth, Options.EffectiveAllowedHosts) is { } invalid) return invalid;

        var endpoint = request.Endpoint.Trim();
        var hash = PushRules.Hash(endpoint);
        var device = PushRules.CleanDevice(request.Device);
        var now = clock.GetUtcNow();
        for (var attempt = 0; ; attempt++)
        {
            var existing = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.EndpointHash == hash, ct);
            if (existing is not null)
            {
                // Same browser: refresh keys, and hand it to whoever is signed in now.
                existing.Refresh(me, request.P256dh.Trim(), request.Auth.Trim(), device, now);
            }
            else
            {
                var mine = await db.PushSubscriptions.Where(s => s.UserId == me).OrderBy(s => s.UpdatedAt).ToListAsync(ct);
                foreach (var old in mine.Take(Math.Max(0, mine.Count - PushSubscription.MaxPerUser + 1)))
                    db.PushSubscriptions.Remove(old);
                db.PushSubscriptions.Add(PushSubscription.Create(me, endpoint, hash, request.P256dh.Trim(), request.Auth.Trim(), device, now));
            }
            try
            {
                await db.SaveChangesAsync(ct);
                return Result.Success();
            }
            catch (DbUpdateException) when (attempt < 2)
            {
                // The same browser subscribed twice at once; the unique index kept one row. Retry as an update.
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task RemoveAsync(RemovePushSubscriptionRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        if (string.IsNullOrWhiteSpace(request.Endpoint)) return;
        var hash = PushRules.Hash(request.Endpoint.Trim());
        await db.PushSubscriptions.Where(s => s.EndpointHash == hash && s.UserId == me).ExecuteDeleteAsync(ct);
    }

    public async Task<Result> RenewAsync(RenewPushSubscriptionRequest request, CancellationToken ct)
    {
        if (!Options.Enabled) return new Error("push.disabled", "Push notifications aren't set up on this server.", ErrorType.Unavailable);
        if (string.IsNullOrWhiteSpace(request.OldEndpoint)) return Error.NotFound("push.not_found", "Subscription not found.");
        var current = await db.PushSubscriptions.FirstOrDefaultAsync(s => s.EndpointHash == PushRules.Hash(request.OldEndpoint.Trim()), ct);
        if (current is null) return Error.NotFound("push.not_found", "Subscription not found.");
        if (PushRules.Validate(request.Endpoint, request.P256dh, request.Auth, Options.EffectiveAllowedHosts) is { } invalid) return invalid;

        var endpoint = request.Endpoint.Trim();
        var hash = PushRules.Hash(endpoint);
        if (hash == current.EndpointHash || await db.PushSubscriptions.AnyAsync(s => s.EndpointHash == hash, ct))
        {
            if (hash != current.EndpointHash) db.PushSubscriptions.Remove(current); // the new one is already registered
            else current.Replace(endpoint, hash, request.P256dh.Trim(), request.Auth.Trim(), clock.GetUtcNow());
        }
        else
        {
            current.Replace(endpoint, hash, request.P256dh.Trim(), request.Auth.Trim(), clock.GetUtcNow());
        }
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<int> DeliverAsync(PushRequest request, CancellationToken ct)
    {
        if (!Options.Enabled) return 0;
        var subscriptions = await db.PushSubscriptions.Where(s => s.UserId == request.UserId).ToListAsync(ct);
        if (subscriptions.Count == 0) return 0;

        var active = await db.Users.AnyAsync(u => u.Id == request.UserId && u.Status == Domain.Identity.UserStatus.Active, ct);
        if (!active)
        {
            // Suspended or deleted: their devices stop receiving anything.
            db.PushSubscriptions.RemoveRange(subscriptions);
            await db.SaveChangesAsync(ct);
            return 0;
        }

        var payload = PushRules.Fit(request.Payload);
        var delivered = 0;
        var now = clock.GetUtcNow();
        foreach (var s in subscriptions)
        {
            // Re-checked at send time: rows saved under an older allowlist are dropped rather than contacted.
            if (!PushRules.IsAllowedHost(new Uri(s.Endpoint).IdnHost, Options.EffectiveAllowedHosts))
            {
                db.PushSubscriptions.Remove(s);
                continue;
            }
            var outcome = await sender.SendAsync(new PushTarget(s.Endpoint, s.P256dh, s.Auth), payload, request.Urgent, ct);
            switch (outcome)
            {
                case PushOutcome.Delivered:
                    s.Delivered(now);
                    delivered++;
                    break;
                case PushOutcome.Gone:
                    db.PushSubscriptions.Remove(s);
                    break;
                default:
                    if (s.Failed()) db.PushSubscriptions.Remove(s);
                    break;
            }
        }
        await db.SaveChangesAsync(ct);
        if (delivered < subscriptions.Count)
            logger.LogInformation("Push for user {UserId}: {Delivered} of {Total} devices accepted it", request.UserId, delivered, subscriptions.Count);
        return delivered;
    }
}
