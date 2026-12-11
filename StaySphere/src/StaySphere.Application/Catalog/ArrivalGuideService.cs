using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;

namespace StaySphere.Application.Catalog;

public interface IArrivalGuideService
{
    /// <summary>The host's guide for editing; null when they haven't written one.</summary>
    Task<Result<HostArrivalGuideDto?>> GetForHostAsync(Guid propertyId, CancellationToken ct);
    Task<Result<HostArrivalGuideDto>> SaveAsync(Guid propertyId, ArrivalGuideRequest request, CancellationToken ct);
    /// <summary>The guest's guide for a confirmed booking, revealed in stages (see <see cref="ArrivalGuidePolicy"/>).</summary>
    Task<Result<ArrivalGuideDto>> GetForReservationAsync(Guid reservationId, CancellationToken ct);
    /// <summary>Tells guests arriving tomorrow or today that their door code is ready. Once per stay.</summary>
    Task<int> SendArrivalNoticesAsync(CancellationToken ct);
}

public sealed class ArrivalGuideService(
    IAppDbContext db,
    ICurrentUser currentUser,
    ISecretProtector secrets,
    INotificationService notifications,
    IAuditLogger audit,
    TimeProvider clock) : IArrivalGuideService
{
    private static readonly Error PropertyNotFound = Error.NotFound("property.not_found", "Listing not found.");
    private static readonly Error ReservationNotFound = Error.NotFound("reservation.not_found", "Reservation not found.");
    public const string NoticeType = "arrival.ready";

    public async Task<Result<HostArrivalGuideDto?>> GetForHostAsync(Guid propertyId, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        var guide = await db.ArrivalGuides.AsNoTracking().FirstOrDefaultAsync(g => g.PropertyId == propertyId, ct);
        return guide is null ? Result<HostArrivalGuideDto?>.Ok(null) : ToHostDto(guide);
    }

    public async Task<Result<HostArrivalGuideDto>> SaveAsync(Guid propertyId, ArrivalGuideRequest request, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        if (request.DoorCode?.Length > ArrivalGuide.MaxSecretLength || request.WifiPassword?.Length > ArrivalGuide.MaxSecretLength)
            return Error.Validation("arrival.secret", $"Codes and passwords can be up to {ArrivalGuide.MaxSecretLength} characters.");

        var now = clock.GetUtcNow();
        var guide = await db.ArrivalGuides.FirstOrDefaultAsync(g => g.PropertyId == propertyId, ct);
        if (guide is null)
        {
            guide = ArrivalGuide.For(propertyId, now);
            db.ArrivalGuides.Add(guide);
        }

        var updated = guide.Update(request.Directions, request.AccessInstructions, request.Parking, request.WifiName, now);
        if (updated.IsFailure) return updated.Error!;
        guide.SetSecrets(Encrypt(request.DoorCode), Encrypt(request.WifiPassword), now);
        // Never the codes themselves: only that they changed.
        audit.Record("arrival.saved", nameof(ArrivalGuide), propertyId.ToString(),
            new { doorCodeChanged = request.DoorCode is not null, wifiPasswordChanged = request.WifiPassword is not null });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (db.IsUniqueViolation(ex))
        {
            return Error.Conflict("arrival.changed", "The guide was just created elsewhere. Reload and try again.");
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("arrival.changed", "The guide was changed elsewhere. Reload and try again.");
        }

        return ToHostDto(guide);
    }

    public async Task<Result<ArrivalGuideDto>> GetForReservationAsync(Guid reservationId, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var r = await db.Reservations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == reservationId, ct);
        // Only the guest of a booking that is actually going ahead (not hosts or staff: they don't need the door code here).
        if (r is null || r.GuestId != me) return ReservationNotFound;
        if (r.Status is not (ReservationStatus.Confirmed or ReservationStatus.Completed))
            return Error.Conflict("arrival.not_confirmed", "The arrival guide is available for confirmed stays.");

        var p = await db.Properties.AsNoTracking().FirstAsync(x => x.Id == r.PropertyId, ct);
        var guide = await db.ArrivalGuides.AsNoTracking().FirstOrDefaultAsync(g => g.PropertyId == r.PropertyId, ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var guideVisible = r.Status == ReservationStatus.Confirmed && ArrivalGuidePolicy.CanSeeGuide(r.CheckIn, r.CheckOut, today);
        var secretsVisible = r.Status == ReservationStatus.Confirmed && ArrivalGuidePolicy.CanSeeSecrets(r.CheckIn, r.CheckOut, today);

        string? doorCode = null, wifiPassword = null;
        if (secretsVisible && guide is not null)
        {
            doorCode = Decrypt(guide.DoorCodeCipher);
            wifiPassword = Decrypt(guide.WifiPasswordCipher);
            if (doorCode is not null)
            {
                audit.Record("arrival.code_viewed", nameof(Reservation), r.Id.ToString());
                await db.SaveChangesAsync(ct);
            }
        }

        // The full street address is part of the guide too: before that, the listing's city is all a guest needs.
        var address = guideVisible && p.Address is not null ? $"{p.Address.Line1}{(string.IsNullOrWhiteSpace(p.Address.Line2) ? "" : ", " + p.Address.Line2)}" : string.Empty;
        return new ArrivalGuideDto(r.Id, p.Title, address, p.Address?.City ?? string.Empty, p.Address?.Country ?? string.Empty,
            guideVisible ? p.Latitude : null, guideVisible ? p.Longitude : null, p.CheckInTime, p.CheckOutTime, p.HouseRules, guide is not null,
            ArrivalGuidePolicy.GuideFrom(r.CheckIn), ArrivalGuidePolicy.SecretsFrom(r.CheckIn), guideVisible, secretsVisible,
            guideVisible ? guide?.Directions : null, guideVisible ? guide?.AccessInstructions : null, guideVisible ? guide?.Parking : null,
            guideVisible ? guide?.WifiName : null, wifiPassword, doorCode);
    }

    public async Task<int> SendArrivalNoticesAsync(CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var due = await db.Reservations.AsNoTracking()
            // Check-in tomorrow (when the code becomes visible), or today if a run was missed.
            .Where(r => r.Status == ReservationStatus.Confirmed && r.CheckIn >= today && r.CheckIn <= today.AddDays(1))
            .Where(r => db.ArrivalGuides.Any(g => g.PropertyId == r.PropertyId))
            .Select(r => new { r.Id, r.GuestId, r.CheckIn, Title = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => p.Title).First() })
            .Take(500).ToListAsync(ct);

        var sent = 0;
        foreach (var r in due)
        {
            var link = $"/trips/{r.Id}#arrival";
            if (await db.Notifications.AnyAsync(n => n.UserId == r.GuestId && n.Type == NoticeType && n.Link == link, ct)) continue;
            var when = r.CheckIn == today ? "today" : "tomorrow";
            await notifications.NotifyAsync(r.GuestId, NoticeType, "Your arrival guide is ready",
                $"You check in at {r.Title} {when}. Directions, the door code and Wi-Fi are in your trip.", link, ct, email: true);
            sent++;
        }

        return sent;
    }

    private async Task<Result> CheckHostAsync(Guid propertyId, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == propertyId && p.DeletedAt == null, ct);
        if (property is null) return PropertyNotFound;
        return AccessRules.CanManageProperty(currentUser, property)
            ? Result.Success()
            : Error.Forbidden("property.forbidden", "You can only manage your own listings.");
    }

    private string? Encrypt(string? value) => value switch
    {
        null => null,                          // keep what's stored
        _ when string.IsNullOrWhiteSpace(value) => string.Empty, // clear it
        _ => secrets.Protect(value.Trim()),
    };

    private string? Decrypt(string? cipher) => cipher is null ? null : secrets.Unprotect(cipher);

    private HostArrivalGuideDto ToHostDto(ArrivalGuide g) =>
        new(g.PropertyId, g.Directions, g.AccessInstructions, g.Parking, g.WifiName, Decrypt(g.WifiPasswordCipher), Decrypt(g.DoorCodeCipher), g.UpdatedAt);
}
