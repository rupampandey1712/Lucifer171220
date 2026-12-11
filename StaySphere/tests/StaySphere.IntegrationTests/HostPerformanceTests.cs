using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Hosting;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class HostPerformanceTests(ApiFactory api)
{
    private Task<(int Views, int PriceChecks)> CountersAsync(Guid propertyId) =>
        api.WithScopeAsync(async sp =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var row = await sp.GetRequiredService<AppDbContext>().ListingDailyStats.AsNoTracking()
                .FirstOrDefaultAsync(s => s.PropertyId == propertyId && s.Date == today);
            return (row?.Views ?? 0, row?.PriceChecks ?? 0);
        });

    private static Task<HttpResponseMessage> QuoteAsync(HttpClient client, Guid propertyId, int daysAhead = 40) =>
        client.PostJsonAsync($"/api/v1/properties/{propertyId}/quote",
            new QuoteRequest(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(daysAhead), DateOnly.FromDateTime(DateTime.UtcNow).AddDays(daysAhead + 2), 2, null));

    [Fact]
    public async Task Views_and_price_checks_count_each_visitor_once_a_day_and_never_the_host()
    {
        var (hostClient, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (first, _) = await api.RegisterAsync();
        var (second, _) = await api.RegisterAsync();

        foreach (var client in new[] { first, first, second, hostClient })
            (await client.PostAsync($"/api/v1/properties/{propertyId}/view", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await QuoteAsync(first, propertyId)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await QuoteAsync(first, propertyId, 50)).StatusCode.ShouldBe(HttpStatusCode.OK); // other dates, same visitor and day
        (await QuoteAsync(hostClient, propertyId)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await CountersAsync(propertyId)).ShouldBe((2, 1));

        // Unknown and unpublished listings aren't counted.
        (await first.PostAsync($"/api/v1/properties/{Guid.NewGuid()}/view", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var draft = await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var p = StaySphere.Domain.Catalog.Property.CreateDraft(host.User.Id, StaySphere.Domain.Catalog.PropertyType.House,
                StaySphere.Domain.Catalog.RoomType.EntirePlace, DateTimeOffset.UtcNow);
            db.Properties.Add(p);
            await db.SaveChangesAsync();
            return p.Id;
        });
        (await first.PostAsync($"/api/v1/properties/{draft}/view", null)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Performance_reports_the_funnel_bookings_responsiveness_market_and_tips()
    {
        var city = $"Perfville {Guid.NewGuid():N}"[..20];
        var (hostClient, host) = await api.RegisterHostAsync();
        var listing = await api.CreatePublishedPropertyAsync(host.User.Id, price: 100m, city: city);
        var loner = await api.CreatePublishedPropertyAsync(host.User.Id, price: 100m, city: city + "x"); // no similar listings
        for (var i = 0; i < 3; i++)
        {
            var (_, other) = await api.RegisterHostAsync();
            await api.CreatePublishedPropertyAsync(other.User.Id, price: 150m, city: city);
        }

        var (guest, _) = await api.RegisterAsync();
        (await guest.PostAsync($"/api/v1/properties/{listing}/view", null)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var quote = await (await QuoteAsync(guest, listing, daysAhead: 5)).ReadAsync<QuoteDto>();
        var reservation = await (await guest.PostJsonAsync("/api/v1/reservations",
            new CreateReservationRequest(listing, quote.CheckIn, quote.CheckOut, 2, quote.QuoteToken, null), Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        (await (await guest.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .ReadAsync<PaymentDto>()).ReservationStatus.ShouldBe("Confirmed");

        var conversation = await (await guest.PostJsonAsync("/api/v1/conversations", new StartConversationRequest(listing, null, "Is there a lift?")))
            .ReadAsync<ConversationDto>();
        (await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages", new { body = "Yes, to every floor." }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var response = await hostClient.GetAsync("/api/v1/host/performance?days=30");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var report = await response.ReadAsync<HostPerformanceDto>();

        report.Days.ShouldBe(30);
        report.To.ShouldBe(DateOnly.FromDateTime(DateTime.UtcNow));
        report.From.ShouldBe(report.To.AddDays(-29));
        report.Currency.ShouldBe("USD");
        report.Current.Bookings.ShouldBe(1);
        report.Current.Views.ShouldBe(1);
        report.Current.PriceChecks.ShouldBe(1);
        report.Current.Conversion.ShouldBe(1);
        report.Current.AverageLeadDays.ShouldBe(5);
        report.Current.AverageStayNights.ShouldBe(2);
        report.Previous.Bookings.ShouldBe(0);
        report.NightsBookedNext30Days.ShouldBe(2);
        report.RevenueNext30Days.ShouldBeGreaterThan(0);
        report.BucketDays.ShouldBe(1);
        report.Series.Count.ShouldBe(30);
        report.Series.Sum(p => p.Views).ShouldBe(1);

        report.Responsiveness.Inquiries.ShouldBe(1);
        report.Responsiveness.ResponseRate.ShouldBe(1);
        report.Responsiveness.MedianResponseMinutes.ShouldNotBeNull();

        var row = report.Listings.Single(l => l.PropertyId == listing);
        row.Bookings.ShouldBe(1);
        row.Market.ShouldNotBeNull();
        row.Market!.Comparables.ShouldBe(3);
        report.Listings.Single(l => l.PropertyId == loner).Market.ShouldBeNull();
        report.Tips.ShouldContain(t => t.Code == "low_visibility" && t.PropertyId == loner);
        report.Tips.ShouldContain(t => t.Code == "empty_calendar");

        // The year view uses weekly points; one listing can be selected.
        var year = await (await hostClient.GetAsync("/api/v1/host/performance?days=365")).ReadAsync<HostPerformanceDto>();
        year.BucketDays.ShouldBe(7);
        year.Series.Count.ShouldBe(53);
        var single = await (await hostClient.GetAsync($"/api/v1/host/performance?days=90&propertyId={loner}")).ReadAsync<HostPerformanceDto>();
        single.Listings.Select(l => l.PropertyId).ShouldBe([loner]);
        single.Current.Bookings.ShouldBe(0);
    }

    [Fact]
    public async Task Performance_validates_the_period_and_ownership()
    {
        var (hostClient, _) = await api.RegisterHostAsync();
        var (_, otherHost) = await api.RegisterHostAsync();
        var theirs = await api.CreatePublishedPropertyAsync(otherHost.User.Id);
        var (guest, _) = await api.RegisterAsync();

        (await hostClient.GetAsync("/api/v1/host/performance?days=7")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await hostClient.GetAsync($"/api/v1/host/performance?propertyId={theirs}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await guest.GetAsync("/api/v1/host/performance")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // A host without listings gets an empty, well-formed report.
        var empty = await (await hostClient.GetAsync("/api/v1/host/performance")).ReadAsync<HostPerformanceDto>();
        empty.Listings.ShouldBeEmpty();
        empty.Current.Occupancy.ShouldBe(0);
        empty.Tips.ShouldBeEmpty();
    }
}
