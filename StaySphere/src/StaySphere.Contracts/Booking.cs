namespace StaySphere.Contracts.Booking;

public sealed record QuoteRequest(DateOnly CheckIn, DateOnly CheckOut, int Guests, string? CouponCode);

public sealed record NightlyRateDto(DateOnly Night, decimal Amount, string Reason);

public sealed record QuoteDto(Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, int Guests, int Nights, string Currency,
    IReadOnlyList<NightlyRateDto> NightlyRates, decimal AverageNightly, decimal Accommodation, decimal Discount, decimal CleaningFee,
    decimal ServiceFee, decimal Taxes, decimal Total, string QuoteToken, DateTimeOffset QuoteExpiresAt, bool Available,
    decimal PromotionDiscount = 0m, string? PromotionName = null);

public sealed record AvailabilityDto(Guid PropertyId, DateOnly From, DateOnly To, IReadOnlyList<DateOnly> UnavailableDates, int MinNights);

public sealed record BlockDatesRequest(IReadOnlyList<DateOnly> Block, IReadOnlyList<DateOnly> Unblock);

public sealed record SeasonalPriceRequest(DateOnly Start, DateOnly End, decimal NightlyPrice);
public sealed record SeasonalPriceDto(Guid Id, DateOnly Start, DateOnly End, decimal NightlyPrice);

public sealed record CreateReservationRequest(Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, int Guests, string QuoteToken, string? CouponCode);

public sealed record ReservationDto(
    Guid Id, Guid PropertyId, string PropertyTitle, string? PropertyImageUrl, string City, string Country,
    Guid GuestId, string GuestName, Guid HostId, string HostName,
    DateOnly CheckIn, DateOnly CheckOut, int Guests, int Nights,
    decimal BaseAmount, decimal CleaningFee, decimal ServiceFee, decimal Taxes, decimal Discount, decimal TotalAmount, string Currency,
    string Status, string CancellationPolicy, DateTimeOffset? HoldExpiresAt, DateTimeOffset CreatedAt, decimal RefundAmount,
    bool CanCancel, bool CanReview, bool HasReview,
    bool RequiresApproval = false, DateTimeOffset? ApprovalDeadline = null, string? DeclineReason = null, bool CanRespond = false);

public sealed record DeclineRequest(string? Reason);

public sealed record CancelReservationRequest(string? Reason);

public sealed record CancellationPreviewDto(Guid ReservationId, decimal RefundAmount, decimal NonRefundable, string Currency, string Explanation);

/// <param name="Kind">EarlyBird, LastMinute, LongStay or FlashSale.</param>
/// <param name="PropertyId">Hosts: one of your listings, or null for all your listings. Admins: null = platform-wide.</param>
public sealed record CreatePromotionRequest(string Name, string Kind, decimal PercentOff, Guid? PropertyId, int? MinNights,
    int? DaysBeforeCheckIn, DateOnly? StayStart, DateOnly? StayEnd, DateTimeOffset? ValidFrom, DateTimeOffset ValidTo);

public sealed record PromotionDto(Guid Id, string Name, string Kind, decimal PercentOff, Guid? HostId, Guid? PropertyId, string? PropertyTitle,
    int? MinNights, int? DaysBeforeCheckIn, DateOnly? StayStart, DateOnly? StayEnd, DateTimeOffset ValidFrom, DateTimeOffset ValidTo,
    bool IsActive, string Summary);

/// <param name="ImpactPercent">How much this factor moved the suggestion (0 for informational factors).</param>
public sealed record PricingFactorDto(string Label, decimal ImpactPercent, string Explanation);

/// <param name="Suggested">Suggested price for the night (null when already booked).</param>
public sealed record PricingDayDto(DateOnly Date, decimal? Suggested, bool Booked, string? Note);

/// <param name="Confidence">High, Medium or Low, depending on how many comparable listings and bookings there are.</param>
public sealed record PricingSuggestionDto(Guid PropertyId, string Title, string Currency, decimal CurrentBasePrice, decimal SuggestedBasePrice,
    decimal CurrentWeekendAdjustmentPercent, decimal SuggestedWeekendAdjustmentPercent, string Confidence, int ComparableCount,
    IReadOnlyList<PricingFactorDto> Factors, IReadOnlyList<PricingDayDto> Calendar);

/// <summary>The host's choice: usually the suggestion, possibly adjusted. Validated by the normal pricing rules.</summary>
public sealed record ApplyPricingRequest(decimal BasePrice, decimal WeekendAdjustmentPercent);

/// <param name="When">Morning, Afternoon, Evening, or a time ("15:00") on arrival and departure days.</param>
/// <param name="ExperienceId">Set when the item is a bookable StaySphere experience session (book it with <paramref name="SlotId"/>).</param>
public sealed record TripPlanItemDto(string When, string Text, Guid? ExperienceId = null, Guid? SlotId = null, string? ExperienceTitle = null,
    DateTimeOffset? StartsAt = null, decimal? PricePerGuest = null, string? Currency = null);

/// <param name="Weather">"Light rain, 12–17°C" when the day is within the forecast window.</param>
public sealed record TripPlanDayDto(DateOnly Date, string Title, string? Weather, IReadOnlyList<TripPlanItemDto> Items);

/// <param name="Engine">"Rules" or the AI provider that wrote it.</param>
/// <param name="Truncated">True when the stay is longer than the planned days (the first ten are planned).</param>
public sealed record TripPlanDto(Guid ReservationId, string City, IReadOnlyList<TripPlanDayDto> Days, string Engine, DateTimeOffset GeneratedAt,
    bool Truncated);
