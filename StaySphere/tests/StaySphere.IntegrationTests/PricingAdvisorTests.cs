using System.Net;
using Microsoft.AspNetCore.Hosting;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class PricingAdvisorTests(ApiFactory api)
{
    private static int _offset = 4100;

    private async Task<(HttpClient Host, Guid ListingId, string City)> MarketAsync(decimal ownPrice, params decimal[] compPrices)
    {
        var city = $"Pricetown{Guid.NewGuid():N}"[..17];
        var (host, auth) = await api.RegisterHostAsync();
        var id = await api.CreatePublishedPropertyAsync(auth.User.Id, price: ownPrice, city: city);
        var (_, other) = await api.RegisterHostAsync();
        foreach (var price in compPrices) await api.CreatePublishedPropertyAsync(other.User.Id, price: price, city: city);
        return (host, id, city);
    }

    private static string Url(Guid id) => $"/api/v1/host/properties/{id}/pricing-suggestion";

    [Fact]
    public async Task Hosts_get_an_explained_suggestion_based_on_similar_places_nearby()
    {
        var (host, id, _) = await MarketAsync(100m, 125, 120, 130, 120, 125);

        var s = await (await host.GetAsync(Url(id))).ReadAsync<PricingSuggestionDto>();

        s.CurrentBasePrice.ShouldBe(100m);
        s.ComparableCount.ShouldBe(5);
        s.Currency.ShouldBe("EUR");
        s.Factors[0].Label.ShouldBe("Similar places nearby");
        s.Factors[0].Explanation.ShouldContain("median of EUR 125");
        s.Factors.ShouldContain(f => f.Label == "Reviews" && f.ImpactPercent == -5, "a new listing without reviews");
        s.SuggestedBasePrice.ShouldBe(Math.Round(125m * 0.95m), "the median, minus 5% for a listing without reviews");
        s.Factors.ShouldContain(f => f.Label == "Area bookings" && f.ImpactPercent == 0, "no bookings nearby is missing data, not low demand");
        s.Calendar.Count.ShouldBe(60);
        s.Calendar.ShouldAllBe(d => d.Booked || d.Suggested > 0);
    }

    [Fact]
    public async Task Booked_nights_show_on_the_calendar()
    {
        var (host, id, _) = await MarketAsync(100m, 100, 100, 100);
        var (guest, _) = await api.RegisterAsync();
        var ci = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(Interlocked.Add(ref _offset, 0) % 40 + 10);
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{id}/quote", new QuoteRequest(ci, ci.AddDays(2), 1, null))).ReadAsync<QuoteDto>();
        var held = await (await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(id, ci, ci.AddDays(2), 1, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString());

        var s = await (await host.GetAsync(Url(id))).ReadAsync<PricingSuggestionDto>();

        s.Calendar.Where(d => d.Booked).Select(d => d.Date).ShouldBe([ci, ci.AddDays(1)]);
    }

    [Fact]
    public async Task Applying_updates_the_listing_price_through_the_normal_rules()
    {
        var (host, id, _) = await MarketAsync(100m, 130, 130, 130, 130, 130);

        var after = await (await host.PostJsonAsync($"{Url(id)}/apply", new ApplyPricingRequest(123m, 10m))).ReadAsync<PricingSuggestionDto>();

        (after.CurrentBasePrice, after.CurrentWeekendAdjustmentPercent).ShouldBe((123m, 10m));
        var listing = await (await api.CreateClient().GetAsync($"/api/v1/properties/{id}")).ReadAsync<PropertyDetailDto>();
        (listing.BasePrice, listing.WeekendAdjustmentPercent).ShouldBe((123m, 10m));
        listing.CleaningFee.ShouldBe(30m, "everything else is kept");
        (await host.PostJsonAsync($"{Url(id)}/apply", new ApplyPricingRequest(0m, 10m))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await host.PostJsonAsync($"{Url(id)}/apply", new ApplyPricingRequest(100m, 500m))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_the_listings_host_can_see_or_apply_suggestions()
    {
        var (_, id, _) = await MarketAsync(100m, 100, 100, 100);
        var (otherHost, _) = await api.RegisterHostAsync();
        var (guest, _) = await api.RegisterAsync();

        (await otherHost.GetAsync(Url(id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await otherHost.PostJsonAsync($"{Url(id)}/apply", new ApplyPricingRequest(500m, 0m))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await guest.GetAsync(Url(id))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task The_feature_flag_turns_it_off()
    {
        var (host, id, _) = await MarketAsync(100m, 100, 100, 100);
        using var off = api.WithWebHostBuilder(b => b.UseSetting("FeatureManagement:DynamicPricing", "false"));
        var client = off.CreateClient();
        client.DefaultRequestHeaders.Authorization = host.DefaultRequestHeaders.Authorization;
        (await client.GetAsync(Url(id))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
