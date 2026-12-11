using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>Digital check-in: encrypted codes, revealed to the right guest at the right time, audited.</summary>
[Collection(ApiCollection.Name)]
public sealed class ArrivalGuideTests(ApiFactory api)
{
    private static readonly ArrivalGuideRequest Guide = new("Tram 28 to Graça, then 3 minutes uphill.", "Keypad on the blue door.",
        "Free street parking after 19:00.", "Alfama-Guest", "sunny-tiles-42", "4815#");

    private async Task<(HttpClient Host, Guid PropertyId)> ListingWithGuideAsync()
    {
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id);
        (await host.PutAsJsonAsync($"/api/v1/host/properties/{propertyId}/arrival-guide", Guide)).StatusCode.ShouldBe(HttpStatusCode.OK);
        return (host, propertyId);
    }

    private static async Task<ReservationDto> BookAsync(HttpClient guest, Guid propertyId, int daysAhead)
    {
        var ci = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(daysAhead);
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, ci.AddDays(2), 2, null))).ReadAsync<QuoteDto>();
        var held = await (await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, ci.AddDays(2), 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        (await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return held;
    }

    private static async Task<ArrivalGuideDto> GuideAsync(HttpClient guest, Guid reservationId)
    {
        var response = await guest.GetAsync($"/api/v1/reservations/{reservationId}/arrival-guide");
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.ShouldBeTrue();
        return await response.ReadAsync<ArrivalGuideDto>();
    }

    [Fact]
    public async Task Codes_are_stored_encrypted_and_the_host_can_edit_them()
    {
        var (host, propertyId) = await ListingWithGuideAsync();
        var stored = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().ArrivalGuides.AsNoTracking().SingleAsync(g => g.PropertyId == propertyId));
        stored.DoorCodeCipher.ShouldNotBeNull();
        stored.DoorCodeCipher.ShouldNotContain("4815");
        stored.WifiPasswordCipher!.ShouldNotContain("sunny");
        api.Services.GetRequiredService<ISecretProtector>().Unprotect(stored.DoorCodeCipher!).ShouldBe("4815#");

        // Null keeps the codes, "" clears one.
        (await host.PutAsJsonAsync($"/api/v1/host/properties/{propertyId}/arrival-guide", Guide with { DoorCode = null, WifiPassword = "" }))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var edited = await (await host.GetAsync($"/api/v1/host/properties/{propertyId}/arrival-guide")).ReadAsync<HostArrivalGuideDto>();
        edited.DoorCode.ShouldBe("4815#");
        edited.WifiPassword.ShouldBeNull();

        var (otherHost, _) = await api.RegisterHostAsync();
        (await otherHost.GetAsync($"/api/v1/host/properties/{propertyId}/arrival-guide")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await otherHost.PutAsJsonAsync($"/api/v1/host/properties/{propertyId}/arrival-guide", Guide)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_guest_sees_the_guide_a_week_ahead_and_the_door_code_from_the_day_before()
    {
        var (_, propertyId) = await ListingWithGuideAsync();
        var (guest, _) = await api.RegisterAsync();

        var far = await BookAsync(guest, propertyId, 30);
        var early = await GuideAsync(guest, far.Id);
        early.HostHasGuide.ShouldBeTrue();
        early.GuideVisible.ShouldBeFalse();
        early.AddressLine.ShouldBeEmpty(); // not even the street address yet
        early.Directions.ShouldBeNull();
        early.DoorCode.ShouldBeNull();
        early.SecretsAvailableFrom.ShouldBe(far.CheckIn.AddDays(-1));

        var soon = await BookAsync(guest, propertyId, 5);
        var week = await GuideAsync(guest, soon.Id);
        week.GuideVisible.ShouldBeTrue();
        week.Directions.ShouldBe(Guide.Directions);
        week.WifiName.ShouldBe("Alfama-Guest");
        week.AddressLine.ShouldNotBeEmpty();
        week.SecretsVisible.ShouldBeFalse();
        week.DoorCode.ShouldBeNull();
        week.WifiPassword.ShouldBeNull();

        var tomorrow = await BookAsync(guest, propertyId, 1);
        var arrival = await GuideAsync(guest, tomorrow.Id);
        arrival.DoorCode.ShouldBe("4815#");
        arrival.WifiPassword.ShouldBe("sunny-tiles-42");
        (await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().AuditLogs
            .CountAsync(a => a.Action == "arrival.code_viewed" && a.EntityId == tomorrow.Id.ToString()))).ShouldBe(1);
    }

    [Fact]
    public async Task Nobody_else_sees_the_code_and_unpaid_or_cancelled_stays_get_nothing()
    {
        var (host, propertyId) = await ListingWithGuideAsync();
        var (guest, _) = await api.RegisterAsync();
        var (stranger, _) = await api.RegisterAsync();
        var booked = await BookAsync(guest, propertyId, 1);

        (await stranger.GetAsync($"/api/v1/reservations/{booked.Id}/arrival-guide")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await host.GetAsync($"/api/v1/reservations/{booked.Id}/arrival-guide")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        (await guest.PostJsonAsync($"/api/v1/reservations/{booked.Id}/cancel", new CancelReservationRequest("changed plans"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.GetAsync($"/api/v1/reservations/{booked.Id}/arrival-guide")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Guests_arriving_tomorrow_are_told_once_that_their_guide_is_ready()
    {
        var (_, propertyId) = await ListingWithGuideAsync();
        var (guest, _) = await api.RegisterAsync();
        var booked = await BookAsync(guest, propertyId, 1);

        (await api.WithScopeAsync(sp => sp.GetRequiredService<IArrivalGuideService>().SendArrivalNoticesAsync(CancellationToken.None))).ShouldBeGreaterThanOrEqualTo(1);
        await api.WithScopeAsync(sp => sp.GetRequiredService<IArrivalGuideService>().SendArrivalNoticesAsync(CancellationToken.None));

        var notes = (await (await guest.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items
            .Where(n => n.Type == ArrivalGuideService.NoticeType).ToList();
        notes.ShouldHaveSingleItem().Link.ShouldBe($"/trips/{booked.Id}#arrival");
    }
}
