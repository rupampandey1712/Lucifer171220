using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Ai;
using StaySphere.Application.Common;
using StaySphere.Contracts.Booking;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Common;
using StaySphere.Domain.Experiences;

namespace StaySphere.Application.Booking;

/// <summary>A bookable experience session during the stay, offered to the planner.</summary>
public sealed record PlannableExperience(Guid ExperienceId, Guid SlotId, string Title, string Category, DateTimeOffset StartsAt, int DurationMinutes,
    decimal PricePerGuest, string Currency);

/// <summary>Everything a planner may use. Nothing else: planners must not invent bookings, prices or facts.</summary>
public sealed record TripFacts(string ListingTitle, string HostName, string City, string Country, DateOnly CheckIn, DateOnly CheckOut,
    TimeOnly CheckInTime, TimeOnly CheckOutTime, int Guests, IReadOnlyDictionary<DateOnly, WeatherDay> Weather,
    IReadOnlyList<PlannableExperience> Experiences);

/// <summary>
/// Deterministic planner: arrival and departure days around the listing's times, real experience sessions on the days
/// they run, and weather-aware general suggestions that never name places it can't know about.
/// </summary>
public static class RuleTripPlanner
{
    private static readonly string[] SunnyMornings =
    [
        "Head out early to explore the old town and its viewpoints before it gets busy",
        "Start with a walk through a local market and breakfast at a neighbourhood café",
        "Take a guided or self-guided walking tour to get your bearings",
    ];
    private static readonly string[] WetMornings =
    [
        "A slow start: find a cosy café, then a museum or gallery",
        "Visit an indoor market or a covered shopping street",
    ];
    private static readonly string[] SunnyAfternoons =
    [
        "Outdoor time: a park, waterfront or beach nearby",
        "Hire bikes or take a boat or tram ride to see a different side of {city}",
        "Find a scenic spot for a long, late lunch outside",
    ];
    private static readonly string[] WetAfternoons =
    [
        "Indoor afternoon: museums, a cooking class or a spa",
        "Catch a film, concert or exhibition",
    ];
    private static readonly string[] Evenings =
    [
        "Try local food in a neighbourhood you haven't visited yet",
        "Sunset drinks somewhere with a view",
        "A relaxed evening in, cooking with ingredients from the market",
    ];

    public static bool IsWet(WeatherDay? day) => day is not null && day.WeatherCode >= 51;

    public static string Describe(WeatherDay day) =>
        string.Create(CultureInfo.InvariantCulture, $"{day.Summary}, {Math.Round(day.MinC)}–{Math.Round(day.MaxC)}°C");

    public static IReadOnlyList<TripPlanDayDto> Build(TripFacts f)
    {
        var lastDay = Days(f).Last();
        var unused = f.Experiences.OrderBy(e => e.StartsAt).ToList();
        var days = new List<TripPlanDayDto>();
        var index = 0;
        foreach (var date in Days(f))
        {
            f.Weather.TryGetValue(date, out var weather);
            var items = new List<TripPlanItemDto>();
            string title;
            if (date == f.CheckIn)
            {
                title = "Arrival";
                items.Add(new($"From {f.CheckInTime:HH\\:mm}", $"Check in at {f.ListingTitle} and settle in"));
                items.Add(new("Evening", $"Stroll around the neighbourhood and ask {f.HostName} for their favourite place to eat nearby"));
            }
            else if (date == f.CheckOut)
            {
                title = "Departure";
                items.Add(new("Morning", $"Pack up and check out by {f.CheckOutTime:HH\\:mm}"));
                items.Add(new("Before you go", "If your journey allows, a last coffee or souvenir stop nearby"));
            }
            else
            {
                title = $"Day {index + 1} in {f.City}";
                var experience = unused.FirstOrDefault(e => DateOnly.FromDateTime(e.StartsAt.UtcDateTime) == date);
                if (experience is not null) unused.Remove(experience);
                var slotOfExperience = experience is null ? null : Part(experience.StartsAt);
                var wet = IsWet(weather);
                foreach (var part in new[] { "Morning", "Afternoon", "Evening" })
                {
                    if (part == slotOfExperience) { items.Add(ToItem(part, experience!)); continue; }
                    var pool = part switch { "Morning" => wet ? WetMornings : SunnyMornings, "Afternoon" => wet ? WetAfternoons : SunnyAfternoons, _ => Evenings };
                    items.Add(new(part, pool[index % pool.Length].Replace("{city}", f.City, StringComparison.Ordinal)));
                }
            }

            days.Add(new TripPlanDayDto(date, title, weather is null ? null : Describe(weather), items));
            index++;
            if (date == lastDay) break;
        }

        return days;
    }

    /// <summary>The planned dates: arrival … departure, at most <see cref="TripPlan.MaxDays"/> (the departure day is kept).</summary>
    public static IEnumerable<DateOnly> Days(TripFacts f)
    {
        var total = f.CheckOut.DayNumber - f.CheckIn.DayNumber + 1;
        if (total <= TripPlan.MaxDays) return Enumerable.Range(0, total).Select(f.CheckIn.AddDays);
        return Enumerable.Range(0, TripPlan.MaxDays - 1).Select(f.CheckIn.AddDays).Append(f.CheckOut);
    }

    public static string Part(DateTimeOffset t) => t.UtcDateTime.Hour switch { < 12 => "Morning", < 17 => "Afternoon", _ => "Evening" };

    public static TripPlanItemDto ToItem(string when, PlannableExperience e) =>
        new(when, $"{e.Title} ({e.Category.ToLowerInvariant()} experience, {e.DurationMinutes / 60.0:0.#} h): bookable on StaySphere",
            e.ExperienceId, e.SlotId, e.Title, e.StartsAt, e.PricePerGuest, e.Currency);
}

public interface ITripPlanService
{
    /// <summary>The stored plan, generated on first view.</summary>
    Task<Result<TripPlanDto>> GetAsync(Guid reservationId, bool includeExperiences, CancellationToken ct);
    Task<Result<TripPlanDto>> RegenerateAsync(Guid reservationId, bool includeExperiences, CancellationToken ct);
}

/// <summary>
/// Plans a confirmed, upcoming stay. Uses the configured AI model when there is one (it writes more varied, local
/// suggestions), otherwise or on failure the <see cref="RuleTripPlanner"/>. The model only gets the facts below and its
/// output is validated: days must match the stay, items are plain text and capped, and an experience is kept only if
/// it is one of the sessions offered, on its own date. Anything else becomes the rules plan for that day.
/// </summary>
public sealed class TripPlanService(IAppDbContext db, ICurrentUser currentUser, IWeatherService weather, TimeProvider clock, AiProviderSettings ai,
    ILogger<TripPlanService> logger, IChatClient? chat = null) : ITripPlanService
{
    public static readonly TimeSpan ModelTimeout = TimeSpan.FromSeconds(25);
    public const int MaxItemsPerDay = 5;
    public const int MaxTextLength = 200;

    private static readonly Error NotFound = Error.NotFound("reservation.not_found", "Reservation not found.");

    public async Task<Result<TripPlanDto>> GetAsync(Guid reservationId, bool includeExperiences, CancellationToken ct)
    {
        var context = await LoadAsync(reservationId, ct);
        if (context.IsFailure) return context.Error!;
        var stored = await db.TripPlans.AsNoTracking().FirstOrDefaultAsync(p => p.ReservationId == reservationId, ct);
        return stored is not null ? ToDto(stored, context.Value.City, context.Value) : await GenerateAsync(context.Value, includeExperiences, ct);
    }

    public async Task<Result<TripPlanDto>> RegenerateAsync(Guid reservationId, bool includeExperiences, CancellationToken ct)
    {
        var context = await LoadAsync(reservationId, ct);
        return context.IsFailure ? context.Error! : await GenerateAsync(context.Value, includeExperiences, ct);
    }

    private sealed record TripContext(Reservation Reservation, string Title, string HostName, string City, string Country, double? Lat, double? Lng,
        TimeOnly CheckInTime, TimeOnly CheckOutTime);

    private async Task<Result<TripContext>> LoadAsync(Guid reservationId, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var r = await db.Reservations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == reservationId && x.GuestId == me, ct);
        if (r is null) return NotFound;
        if (r.Status != ReservationStatus.Confirmed || r.CheckOut < DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            return Error.Validation("trip_plan.not_available", "Trip plans are available for confirmed, upcoming stays.");
        var p = await db.Properties.AsNoTracking().Where(x => x.Id == r.PropertyId)
            .Select(x => new { x.Title, x.HostId, City = x.Address!.City, Country = x.Address.Country, x.Latitude, x.Longitude, x.CheckInTime, x.CheckOutTime })
            .FirstAsync(ct);
        var host = await db.Users.AsNoTracking().Where(u => u.Id == p.HostId).Select(u => u.DisplayName).FirstAsync(ct);
        return new TripContext(r, p.Title, host.Split(' ')[0], p.City, p.Country, p.Latitude, p.Longitude, p.CheckInTime, p.CheckOutTime);
    }

    private async Task<TripPlanDto> GenerateAsync(TripContext c, bool includeExperiences, CancellationToken ct)
    {
        var r = c.Reservation;
        var forecast = new Dictionary<DateOnly, WeatherDay>();
        if (c.Lat is { } lat && c.Lng is { } lng)
        {
            try
            {
                var result = await weather.GetForecastAsync(lat, lng, ct);
                foreach (var d in result?.Daily ?? []) if (d.Date >= r.CheckIn && d.Date <= r.CheckOut) forecast[d.Date] = d;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Weather unavailable for trip plan");
            }
        }

        var experiences = includeExperiences ? await ExperiencesAsync(c, ct) : [];
        var facts = new TripFacts(c.Title, c.HostName, c.City, c.Country, r.CheckIn, r.CheckOut, c.CheckInTime, c.CheckOutTime, r.Guests, forecast, experiences);

        var (days, engine) = (RuleTripPlanner.Build(facts), AiProviders.Rules);
        if (chat is not null && ai.UsesAgent)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(ModelTimeout);
                days = Validate(await AskModelAsync(chat, facts, timeout.Token), facts, days);
                engine = ai.Provider;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "AI trip plan failed; using the rules planner");
            }
        }

        var json = JsonSerializer.Serialize(days, Json.Options);
        var plan = await db.TripPlans.FirstOrDefaultAsync(p => p.ReservationId == r.Id, ct);
        if (plan is null) db.TripPlans.Add(plan = TripPlan.Create(r.Id));
        plan.Update(json, engine, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        return ToDto(plan, c.City, c);
    }

    private async Task<IReadOnlyList<PlannableExperience>> ExperiencesAsync(TripContext c, CancellationToken ct)
    {
        var r = c.Reservation;
        var from = clock.GetUtcNow().AddHours(1);
        var start = new DateTimeOffset(r.CheckIn.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var end = new DateTimeOffset(r.CheckOut.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var rows = await db.Experiences.AsNoTracking()
            .Where(e => e.Status == ExperienceStatus.Published && e.City == c.City && e.MaxGuests >= r.Guests)
            .SelectMany(e => e.Slots.Where(s => !s.Cancelled && s.StartsAt >= start && s.StartsAt < end && s.StartsAt > from && s.Capacity - s.Booked >= r.Guests),
                (e, s) => new { e.Id, SlotId = s.Id, e.Title, e.Category, s.StartsAt, e.DurationMinutes, e.PricePerGuest, e.Currency })
            .OrderBy(x => x.StartsAt).Take(30).ToListAsync(ct);
        return rows.Select(x => new PlannableExperience(x.Id, x.SlotId, x.Title, x.Category.ToString(), x.StartsAt, x.DurationMinutes, x.PricePerGuest, x.Currency)).ToList();
    }

    private TripPlanDto ToDto(TripPlan plan, string city, TripContext c)
    {
        var days = JsonSerializer.Deserialize<List<TripPlanDayDto>>(plan.PlanJson, Json.Options) ?? [];
        return new TripPlanDto(plan.ReservationId, city, days, plan.Engine, plan.GeneratedAt,
            c.Reservation.CheckOut.DayNumber - c.Reservation.CheckIn.DayNumber + 1 > TripPlan.MaxDays);
    }

    public sealed record ModelItem(string? When, string? Text, string? ExperienceSlotId);
    public sealed record ModelDay(string? Date, string? Title, List<ModelItem>? Items);
    public sealed record ModelPlan(List<ModelDay>? Days);

    private static async Task<ModelPlan> AskModelAsync(IChatClient chat, TripFacts f, CancellationToken ct)
    {
        var days = RuleTripPlanner.Days(f).Select(d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).ToList();
        var facts = new
        {
            city = f.City, country = f.Country, guests = f.Guests, arrivalDate = days[0], checkInFrom = f.CheckInTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            departureDate = days[^1], checkOutBy = f.CheckOutTime.ToString("HH:mm", CultureInfo.InvariantCulture), daysToPlan = days,
            weather = f.Weather.Values.Select(w => new { date = w.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), forecast = RuleTripPlanner.Describe(w) }),
            bookableExperiences = f.Experiences.Select(e => new
            {
                experienceSlotId = e.SlotId, e.Title, e.Category, startsAtUtc = e.StartsAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), hours = e.DurationMinutes / 60.0,
            }),
        };
        var system = """
            You plan a holiday day by day for a guest staying in a rental. Write one entry per date in daysToPlan, in order.
            The first day is arrival (start after checkInFrom); the last is departure (check out by checkOutBy). Full days have Morning, Afternoon and Evening items.
            Suggest well-known, real places or activities in the city only when you are confident they exist; otherwise describe the kind of activity.
            Use the weather when given (indoor ideas for rain). Where a bookable experience fits, add it on its own date with its experienceSlotId,
            and use no other ids. Never invent bookings, prices, opening hours or reservations. Keep each item under 160 characters.
            """;
        var response = await chat.GetResponseAsync<ModelPlan>(
            [new ChatMessage(ChatRole.System, system), new ChatMessage(ChatRole.User, JsonSerializer.Serialize(facts, Json.Options))],
            new ChatOptions { Temperature = 0.6f, MaxOutputTokens = 3000 }, cancellationToken: ct);
        return response.Result;
    }

    /// <summary>
    /// Keeps the model's plan only where it is well-formed: one day per planned date (missing or broken days fall back to
    /// the rules plan), plain capped text, and experiences only from the offered sessions on their own date.
    /// </summary>
    public static IReadOnlyList<TripPlanDayDto> Validate(ModelPlan plan, TripFacts f, IReadOnlyList<TripPlanDayDto> fallback)
    {
        var offered = f.Experiences.ToDictionary(e => e.SlotId.ToString(), StringComparer.OrdinalIgnoreCase);
        var byDate = (plan.Days ?? []).Where(d => DateOnly.TryParseExact(d.Date, "yyyy-MM-dd", out _))
            .GroupBy(d => DateOnly.ParseExact(d.Date!, "yyyy-MM-dd")).ToDictionary(g => g.Key, g => g.First());
        static string Clean(string s, int max)
        {
            var text = string.Join(' ', new string(s.Where(c => !char.IsControl(c) && c is not ('<' or '>')).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
        }

        return fallback.Select(rules =>
        {
            if (!byDate.TryGetValue(rules.Date, out var day) || day.Items is not { Count: > 0 }) return rules;
            var items = day.Items.Where(i => !string.IsNullOrWhiteSpace(i.Text)).Take(MaxItemsPerDay).Select(i =>
            {
                var when = Clean(string.IsNullOrWhiteSpace(i.When) ? "Anytime" : i.When, 20);
                if (i.ExperienceSlotId is { } id && offered.TryGetValue(id, out var e) && DateOnly.FromDateTime(e.StartsAt.UtcDateTime) == rules.Date)
                    return RuleTripPlanner.ToItem(RuleTripPlanner.Part(e.StartsAt), e);
                return new TripPlanItemDto(when, Clean(i.Text!, MaxTextLength));
            }).ToList();
            return items.Count == 0 ? rules : rules with { Title = Clean(string.IsNullOrWhiteSpace(day.Title) ? rules.Title : day.Title, 60), Items = items };
        }).ToList();
    }
}
