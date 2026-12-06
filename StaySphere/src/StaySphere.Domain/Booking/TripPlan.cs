namespace StaySphere.Domain.Booking;

/// <summary>
/// A guest's day-by-day plan for one reservation, generated on first view and on request. Stored as JSON: it is a
/// read model for the trip page, not something other rules depend on.
/// </summary>
public sealed class TripPlan
{
    public const int MaxDays = 10;

    private TripPlan() { }

    public Guid ReservationId { get; private set; }
    public string PlanJson { get; private set; } = default!;
    /// <summary>"Rules" or the AI provider that wrote it.</summary>
    public string Engine { get; private set; } = default!;
    public DateTimeOffset GeneratedAt { get; private set; }

    public static TripPlan Create(Guid reservationId) => new() { ReservationId = reservationId };

    public void Update(string planJson, string engine, DateTimeOffset now)
    {
        PlanJson = planJson;
        Engine = engine;
        GeneratedAt = now;
    }
}
