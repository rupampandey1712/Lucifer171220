using System.Globalization;

namespace StaySphere.Domain.Pricing;

/// <summary>What the market looks like around one listing (gathered by the application layer).</summary>
public sealed record MarketSnapshot(
    decimal CurrentBasePrice,
    decimal CurrentWeekendAdjustmentPercent,
    string Currency,
    string City,
    IReadOnlyList<decimal> ComparablePrices,
    double ComparableAverageRating,
    double? AreaOccupancy30,
    double? AreaWeekendOccupancy60,
    double? AreaWeekdayOccupancy60,
    double OwnOccupancy30,
    double? DemandIndex,
    double Rating,
    int ReviewCount,
    IReadOnlySet<DateOnly> BookedNights,
    DateOnly Today);

public sealed record PriceFactor(string Label, decimal ImpactPercent, string Explanation);

public sealed record PricedDay(DateOnly Date, decimal? Suggested, bool Booked, string? Note);

public sealed record PriceAdvice(decimal SuggestedBasePrice, decimal SuggestedWeekendAdjustmentPercent, string Confidence,
    IReadOnlyList<PriceFactor> Factors, IReadOnlyList<PricedDay> Calendar);

/// <summary>
/// Explainable price suggestions for hosts. Deliberately rule-based (no model): every change comes from a named factor
/// with its own effect and reason, and the result stays within ±40% of the host's current price. Advisory only:
/// nothing changes until the host applies it.
/// </summary>
public static class PriceAdvisor
{
    public const int CalendarDays = 60;
    public const decimal MaxChange = 0.40m;
    public const decimal LastMinuteDiscount = 0.10m;
    public const int LastMinuteDays = 7;

    public static PriceAdvice Advise(MarketSnapshot m)
    {
        var factors = new List<PriceFactor>();
        var comps = m.ComparablePrices.Count;
        var current = m.CurrentBasePrice;
        string P(decimal amount) => string.Create(CultureInfo.InvariantCulture, $"{m.Currency} {amount:0}");
        static string Pct(double share) => string.Create(CultureInfo.InvariantCulture, $"{share * 100:0}%");

        // 1. Market anchor: what similar places nearby charge. Trusted more as the sample grows.
        var start = current;
        if (comps >= 3)
        {
            var median = Median(m.ComparablePrices);
            var weight = comps >= 5 ? 1m : 0.5m;
            start = current + (median - current) * weight;
            factors.Add(new PriceFactor("Similar places nearby", Impact(start, current),
                $"{comps} similar listings in {m.City} charge a median of {P(median)} a night" + (weight < 1 ? " (few comparables, so weighted at half)." : ".")));
        }
        else
        {
            factors.Add(new PriceFactor("Similar places nearby", 0, $"Not enough similar listings in {m.City} to compare against yet."));
        }

        var multiplier = 1m;
        void Apply(string label, decimal percent, string why)
        {
            multiplier *= 1 + percent / 100m;
            factors.Add(new PriceFactor(label, percent, why));
        }

        // 2. Demand: how often travellers search for this city compared with other cities.
        if (m.DemandIndex is { } demand)
        {
            var share = string.Create(CultureInfo.InvariantCulture, $"{Math.Abs(demand - 1) * 100:0}%");
            if (demand >= 1.3) Apply("Search demand", 8, $"Searches for {m.City} are {share} above the average city this month.");
            else if (demand >= 1.05) Apply("Search demand", 4, $"Searches for {m.City} are {share} above the average city this month.");
            else if (demand <= 0.7) Apply("Search demand", -5, $"Searches for {m.City} are {share} below the average city this month.");
        }

        // 3. How booked the area already is (null = too few bookings nearby to tell).
        if (m.AreaOccupancy30 is null)
            factors.Add(new PriceFactor("Area bookings", 0, "Not enough upcoming bookings at similar places yet to judge demand, so they don't affect the suggestion."));
        if (m.AreaOccupancy30 is { } area)
        {
            if (area >= 0.7) Apply("Area bookings", 8, $"Similar places are {Pct(area)} booked for the next 30 days.");
            else if (area >= 0.5) Apply("Area bookings", 4, $"Similar places are {Pct(area)} booked for the next 30 days.");
            else if (area <= 0.25) Apply("Area bookings", -5, $"Similar places are only {Pct(area)} booked for the next 30 days.");
        }

        // 4. Quality relative to the competition.
        if (m.ReviewCount == 0) Apply("Reviews", -5, "New listings without reviews usually book faster starting a little below the market.");
        else if (m.Rating >= 4.8 && m.ReviewCount >= 5 && m.Rating >= m.ComparableAverageRating + 0.1)
            Apply("Reviews", 5, string.Create(CultureInfo.InvariantCulture, $"Rated {m.Rating:0.00} from {m.ReviewCount} reviews, above similar places ({m.ComparableAverageRating:0.00})."));
        else if (m.Rating < 4.3 && m.ReviewCount >= 3)
            Apply("Reviews", -5, string.Create(CultureInfo.InvariantCulture, $"Rated {m.Rating:0.00}, below what guests expect at this price."));

        // 5. Booking pace: is this listing filling faster or slower than the area?
        if (m.AreaOccupancy30 is { } a2)
        {
            if (m.OwnOccupancy30 >= a2 + 0.2) Apply("Your booking pace", 5, $"You're {Pct(m.OwnOccupancy30)} booked for the next 30 days, ahead of similar places.");
            else if (m.OwnOccupancy30 <= a2 - 0.2) Apply("Your booking pace", -5, $"You're {Pct(m.OwnOccupancy30)} booked for the next 30 days, behind similar places.");
        }

        var suggested = Math.Round(start * multiplier, 0, MidpointRounding.AwayFromZero);
        var low = Math.Max(1, Math.Ceiling(current * (1 - MaxChange)));
        var high = Math.Floor(current * (1 + MaxChange));
        if (suggested < low || suggested > high)
        {
            suggested = Math.Clamp(suggested, low, high);
            factors.Add(new PriceFactor("Limit", 0, string.Create(CultureInfo.InvariantCulture, $"Kept within {MaxChange * 100:0}% of your current price; change prices gradually and review the results.")));
        }

        // Weekends: suggest a premium only when the area's weekends fill noticeably better than weekdays.
        var weekend = m.CurrentWeekendAdjustmentPercent;
        if (m.AreaWeekendOccupancy60 is { } we && m.AreaWeekdayOccupancy60 is { } wd && we - wd >= 0.1 && weekend < 10)
        {
            weekend = 10;
            factors.Add(new PriceFactor("Weekends", 10, $"Weekends nearby are {Pct(we)} booked versus {Pct(wd)} on weekdays."));
        }

        var calendar = Enumerable.Range(0, CalendarDays).Select(i =>
        {
            var date = m.Today.AddDays(i);
            if (m.BookedNights.Contains(date)) return new PricedDay(date, null, true, "Booked");
            var price = suggested;
            string? note = null;
            if (date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday && weekend != 0) { price += price * weekend / 100m; note = "Weekend"; }
            if (i < LastMinuteDays) { price *= 1 - LastMinuteDiscount; note = note is null ? "Last minute" : note + ", last minute"; }
            return new PricedDay(date, Math.Round(price, 0, MidpointRounding.AwayFromZero), false, note);
        }).ToList();

        var confidence = comps >= 8 && m.AreaOccupancy30 is not null ? "High" : comps >= 3 ? "Medium" : "Low";
        return new PriceAdvice(suggested, weekend, confidence, factors, calendar);
    }

    private static decimal Impact(decimal value, decimal current) => current == 0 ? 0 : Math.Round((value - current) / current * 100, 1);

    public static decimal Median(IReadOnlyList<decimal> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }
}
