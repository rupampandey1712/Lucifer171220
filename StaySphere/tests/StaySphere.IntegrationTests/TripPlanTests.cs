using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Ai;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Experiences;
using StaySphere.Contracts.Payments;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class TripPlanTests(ApiFactory api)
{
    private static int _offset = 5000;

    /// <summary>A confirmed stay of <paramref name="nights"/> in a fresh city, plus an experience session on day 2 at 10:00 UTC.</summary>
    private async Task<(HttpClient Guest, ReservationDto Stay, ExperienceSlotDto Slot)> ConfirmedStayAsync(int nights = 3)
    {
        var city = $"Plancity{Guid.NewGuid():N}"[..16];
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id, city: city);
        var ci = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(Interlocked.Add(ref _offset, 7) % 300 + 20);

        var experience = await (await host.PostJsonAsync("/api/v1/host/experiences", new CreateExperienceRequest("Tile painting class",
            "Paint your own tile with a local ceramicist; all materials included and fired for you.", "Art", city, "PT", "Studio door", 120, 8, 40m, "EUR", null)))
            .ReadAsync<ExperienceDetailDto>();
        var slot = await (await host.PostJsonAsync($"/api/v1/host/experiences/{experience.Id}/slots",
            new AddExperienceSlotRequest(new DateTimeOffset(ci.AddDays(1).ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero), null))).ReadAsync<ExperienceSlotDto>();
        await host.PostJsonAsync($"/api/v1/host/experiences/{experience.Id}/publish", new { });

        var (guest, _) = await api.RegisterAsync();
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, ci.AddDays(nights), 2, null))).ReadAsync<QuoteDto>();
        var held = await (await guest.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, ci.AddDays(nights), 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        (await guest.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return (guest, held, slot);
    }

    [Fact]
    public async Task A_confirmed_stay_gets_a_plan_with_the_experiences_running_during_it()
    {
        var (guest, stay, slot) = await ConfirmedStayAsync(nights: 3);

        var plan = await (await guest.GetAsync($"/api/v1/reservations/{stay.Id}/trip-plan")).ReadAsync<TripPlanDto>();

        plan.Engine.ShouldBe("Rules");
        plan.Days.Count.ShouldBe(4);
        plan.Days[0].Title.ShouldBe("Arrival");
        plan.Days[^1].Title.ShouldBe("Departure");
        var item = plan.Days[1].Items.Single(i => i.SlotId == slot.Id);
        (item.When, item.ExperienceTitle, item.PricePerGuest).ShouldBe(("Morning", "Tile painting class", 40m));

        var again = await (await guest.GetAsync($"/api/v1/reservations/{stay.Id}/trip-plan")).ReadAsync<TripPlanDto>();
        again.GeneratedAt.ShouldBe(plan.GeneratedAt, "stored after the first view");
        var regenerated = await (await guest.PostJsonAsync($"/api/v1/reservations/{stay.Id}/trip-plan/regenerate", new { })).ReadAsync<TripPlanDto>();
        regenerated.GeneratedAt.ShouldBeGreaterThan(plan.GeneratedAt);
    }

    [Fact]
    public async Task Experiences_are_left_out_while_that_feature_is_off()
    {
        var (guest, stay, _) = await ConfirmedStayAsync();
        using var off = api.WithWebHostBuilder(b => b.UseSetting("FeatureManagement:Experiences", "false"));
        var client = off.CreateClient();
        client.DefaultRequestHeaders.Authorization = guest.DefaultRequestHeaders.Authorization;

        var plan = await (await client.GetAsync($"/api/v1/reservations/{stay.Id}/trip-plan")).ReadAsync<TripPlanDto>();

        plan.Days.SelectMany(d => d.Items).ShouldAllBe(i => i.ExperienceId == null);
    }

    [Fact]
    public async Task Only_the_guest_of_a_confirmed_upcoming_stay_gets_a_plan()
    {
        var (_, stay, _) = await ConfirmedStayAsync();
        var (stranger, _) = await api.RegisterAsync();
        (await stranger.GetAsync($"/api/v1/reservations/{stay.Id}/trip-plan")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var (guest, stay2, _) = await ConfirmedStayAsync();
        (await guest.PostJsonAsync($"/api/v1/reservations/{stay2.Id}/cancel", new CancelReservationRequest("Plans changed"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (await guest.GetAsync($"/api/v1/reservations/{stay2.Id}/trip-plan")).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    private sealed class FakeModel(Func<string> reply) : IChatClient
    {
        public string? LastUserMessage;
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            LastUserMessage = messages.Last().Text;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply())));
        }
        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    [Fact]
    public async Task The_model_plans_from_the_facts_and_only_offered_sessions_are_linked()
    {
        var (guest, stay, slot) = await ConfirmedStayAsync(nights: 2);
        var day2 = stay.CheckIn.AddDays(1).ToString("yyyy-MM-dd");
        var model = new FakeModel(() => $$"""
            {"days":[{"date":"{{day2}}","title":"Art and the river","items":[
              {"when":"Morning","text":"Paint a tile","experienceSlotId":"{{slot.Id}}"},
              {"when":"Afternoon","text":"Free upgrade to a yacht tour","experienceSlotId":"{{Guid.NewGuid()}}"},
              {"when":"Evening","text":"Riverside dinner"}]}]}
            """);
        using var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton<IChatClient>(model);
            s.AddSingleton(new AiProviderSettings(AiProviders.Gemini, "test-model", null, "test-key", null));
        }));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = guest.DefaultRequestHeaders.Authorization;

        var plan = await (await client.GetAsync($"/api/v1/reservations/{stay.Id}/trip-plan")).ReadAsync<TripPlanDto>();

        plan.Engine.ShouldBe("Gemini");
        plan.Days.Count.ShouldBe(3);
        plan.Days[0].Title.ShouldBe("Arrival", "days the model skipped come from the rules planner");
        plan.Days[1].Title.ShouldBe("Art and the river");
        plan.Days[1].Items.Count(i => i.SlotId is not null).ShouldBe(1);
        plan.Days[1].Items.Single(i => i.SlotId is not null).SlotId.ShouldBe(slot.Id);
        model.LastUserMessage!.ShouldContain(slot.Id.ToString());
        model.LastUserMessage!.Contains(stay.Id.ToString(), StringComparison.OrdinalIgnoreCase).ShouldBeFalse("the model gets trip facts, not booking identifiers");
    }
}
