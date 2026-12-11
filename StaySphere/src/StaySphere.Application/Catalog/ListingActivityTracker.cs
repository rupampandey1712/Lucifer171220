using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;

namespace StaySphere.Application.Catalog;

/// <summary>Atomic daily counters, kept out of the request's unit of work (Infrastructure: a single MERGE).</summary>
public interface IListingActivityStore
{
    Task IncrementAsync(Guid propertyId, DateOnly date, ListingActivity activity, CancellationToken ct);
}

/// <summary>
/// Counts listing views and price checks for the host performance funnel: once per visitor, listing, activity and day,
/// never the host's own, and only counts are stored. A visitor is the signed-in user, or a salted hash of the IP address
/// (requests with neither — background jobs — aren't counted).
/// </summary>
public interface IListingActivityTracker
{
    Task<Result> RecordAsync(Guid propertyId, ListingActivity activity, CancellationToken ct);
}

public sealed class ListingActivityTracker(
    IAppDbContext db,
    ICurrentUser currentUser,
    ICacheService cache,
    IListingActivityStore store,
    TimeProvider clock) : IListingActivityTracker
{
    private static readonly Error NotFound = Error.NotFound("property.not_found", "Listing not found.");

    public async Task<Result> RecordAsync(Guid propertyId, ListingActivity activity, CancellationToken ct)
    {
        var listing = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId && p.DeletedAt == null)
            .Select(p => new { p.HostId, p.Status }).FirstOrDefaultAsync(ct);
        if (listing is null || listing.Status != PropertyStatus.Published) return NotFound;

        var visitor = VisitorKey();
        if (visitor is null || currentUser.UserId == listing.HostId) return Result.Success();

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var key = $"listing-activity:{activity}:{propertyId:N}:{today:yyyyMMdd}:{visitor}";
        if (await cache.GetAsync<string>(key, ct) is not null) return Result.Success();
        await cache.SetAsync(key, "1", TimeSpan.FromHours(26), ct);
        await store.IncrementAsync(propertyId, today, activity, ct);
        return Result.Success();
    }

    private string? VisitorKey()
    {
        if (currentUser.UserId is { } id) return id.ToString("N");
        if (string.IsNullOrEmpty(currentUser.IpAddress)) return null;
        // Hashed (and namespaced) so the cache never holds raw IP addresses.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("staysphere-listing-visitor:" + currentUser.IpAddress));
        return Convert.ToHexString(hash, 0, 12);
    }
}
