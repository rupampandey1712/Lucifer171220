namespace StaySphere.Contracts.Search;

public enum SearchSort
{
    Recommended,
    PriceLowHigh,
    PriceHighLow,
    Rating,
    MostReviewed,
    Distance,
    Newest,
}

public sealed record SearchPropertiesQuery
{
    public string? Location { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public double? RadiusKm { get; init; }
    /// <summary>Map bounds: south,west,north,east.</summary>
    public double? South { get; init; }
    public double? West { get; init; }
    public double? North { get; init; }
    public double? East { get; init; }
    public DateOnly? CheckIn { get; init; }
    public DateOnly? CheckOut { get; init; }
    public int? Guests { get; init; }
    public IReadOnlyList<string>? PropertyTypes { get; init; }
    public string? RoomType { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public int? Bedrooms { get; init; }
    public int? Beds { get; init; }
    public decimal? Bathrooms { get; init; }
    public IReadOnlyList<string>? Amenities { get; init; }
    public double? MinRating { get; init; }
    public bool? InstantBook { get; init; }
    public bool? PetsAllowed { get; init; }
    /// <summary>Review themes ("Guests say"), e.g. spotless, quiet, great-location. Listings must have all of them.</summary>
    public IReadOnlyList<string>? Tags { get; init; }
    /// <summary>Only listings with a 360° virtual tour.</summary>
    public bool? HasTour { get; init; }
    public SearchSort Sort { get; init; } = SearchSort.Recommended;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? Cursor { get; init; }
}

public sealed record DestinationDto(string City, string Country, int ListingCount, double Latitude, double Longitude, string? ImageUrl);

public sealed record GeocodeResultDto(string DisplayName, double Latitude, double Longitude, string? City, string? Country, string? CountryCode);

/// <param name="Code">ISO 3166-1 alpha-2, e.g. PT.</param>
public sealed record CountryDto(string Code, string Name, string? Flag, IReadOnlyList<string> Currencies);

public sealed record SearchTermDto(string Location, int Searches);

/// <summary>Anonymised demand over the last <paramref name="Days"/> days. Terms searched fewer than 3 times are never shown.</summary>
public sealed record SearchInsightsDto(int Days, int TotalSearches, IReadOnlyList<SearchTermDto> TopDestinations, IReadOnlyList<SearchTermDto> ZeroResultSearches);

/// <param name="Query">What the guest typed, e.g. "quiet flat in Lisbon for 4 under €150 with parking, first week of June".</param>
public sealed record InterpretSearchRequest(string Query);

/// <summary>Search filters understood from a plain-language request. Every field is validated server-side.</summary>
/// <param name="Understood">Short human-readable chips of what was understood ("Lisbon", "4 guests", "Up to 150/night").</param>
/// <param name="Engine">Which interpreter produced it: the configured AI provider (e.g. "Gemini") or "Rules".</param>
public sealed record InterpretedSearchDto(string? Location, DateOnly? CheckIn, DateOnly? CheckOut, int? Guests, decimal? MinPrice, decimal? MaxPrice,
    IReadOnlyList<string> PropertyTypes, IReadOnlyList<string> Amenities, int? Bedrooms, bool? PetsAllowed, bool? InstantBook, string Sort,
    IReadOnlyList<string> Understood, string Engine, IReadOnlyList<string>? Tags = null);
