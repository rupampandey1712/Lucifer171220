using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Contracts.Booking;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;
using StaySphere.Domain.Pricing;

namespace StaySphere.Application.Booking;

public interface IPricingAdvisorService
{
    Task<Result<PricingSuggestionDto>> SuggestAsync(Guid propertyId, CancellationToken ct);
    Task<Result<PricingSuggestionDto>> ApplyAsync(Guid propertyId, ApplyPricingRequest request, CancellationToken ct);
}

/// <summary>Gathers the market around a host's listing and asks <see cref="PriceAdvisor"/> for an explainable suggestion.</summary>
public sealed class PricingAdvisorService(IAppDbContext db, ICurrentUser currentUser, IAuditLogger audit, TimeProvider clock) : IPricingAdvisorService
{
    private static readonly Error NotFound = Error.NotFound("property.not_found", "Listing not found.");

    /// <summary>Booked nights among similar places needed before occupancy counts as a signal.</summary>
    public const int MinBookedNights = 5;

    public async Task<Result<PricingSuggestionDto>> SuggestAsync(Guid propertyId, CancellationToken ct)
    {
        var hostId = currentUser.RequireUserId();
        var p = await db.Properties.AsNoTracking().FirstOrDefaultAsync(x => x.Id == propertyId && x.HostId == hostId && x.DeletedAt == null, ct);
        if (p is null) return NotFound;
        if (p.Address is null) return Error.Validation("pricing.no_location", "Add the listing's address first: suggestions compare it with places nearby.");

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var city = p.Address.City;

        // Comparable listings: same city and currency, similar size; widened to the whole city if that finds too few.
        var sameCity = db.Properties.AsNoTracking().Where(x => x.Id != p.Id && x.Status == PropertyStatus.Published && x.DeletedAt == null &&
            x.Address != null && x.Address.City == city && x.Currency == p.Currency);
        var comps = await sameCity.Where(x => Math.Abs(x.MaxGuests - p.MaxGuests) <= 2 && Math.Abs(x.Bedrooms - p.Bedrooms) <= 1)
            .Select(x => new { x.Id, x.BasePrice, x.RatingAverage, x.ReviewCount }).ToListAsync(ct);
        if (comps.Count < 3)
            comps = await sameCity.Select(x => new { x.Id, x.BasePrice, x.RatingAverage, x.ReviewCount }).ToListAsync(ct);

        var horizon = today.AddDays(PriceAdvisor.CalendarDays);
        var compIds = comps.Select(c => c.Id).ToList();
        var compNights = compIds.Count == 0 ? [] : await db.ReservationNights.AsNoTracking()
            .Where(n => n.IsActive && compIds.Contains(n.PropertyId) && n.Night >= today && n.Night < horizon).Select(n => n.Night).ToListAsync(ct);
        var ownNights = (await db.ReservationNights.AsNoTracking()
            .Where(n => n.IsActive && n.PropertyId == p.Id && n.Night >= today && n.Night < horizon).Select(n => n.Night).ToListAsync(ct)).ToHashSet();

        // Too few upcoming bookings nearby is missing data, not low demand: don't let it push prices down.
        double? Occupancy(Func<DateOnly, bool> include, int days, int minBookedNights)
        {
            if (compIds.Count == 0 || compNights.Count(include) < minBookedNights) return null;
            var nights = Enumerable.Range(0, days).Select(today.AddDays).Count(include);
            return nights == 0 ? null : (double)compNights.Count(include) / (nights * compIds.Count);
        }

        static bool IsWeekend(DateOnly d) => d.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
        var in30 = today.AddDays(30);

        // Demand: anonymised searches for this city in the last 30 days, against the average searched city.
        var since = clock.GetUtcNow().AddDays(-30);
        var searches = await db.SearchQueryLogs.AsNoTracking().Where(l => l.SearchedAt >= since && l.Location != null)
            .GroupBy(l => l.Location!).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        double? demand = null;
        var citySearches = searches.Where(s => s.Key.StartsWith(city.ToLowerInvariant(), StringComparison.Ordinal)).Sum(s => s.Count);
        if (searches.Count >= 3 && searches.Sum(s => s.Count) >= 30)
            demand = citySearches / searches.Average(s => (double)s.Count);

        var snapshot = new MarketSnapshot(p.BasePrice, p.WeekendAdjustmentPercent, p.Currency, city, comps.Select(c => c.BasePrice).ToList(),
            comps.Where(c => c.ReviewCount > 0).Select(c => c.RatingAverage).DefaultIfEmpty(0).Average(),
            Occupancy(d => d < in30, 30, MinBookedNights), Occupancy(IsWeekend, PriceAdvisor.CalendarDays, MinBookedNights),
            Occupancy(d => !IsWeekend(d), PriceAdvisor.CalendarDays, MinBookedNights),
            (double)ownNights.Count(d => d < in30) / 30, demand, p.RatingAverage, p.ReviewCount, ownNights, today);
        var advice = PriceAdvisor.Advise(snapshot);

        return new PricingSuggestionDto(p.Id, p.Title, p.Currency, p.BasePrice, advice.SuggestedBasePrice, p.WeekendAdjustmentPercent,
            advice.SuggestedWeekendAdjustmentPercent, advice.Confidence, comps.Count,
            advice.Factors.Select(f => new PricingFactorDto(f.Label, f.ImpactPercent, f.Explanation)).ToList(),
            advice.Calendar.Select(d => new PricingDayDto(d.Date, d.Suggested, d.Booked, d.Note)).ToList());
    }

    public async Task<Result<PricingSuggestionDto>> ApplyAsync(Guid propertyId, ApplyPricingRequest request, CancellationToken ct)
    {
        var hostId = currentUser.RequireUserId();
        var p = await db.Properties.FirstOrDefaultAsync(x => x.Id == propertyId && x.HostId == hostId && x.DeletedAt == null, ct);
        if (p is null) return NotFound;

        var before = new { p.BasePrice, p.WeekendAdjustmentPercent };
        // Same rules as editing the price by hand; only the base price and weekend adjustment change.
        var result = p.UpdatePricing(request.BasePrice, p.CleaningFee, p.Currency, request.WeekendAdjustmentPercent,
            p.WeeklyDiscountPercent, p.MonthlyDiscountPercent, p.MinNights);
        if (result.IsFailure) return result.Error!;
        audit.Record("pricing.suggestion_applied", nameof(Property), p.Id.ToString(),
            new { before, after = new { request.BasePrice, request.WeekendAdjustmentPercent } });
        await db.SaveChangesAsync(ct);
        return await SuggestAsync(propertyId, ct);
    }
}
