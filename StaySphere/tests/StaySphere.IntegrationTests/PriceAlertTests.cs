using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>Price alerts: server-side re-quotes, notifications for real drops and freed-up dates, never twice for the same news.</summary>
[Collection(ApiCollection.Name)]
public sealed class PriceAlertTests(ApiFactory api)
{
    private static int _offset = 1900;

    private static (DateOnly, DateOnly) NextDates()
    {
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(Interlocked.Add(ref _offset, 10));
        return (start, start.AddDays(3));
    }

    private async Task<int> RunJobAsync(Guid alertId)
    {
        await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE engagement.PriceAlerts SET LastCheckedAt = {DateTimeOffset.UtcNow.AddHours(-2)} WHERE Id = {alertId}"));
        return await api.WithScopeAsync(sp => sp.GetRequiredService<IPriceAlertService>().CheckDueAsync(CancellationToken.None));
    }

    private static async Task<PriceAlertDto> AlertAsync(HttpClient guest, Guid id) =>
        (await (await guest.GetAsync("/api/v1/price-alerts")).ReadAsync<List<PriceAlertDto>>()).Single(a => a.Id == id);

    private static async Task<int> NotificationsAsync(HttpClient client, string type) =>
        (await (await client.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items.Count(n => n.Type == type);

    [Fact]
    public async Task A_real_price_drop_is_announced_once_with_a_link_back_to_the_stay()
    {
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id, 200m);
        var (guest, _) = await api.RegisterAsync();
        var (ci, co) = NextDates();

        var created = await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, ci, co, 2, null));
        created.StatusCode.ShouldBe(HttpStatusCode.OK);
        var alert = await created.ReadAsync<PriceAlertDto>();
        alert.Status.ShouldBe("Active");
        alert.Available.ShouldBeTrue();
        alert.BaselineTotal.ShouldBeGreaterThan(0);
        // Watching the same dates again is idempotent.
        (await (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, ci, co, 2, null))).ReadAsync<PriceAlertDto>())
            .Id.ShouldBe(alert.Id);

        // A tiny change is no news.
        var small = await host.PostJsonAsync($"/api/v1/properties/{propertyId}/seasonal-prices", new SeasonalPriceRequest(ci, co, 196m));
        small.IsSuccessStatusCode.ShouldBeTrue();
        (await RunJobAsync(alert.Id)).ShouldBe(0);

        // The host drops the nightly price by a quarter: the guest hears about it.
        (await host.DeleteAsync($"/api/v1/properties/{propertyId}/seasonal-prices/{(await small.ReadAsync<SeasonalPriceDto>()).Id}")).IsSuccessStatusCode.ShouldBeTrue();
        (await host.PostJsonAsync($"/api/v1/properties/{propertyId}/seasonal-prices", new SeasonalPriceRequest(ci, co, 150m))).IsSuccessStatusCode.ShouldBeTrue();
        (await RunJobAsync(alert.Id)).ShouldBe(1);
        var after = await AlertAsync(guest, alert.Id);
        after.CurrentTotal.ShouldBeLessThan(alert.BaselineTotal * 0.95m);
        after.LowestTotal.ShouldBe(after.CurrentTotal);

        // Same price on the next check: not announced again.
        (await RunJobAsync(alert.Id)).ShouldBe(0);
        var count = await HttpExtensions.EventuallyAsync(() => NotificationsAsync(guest, "price.dropped"), n => n >= 1);
        count.ShouldBe(1);
        var note = (await (await guest.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items
            .First(n => n.Type == "price.dropped");
        note.Link.ShouldBe($"/property/{propertyId}?checkIn={ci:yyyy-MM-dd}&checkOut={co:yyyy-MM-dd}&guests=2");
    }

    [Fact]
    public async Task Freed_up_dates_are_announced_and_a_target_price_is_respected()
    {
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id, 100m);
        var (guest, _) = await api.RegisterAsync();
        var (ci, co) = NextDates();

        (await host.PutAsJsonAsync($"/api/v1/properties/{propertyId}/blocked-dates", new BlockDatesRequest([ci.AddDays(1)], []))).IsSuccessStatusCode.ShouldBeTrue();
        var alert = await (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, ci, co, 2, null))).ReadAsync<PriceAlertDto>();
        alert.Available.ShouldBeFalse();
        (await RunJobAsync(alert.Id)).ShouldBe(0);

        (await host.PutAsJsonAsync($"/api/v1/properties/{propertyId}/blocked-dates", new BlockDatesRequest([], [ci.AddDays(1)]))).IsSuccessStatusCode.ShouldBeTrue();
        (await RunJobAsync(alert.Id)).ShouldBe(1);
        (await AlertAsync(guest, alert.Id)).Available.ShouldBeTrue();
        (await HttpExtensions.EventuallyAsync(() => NotificationsAsync(guest, "price.available"), n => n >= 1)).ShouldBe(1);

        // A target below today's total: only a fall under it (or a 5% drop) counts.
        var (ci2, co2) = NextDates();
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci2, co2, 2, null))).ReadAsync<QuoteDto>();
        (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, ci2, co2, 2, quote.Total + 1)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        var targeted = await (await guest.PostJsonAsync("/api/v1/price-alerts",
            new CreatePriceAlertRequest(propertyId, ci2, co2, 2, quote.Total - 1))).ReadAsync<PriceAlertDto>();
        targeted.TargetTotal.ShouldBe(quote.Total - 1);
    }

    [Fact]
    public async Task Alerts_are_private_limited_and_end_when_the_listing_goes_away()
    {
        var (_, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id);
        var (guest, _) = await api.RegisterAsync();
        var (stranger, _) = await api.RegisterAsync();
        var (ci, co) = NextDates();

        var alert = await (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, ci, co, 2, null))).ReadAsync<PriceAlertDto>();
        (await (await stranger.GetAsync("/api/v1/price-alerts")).ReadAsync<List<PriceAlertDto>>()).ShouldBeEmpty();
        (await stranger.DeleteAsync($"/api/v1/price-alerts/{alert.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(propertyId, co, ci, 2, null))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await guest.PostJsonAsync("/api/v1/price-alerts", new CreatePriceAlertRequest(Guid.NewGuid(), ci, co, 2, null))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await api.CreateClient().GetAsync("/api/v1/price-alerts")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Unpublished listing: the next check ends the alert instead of retrying forever.
        await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE catalog.Properties SET DeletedAt = {DateTimeOffset.UtcNow} WHERE Id = {propertyId}"));
        await RunJobAsync(alert.Id);
        (await AlertAsync(guest, alert.Id)).Status.ShouldBe("Ended");

        (await guest.DeleteAsync($"/api/v1/price-alerts/{alert.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await (await guest.GetAsync("/api/v1/price-alerts")).ReadAsync<List<PriceAlertDto>>()).ShouldBeEmpty();
    }
}
