using StaySphere.Contracts.Hosting;

namespace StaySphere.Application.Hosting;

/// <summary>A confirmed stay, with its per-night amounts already in the report currency.</summary>
public sealed record StayRow(Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, decimal RoomPerNight, decimal TotalPerNight);

public sealed record BookingRow(Guid PropertyId, DateTimeOffset ConfirmedAt, DateOnly CheckIn, int Nights, bool Cancelled);

/// <param name="OpenFrom">First night the listing could be booked (its first publication); null if never published.</param>
public sealed record ListingRow(Guid Id, DateOnly? OpenFrom);

public sealed record ActivityRow(Guid PropertyId, DateOnly Date, int Views, int PriceChecks);

public sealed record MessageRow(Guid ConversationId, bool FromHost, DateTimeOffset SentAt);

/// <summary>The arithmetic behind the host performance dashboard, free of I/O so it can be tested directly.</summary>
public static class PerformanceMath
{
    /// <summary>A guest waiting longer than this without a reply counts as not answered.</summary>
    public static readonly TimeSpan ResponseWindow = TimeSpan.FromHours(24);

    /// <summary>Nights of [start, end) that fall in [from, to).</summary>
    public static int Overlap(DateOnly start, DateOnly end, DateOnly from, DateOnly to) =>
        Math.Max(0, Math.Min(end.DayNumber, to.DayNumber) - Math.Max(start.DayNumber, from.DayNumber));

    /// <summary>Nights in [from, to) a listing was open: published by then and not blocked by the host or another calendar.</summary>
    public static int AvailableNights(ListingRow listing, DateOnly from, DateOnly to, IReadOnlySet<(Guid, DateOnly)> blocked)
    {
        if (listing.OpenFrom is not { } open) return 0;
        var start = open > from ? open : from;
        var nights = 0;
        for (var d = start; d < to; d = d.AddDays(1))
            if (!blocked.Contains((listing.Id, d))) nights++;
        return nights;
    }

    /// <summary>KPIs for [from, to) over the given listings; rows for other listings are ignored.</summary>
    public static PerformanceKpisDto Kpis(DateOnly from, DateOnly to, IReadOnlyCollection<ListingRow> listings, IReadOnlySet<(Guid, DateOnly)> blocked,
        IReadOnlyCollection<StayRow> stays, IReadOnlyCollection<BookingRow> bookings, IReadOnlyCollection<ActivityRow> activity)
    {
        var ids = listings.Select(l => l.Id).ToHashSet();
        var periodStart = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var periodEnd = new DateTimeOffset(to.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        int bookedNights = 0;
        decimal revenue = 0, roomRevenue = 0;
        foreach (var s in stays.Where(s => ids.Contains(s.PropertyId)))
        {
            var nights = Overlap(s.CheckIn, s.CheckOut, from, to);
            bookedNights += nights;
            revenue += nights * s.TotalPerNight;
            roomRevenue += nights * s.RoomPerNight;
        }

        var available = listings.Sum(l => AvailableNights(l, from, to, blocked));
        var made = bookings.Where(b => ids.Contains(b.PropertyId) && b.ConfirmedAt >= periodStart && b.ConfirmedAt < periodEnd).ToList();
        var seen = activity.Where(a => ids.Contains(a.PropertyId) && a.Date >= from && a.Date < to).ToList();
        var views = seen.Sum(a => a.Views);

        return new PerformanceKpisDto(
            decimal.Round(revenue, 2),
            bookedNights,
            available,
            available == 0 ? 0 : Math.Round(Math.Min(1, bookedNights / (double)available), 3),
            bookedNights == 0 ? 0 : decimal.Round(roomRevenue / bookedNights, 2),
            available == 0 ? 0 : decimal.Round(roomRevenue / available, 2),
            made.Count,
            views,
            seen.Sum(a => a.PriceChecks),
            views == 0 ? 0 : Math.Round(made.Count / (double)views, 4),
            made.Count == 0 ? 0 : Math.Round(made.Average(b => Math.Max(0, b.CheckIn.DayNumber - DateOnly.FromDateTime(b.ConfirmedAt.UtcDateTime).DayNumber)), 1),
            made.Count == 0 ? 0 : Math.Round(made.Average(b => b.Nights), 1),
            made.Count == 0 ? 0 : Math.Round(made.Count(b => b.Cancelled) / (double)made.Count, 3));
    }

    /// <summary>
    /// Splits each conversation into guest "turns": the first guest message after the host last spoke starts a wait, the
    /// host's next message ends it. Waits still under <see cref="ResponseWindow"/> at <paramref name="now"/> are left out.
    /// </summary>
    public static (int Inquiries, double? Rate, double? MedianMinutes) Responsiveness(IEnumerable<MessageRow> messages, DateTimeOffset now)
    {
        var answeredInTime = 0;
        var counted = 0;
        var minutes = new List<double>();
        foreach (var conversation in messages.GroupBy(m => m.ConversationId))
        {
            DateTimeOffset? waitingSince = null;
            foreach (var m in conversation.OrderBy(m => m.SentAt))
            {
                if (!m.FromHost) { waitingSince ??= m.SentAt; continue; }
                if (waitingSince is not { } since) continue;
                var took = m.SentAt - since;
                minutes.Add(took.TotalMinutes);
                counted++;
                if (took <= ResponseWindow) answeredInTime++;
                waitingSince = null;
            }

            if (waitingSince is { } open && now - open > ResponseWindow) counted++; // never answered
        }

        return (counted, counted == 0 ? null : Math.Round(answeredInTime / (double)counted, 3), minutes.Count == 0 ? null : Math.Round(Median(minutes), 1));
    }

    public static double Median(IReadOnlyList<double> values)
    {
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>Time series in buckets of <paramref name="bucketDays"/> days starting at <paramref name="from"/>.</summary>
    public static IReadOnlyList<PerformancePointDto> Series(DateOnly from, DateOnly to, int bucketDays, IReadOnlyCollection<ListingRow> listings,
        IReadOnlyCollection<StayRow> stays, IReadOnlyCollection<ActivityRow> activity)
    {
        var ids = listings.Select(l => l.Id).ToHashSet();
        var points = new List<PerformancePointDto>();
        for (var start = from; start < to; start = start.AddDays(bucketDays))
        {
            var end = start.AddDays(bucketDays) < to ? start.AddDays(bucketDays) : to;
            int nights = 0;
            decimal revenue = 0;
            foreach (var s in stays.Where(s => ids.Contains(s.PropertyId)))
            {
                var n = Overlap(s.CheckIn, s.CheckOut, start, end);
                nights += n;
                revenue += n * s.TotalPerNight;
            }

            points.Add(new PerformancePointDto(start, activity.Where(a => ids.Contains(a.PropertyId) && a.Date >= start && a.Date < end).Sum(a => a.Views),
                nights, decimal.Round(revenue, 2)));
        }

        return points;
    }
}
