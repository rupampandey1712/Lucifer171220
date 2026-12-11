using StaySphere.Application.Hosting;

namespace StaySphere.UnitTests.Application;

public sealed class PerformanceMathTests
{
    private static readonly Guid A = Guid.NewGuid();
    private static readonly Guid B = Guid.NewGuid();
    private static readonly DateOnly From = new(2030, 3, 1);
    private static readonly DateOnly To = new(2030, 3, 31); // 30 nights
    private static readonly HashSet<(Guid, DateOnly)> NoBlocks = [];

    private static DateTimeOffset At(DateOnly d, int hour = 12) => new(d.ToDateTime(new TimeOnly(hour, 0)), TimeSpan.Zero);

    [Fact]
    public void Overlap_counts_only_nights_inside_the_window()
    {
        Assert.Equal(3, PerformanceMath.Overlap(new(2030, 2, 26), new(2030, 3, 4), From, To)); // starts before
        Assert.Equal(2, PerformanceMath.Overlap(new(2030, 3, 29), new(2030, 4, 5), From, To)); // ends after
        Assert.Equal(0, PerformanceMath.Overlap(new(2030, 4, 1), new(2030, 4, 5), From, To));
    }

    [Fact]
    public void Available_nights_start_at_publication_and_skip_blocked_dates()
    {
        var blocked = new HashSet<(Guid, DateOnly)> { (A, new(2030, 3, 20)), (A, new(2030, 3, 21)), (B, new(2030, 3, 20)) };

        Assert.Equal(28, PerformanceMath.AvailableNights(new ListingRow(A, new(2029, 1, 1)), From, To, blocked));
        Assert.Equal(10, PerformanceMath.AvailableNights(new ListingRow(A, new(2030, 3, 19)), From, To, blocked)); // 12 nights, 2 blocked
        Assert.Equal(0, PerformanceMath.AvailableNights(new ListingRow(A, null), From, To, blocked)); // never published
    }

    [Fact]
    public void Kpis_combine_stays_bookings_and_activity()
    {
        ListingRow[] listings = [new(A, new(2029, 1, 1)), new(B, new(2029, 1, 1))];
        StayRow[] stays =
        [
            new(A, new(2030, 3, 5), new(2030, 3, 10), 100m, 120m), // 5 nights
            new(B, new(2030, 3, 28), new(2030, 4, 3), 50m, 60m),   // 3 nights in the window
            new(Guid.NewGuid(), new(2030, 3, 5), new(2030, 3, 6), 999m, 999m), // someone else's listing
        ];
        BookingRow[] bookings =
        [
            new(A, At(new(2030, 3, 1)), new(2030, 3, 5), 5, false),   // 4 days ahead
            new(B, At(new(2030, 3, 2)), new(2030, 3, 28), 6, false),  // 26 days ahead
            new(B, At(new(2030, 3, 3)), new(2030, 3, 12), 2, true),   // cancelled
            new(A, At(new(2030, 2, 27)), new(2030, 3, 5), 5, false),  // confirmed before the window
        ];
        ActivityRow[] activity = [new(A, new(2030, 3, 1), 40, 10), new(B, new(2030, 3, 15), 20, 5), new(A, new(2030, 2, 28), 500, 1)];

        var k = PerformanceMath.Kpis(From, To, listings, NoBlocks, stays, bookings, activity);

        Assert.Equal(8, k.BookedNights);
        Assert.Equal(60, k.AvailableNights);
        Assert.Equal(0.133, k.Occupancy);
        Assert.Equal(5 * 120m + 3 * 60m, k.Revenue);
        Assert.Equal(decimal.Round((5 * 100m + 3 * 50m) / 8, 2), k.AverageDailyRate);
        Assert.Equal(decimal.Round((5 * 100m + 3 * 50m) / 60, 2), k.RevPar);
        Assert.Equal(3, k.Bookings);
        Assert.Equal(60, k.Views);
        Assert.Equal(15, k.PriceChecks);
        Assert.Equal(0.05, k.Conversion);
        Assert.Equal(Math.Round((4 + 26 + 9) / 3.0, 1), k.AverageLeadDays);
        Assert.Equal(Math.Round(13 / 3.0, 1), k.AverageStayNights);
        Assert.Equal(0.333, k.CancellationRate);
    }

    [Fact]
    public void Kpis_for_an_empty_period_are_zero_not_errors()
    {
        var k = PerformanceMath.Kpis(From, To, [new ListingRow(A, null)], NoBlocks, [], [], []);
        Assert.Equal(0, k.Occupancy);
        Assert.Equal(0m, k.AverageDailyRate);
        Assert.Equal(0, k.Conversion);
        Assert.Equal(0, k.CancellationRate);
    }

    [Fact]
    public void Responsiveness_measures_guest_turns_and_leaves_fresh_ones_out()
    {
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        var c3 = Guid.NewGuid();
        var t = new DateTimeOffset(2030, 3, 1, 9, 0, 0, TimeSpan.Zero);
        MessageRow[] messages =
        [
            // c1: guest asks twice, host answers after 30 min (one turn), later guest asks again and gets an answer in 2 h.
            new(c1, false, t), new(c1, false, t.AddMinutes(5)), new(c1, true, t.AddMinutes(30)),
            new(c1, false, t.AddDays(1)), new(c1, true, t.AddDays(1).AddHours(2)),
            // c2: host writes first (not a guest turn), guest replies, host answers after 2 days (late).
            new(c2, true, t), new(c2, false, t.AddHours(1)), new(c2, true, t.AddHours(1).AddDays(2)),
            // c3: one unanswered for 3 days (counts, missed) and…
            new(c3, false, t),
        ];
        var now = t.AddDays(3).AddHours(1);

        var (inquiries, rate, median) = PerformanceMath.Responsiveness(messages, now);

        Assert.Equal(4, inquiries);
        Assert.Equal(0.5, rate);
        Assert.Equal(120, median); // 30, 120, 2880 minutes

        // A question asked an hour ago isn't late yet.
        var (fresh, freshRate, _) = PerformanceMath.Responsiveness([new MessageRow(c1, false, now.AddHours(-1))], now);
        Assert.Equal(0, fresh);
        Assert.Null(freshRate);
    }

    [Fact]
    public void Series_buckets_views_nights_and_revenue()
    {
        ListingRow[] listings = [new(A, new(2029, 1, 1))];
        StayRow[] stays = [new(A, new(2030, 3, 6), new(2030, 3, 9), 100m, 110m)];
        ActivityRow[] activity = [new(A, new(2030, 3, 1), 3, 1), new(A, new(2030, 3, 8), 4, 0)];

        var weekly = PerformanceMath.Series(From, To, 7, listings, stays, activity);

        Assert.Equal(5, weekly.Count); // 4 full weeks + 2 days
        Assert.Equal(new DateOnly(2030, 3, 29), weekly[^1].Date);
        Assert.Equal((3, 2, 220m), (weekly[0].Views, weekly[0].BookedNights, weekly[0].Revenue)); // 6th, 7th
        Assert.Equal((4, 1, 110m), (weekly[1].Views, weekly[1].BookedNights, weekly[1].Revenue)); // 8th
        Assert.Equal(30, PerformanceMath.Series(From, To, 1, listings, stays, activity).Count);
    }

    [Fact]
    public void Median_handles_odd_and_even_counts()
    {
        Assert.Equal(2, PerformanceMath.Median([3, 1, 2]));
        Assert.Equal(2.5, PerformanceMath.Median([4, 1, 2, 3]));
    }
}
