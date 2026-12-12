using StaySphere.Application.Hosting;
using StaySphere.Domain.Hosting;

namespace StaySphere.UnitTests.Hosting;

public sealed class TurnoverMathTests
{
    private static readonly DateOnly D = new(2030, 5, 1);
    private static PlannedStay Booking(int start, int end, int guests = 2) => new(D.AddDays(start), D.AddDays(end), guests, Guid.NewGuid(), null);
    private static PlannedStay Imported(int start, int end, Guid calendar) => new(D.AddDays(start), D.AddDays(end), null, null, calendar);

    [Fact]
    public void Plans_one_turnover_per_checkout_with_who_arrives_next()
    {
        var a = Booking(0, 3);
        var b = Booking(3, 5, guests: 4);   // same-day turnaround after a
        var c = Booking(8, 10);
        var plans = TurnoverMath.Plan([c, a, b], D, D.AddDays(30));

        plans.Select(p => p.Date).ShouldBe([D.AddDays(3), D.AddDays(5), D.AddDays(10)]);
        plans[0].Leaving.ShouldBe(a);
        plans[0].NextCheckIn.ShouldBe(D.AddDays(3));
        plans[0].NextGuests.ShouldBe(4);
        plans[1].NextCheckIn.ShouldBe(D.AddDays(8));
        plans[2].NextCheckIn.ShouldBeNull();
    }

    [Fact]
    public void Only_checkouts_in_the_window_are_planned_but_later_arrivals_still_count()
    {
        var plans = TurnoverMath.Plan([Booking(-10, -5), Booking(0, 2), Booking(20, 25)], D, D.AddDays(10));
        plans.ShouldHaveSingleItem().Date.ShouldBe(D.AddDays(2));
        plans[0].NextCheckIn.ShouldBe(D.AddDays(20));
    }

    [Fact]
    public void A_booking_wins_over_an_imported_stay_leaving_the_same_day()
    {
        var calendar = Guid.NewGuid();
        var booking = Booking(1, 4);
        var echo = Imported(1, 4, calendar);
        var external = Imported(6, 9, calendar);
        var plans = TurnoverMath.Plan([echo, booking, external], D, D.AddDays(30));

        plans.Count.ShouldBe(2);
        plans[0].Leaving.ShouldBe(booking);
        plans[0].NextCheckIn.ShouldBe(D.AddDays(6));
        plans[0].NextGuests.ShouldBeNull(); // other sites don't say how many guests
        plans[1].Leaving.SourceCalendarId.ShouldBe(calendar);
    }

    [Theory]
    [InlineData(3, 3, 240)]    // 11:00 → 15:00 the same day
    [InlineData(3, 4, null)]   // next guests arrive the day after
    [InlineData(3, null, null)]
    public void The_same_day_window_runs_from_checkout_to_check_in(int date, int? next, int? minutes) =>
        TurnoverMath.SameDayWindow(D.AddDays(date), next is null ? null : D.AddDays(next.Value), new TimeOnly(11, 0), new TimeOnly(15, 0)).ShouldBe(minutes);
}

public sealed class TurnoverRulesTests
{
    private static readonly DateOnly Day = new(2030, 5, 10);
    private static readonly DateTimeOffset Now = new(2030, 5, 10, 12, 0, 0, TimeSpan.Zero);

    private static Turnover New(Guid? cleaner = null) =>
        Turnover.Plan(Guid.NewGuid(), Guid.NewGuid(), Day, Guid.NewGuid(), null, cleaner, 40m, "EUR", Now.AddDays(-5));

    [Fact]
    public void A_cleaning_can_not_be_done_well_before_its_day()
    {
        var t = New();
        t.Complete("cleaner", null, Day.AddDays(-3), Now).Error!.Code.ShouldBe("turnover.too_early");
        t.Start(Day.AddDays(-1), Now).IsSuccess.ShouldBeTrue(); // a day early is fine: the listing's day may differ from UTC
        t.Status.ShouldBe(TurnoverStatus.Started);
        t.Complete("cleaner", "All good", Day, Now).IsSuccess.ShouldBeTrue();
        t.Status.ShouldBe(TurnoverStatus.Done);
        t.CompletedBy.ShouldBe("cleaner");
        t.Complete("host", null, Day, Now).Error!.Code.ShouldBe("turnover.closed");
    }

    [Fact]
    public void Cancelled_cleanings_come_back_when_a_stay_checks_out_that_day_again_but_done_ones_stay_done()
    {
        var t = New();
        t.Cancel(Now).ShouldBeTrue();
        t.Assign(Guid.NewGuid(), Now).Error!.Code.ShouldBe("turnover.closed");
        t.Refresh(null, Guid.NewGuid(), null, null, Now).ShouldBeTrue();
        t.Status.ShouldBe(TurnoverStatus.Scheduled);

        t.Complete("host", null, Day, Now);
        t.Cancel(Now).ShouldBeFalse();
        t.Status.ShouldBe(TurnoverStatus.Done);
    }

    [Fact]
    public void Reassigning_resets_the_notice_and_progress()
    {
        var first = Guid.NewGuid();
        var t = New(first);
        t.MarkCleanerNotified(Now);
        t.MarkReminderSent(Now);
        t.Start(Day, Now);

        t.Assign(Guid.NewGuid(), Now).IsSuccess.ShouldBeTrue();
        t.CleanerNotifiedAt.ShouldBeNull();
        t.ReminderSentAt.ShouldBeNull();
        t.Status.ShouldBe(TurnoverStatus.Scheduled);
        t.StartedAt.ShouldBeNull();
    }

    [Fact]
    public void Issues_need_a_description_and_pay_changes_only_touch_open_cleanings()
    {
        var t = New();
        t.ReportIssue("  ", Now).Error!.Code.ShouldBe("turnover.issue");
        t.ReportIssue("The kettle is broken", Now).IsSuccess.ShouldBeTrue();
        t.IssueNote.ShouldBe("The kettle is broken");

        t.UpdatePay(50m, Now);
        t.Pay.ShouldBe(50m);
        t.Complete("host", null, Day, Now);
        t.UpdatePay(60m, Now);
        t.Pay.ShouldBe(50m);
    }

    [Fact]
    public void Settings_and_cleaners_are_validated()
    {
        var s = CleaningSettings.For(Guid.NewGuid(), Now);
        s.Update(null, 10, null, null, Now).Error!.Code.ShouldBe("cleaning.duration");
        s.Update(null, 120, Enumerable.Range(0, 31).Select(i => $"Task {i}"), null, Now).Error!.Code.ShouldBe("cleaning.checklist");
        s.Update(null, 120, ["  Beds ", "", "Bathroom\nfloor"], 39.999m, Now).IsSuccess.ShouldBeTrue();
        s.ChecklistItems.ShouldBe(["Beds", "Bathroom floor"]);
        s.Pay.ShouldBe(40.00m);

        Cleaner.Create(Guid.NewGuid(), " ", null, null, "h", "c", Now).Error!.Code.ShouldBe("cleaner.name");
        Cleaner.Create(Guid.NewGuid(), "Maria", "not-an-email", null, "h", "c", Now).Error!.Code.ShouldBe("cleaner.email");
        Cleaner.Create(Guid.NewGuid(), " Maria ", " maria@example.com ", null, "h", "c", Now).Value.Name.ShouldBe("Maria");
    }
}
