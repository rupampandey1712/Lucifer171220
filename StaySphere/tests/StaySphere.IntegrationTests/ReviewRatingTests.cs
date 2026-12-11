using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Booking;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Reviews;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>A listing's rating follows its reviews, however many arrive at once.</summary>
[Collection(ApiCollection.Name)]
public sealed class ReviewRatingTests(ApiFactory api)
{
    private static int _offset = 5200;

    /// <summary>A guest with a completed (checked-out) stay at the listing, ready to review it.</summary>
    private async Task<(HttpClient Guest, Guid ReservationId)> FinishedStayAsync(Guid propertyId)
    {
        var (guest, _) = await api.RegisterAsync();
        var ci = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(Interlocked.Add(ref _offset, 10));
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, ci.AddDays(2), 1, null))).ReadAsync<QuoteDto>();
        var hold = await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, ci.AddDays(2), 1, quote.QuoteToken, null),
            Guid.NewGuid().ToString());
        hold.StatusCode.ShouldBe(HttpStatusCode.Created);
        var held = await hold.ReadAsync<ReservationDto>();
        (await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        var checkout = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE booking.Reservations SET CheckIn = {checkout.AddDays(-2)}, CheckOut = {checkout} WHERE Id = {held.Id}"));
        return (guest, held.Id);
    }

    [Fact]
    public async Task Reviews_arriving_together_all_succeed_and_the_rating_counts_every_one()
    {
        var (_, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var stays = new List<(HttpClient Guest, Guid ReservationId)>();
        for (var i = 0; i < 12; i++) stays.Add(await FinishedStayAsync(propertyId));
        await api.WithScopeAsync(sp => sp.GetRequiredService<IBookingMaintenance>().CompleteFinishedStaysAsync(CancellationToken.None));

        // Each review recalculates the listing's rating in the request and again in the outbox handler. Run them all at
        // once: before the fix, those recalculations collided on the listing's rowversion and failed guests' requests.
        var ratings = Enumerable.Range(0, stays.Count).Select(i => i % 2 == 0 ? 5 : 4).ToList();
        var responses = await Task.WhenAll(stays.Select((s, i) => s.Guest.PostJsonAsync("/api/v1/reviews",
            new CreateReviewRequest(s.ReservationId, ratings[i], 5, 5, 5, 5, 5, 5, "Lovely stay, spotless and quiet."))));
        responses.Select(r => r.StatusCode).ShouldAllBe(c => c == HttpStatusCode.OK);

        // Every review is in the stored rating (read from the database: the API's listing cache isn't what's under test).
        var stored = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Properties.AsNoTracking()
            .Where(p => p.Id == propertyId).Select(p => new { p.ReviewCount, p.RatingAverage }).SingleAsync());
        stored.ReviewCount.ShouldBe(12);
        stored.RatingAverage.ShouldBe(4.5);
    }
}
