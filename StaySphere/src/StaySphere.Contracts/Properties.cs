namespace StaySphere.Contracts.Properties;

public sealed record AddressDto(string Line1, string? Line2, string City, string? Region, string? PostalCode, string CountryCode, string Country);

/// <param name="AiGenerated">An AI-generated illustration (demo data), not a photo of the real place: show it with a label.</param>
public sealed record ImageDto(Guid Id, string Url, string ThumbnailUrl, int Width, int Height, int SortOrder, bool AiGenerated = false);

public sealed record AmenityDto(string Code, string Name, string Category, string Icon);

public sealed record HostSummaryDto(Guid Id, string DisplayName, string? AvatarUrl, DateTimeOffset JoinedAt, int ListingCount, double Rating, bool Verified = false);

public sealed record PropertyDetailDto(
    Guid Id, Guid HostId, string Title, string Description, string PropertyType, string RoomType,
    int MaxGuests, int Bedrooms, int Beds, decimal Bathrooms,
    decimal BasePrice, decimal CleaningFee, string Currency, decimal WeekendAdjustmentPercent, decimal WeeklyDiscountPercent, decimal MonthlyDiscountPercent, int MinNights,
    AddressDto? Address, double? Latitude, double? Longitude, string Status, bool InstantBook,
    bool PetsAllowed, bool SmokingAllowed, bool EventsAllowed, string? HouseRules, string CheckInTime, string CheckOutTime,
    string CancellationPolicy, double RatingAverage, int ReviewCount,
    IReadOnlyList<ImageDto> Images, IReadOnlyList<AmenityDto> Amenities, HostSummaryDto Host, DateTimeOffset UpdatedAt,
    IReadOnlyList<TourSceneDto>? Tour = null);

public sealed record PropertyCardDto(
    Guid Id, string Title, string PropertyType, string RoomType, string City, string Country, double? Latitude, double? Longitude,
    decimal NightlyPrice, string Currency, decimal? TotalPrice, double RatingAverage, int ReviewCount, int MaxGuests, int Bedrooms, int Beds,
    bool InstantBook, IReadOnlyList<string> ImageUrls, double? DistanceKm, bool AiImages = false, bool HasTour = false);

public sealed record CreatePropertyRequest(string PropertyType, string RoomType, string? Title);

public sealed record UpdatePropertyRequest(
    string? Title, string? Description, string? PropertyType, string? RoomType,
    int? MaxGuests, int? Bedrooms, int? Beds, decimal? Bathrooms,
    AddressDto? Address, double? Latitude, double? Longitude,
    IReadOnlyList<string>? Amenities,
    PricingRequest? Pricing,
    RulesRequest? Rules);

public sealed record PricingRequest(decimal BasePrice, decimal CleaningFee, string Currency, decimal WeekendAdjustmentPercent,
    decimal WeeklyDiscountPercent, decimal MonthlyDiscountPercent, int MinNights);

public sealed record RulesRequest(bool PetsAllowed, bool SmokingAllowed, bool EventsAllowed, string? HouseRules,
    string CheckInTime, string CheckOutTime, string CancellationPolicy, bool InstantBook);

public sealed record HostPropertyListItemDto(Guid Id, string Title, string Status, string City, decimal BasePrice, string Currency,
    string? CoverImageUrl, double RatingAverage, int ReviewCount, int UpcomingReservations, DateTimeOffset UpdatedAt, int CompletionPercent);

public sealed record ReorderImagesRequest(IReadOnlyList<Guid> ImageIds);

/// <summary>A doorway in a tour room. Angles in degrees: yaw −180…180 (0 = centre of the photo), pitch −90 (floor)…90.</summary>
public sealed record TourHotspotDto(Guid TargetSceneId, double Yaw, double Pitch);

/// <summary>One room of the 360° virtual tour (an equirectangular panorama) and its doorways to other rooms.</summary>
public sealed record TourSceneDto(Guid Id, string Name, string Url, string ThumbnailUrl, int SortOrder, double InitialYaw, IReadOnlyList<TourHotspotDto> Hotspots);

public sealed record UpdateTourSceneRequest(string Name, double InitialYaw, IReadOnlyList<TourHotspotDto> Hotspots);

public sealed record ReorderTourRequest(IReadOnlyList<Guid> SceneIds);

/// <summary>
/// The host's digital check-in. DoorCode / WifiPassword: null keeps what's stored, "" clears it. They're stored encrypted.
/// </summary>
public sealed record ArrivalGuideRequest(string? Directions, string? AccessInstructions, string? Parking, string? WifiName, string? WifiPassword,
    string? DoorCode);

/// <summary>What the host sees when editing (including the decrypted secrets: it's their own listing).</summary>
public sealed record HostArrivalGuideDto(Guid PropertyId, string? Directions, string? AccessInstructions, string? Parking, string? WifiName,
    string? WifiPassword, string? DoorCode, DateTimeOffset UpdatedAt);

/// <summary>
/// The guest's arrival guide for a booking. Guide fields are null until <see cref="GuideAvailableFrom"/>; the door code
/// and Wi-Fi password until <see cref="SecretsAvailableFrom"/>. Address, times and house rules always come from the listing.
/// </summary>
public sealed record ArrivalGuideDto(Guid ReservationId, string PropertyTitle, string AddressLine, string City, string Country,
    double? Latitude, double? Longitude, TimeOnly CheckInTime, TimeOnly CheckOutTime, string? HouseRules, bool HostHasGuide,
    DateOnly GuideAvailableFrom, DateOnly SecretsAvailableFrom, bool GuideVisible, bool SecretsVisible, string? Directions,
    string? AccessInstructions, string? Parking, string? WifiName, string? WifiPassword, string? DoorCode);

/// <summary>
/// Ask the listing writer for a title, description and highlights from the listing's saved facts. Notes: the host's
/// own words about what makes the place special (optional, up to 1000 characters). Tone: Warm, Professional or Lively.
/// </summary>
public sealed record ListingWriterRequest(string? Notes, string? Tone);

/// <summary>
/// A suggestion only: nothing is saved until the host applies it. Warnings flag text to check before using it (for
/// example an amenity the listing doesn't have). Engine is the model provider, or "Rules" for the built-in writer.
/// </summary>
public sealed record ListingDraftDto(string Title, string Description, IReadOnlyList<string> Highlights, IReadOnlyList<string> Warnings,
    string Engine, int RemainingToday);

/// <summary>A host's calendar sync for one listing: the feed other sites import, and the feeds imported from them.</summary>
public sealed record CalendarSyncDto(Guid PropertyId, string ExportUrl, DateTimeOffset? ExportLastFetchedAt, IReadOnlyList<CalendarImportDto> Imports);

/// <summary>
/// An imported calendar. Host is the feed's domain only (the full URL is a secret and is never returned). Status:
/// Pending, Ok or Failing. Conflicts: periods it marks busy that overlap StaySphere reservations (possible double bookings).
/// </summary>
public sealed record CalendarImportDto(Guid Id, string Name, string Host, string Status, DateTimeOffset? LastSyncedAt, DateTimeOffset? LastAttemptAt,
    string? LastError, int EventCount, int BlockedNights, IReadOnlyList<CalendarRangeDto> Conflicts);

/// <summary>Nights from Start (inclusive) to End (exclusive, the checkout day).</summary>
public sealed record CalendarRangeDto(DateOnly Start, DateOnly End);

/// <summary>Url: the other site's iCal export address (https:// or webcal://).</summary>
public sealed record AddCalendarImportRequest(string Name, string Url);
