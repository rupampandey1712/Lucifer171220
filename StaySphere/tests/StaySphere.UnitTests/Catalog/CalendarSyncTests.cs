using System.Net;
using StaySphere.Application.Catalog;
using StaySphere.Domain.Catalog;

namespace StaySphere.UnitTests.Catalog;

public sealed class ICalendarReaderTests
{
    private static string Cal(params string[] body) => "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Join("\r\n", body) + "\r\nEND:VCALENDAR\r\n";

    [Fact]
    public void Reads_all_day_and_timed_events_as_nights()
    {
        var parsed = ICalendarReader.Parse(Cal(
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:20270601", "DTEND;VALUE=DATE:20270604", "SUMMARY:Reserved", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART;TZID=Europe/Lisbon:20270710T150000", "DTEND;TZID=Europe/Lisbon:20270712T110000", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART:20270801T090000Z", "DTEND:20270801T170000Z", "END:VEVENT"));

        parsed.IsValid.ShouldBeTrue();
        parsed.Events.Select(e => (e.Start, e.End)).ShouldBe([
            (new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4)),
            (new DateOnly(2027, 7, 10), new DateOnly(2027, 7, 12)),
            (new DateOnly(2027, 8, 1), new DateOnly(2027, 8, 2)), // same-day timed event still blocks that night
        ]);
        parsed.Events[0].Summary.ShouldBe("Reserved");
    }

    [Fact]
    public void Handles_folded_lines_durations_missing_ends_and_skips_free_or_cancelled_events()
    {
        var parsed = ICalendarReader.Parse(Cal(
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:2027", " 0901", "DURATION:P1W", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:20271001", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:20271101", "DTEND;VALUE=DATE:20271105", "STATUS:CANCELLED", "END:VEVENT",
            "BEGIN:VEVENT", "DTSTART;VALUE=DATE:20271201", "DTEND;VALUE=DATE:20271205", "TRANSP:TRANSPARENT", "END:VEVENT",
            "BEGIN:VEVENT", "SUMMARY:no start", "END:VEVENT"));

        parsed.Events.Select(e => (e.Start, e.End)).ShouldBe([
            (new DateOnly(2027, 9, 1), new DateOnly(2027, 9, 8)),
            (new DateOnly(2027, 10, 1), new DateOnly(2027, 10, 2)),
        ]);
    }

    [Theory]
    [InlineData("<!doctype html><html><body>Sign in</body></html>")]
    [InlineData("")]
    public void Anything_that_isnt_a_calendar_is_invalid(string body) => ICalendarReader.Parse(body).IsValid.ShouldBeFalse();

    [Fact]
    public void An_empty_calendar_is_valid_and_frees_everything() => ICalendarReader.Parse(Cal()).ShouldSatisfyAllConditions(
        p => p.IsValid.ShouldBeTrue(), p => p.Events.ShouldBeEmpty());
}

public sealed class ICalendarWriterTests
{
    [Fact]
    public void Writes_a_feed_other_sites_and_our_reader_understand()
    {
        var title = "Sunny flat, rooftop views; ☀️ " + new string('x', 80);
        var text = ICalendarWriter.Write(title, [
            new("r1@staysphere", new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4), "Reserved (StaySphere)"),
            new("b1@staysphere", new DateOnly(2027, 6, 10), new DateOnly(2027, 6, 11), "Not available"),
        ], new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        text.ShouldStartWith("BEGIN:VCALENDAR\r\n");
        text.ShouldContain("DTSTART;VALUE=DATE:20270601\r\nDTEND;VALUE=DATE:20270604");
        text.ShouldContain(@"X-WR-CALNAME:Sunny flat\, rooftop views\; ");
        text.Split("\r\n").ShouldAllBe(l => System.Text.Encoding.UTF8.GetByteCount(l) <= 75);
        ICalendarReader.Parse(text).Events.Select(e => (e.Start, e.End)).ShouldBe([
            (new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 4)), (new DateOnly(2027, 6, 10), new DateOnly(2027, 6, 11))]);
    }

    [Fact]
    public void Groups_dates_into_ranges()
    {
        var d = new DateOnly(2027, 1, 1);
        ICalendarWriter.Ranges([d.AddDays(2), d, d.AddDays(1), d.AddDays(6), d.AddDays(1)])
            .ShouldBe([(d, d.AddDays(3)), (d.AddDays(6), d.AddDays(7))]);
        ICalendarWriter.Ranges([]).ShouldBeEmpty();
    }
}

public sealed class OutboundUrlPolicyTests
{
    [Theory]
    [InlineData("https://www.airbnb.com/calendar/ical/123.ics?s=abc", "https://www.airbnb.com/calendar/ical/123.ics?s=abc")]
    [InlineData("webcal://calendar.example.com/feed.ics", "https://calendar.example.com/feed.ics")]
    public void Accepts_public_https_and_webcal_addresses(string input, string expected) =>
        OutboundUrlPolicy.Validate(input).Url!.AbsoluteUri.ShouldBe(expected);

    [Theory]
    [InlineData("http://example.com/feed.ics")]
    [InlineData("https://example.com:8443/feed.ics")]
    [InlineData("https://user:pass@example.com/feed.ics")]
    [InlineData("https://127.0.0.1/feed.ics")]
    [InlineData("https://[::1]/feed.ics")]
    [InlineData("https://localhost/feed.ics")]
    [InlineData("https://intranet/feed.ics")]
    [InlineData("https://db.internal/feed.ics")]
    [InlineData("file:///etc/passwd")]
    [InlineData("")]
    public void Rejects_everything_else(string input) => OutboundUrlPolicy.Validate(input).Url.ShouldBeNull();

    [Theory]
    [InlineData("93.184.216.34", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("10.0.0.5", false)]
    [InlineData("172.20.1.1", false)]
    [InlineData("192.168.1.10", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    public void Only_public_addresses_may_be_dialled(string address, bool allowed) =>
        OutboundUrlPolicy.IsPublic(IPAddress.Parse(address)).ShouldBe(allowed);
}

public sealed class CalendarImportDomainTests
{
    private static readonly DateOnly D = new(2027, 5, 1);

    private static Property Listing() => Property.CreateDraft(Guid.NewGuid(), PropertyType.Apartment, RoomType.EntirePlace, DateTimeOffset.UtcNow);

    [Fact]
    public void Imported_nights_follow_the_feed_and_never_take_over_the_hosts_own_blocks()
    {
        var p = Listing();
        var calendar = Guid.NewGuid();
        p.BlockDates([D]);

        p.SyncImportedNights(calendar, new HashSet<DateOnly> { D, D.AddDays(1), D.AddDays(2) }).ShouldBe((2, 0));
        p.SyncImportedNights(calendar, new HashSet<DateOnly> { D.AddDays(2) }).ShouldBe((0, 1));
        p.BlockedDates.Select(b => (b.Date, b.SourceCalendarId)).ShouldBe([(D, null), (D.AddDays(2), calendar)], ignoreOrder: true);

        p.UnblockDates([D, D.AddDays(2)]); // the host can lift their own block, not the other site's booking
        p.BlockedDates.ShouldHaveSingleItem().SourceCalendarId.ShouldBe(calendar);
        p.ReleaseImportedNights(calendar).ShouldBe(1);
        p.BlockedDates.ShouldBeEmpty();
    }

    [Fact]
    public void Two_calendars_blocking_the_same_night_keep_it_blocked_until_neither_lists_it()
    {
        var p = Listing();
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        p.SyncImportedNights(a, new HashSet<DateOnly> { D });
        p.SyncImportedNights(b, new HashSet<DateOnly> { D }).ShouldBe((0, 0));
        p.ReleaseImportedNights(a);
        p.BlockedDates.ShouldBeEmpty(); // b picks it up again on its next sync
        p.SyncImportedNights(b, new HashSet<DateOnly> { D }).ShouldBe((1, 0));
    }

    [Fact]
    public void Failures_back_off_and_alert_the_host_once()
    {
        var now = DateTimeOffset.UtcNow;
        var c = CalendarImport.Create(Guid.NewGuid(), "Airbnb", "www.airbnb.com", "v1.x", now).Value;
        c.NextSyncAt.ShouldBe(DateTimeOffset.MinValue);

        c.Failed("timeout", now).ShouldBeFalse();
        c.NextSyncAt.ShouldBe(now + TimeSpan.FromHours(1));
        c.Failed("timeout", now).ShouldBeFalse();
        c.Failed("timeout", now).ShouldBeTrue();
        c.Failed("timeout", now).ShouldBeFalse();
        for (var i = 0; i < 10; i++) c.Failed("timeout", now);
        c.NextSyncAt.ShouldBe(now + CalendarImport.MaxBackoff);

        c.Synced(3, 9, "\"e1\"", null, now);
        (c.Status, c.ConsecutiveFailures, c.LastError, c.NextSyncAt).ShouldBe((CalendarSyncStatus.Ok, 0, (string?)null, now + CalendarImport.SyncInterval));
    }

    [Fact]
    public void Each_set_of_double_bookings_is_reported_once()
    {
        var c = CalendarImport.Create(Guid.NewGuid(), "Vrbo", "www.vrbo.com", "v1.x", DateTimeOffset.UtcNow).Value;
        c.ShouldReportConflicts("").ShouldBeFalse();
        c.ShouldReportConflicts("20270501-20270503").ShouldBeTrue();
        c.ShouldReportConflicts("20270501-20270503").ShouldBeFalse();
        c.ShouldReportConflicts("").ShouldBeFalse();
        c.ShouldReportConflicts("20270501-20270503").ShouldBeTrue("it came back after being resolved");
    }

    [Fact]
    public void Names_are_required() =>
        CalendarImport.Create(Guid.NewGuid(), "  ", "x.com", "v1.x", DateTimeOffset.UtcNow).IsFailure.ShouldBeTrue();
}
