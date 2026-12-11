using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Booking;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Domain.Common;
using StaySphere.Domain.Engagement;

namespace StaySphere.Application.Engagement;

public interface IPriceAlertService
{
    Task<Result<PriceAlertDto>> CreateAsync(CreatePriceAlertRequest request, CancellationToken ct);
    Task<IReadOnlyList<PriceAlertDto>> ListMineAsync(CancellationToken ct);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct);
    /// <summary>Re-quotes the watched stays checked longest ago and notifies guests of drops and freed-up dates.</summary>
    Task<int> CheckDueAsync(CancellationToken ct);
}

public sealed class PriceAlertService(
    IAppDbContext db,
    IPricingService pricing,
    ICurrentUser currentUser,
    TimeProvider clock,
    ILogger<PriceAlertService> logger) : IPriceAlertService
{
    /// <summary>How often a watched stay is re-quoted at most, and how many stays one run checks.</summary>
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);
    public const int BatchSize = 200;

    private static readonly Error NotFound = Error.NotFound("alert.not_found", "Price alert not found.");

    public async Task<Result<PriceAlertDto>> CreateAsync(CreatePriceAlertRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var existing = await db.PriceAlerts.AsNoTracking().FirstOrDefaultAsync(a => a.UserId == me && a.PropertyId == request.PropertyId &&
            a.CheckIn == request.CheckIn && a.CheckOut == request.CheckOut && a.Status == PriceAlertStatus.Active, ct);
        if (existing is not null) return await ToDtoAsync(existing, ct); // watching these dates already: idempotent

        if (await db.PriceAlerts.CountAsync(a => a.UserId == me && a.Status == PriceAlertStatus.Active, ct) >= PriceAlert.MaxActivePerUser)
            return Error.Validation("alert.limit", $"You can watch up to {PriceAlert.MaxActivePerUser} stays. Remove one to add another.");
        if (await db.Properties.AnyAsync(p => p.Id == request.PropertyId && p.HostId == me, ct))
            return Error.Validation("alert.own", "You can't watch the price of your own listing.");

        var quote = await pricing.QuoteAsync(request.PropertyId, new QuoteRequest(request.CheckIn, request.CheckOut, request.Guests, null), ct);
        if (quote.IsFailure) return quote.Error!;
        var q = quote.Value;
        var alert = PriceAlert.Create(me, request.PropertyId, q.CheckIn, q.CheckOut, q.Guests, q.Total, q.Currency, q.Available,
            request.TargetTotal, clock.GetUtcNow());
        if (alert.IsFailure) return alert.Error!;
        db.PriceAlerts.Add(alert.Value);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (db.IsUniqueViolation(ex))
        {
            db.ResetTracking(); // a double click created it already
            var created = await db.PriceAlerts.AsNoTracking().FirstAsync(a => a.UserId == me && a.PropertyId == request.PropertyId &&
                a.CheckIn == request.CheckIn && a.CheckOut == request.CheckOut && a.Status == PriceAlertStatus.Active, ct);
            return await ToDtoAsync(created, ct);
        }

        return await ToDtoAsync(alert.Value, ct);
    }

    public async Task<IReadOnlyList<PriceAlertDto>> ListMineAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var since = clock.GetUtcNow().AddDays(-30); // ended alerts linger a month so people see what happened
        return await Project(db.PriceAlerts.Where(a => a.UserId == me && (a.Status == PriceAlertStatus.Active || a.UpdatedAt > since)))
            .Take(50).ToListAsync(ct);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var deleted = await db.PriceAlerts.Where(a => a.Id == id && a.UserId == me).ExecuteDeleteAsync(ct);
        return deleted == 0 ? NotFound : Result.Success();
    }

    public async Task<int> CheckDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var due = now - CheckEvery;
        var alerts = await db.PriceAlerts.Where(a => a.Status == PriceAlertStatus.Active && a.LastCheckedAt <= due)
            .OrderBy(a => a.LastCheckedAt).Take(BatchSize).ToListAsync(ct);
        var notified = 0;

        // Several people often watch the same stay: quote each distinct stay once per run.
        foreach (var stay in alerts.GroupBy(a => (a.PropertyId, a.CheckIn, a.CheckOut, a.Guests)))
        {
            var quote = stay.Key.CheckIn > DateOnly.FromDateTime(now.UtcDateTime)
                ? await pricing.QuoteAsync(stay.Key.PropertyId, new QuoteRequest(stay.Key.CheckIn, stay.Key.CheckOut, stay.Key.Guests, null), ct)
                : null;
            foreach (var alert in stay)
            {
                if (quote is null) alert.Observe(alert.CurrentTotal, alert.Currency, alert.Available, now); // check-in reached: expires
                else if (quote.IsFailure)
                {
                    // Unpublished, deleted, or the stay no longer fits the listing (e.g. fewer guests allowed): stop watching.
                    logger.LogInformation("Price alert {AlertId} ended: {Reason}", alert.Id, quote.Error!.Code);
                    alert.End(now);
                }
                else if (alert.Observe(quote.Value.Total, quote.Value.Currency, quote.Value.Available, now) is not null) notified++;
            }
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ResetTracking(); // a guest removed an alert meanwhile, or another replica ran; the next run catches up
            return 0;
        }

        return notified;
    }

    private async Task<PriceAlertDto> ToDtoAsync(PriceAlert alert, CancellationToken ct) =>
        await Project(db.PriceAlerts.Where(a => a.Id == alert.Id)).FirstAsync(ct);

    private IQueryable<PriceAlertDto> Project(IQueryable<PriceAlert> query) =>
        from a in query.AsNoTracking()
        orderby a.Status, a.CheckIn
        let p = db.Properties.Where(x => x.Id == a.PropertyId).Select(x => new
        {
            x.Title, City = x.Address != null ? x.Address.City : "",
            Image = x.Images.OrderBy(i => i.SortOrder).Select(i => i.ThumbnailUrl).FirstOrDefault(),
        }).First()
        select new PriceAlertDto(a.Id, a.PropertyId, p.Title, p.Image, p.City, a.CheckIn, a.CheckOut, a.Guests, a.Currency, a.BaselineTotal,
            a.CurrentTotal, a.LowestTotal, a.TargetTotal, a.Available, a.Status.ToString(), a.LastCheckedAt, a.CreatedAt);
}
