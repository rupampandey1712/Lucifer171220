using System.Globalization;
using System.Text.RegularExpressions;
using StaySphere.Contracts.Search;
using StaySphere.Domain.Catalog;

namespace StaySphere.Application.Search;

/// <summary>Raw, unvalidated filters (from the rules parser or a model). <see cref="TripQueryParser.Normalize"/> validates them.</summary>
public sealed record TripFilters
{
    public string? Location { get; init; }
    public DateOnly? CheckIn { get; init; }
    public DateOnly? CheckOut { get; init; }
    public int? Guests { get; init; }
    public decimal? MinPrice { get; init; }
    public decimal? MaxPrice { get; init; }
    public IReadOnlyList<string>? PropertyTypes { get; init; }
    public IReadOnlyList<string>? Amenities { get; init; }
    public int? Bedrooms { get; init; }
    public bool? PetsAllowed { get; init; }
    public bool? InstantBook { get; init; }
    public string? Sort { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
}

/// <summary>
/// Deterministic English parser for trip descriptions: always available (no key, no network) and the fallback when the
/// AI interpreter fails. Also the single place that validates filters, whichever interpreter produced them.
/// </summary>
public static partial class TripQueryParser
{
    public const int MaxQueryLength = 300;
    public const int MaxGuests = 16;
    public const int MaxNights = 90;

    private static readonly string[] Months = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[..12].Select(m => m.ToLowerInvariant()).ToArray();
    private static readonly string[] Weekdays = ["monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday"];

    public static readonly IReadOnlyDictionary<string, string> AmenityWords = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["wifi"] = "wifi", ["wi-fi"] = "wifi", ["internet"] = "wifi", ["pool"] = "pool", ["swimming"] = "pool", ["parking"] = "parking",
        ["kitchen"] = "kitchen", ["air conditioning"] = "air-conditioning", ["aircon"] = "air-conditioning", ["a/c"] = "air-conditioning", ["ac"] = "air-conditioning",
        ["washer"] = "washer", ["washing machine"] = "washer", ["dryer"] = "dryer", ["workspace"] = "workspace", ["desk"] = "workspace",
        ["work from"] = "workspace", ["hot tub"] = "hot-tub", ["jacuzzi"] = "hot-tub", ["gym"] = "gym", ["fireplace"] = "fireplace",
        ["beach"] = "beachfront", ["beachfront"] = "beachfront", ["sea view"] = "beachfront", ["lake"] = "lake-access", ["ski"] = "ski-in-out",
        ["ev charger"] = "ev-charger", ["charger"] = "ev-charger", ["bbq"] = "bbq", ["barbecue"] = "bbq", ["garden"] = "garden",
        ["elevator"] = "elevator", ["lift"] = "elevator", ["crib"] = "crib", ["cot"] = "crib", ["high chair"] = "high-chair",
        ["wheelchair"] = "step-free", ["step-free"] = "step-free", ["accessible"] = "step-free", ["self check-in"] = "self-check-in",
        ["tv"] = "tv", ["heating"] = "heating",
    };

    /// <summary>Words that ask for a review theme ("somewhere quiet and spotless") rather than an amenity.</summary>
    private static readonly (string Pattern, string Tag)[] TagWords =
    [
        (@"\b(quiet|peaceful|calm)\b", "quiet"), (@"\b(clean|spotless)\b", "spotless"), (@"\b(great|good|central|convenient) location\b|\bcentral(ly located)?\b|\bwell[- ]located\b", "great-location"),
        (@"\b(great|good|amazing|stunning|nice) views?\b|\bwith a view\b", "great-view"), (@"\b(good|great|best) value\b", "good-value"),
        (@"\b(great|good|friendly|helpful) hosts?\b", "great-host"), (@"\bfamil(y|ies)[- ]friendly\b|\bfor (a |the )?famil(y|ies)\b|\bwith kids\b", "family-friendly"),
        (@"\b(comfy|comfortable) beds?\b", "comfy-beds"), (@"\b(fast|good|reliable) wi-?fi\b", "fast-wifi"), (@"\beasy check-?in\b", "easy-check-in"),
    ];

    private static readonly (string Pattern, PropertyType Type)[] TypeWords =
    [
        (@"\bvillas?\b", PropertyType.Villa), (@"\bcabins?\b|\bchalets?\b", PropertyType.Cabin), (@"\b(apartments?|flats?|studios?|lofts?)\b", PropertyType.Apartment),
        (@"\bcottages?\b", PropertyType.Cottage), (@"\bhotels?\b", PropertyType.Hotel), (@"\bhostels?\b", PropertyType.Hostel), (@"\bresorts?\b", PropertyType.Resort),
        (@"\bguest ?houses?\b", PropertyType.GuestHouse), (@"\bfarm(stay| stay|house)?s?\b", PropertyType.FarmStay),
        (@"\bb ?& ?b\b|\bbed and breakfast\b", PropertyType.BedAndBreakfast), (@"\btree ?houses?\b|\bunique\b|\bdomes?\b", PropertyType.UniqueStay),
        (@"\bhouses?\b|\bhomes?\b", PropertyType.House),
    ];

    /// <summary>Parses a description. <paramref name="knownPlaces"/> are cities/countries we have listings in (matched first).</summary>
    public static TripFilters Parse(string query, DateOnly today, IReadOnlyCollection<string> knownPlaces)
    {
        var text = query.Length > MaxQueryLength ? query[..MaxQueryLength] : query;
        var m = text.ToLowerInvariant();

        int? guests = null;
        if (GuestsRegex().Match(m) is { Success: true } g) guests = int.Parse(g.Groups[1].Value, CultureInfo.InvariantCulture);
        else if (ForCountRegex().Match(m) is { Success: true } fc) guests = int.Parse(fc.Groups[1].Value, CultureInfo.InvariantCulture);
        else if (FamilyRegex().Match(m) is { Success: true } f) guests = int.Parse(f.Groups[1].Value, CultureInfo.InvariantCulture);
        else if (Regex.IsMatch(m, @"\b(couple|two of us|romantic|honeymoon)\b")) guests = 2;
        else if (Regex.IsMatch(m, @"\b(solo|just me|by myself)\b")) guests = 1;

        decimal? min = null, max = null;
        if (BetweenRegex().Match(m) is { Success: true } b) { min = Dec(b.Groups[1].Value); max = Dec(b.Groups[2].Value); }
        if (MaxPriceRegex().Match(m) is { Success: true } mx) max = Dec(mx.Groups[1].Value);
        if (MinPriceRegex().Match(m) is { Success: true } mn) min = Dec(mn.Groups[1].Value);

        int? bedrooms = BedroomsRegex().Match(m) is { Success: true } br ? int.Parse(br.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        var types = TypeWords.Where(t => Regex.IsMatch(m, t.Pattern)).Select(t => t.Type.ToString()).Distinct().Take(3).ToList();
        var amenities = AmenityWords.Where(kv => Regex.IsMatch(m, $@"(?<![a-z]){Regex.Escape(kv.Key)}(?![a-z])")).Select(kv => kv.Value).Distinct().ToList();
        bool? pets = Regex.IsMatch(m, @"\b(pets?|dogs?|cats?|pet[- ]friendly)\b") ? true : null;
        bool? instant = Regex.IsMatch(m, @"\binstant(ly)?[- ]book") ? true : null;
        string? sort = Regex.IsMatch(m, @"\b(cheapest|cheap|budget|lowest price|affordable)\b") ? nameof(SearchSort.PriceLowHigh)
            : Regex.IsMatch(m, @"\b(best[- ]rated|top[- ]rated|highest rated|best reviews?)\b") ? nameof(SearchSort.Rating)
            : Regex.IsMatch(m, @"\b(luxury|luxurious|most expensive)\b") ? nameof(SearchSort.PriceHighLow) : null;

        var (checkIn, checkOut) = ParseDates(m, today);
        if (checkIn is { } start && checkOut is null && NightsRegex().Match(m) is { Success: true } n)
            checkOut = start.AddDays(int.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture));

        return new TripFilters
        {
            Location = FindPlace(text, knownPlaces), CheckIn = checkIn, CheckOut = checkOut, Guests = guests, MinPrice = min, MaxPrice = max,
            PropertyTypes = types, Amenities = amenities, Bedrooms = bedrooms, PetsAllowed = pets, InstantBook = instant, Sort = sort,
            Tags = TagWords.Where(t => Regex.IsMatch(m, t.Pattern)).Select(t => t.Tag).Distinct().ToList(),
        };
    }

    private static decimal Dec(string s) => decimal.Parse(s.Replace(",", "", StringComparison.Ordinal), CultureInfo.InvariantCulture);

    private static string? FindPlace(string text, IReadOnlyCollection<string> knownPlaces)
    {
        // Longest known place mentioned wins ("New York" over "York").
        var known = knownPlaces.Where(p => p.Length >= 3 && Regex.IsMatch(text, $@"(?<!\p{{L}}){Regex.Escape(p)}(?!\p{{L}})", RegexOptions.IgnoreCase))
            .OrderByDescending(p => p.Length).FirstOrDefault();
        if (known is not null) return known;

        // Otherwise a capitalised place after "in/near/to/around": "in Porto", "near Lake Como".
        foreach (Match candidate in PlaceRegex().Matches(text))
        {
            var place = candidate.Groups[1].Value.Trim();
            var first = place.Split(' ')[0].ToLowerInvariant();
            if (!Months.Contains(first) && !Weekdays.Contains(first) && first is not ("the" or "a" or "my")) return place;
        }

        return null;
    }

    private static int? Month(string word)
    {
        var w = word.ToLowerInvariant();
        var i = Array.FindIndex(Months, m => m == w || (w.Length >= 3 && m.StartsWith(w, StringComparison.Ordinal)));
        return i < 0 ? null : i + 1;
    }

    /// <summary>The next occurrence of <paramref name="day"/>/<paramref name="month"/> on or after today.</summary>
    private static DateOnly? Next(int month, int day, DateOnly today)
    {
        for (var year = today.Year; year <= today.Year + 1; year++)
        {
            if (day > DateTime.DaysInMonth(year, month)) continue;
            var d = new DateOnly(year, month, day);
            if (d >= today) return d;
        }

        return null;
    }

    private static (DateOnly? CheckIn, DateOnly? CheckOut) ParseDates(string m, DateOnly today)
    {
        var iso = IsoDateRegex().Matches(m).Select(x => DateOnly.TryParse(x.Value, CultureInfo.InvariantCulture, out var d) ? d : (DateOnly?)null)
            .Where(d => d is not null).Select(d => d!.Value).ToList();
        if (iso.Count >= 2) return (iso[0], iso[1]);

        // "1-7 june", "1st to 7th of june"
        if (DayRangeMonthRegex().Match(m) is { Success: true } r1 && Month(r1.Groups[3].Value) is { } mo1 &&
            Next(mo1, int.Parse(r1.Groups[1].Value, CultureInfo.InvariantCulture), today) is { } s1)
            return (s1, SameOrNextMonth(s1, mo1, int.Parse(r1.Groups[2].Value, CultureInfo.InvariantCulture)));

        // "june 1-7", "june 1 to 7"
        if (MonthDayRangeRegex().Match(m) is { Success: true } r2 && Month(r2.Groups[1].Value) is { } mo2 &&
            Next(mo2, int.Parse(r2.Groups[2].Value, CultureInfo.InvariantCulture), today) is { } s2)
            return (s2, SameOrNextMonth(s2, mo2, int.Parse(r2.Groups[3].Value, CultureInfo.InvariantCulture)));

        // "first week of june", "last week of july"
        if (WeekOfMonthRegex().Match(m) is { Success: true } w && Month(w.Groups[2].Value) is { } mo3)
        {
            var startDay = w.Groups[1].Value switch { "first" => 1, "second" => 8, "third" => 15, "fourth" => 22, _ => 0 };
            var anchor = Next(mo3, 1, today.AddDays(-(today.Day - 1))) ?? new DateOnly(today.Year, mo3, 1);
            if (anchor < new DateOnly(today.Year, today.Month, 1)) anchor = anchor.AddYears(1);
            var start = startDay == 0 ? new DateOnly(anchor.Year, mo3, DateTime.DaysInMonth(anchor.Year, mo3)).AddDays(-6) : new DateOnly(anchor.Year, mo3, startDay);
            if (start < today) start = start.AddYears(1);
            return (start, start.AddDays(7));
        }

        // "this weekend" / "next weekend": Friday → Sunday
        if (Regex.IsMatch(m, @"\b(this|next|coming) weekend\b"))
        {
            var friday = today.AddDays(((int)DayOfWeek.Friday - (int)today.DayOfWeek + 7) % 7);
            if (m.Contains("next weekend", StringComparison.Ordinal) && friday <= today.AddDays(2)) friday = friday.AddDays(7);
            return (friday, friday.AddDays(2));
        }

        // A single date ("from june 12", "on 12 june") — paired with "for N nights" by the caller.
        if (SingleDateRegex().Match(m) is { Success: true } sd)
        {
            var (dayText, monthText) = sd.Groups[1].Success ? (sd.Groups[1].Value, sd.Groups[2].Value) : (sd.Groups[4].Value, sd.Groups[3].Value);
            if (Month(monthText) is { } mo4 && Next(mo4, int.Parse(dayText, CultureInfo.InvariantCulture), today) is { } d) return (d, null);
        }

        return (null, null);
    }

    private static DateOnly? SameOrNextMonth(DateOnly start, int month, int endDay)
    {
        var y = start.Year;
        var m = endDay > start.Day ? month : month % 12 + 1;
        if (m < month) y++;
        return endDay <= DateTime.DaysInMonth(y, m) ? new DateOnly(y, m, endDay) : null;
    }

    /// <summary>
    /// Validates filters from any interpreter (a model's output is untrusted): unknown types and amenities are dropped,
    /// numbers are clamped, and dates must be a future stay of 1–90 nights.
    /// </summary>
    public static InterpretedSearchDto Normalize(TripFilters f, DateOnly today, IReadOnlySet<string> amenityCodes, string engine)
    {
        var location = f.Location is null ? null : LocationCleanRegex().Replace(f.Location, "").Trim();
        if (string.IsNullOrWhiteSpace(location) || location.Length > 100) location = null;

        var guests = f.Guests is >= 1 ? Math.Min(f.Guests.Value, MaxGuests) : (int?)null;
        decimal? Price(decimal? p) => p is > 0 and <= 100_000 ? decimal.Round(p.Value, 0) : null;
        var (min, max) = (Price(f.MinPrice), Price(f.MaxPrice));
        if (min > max) (min, max) = (max, min);

        DateOnly? ci = f.CheckIn, co = f.CheckOut;
        if (ci is null || co is null || ci < today || ci > today.AddYears(2) || co <= ci || co.Value.DayNumber - ci.Value.DayNumber > MaxNights) (ci, co) = (null, null);

        var types = (f.PropertyTypes ?? []).Select(t => Enum.TryParse<PropertyType>(t, true, out var v) ? v.ToString() : null)
            .Where(t => t is not null).Select(t => t!).Distinct().Take(3).ToList();
        var amenities = (f.Amenities ?? []).Select(a => a.Trim().ToLowerInvariant()).Where(amenityCodes.Contains).Distinct().Take(8).ToList();
        var bedrooms = f.Bedrooms is >= 1 and <= 20 ? f.Bedrooms : null;
        var tags = (f.Tags ?? []).Select(t => t.Trim().ToLowerInvariant()).Where(Domain.Reviews.ReviewTags.IsKnown).Distinct().Take(4).ToList();
        var sort = Enum.TryParse<SearchSort>(f.Sort, true, out var s) && s != SearchSort.Distance ? s.ToString() : nameof(SearchSort.Recommended);

        var chips = new List<string>();
        if (location is not null) chips.Add(location);
        if (ci is { } a && co is { } b) chips.Add($"{a.ToString("d MMM", CultureInfo.InvariantCulture)} – {b.ToString("d MMM", CultureInfo.InvariantCulture)} ({b.DayNumber - a.DayNumber} nights)");
        if (guests is { } g) chips.Add(g == 1 ? "1 guest" : $"{g} guests");
        if (min is not null && max is not null) chips.Add($"{min:0}–{max:0}/night");
        else if (max is not null) chips.Add($"Up to {max:0}/night");
        else if (min is not null) chips.Add($"From {min:0}/night");
        if (bedrooms is { } bd) chips.Add($"{bd}+ bedroom{(bd == 1 ? "" : "s")}");
        chips.AddRange(types.Select(Humanize));
        chips.AddRange(amenities.Select(a => Humanize(a.Replace('-', ' '))));
        chips.AddRange(tags.Select(t => $"Guests say: {Domain.Reviews.ReviewTags.Labels[t].ToLowerInvariant()}"));
        if (f.PetsAllowed == true) chips.Add("Pets allowed");
        if (f.InstantBook == true) chips.Add("Instant book");
        if (sort != nameof(SearchSort.Recommended)) chips.Add(sort switch { "PriceLowHigh" => "Cheapest first", "PriceHighLow" => "Priciest first", "Rating" => "Best rated", _ => sort });

        return new InterpretedSearchDto(location, ci, co, guests, min, max, types, amenities, bedrooms, f.PetsAllowed == true ? true : null,
            f.InstantBook == true ? true : null, sort, chips, engine, tags);
    }

    private static string Humanize(string s) => s.Length == 0 ? s :
        char.ToUpperInvariant(s[0]) + Regex.Replace(s[1..], "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    // "4 guests", "6 people", "3 adults"
    [GeneratedRegex(@"\b(\d{1,2})\s*(?:guests?|people|persons|adults|travell?ers|pax|of us)\b")]
    private static partial Regex GuestsRegex();
    // "for 4" (but not "for 3 nights", "for 2 bedrooms", "for 100 euros")
    [GeneratedRegex(@"\bfor\s+(\d{1,2})\b(?!\s*(?:nights?|days?|weeks?|beds?|bedrooms?|br\b|€|\$|£|eur|usd|euros?|dollars?|pounds?))")]
    private static partial Regex ForCountRegex();
    [GeneratedRegex(@"\bfamily of (\d{1,2})\b")]
    private static partial Regex FamilyRegex();
    [GeneratedRegex(@"\b(?:under|below|less than|max(?:imum)?|up to|no more than|cheaper than|<)\s*[€$£]?\s*(\d{1,3}(?:,\d{3})*|\d+)")]
    private static partial Regex MaxPriceRegex();
    [GeneratedRegex(@"\b(?:over|above|more than|at least|min(?:imum)?|from)\s*[€$£]\s*(\d{1,3}(?:,\d{3})*|\d+)|\b(?:over|above|more than|at least)\s*(\d+)\s*(?:€|\$|£|eur|usd|a night|per night)")]
    private static partial Regex MinPriceRegex();
    [GeneratedRegex(@"\bbetween\s*[€$£]?\s*(\d+)\s*(?:and|-|to)\s*[€$£]?\s*(\d+)")]
    private static partial Regex BetweenRegex();
    [GeneratedRegex(@"\b(\d{1,2})\s*(?:\+\s*)?(?:bed ?rooms?|br\b|bdr?m?s?\b)")]
    private static partial Regex BedroomsRegex();
    [GeneratedRegex(@"\b(\d{1,2})\s*nights?\b")]
    private static partial Regex NightsRegex();
    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex IsoDateRegex();
    [GeneratedRegex(@"\b(\d{1,2})(?:st|nd|rd|th)?\s*(?:-|–|to|until|till)\s*(\d{1,2})(?:st|nd|rd|th)?\s*(?:of\s+)?([a-z]{3,9})\b")]
    private static partial Regex DayRangeMonthRegex();
    [GeneratedRegex(@"\b([a-z]{3,9})\s+(\d{1,2})(?:st|nd|rd|th)?\s*(?:-|–|to|until|till)\s*(\d{1,2})(?:st|nd|rd|th)?\b")]
    private static partial Regex MonthDayRangeRegex();
    [GeneratedRegex(@"\b(first|second|third|fourth|last)\s+week\s+(?:of|in)\s+([a-z]{3,9})\b")]
    private static partial Regex WeekOfMonthRegex();
    [GeneratedRegex(@"\b(?:from|on|starting|arriving)\s+(?:(\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?([a-z]{3,9})|([a-z]{3,9})\s+(\d{1,2})(?:st|nd|rd|th)?)\b")]
    private static partial Regex SingleDateRegex();
    [GeneratedRegex(@"\b(?:in|near|to|around|visiting)\s+([A-Z][\p{L}'-]+(?:\s+[A-Z][\p{L}'-]+)?)")]
    private static partial Regex PlaceRegex();
    [GeneratedRegex(@"[^\p{L}\s,'.-]")]
    private static partial Regex LocationCleanRegex();
}
