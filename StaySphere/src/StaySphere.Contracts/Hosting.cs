namespace StaySphere.Contracts.Hosting;

/// <summary>Headline numbers for one period. Money is in the host's preferred currency.</summary>
/// <param name="Revenue">Accommodation (after discounts) plus cleaning fees, for nights stayed in the period.</param>
/// <param name="Occupancy">Booked nights ÷ nights the listings were open (published, not blocked).</param>
/// <param name="AverageDailyRate">Accommodation revenue per booked night.</param>
/// <param name="RevPar">Accommodation revenue per available night.</param>
/// <param name="Bookings">Bookings confirmed in the period (including ones later cancelled).</param>
/// <param name="Views">Distinct visitors per day who opened a listing.</param>
/// <param name="PriceChecks">Distinct visitors per day who checked a price for dates.</param>
/// <param name="Conversion">Bookings ÷ views.</param>
/// <param name="AverageLeadDays">Days from confirmation to check-in.</param>
/// <param name="CancellationRate">Share of the period's bookings that were cancelled.</param>
public sealed record PerformanceKpisDto(decimal Revenue, int BookedNights, int AvailableNights, double Occupancy, decimal AverageDailyRate,
    decimal RevPar, int Bookings, int Views, int PriceChecks, double Conversion, double AverageLeadDays, double AverageStayNights,
    double CancellationRate);

/// <param name="Date">First day of the bucket (one day, or a week for the 365-day view).</param>
public sealed record PerformancePointDto(DateOnly Date, int Views, int BookedNights, decimal Revenue);

/// <param name="Inquiries">Guest messages that were waiting for a reply (a reply ends the wait).</param>
/// <param name="ResponseRate">Share answered within 24 hours (null without inquiries).</param>
/// <param name="AcceptanceRate">Booking requests accepted ÷ decided (null without decided requests).</param>
public sealed record ResponsivenessDto(int Inquiries, double? ResponseRate, double? MedianResponseMinutes, int Requests, double? AcceptanceRate);

public sealed record ReviewScoresDto(int Count, double Overall, double Cleanliness, double Accuracy, double Communication, double Location,
    double CheckIn, double Value);

/// <summary>Similar listings (same city and type, other hosts) over the same period; only shown with enough of them.</summary>
public sealed record MarketComparisonDto(int Comparables, decimal? AverageDailyRate, double Occupancy, double? Rating);

public sealed record ListingPerformanceDto(Guid PropertyId, string Title, string Status, int Views, int PriceChecks, int Bookings,
    double Conversion, double Occupancy, decimal AverageDailyRate, decimal Revenue, double Rating, int ReviewCount, MarketComparisonDto? Market);

/// <param name="Code">Stable identifier, e.g. "price_above_market".</param>
/// <param name="Link">Where to act on it in the app, when there's a natural place.</param>
public sealed record PerformanceTipDto(string Code, string Title, string Detail, Guid? PropertyId, string? Link);

/// <param name="To">Last day of the period (today).</param>
/// <param name="Previous">The equally long period just before, for comparison.</param>
/// <param name="BucketDays">Days per point in <see cref="Series"/>: 1, or 7 for the year view.</param>
public sealed record HostPerformanceDto(int Days, DateOnly From, DateOnly To, string Currency, Guid? PropertyId,
    PerformanceKpisDto Current, PerformanceKpisDto Previous, int BucketDays, IReadOnlyList<PerformancePointDto> Series,
    ResponsivenessDto Responsiveness, ReviewScoresDto? Reviews, int NightsBookedNext30Days, decimal RevenueNext30Days,
    IReadOnlyList<ListingPerformanceDto> Listings, IReadOnlyList<PerformanceTipDto> Tips);
