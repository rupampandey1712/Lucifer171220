using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Catalog;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Platform;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>The listing writer drafts from the listing's real facts, never saves on its own, and is capped per host per day.</summary>
[Collection(ApiCollection.Name)]
public sealed class ListingWriterTests(ApiFactory api)
{
    private static string Url(Guid id) => $"/api/v1/host/properties/{id}/listing-writer";

    [Fact]
    public async Task A_host_gets_a_draft_built_from_the_listing_without_changing_it()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(auth.User.Id, city: "Porto");

        var response = await host.PostJsonAsync(Url(propertyId), new ListingWriterRequest("Rooftop terrace; call me on +351 912 345 678", "Professional"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var draft = await response.ReadAsync<ListingDraftDto>();

        draft.Engine.ShouldBe("Rules");
        draft.Title.ShouldContain("Porto");
        draft.Description.ShouldContain("Rooftop terrace");
        draft.Description.ShouldNotContain("912");
        draft.Warnings.ShouldContain(w => w.Contains("contact details"));
        draft.RemainingToday.ShouldBe(ListingWriterService.DailyLimit - 1);

        var stored = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Properties.AsNoTracking().SingleAsync(p => p.Id == propertyId));
        stored.Title.ShouldBe("Integration test flat in Porto");
    }

    [Fact]
    public async Task Only_the_listings_host_can_use_it_and_bad_input_is_rejected()
    {
        var (_, auth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(auth.User.Id);
        var (other, _) = await api.RegisterHostAsync();
        var (guest, _) = await api.RegisterAsync();

        (await other.PostJsonAsync(Url(propertyId), new ListingWriterRequest(null, null))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await guest.PostJsonAsync(Url(propertyId), new ListingWriterRequest(null, null))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Tone_and_notes_are_validated_and_use_is_capped_per_day()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(auth.User.Id);

        (await host.PostJsonAsync(Url(propertyId), new ListingWriterRequest(null, "Sarcastic"))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await host.PostJsonAsync(Url(propertyId), new ListingWriterRequest(new string('x', 1001), null))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        await api.WithScopeAsync(async sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            for (var i = 0; i < ListingWriterService.DailyLimit; i++)
                db.AuditLogs.Add(AuditLog.Create(auth.User.Id, ListingWriterService.AuditAction, "Property", propertyId.ToString(), null, null, null, DateTimeOffset.UtcNow.AddMinutes(-i)));
            await db.SaveChangesAsync();
        });
        (await host.PostJsonAsync(Url(propertyId), new ListingWriterRequest(null, null))).StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
    }
}
