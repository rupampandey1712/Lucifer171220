using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Contracts;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>iCal sync with other booking sites: imported bookings block dates here, our feed tells them about ours.</summary>
[Collection(ApiCollection.Name)]
public sealed class CalendarSyncTests(ApiFactory api)
{
    /// <summary>Stands in for the other sites: a feed body (or failure) per URL.</summary>
    private sealed class FakeFeeds : ICalendarFetcher
    {
        public ConcurrentDictionary<string, CalendarFetchResult> Responses { get; } = new();
        public Task<CalendarFetchResult> FetchAsync(Uri url, string? etag, DateTimeOffset? lastModified, CancellationToken ct) =>
            Task.FromResult(Responses.TryGetValue(url.AbsoluteUri, out var r) ? r : CalendarFetchResult.Fail("The calendar site couldn't be reached."));
        public void Serve(string url, params (DateOnly Start, DateOnly End)[] stays) => Responses[url] = new(true, false,
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\n" + string.Concat(stays.Select(s => $"BEGIN:VEVENT\r\nDTSTART;VALUE=DATE:{s.Start:yyyyMMdd}\r\nDTEND;VALUE=DATE:{s.End:yyyyMMdd}\r\nSUMMARY:Reserved\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n",
            null, null, null);
    }

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.UtcNow);

    private async Task<(WebApplicationFactory<Program> App, FakeFeeds Feeds, HttpClient Host, Guid HostId, Guid PropertyId)> SetupAsync()
    {
        var feeds = new FakeFeeds();
        var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ICalendarFetcher>(feeds)));
        var (main, auth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(auth.User.Id);
        var host = app.CreateClient();
        host.DefaultRequestHeaders.Authorization = main.DefaultRequestHeaders.Authorization;
        return (app, feeds, host, auth.User.Id, propertyId);
    }

    private static string Base(Guid propertyId) => $"/api/v1/host/properties/{propertyId}/calendar-sync";

    private static async Task<CalendarSyncDto> AddAsync(HttpClient host, Guid propertyId, string name, string url)
    {
        var response = await host.PostJsonAsync($"{Base(propertyId)}/imports", new AddCalendarImportRequest(name, url));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.ReadAsync<CalendarSyncDto>();
    }

    private static async Task<List<DateOnly>> UnavailableAsync(HttpClient client, Guid propertyId) =>
        (await (await client.GetAsync($"/api/v1/properties/{propertyId}/availability?from={Today:yyyy-MM-dd}&to={Today.AddDays(400):yyyy-MM-dd}"))
            .ReadAsync<AvailabilityDto>()).UnavailableDates.ToList();

    /// <summary>Runs the background job as if the import were due (the job only fetches every 30 minutes).</summary>
    private static async Task RunJobAsync(WebApplicationFactory<Program> app, Guid propertyId)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE catalog.CalendarImports SET LastAttemptAt = {DateTimeOffset.UtcNow.AddDays(-1)} WHERE PropertyId = {propertyId}");
        await scope.ServiceProvider.GetRequiredService<ICalendarSyncService>().SyncDueAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Bookings_on_another_site_block_dates_here_and_free_them_when_cancelled_there()
    {
        var (app, feeds, host, _, propertyId) = await SetupAsync();
        using var _ = app;
        const string url = "https://www.airbnb.com/calendar/ical/1.ics?s=secret";
        feeds.Serve(url, (Today.AddDays(40), Today.AddDays(43)), (Today.AddDays(-5), Today.AddDays(2)));

        var sync = await AddAsync(host, propertyId, "Airbnb", url);
        var import = sync.Imports.ShouldHaveSingleItem();
        (import.Status, import.Host, import.EventCount, import.BlockedNights).ShouldBe(("Ok", "www.airbnb.com", 2, 5));
        sync.ExportUrl.ShouldStartWith("http://localhost:5173/api/v1/calendar/");
        (await host.GetStringAsync(Base(propertyId))).ShouldNotContain("secret", Case.Sensitive, "the feed URL is never sent back");

        var guest = api.CreateClient();
        (await UnavailableAsync(guest, propertyId)).ShouldBe([Today, Today.AddDays(1), Today.AddDays(40), Today.AddDays(41), Today.AddDays(42)]);
        var (booker, _) = await api.RegisterAsync();
        var quote = await (await booker.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(Today.AddDays(41), Today.AddDays(44), 2, null))).ReadAsync<QuoteDto>();
        quote.Available.ShouldBeFalse();
        (await booker.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, Today.AddDays(41), Today.AddDays(44), 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).IsSuccessStatusCode.ShouldBeFalse();

        // The host can't lift the other site's booking by hand...
        (await host.PutAsJsonAsync($"/api/v1/properties/{propertyId}/blocked-dates", new BlockDatesRequest([], [Today.AddDays(41)]))).EnsureSuccessStatusCode();
        (await UnavailableAsync(guest, propertyId)).ShouldContain(Today.AddDays(41));

        // ...but when it's cancelled there, the next sync frees the nights.
        feeds.Serve(url, (Today.AddDays(-5), Today.AddDays(2)));
        await RunJobAsync(app, propertyId);
        (await UnavailableAsync(guest, propertyId)).ShouldBe([Today, Today.AddDays(1)]);

        // Removing the calendar releases everything it blocked.
        (await host.DeleteAsync($"{Base(propertyId)}/imports/{import.Id}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await UnavailableAsync(guest, propertyId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_broken_feed_never_frees_dates_and_the_host_is_told_once()
    {
        var (app, feeds, host, hostId, propertyId) = await SetupAsync();
        using var _ = app;
        const string url = "https://admin.booking.com/hotel/ical/2.ics";
        feeds.Serve(url, (Today.AddDays(10), Today.AddDays(12)));
        await AddAsync(host, propertyId, "Booking.com", url);

        feeds.Responses[url] = new(true, false, "<html>Please sign in</html>", null, null, null); // 200, but not a calendar
        await RunJobAsync(app, propertyId);
        feeds.Responses[url] = CalendarFetchResult.Fail("The calendar site returned an error (HTTP 500).");
        await RunJobAsync(app, propertyId);
        await RunJobAsync(app, propertyId);
        await RunJobAsync(app, propertyId);

        (await UnavailableAsync(api.CreateClient(), propertyId)).ShouldBe([Today.AddDays(10), Today.AddDays(11)]);
        var import = (await (await host.GetAsync(Base(propertyId))).ReadAsync<CalendarSyncDto>()).Imports.Single();
        (import.Status, import.LastError).ShouldBe(("Failing", "The calendar site returned an error (HTTP 500)."));
        (await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Notifications
            .CountAsync(n => n.UserId == hostId && n.Type == CalendarSyncService.FailingNotice))).ShouldBe(1);

        (await host.PostJsonAsync($"{Base(propertyId)}/imports/{import.Id}/sync", new { })).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }

    [Fact]
    public async Task A_booking_elsewhere_that_overlaps_one_here_is_flagged_as_a_possible_double_booking()
    {
        var (app, feeds, host, hostId, propertyId) = await SetupAsync();
        using var _ = app;
        var (guest, _) = await api.RegisterAsync();
        var ci = Today.AddDays(60);
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, ci.AddDays(3), 2, null))).ReadAsync<QuoteDto>();
        var held = await (await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, ci.AddDays(3), 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        (await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        const string url = "https://www.vrbo.com/icalendar/3.ics";
        feeds.Serve(url, (ci.AddDays(2), ci.AddDays(5)));
        var sync = await AddAsync(host, propertyId, "Vrbo", url);
        sync.Imports.Single().Conflicts.ShouldBe([new CalendarRangeDto(ci.AddDays(2), ci.AddDays(3))]);
        await RunJobAsync(app, propertyId);

        var notices = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Notifications
            .Where(n => n.UserId == hostId && n.Type == CalendarSyncService.ConflictNotice).ToListAsync());
        notices.ShouldHaveSingleItem().Body.ShouldContain("Vrbo");
    }

    [Fact]
    public async Task Our_feed_lists_bookings_and_the_hosts_blocks_without_guest_details_and_rotating_it_cuts_off_the_old_url()
    {
        var (app, feeds, host, _, propertyId) = await SetupAsync();
        using var _ = app;
        var (guest, guestAuth) = await api.RegisterAsync("Gina Guestly");
        var ci = Today.AddDays(30);
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, ci.AddDays(2), 2, null))).ReadAsync<QuoteDto>();
        var held = await (await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, ci.AddDays(2), 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString());
        (await host.PutAsJsonAsync($"/api/v1/properties/{propertyId}/blocked-dates", new BlockDatesRequest([Today.AddDays(50), Today.AddDays(51)], []))).EnsureSuccessStatusCode();
        feeds.Serve("https://calendar.example.com/x.ics", (Today.AddDays(90), Today.AddDays(92)));
        var sync = await AddAsync(host, propertyId, "Personal", "https://calendar.example.com/x.ics");

        var path = new Uri(sync.ExportUrl).PathAndQuery;
        var anonymous = api.CreateClient();
        var response = await anonymous.GetAsync(path);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.ShouldBe("text/calendar");
        var feed = await response.Content.ReadAsStringAsync();
        feed.ShouldContain($"DTSTART;VALUE=DATE:{ci:yyyyMMdd}\r\nDTEND;VALUE=DATE:{ci.AddDays(2):yyyyMMdd}");
        feed.ShouldContain($"DTSTART;VALUE=DATE:{Today.AddDays(50):yyyyMMdd}\r\nDTEND;VALUE=DATE:{Today.AddDays(52):yyyyMMdd}");
        feed.ShouldNotContain(Today.AddDays(90).ToString("yyyyMMdd"), Case.Sensitive, "imported bookings aren't echoed back");
        feed.ShouldNotContain("Gina");
        feed.ShouldNotContain(guestAuth.User.Email);
        ICalendarReader.Parse(feed).Events.Count.ShouldBe(2);

        var rotated = await (await host.PostJsonAsync($"{Base(propertyId)}/export/rotate", new { })).ReadAsync<CalendarSyncDto>();
        rotated.ExportUrl.ShouldNotBe(sync.ExportUrl);
        (await anonymous.GetAsync(path)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await anonymous.GetAsync(new Uri(rotated.ExportUrl).PathAndQuery)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync("/api/v1/calendar/not-a-token.ics")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Only_safe_addresses_and_the_listings_own_host_are_accepted()
    {
        var (app, feeds, host, _, propertyId) = await SetupAsync();
        using var _ = app;
        foreach (var bad in new[] { "http://example.com/a.ics", "https://localhost/a.ics", "https://10.0.0.8/a.ics", "https://metadata.internal/a.ics" })
            (await host.PostJsonAsync($"{Base(propertyId)}/imports", new AddCalendarImportRequest("Bad", bad))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity, bad);

        for (var i = 0; i < 5; i++)
        {
            feeds.Serve($"https://cal{i}.example.com/a.ics");
            await AddAsync(host, propertyId, $"Calendar {i}", $"https://cal{i}.example.com/a.ics");
        }
        (await host.PostJsonAsync($"{Base(propertyId)}/imports", new AddCalendarImportRequest("Sixth", "https://cal6.example.com/a.ics")))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);

        var (otherHost, _) = await api.RegisterHostAsync();
        (await otherHost.GetAsync(Base(propertyId))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await otherHost.PostJsonAsync($"{Base(propertyId)}/imports", new AddCalendarImportRequest("Mine", "https://x.example.com/a.ics")))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }
}

/// <summary>The real fetcher refuses to connect anywhere private, whatever the URL (or a redirect) says.</summary>
public sealed class HttpCalendarFetcherTests
{
    private static StaySphere.Infrastructure.External.HttpCalendarFetcher Fetcher()
    {
        var http = new HttpClient(StaySphere.Infrastructure.External.HttpCalendarFetcher.CreateHandler());
        StaySphere.Infrastructure.External.HttpCalendarFetcher.Configure(http);
        return new(http, Microsoft.Extensions.Logging.Abstractions.NullLogger<StaySphere.Infrastructure.External.HttpCalendarFetcher>.Instance);
    }

    [Theory]
    [InlineData("https://127.0.0.1/feed.ics", "private network")]
    [InlineData("https://[::1]/feed.ics", "private network")]
    [InlineData("https://169.254.169.254/latest/meta-data", "private network")]
    [InlineData("https://127.0.0.1:8443/feed.ics", "standard port")]
    public async Task Private_addresses_are_refused_at_connect_time(string url, string reason)
    {
        var result = await Fetcher().FetchAsync(new Uri(url), null, null, CancellationToken.None);
        result.Success.ShouldBeFalse();
        result.Error!.ShouldContain(reason);
    }
}
