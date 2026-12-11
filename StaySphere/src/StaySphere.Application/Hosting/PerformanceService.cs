using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Contracts.Hosting;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;
using StaySphere.Domain.Reviews;

namespace StaySphere.Application.Hosting;

public interface IHostPerformanceService
{
    /// <param name="days">30, 90 or 365 — the period ending today.</param>
    /// <param name="propertyId">One of the host's listings, or null for all of them.</param>
    Task<Result<HostPerformanceDto>> GetAsync(int days, Guid? propertyId, CancellationToken ct);
}

/// <summary>
/// The host performance dashboard: occupancy, rates, revenue and the view → price check → booking funnel for a period,
/// compared with the period before and with similar listings, plus responsiveness, review scores and plain-language tips.
/// </summary>
public sealed class HostPerformanceService(IAppDbContext db, ICurrentUser currentUser, ICurrencyService currency, TimeProvider clock)
    : IHostPerformanceService
{
    public static readonly int[] Periods = [30, 90, 365];

    /// <summary>Fewer similar listings than this and the market comparison is withheld (it would expose individual listings).</summary>
    public const int MinComparables = 3;

    private const int MaxComparables = 200;
    private const int MaxTips = 6;

    private static readonly ReservationStatus[] Stayed = [ReservationStatus.Confirmed, ReservationStatus.Completed];
    private static readonly ReservationStatus[] Cancelled = [ReservationStatus.Cancelled, ReservationStatus.RefundPending, ReservationStatus.Refunded];

    private sealed record Listing(Guid Id, string Title, PropertyStatus Status, PropertyType Type, string? City, DateOnly? OpenFrom,
        double Rating, int ReviewCount);

    public async Task<Result<HostPerformanceDto>> GetAsync(int days, Guid? propertyId, CancellationToken ct)
    {
        if (!Periods.Contains(days)) return Error.Validation("performance.days", "Choose a period of 30, 90 or 365 days.");
        var hostId = currentUser.RequireUserId();
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var to = today.AddDays(1); // the period includes today
        var from = to.AddDays(-days);
        var previousFrom = from.AddDays(-days);
        var aheadTo = to.AddDays(30);

        var all = (await db.Properties.AsNoTracking().Where(p => p.HostId == hostId && p.DeletedAt == null)
                .Select(p => new { p.Id, p.Title, p.Status, p.PropertyType, City = p.Address != null ? p.Address.City : null, p.PublishedAt, p.RatingAverage, p.ReviewCount })
                .ToListAsync(ct))
            .Select(p => new Listing(p.Id, p.Title, p.Status, p.PropertyType, p.City,
                p.PublishedAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null, p.RatingAverage, p.ReviewCount))
            .ToList();
        if (propertyId is { } only && all.All(l => l.Id != only)) return Error.NotFound("property.not_found", "Listing not found.");
        var listings = propertyId is { } id ? all.Where(l => l.Id == id).ToList() : all;
        var ids = listings.Select(l => l.Id).ToList();

        var reportCurrency = await db.Users.Where(u => u.Id == hostId).Select(u => u.PreferredCurrency).FirstAsync(ct);
        var convert = await ConverterAsync(reportCurrency, ct);

        var stays = await StaysAsync(ids, previousFrom, aheadTo, convert, ct);
        var previousStart = Start(previousFrom);
        var bookings = (await db.Reservations.AsNoTracking()
                .Where(r => ids.Contains(r.PropertyId) && r.ConfirmedAt != null && r.ConfirmedAt >= previousStart)
                .Select(r => new { r.PropertyId, r.ConfirmedAt, r.CheckIn, r.Nights, r.Status }).ToListAsync(ct))
            .Select(r => new BookingRow(r.PropertyId, r.ConfirmedAt!.Value, r.CheckIn, r.Nights, Cancelled.Contains(r.Status))).ToList();
        var blocked = await BlockedAsync(ids, previousFrom, to, ct);
        var activity = await db.ListingDailyStats.AsNoTracking().Where(s => ids.Contains(s.PropertyId) && s.Date >= previousFrom && s.Date < to)
            .Select(s => new ActivityRow(s.PropertyId, s.Date, s.Views, s.PriceChecks)).ToListAsync(ct);

        var rows = listings.Select(l => new ListingRow(l.Id, l.OpenFrom)).ToList();
        var current = PerformanceMath.Kpis(from, to, rows, blocked, stays, bookings, activity);
        var previous = PerformanceMath.Kpis(previousFrom, from, rows, blocked, stays, bookings, activity);
        var bucket = days > 90 ? 7 : 1;
        var series = PerformanceMath.Series(from, to, bucket, rows, stays, activity);

        var responsiveness = await ResponsivenessAsync(ids, hostId, Start(from), now, ct);
        var reviews = await ReviewsAsync(ids, Start(from), ct);
        var ahead = stays.Sum(s => PerformanceMath.Overlap(s.CheckIn, s.CheckOut, to, aheadTo));
        var aheadRevenue = decimal.Round(stays.Sum(s => PerformanceMath.Overlap(s.CheckIn, s.CheckOut, to, aheadTo) * s.TotalPerNight), 2);

        var markets = await MarketsAsync(hostId, listings, from, to, convert, ct);
        var listingRows = listings.Select(l =>
        {
            var k = PerformanceMath.Kpis(from, to, [new ListingRow(l.Id, l.OpenFrom)], blocked, stays, bookings, activity);
            return new ListingPerformanceDto(l.Id, string.IsNullOrWhiteSpace(l.Title) ? "Untitled listing" : l.Title, l.Status.ToString(),
                k.Views, k.PriceChecks, k.Bookings, k.Conversion, k.Occupancy, k.AverageDailyRate, k.Revenue, l.Rating, l.ReviewCount,
                markets.GetValueOrDefault(l.Id));
        }).OrderByDescending(l => l.Revenue).ThenBy(l => l.Title).ToList();

        var tips = Tips(days, listingRows, responsiveness, reviews, ahead, listings.Count(l => l.Status == PropertyStatus.Published), reportCurrency);

        return new HostPerformanceDto(days, from, today, reportCurrency, propertyId, current, previous, bucket, series, responsiveness, reviews,
            ahead, aheadRevenue, listingRows, tips);
    }

    private static DateTimeOffset Start(DateOnly day) => new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private async Task<Func<decimal, string, decimal>> ConverterAsync(string target, CancellationToken ct)
    {
        var rates = (await currency.GetRatesAsync("USD", ct)).Rates;
        decimal Rate(string code) => rates.TryGetValue(code.Trim(), out var r) && r > 0 ? r : 0;
        return (amount, from) =>
        {
            if (string.Equals(from.Trim(), target, StringComparison.OrdinalIgnoreCase)) return amount;
            var (source, dest) = (Rate(from), Rate(target));
            return source == 0 || dest == 0 ? amount : amount / source * dest;
        };
    }

    private async Task<List<StayRow>> StaysAsync(IReadOnlyCollection<Guid> ids, DateOnly from, DateOnly to, Func<decimal, string, decimal> convert,
        CancellationToken ct) =>
        (await db.Reservations.AsNoTracking()
            .Where(r => ids.Contains(r.PropertyId) && Stayed.Contains(r.Status) && r.CheckOut > from && r.CheckIn < to && r.Nights > 0)
            .Select(r => new { r.PropertyId, r.CheckIn, r.CheckOut, r.Nights, r.BaseAmount, r.Discount, r.CleaningFee, r.Currency })
            .ToListAsync(ct))
        .Select(r =>
        {
            var room = convert(Math.Max(0, r.BaseAmount - r.Discount), r.Currency) / r.Nights;
            return new StayRow(r.PropertyId, r.CheckIn, r.CheckOut, room, room + convert(r.CleaningFee, r.Currency) / r.Nights);
        }).ToList();

    private async Task<HashSet<(Guid, DateOnly)>> BlockedAsync(IReadOnlyCollection<Guid> ids, DateOnly from, DateOnly to, CancellationToken ct) =>
        (await db.Properties.AsNoTracking().Where(p => ids.Contains(p.Id))
            .SelectMany(p => p.BlockedDates).Where(b => b.Date >= from && b.Date < to)
            .Select(b => new { b.PropertyId, b.Date }).ToListAsync(ct))
        .Select(b => (b.PropertyId, b.Date)).ToHashSet();

    private async Task<ResponsivenessDto> ResponsivenessAsync(IReadOnlyCollection<Guid> ids, Guid hostId, DateTimeOffset since, DateTimeOffset now,
        CancellationToken ct)
    {
        var messages = await db.Messages.AsNoTracking()
            .Where(m => m.SentAt >= since && db.Conversations.Any(c => c.Id == m.ConversationId && c.HostId == hostId && ids.Contains(c.PropertyId)))
            .Select(m => new MessageRow(m.ConversationId, m.SenderId == hostId, m.SentAt)).ToListAsync(ct);
        var (inquiries, rate, median) = PerformanceMath.Responsiveness(messages, now);

        var requests = await db.Reservations.AsNoTracking()
            .Where(r => ids.Contains(r.PropertyId) && r.RequiresApproval && r.CreatedAt >= since)
            .Select(r => new { Accepted = r.ConfirmedAt != null, Declined = r.Status == ReservationStatus.Declined }).ToListAsync(ct);
        var decided = requests.Count(r => r.Accepted || r.Declined);
        return new ResponsivenessDto(inquiries, rate, median, requests.Count,
            decided == 0 ? null : Math.Round(requests.Count(r => r.Accepted) / (double)decided, 3));
    }

    private async Task<ReviewScoresDto?> ReviewsAsync(IReadOnlyCollection<Guid> ids, DateTimeOffset since, CancellationToken ct)
    {
        var reviews = await db.Reviews.AsNoTracking()
            .Where(r => ids.Contains(r.PropertyId) && r.Status == ReviewStatus.Published && r.CreatedAt >= since)
            .Select(r => new { r.Overall, r.Cleanliness, r.Accuracy, r.Communication, r.Location, r.CheckIn, r.Value }).ToListAsync(ct);
        if (reviews.Count == 0) return null;
        return new ReviewScoresDto(reviews.Count,
            Math.Round(reviews.Average(r => r.Overall), 2), Math.Round(reviews.Average(r => r.Cleanliness), 2), Math.Round(reviews.Average(r => r.Accuracy), 2),
            Math.Round(reviews.Average(r => r.Communication), 2), Math.Round(reviews.Average(r => r.Location), 2), Math.Round(reviews.Average(r => r.CheckIn), 2),
            Math.Round(reviews.Average(r => r.Value), 2));
    }

    /// <summary>Same city and type, other hosts' published listings, over the same period.</summary>
    private async Task<Dictionary<Guid, MarketComparisonDto>> MarketsAsync(Guid hostId, IReadOnlyCollection<Listing> listings, DateOnly from, DateOnly to,
        Func<decimal, string, decimal> convert, CancellationToken ct)
    {
        var result = new Dictionary<Guid, MarketComparisonDto>();
        foreach (var group in listings.Where(l => l.Status == PropertyStatus.Published && !string.IsNullOrWhiteSpace(l.City)).GroupBy(l => (City: l.City!, l.Type)))
        {
            var (city, type) = group.Key;
            var comparables = await db.Properties.AsNoTracking()
                .Where(p => p.HostId != hostId && p.DeletedAt == null && p.Status == PropertyStatus.Published && p.PropertyType == type
                            && p.Address != null && p.Address.City == city)
                .OrderBy(p => p.Id).Take(MaxComparables)
                .Select(p => new { p.Id, p.PublishedAt, p.RatingAverage, p.ReviewCount }).ToListAsync(ct);
            if (comparables.Count < MinComparables) continue;

            var compIds = comparables.Select(c => c.Id).ToList();
            var stays = await StaysAsync(compIds, from, to, convert, ct);
            var blocked = await BlockedAsync(compIds, from, to, ct);
            var rows = comparables.Select(c => new ListingRow(c.Id, c.PublishedAt is { } at ? DateOnly.FromDateTime(at.UtcDateTime) : null)).ToList();
            var market = PerformanceMath.Kpis(from, to, rows, blocked, stays, [], []);
            var rated = comparables.Where(c => c.ReviewCount > 0).ToList();
            var dto = new MarketComparisonDto(comparables.Count, market.BookedNights == 0 ? null : market.AverageDailyRate, market.Occupancy,
                rated.Count == 0 ? null : Math.Round(rated.Average(c => c.RatingAverage), 2));
            foreach (var listing in group) result[listing.Id] = dto;
        }

        return result;
    }

    private static string Pct(double value) => string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value * 100):0}%");

    private static IReadOnlyList<PerformanceTipDto> Tips(int days, IReadOnlyList<ListingPerformanceDto> listings, ResponsivenessDto responsiveness,
        ReviewScoresDto? reviews, int nightsAhead, int publishedCount, string currencyCode)
    {
        var tips = new List<PerformanceTipDto>();
        var monthly = 30.0 / days;

        foreach (var l in listings.Where(l => l.Status == nameof(PropertyStatus.Published)))
        {
            if (l.Market is { AverageDailyRate: { } marketRate } m && marketRate > 0 && l.Occupancy < m.Occupancy - 0.15 && l.AverageDailyRate > marketRate * 1.1m)
                tips.Add(new PerformanceTipDto("price_above_market", $"“{l.Title}” is priced above similar places",
                    string.Create(CultureInfo.InvariantCulture,
                        $"It was booked {Pct(l.Occupancy)} of open nights vs {Pct(m.Occupancy)} for {m.Comparables} similar listings, at {l.AverageDailyRate:0} vs {marketRate:0} {currencyCode} a night. Smart pricing can suggest dates to lower."),
                    l.PropertyId, $"/host/properties/{l.PropertyId}/pricing"));
            else if (l.Views * monthly >= 30 && l.Conversion < 0.01)
                tips.Add(new PerformanceTipDto("low_conversion", $"Many views, few bookings for “{l.Title}”",
                    $"{l.Views} views led to {l.Bookings} booking{(l.Bookings == 1 ? "" : "s")}. Guests look but don't book: check the first photos, the title and the total price including fees.",
                    l.PropertyId, $"/host/properties/{l.PropertyId}/edit"));
            else if (l.Views * monthly < 10)
                tips.Add(new PerformanceTipDto("low_visibility", $"“{l.Title}” isn't seen much",
                    "Under 10 views a month. More photos, a complete amenity list and instant book help listings show up higher in search.",
                    l.PropertyId, $"/host/properties/{l.PropertyId}/edit"));
        }

        if (responsiveness.Inquiries >= 3 && (responsiveness.ResponseRate < 0.9 || responsiveness.MedianResponseMinutes > 60))
            tips.Add(new PerformanceTipDto("slow_responses", "Reply to guests faster",
                string.Create(CultureInfo.InvariantCulture,
                    $"You answered {Pct(responsiveness.ResponseRate ?? 0)} of guest messages within a day{(responsiveness.MedianResponseMinutes is { } med ? $", typically after {Duration(med)}" : "")}. Guests often book whoever replies first — aim for under an hour."),
                null, "/messages"));
        if (responsiveness.Requests >= 3 && responsiveness.AcceptanceRate < 0.8)
            tips.Add(new PerformanceTipDto("low_acceptance", "Accept more booking requests",
                $"You accepted {Pct(responsiveness.AcceptanceRate ?? 0)} of decided requests. Declined and expired requests push guests elsewhere; instant book avoids them.",
                null, "/host/reservations?scope=requests"));
        if (reviews is { Count: >= 3, Cleanliness: < 4.5 })
            tips.Add(new PerformanceTipDto("cleanliness", "Cleanliness is your lowest-rated area",
                string.Create(CultureInfo.InvariantCulture, $"Guests rated cleanliness {reviews.Cleanliness:0.0}/5 in this period. A checklist for turnovers and fresh linen photos in the listing help."),
                null, "/host/reviews"));
        if (publishedCount > 0 && nightsAhead < publishedCount * 30 * 0.2)
            tips.Add(new PerformanceTipDto("empty_calendar", "Your next 30 days are mostly open",
                $"{nightsAhead} night{(nightsAhead == 1 ? " is" : "s are")} booked across {publishedCount} listing{(publishedCount == 1 ? "" : "s")}. A short last-minute promotion can fill gaps.",
                null, "/host/promotions"));

        return tips.Take(MaxTips).ToList();
    }

    private static string Duration(double minutes) =>
        minutes < 60 ? $"{Math.Max(1, Math.Round(minutes)):0} min" : minutes < 48 * 60 ? $"{Math.Round(minutes / 60):0} h" : $"{Math.Round(minutes / 1440):0} days";
}
