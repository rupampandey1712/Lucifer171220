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

// ---- Cleaning & turnovers ----

/// <param name="Link">The cleaner's private schedule page (relative to the web app); anyone with it can see their jobs.</param>
public sealed record CleanerDto(Guid Id, string Name, string? Email, string? Phone, bool IsActive, string Link, int UpcomingJobs);

public sealed record SaveCleanerRequest(string Name, string? Email, string? Phone);

/// <param name="CheckOutTime">"HH:mm" in the listing's local time.</param>
public sealed record CleaningSettingsDto(Guid PropertyId, string PropertyTitle, Guid? DefaultCleanerId, int DurationMinutes,
    IReadOnlyList<string> Checklist, decimal? Pay, string Currency, string CheckOutTime, string CheckInTime);

public sealed record SaveCleaningSettingsRequest(Guid? DefaultCleanerId, int DurationMinutes, IReadOnlyList<string>? Checklist, decimal? Pay);

/// <param name="Date">The checkout day; cleaning can start at <paramref name="CheckOutTime"/>.</param>
/// <param name="SameDay">The next guests arrive the same day: cleaning must be done by <paramref name="NextCheckInTime"/>.</param>
/// <param name="WindowMinutes">Time between checkout and the next check-in, when the next guests arrive the same day.</param>
/// <param name="Tight">The window is shorter than the listing's usual cleaning time.</param>
/// <param name="Source">"StaySphere" or the name of the imported calendar the stay came from.</param>
/// <param name="Status">Scheduled, Started, Done or Cancelled.</param>
public sealed record TurnoverDto(Guid Id, Guid PropertyId, string PropertyTitle, DateOnly Date, string CheckOutTime, DateOnly? NextCheckIn,
    string NextCheckInTime, int? NextGuests, bool SameDay, int? WindowMinutes, bool Tight, string Source, string? GuestName, Guid? CleanerId,
    string? CleanerName, string Status, decimal? Pay, string Currency, string? HostNote, string? IssueNote, DateTimeOffset? IssueReportedAt,
    DateTimeOffset? CompletedAt, string? CompletedBy, string? CompletionNote);

public sealed record CleanerPayDto(Guid CleanerId, string CleanerName, int Turnovers, decimal Amount, string Currency);

/// <param name="Unassigned">Open turnovers in the period with nobody to clean.</param>
/// <param name="Tight">Open same-day turnovers shorter than the usual cleaning time.</param>
/// <param name="Issues">Turnovers in the period where a cleaner reported a problem.</param>
/// <param name="PayThisMonth">Done this calendar month, per cleaner and currency — what to pay them.</param>
public sealed record TurnoverScheduleDto(DateOnly From, DateOnly To, IReadOnlyList<TurnoverDto> Turnovers, int Unassigned, int Tight, int Issues,
    IReadOnlyList<CleanerPayDto> PayThisMonth);

/// <param name="CleanerId">Null leaves it unassigned.</param>
public sealed record UpdateTurnoverRequest(Guid? CleanerId, string? HostNote);

public sealed record TurnoverNoteRequest(string? Note);

/// <param name="Address">Shown for jobs in the next 14 days only.</param>
public sealed record CleanerJobDto(Guid Id, string PropertyTitle, string? Address, DateOnly Date, string CheckOutTime, DateOnly? NextCheckIn,
    string NextCheckInTime, int? NextGuests, bool SameDay, int DurationMinutes, IReadOnlyList<string> Checklist, string? HostNote,
    string Status, string? IssueNote, DateTimeOffset? CompletedAt, decimal? Pay, string Currency);

/// <param name="CalendarUrl">An iCal feed of these jobs to add to a phone calendar.</param>
public sealed record CleanerScheduleDto(string CleanerName, string HostName, IReadOnlyList<CleanerJobDto> Jobs, string CalendarUrl);
