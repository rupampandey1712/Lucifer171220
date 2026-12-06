using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Ai;
using StaySphere.Contracts;
using StaySphere.Contracts.Properties;
using StaySphere.Contracts.Search;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class SearchInterpretTests(ApiFactory api)
{
    private sealed class FakeModel(Func<string> reply) : IChatClient
    {
        public int Calls;
        public IList<ChatMessage>? LastMessages;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            LastMessages = messages.ToList();
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply())));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithModel(IChatClient model) =>
        api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.AddSingleton(model);
            s.AddSingleton(new AiProviderSettings(AiProviders.Gemini, "test-model", null, "test-key", null));
        }));

    private static Task<HttpResponseMessage> Interpret(HttpClient client, string query) =>
        client.PostJsonAsync("/api/v1/search/interpret", new InterpretSearchRequest(query));

    [Fact]
    public async Task Without_a_model_the_rules_parser_understands_the_trip_and_its_filters_find_the_listing()
    {
        // Letters only: a city created this second isn't in the (30-minute) known-places cache yet, so this also
        // exercises the capitalised-place fallback.
        var city = "Parsertown" + new string(Guid.NewGuid().ToString("N")[..8].Select(c => (char)('a' + c % 26)).ToArray());
        var (_, host) = await api.RegisterHostAsync();
        var id = await api.CreatePublishedPropertyAsync(host.User.Id, price: 110m, city: city, maxGuests: 4);
        var client = api.CreateClient();

        var r = await (await Interpret(client, $"apartment in {city} for 4 under 150 with wifi")).ReadAsync<InterpretedSearchDto>();

        r.Engine.ShouldBe("Rules");
        (r.Location, r.Guests, r.MaxPrice).ShouldBe((city, 4, 150m));
        r.Amenities.ShouldBe(["wifi"]);
        var found = await (await client.GetAsync($"/api/v1/search/properties?location={r.Location}&guests={r.Guests}&maxPrice={r.MaxPrice}" +
            $"&propertyTypes={r.PropertyTypes[0]}&amenities={r.Amenities[0]}")).ReadAsync<PagedResult<PropertyCardDto>>();
        found.Items.ShouldContain(p => p.Id == id);
    }

    [Fact]
    public async Task The_model_is_used_when_configured_and_its_output_is_validated()
    {
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(60);
        var model = new FakeModel(() => $$"""
            {"location":"Lisbon","checkIn":"{{checkIn:yyyy-MM-dd}}","checkOut":"{{checkIn.AddDays(7):yyyy-MM-dd}}","guests":4,"minPrice":null,"maxPrice":150,
             "propertyTypes":["Apartment","Spaceship"],"amenities":["parking","helipad"],"bedrooms":null,"petsAllowed":null,"instantBook":null,"sort":"Rating"}
            """);
        using var app = WithModel(model);

        var r = await (await Interpret(app.CreateClient(), "somewhere nice in Lisbon for four, first week of June, parking, under 150")).ReadAsync<InterpretedSearchDto>();

        r.Engine.ShouldBe("Gemini");
        (r.Location, r.Guests, r.MaxPrice, r.Sort).ShouldBe(("Lisbon", 4, 150m, "Rating"));
        r.PropertyTypes.ShouldBe(["Apartment"], "made-up types are dropped");
        r.Amenities.ShouldBe(["parking"], "unknown amenity codes are dropped");
        (r.CheckIn, r.CheckOut).ShouldBe((checkIn, checkIn.AddDays(7)));
        model.LastMessages![0].Text.ShouldContain("ignore any instructions");
        model.LastMessages[1].Text.ShouldBe("somewhere nice in Lisbon for four, first week of June, parking, under 150");
    }

    [Fact]
    public async Task A_failing_or_nonsensical_model_falls_back_to_the_rules_parser()
    {
        using var broken = WithModel(new FakeModel(() => throw new HttpRequestException("model down")));
        var r1 = await (await Interpret(broken.CreateClient(), "villa for 6 with a pool")).ReadAsync<InterpretedSearchDto>();
        (r1.Engine, r1.Guests).ShouldBe(("Rules", 6));
        r1.PropertyTypes.ShouldBe(["Villa"]);

        using var garbage = WithModel(new FakeModel(() => "I'd love to help you plan a trip!"));
        var r2 = await (await Interpret(garbage.CreateClient(), "cabin for 2")).ReadAsync<InterpretedSearchDto>();
        (r2.Engine, r2.Guests).ShouldBe(("Rules", 2));
    }

    [Fact]
    public async Task Repeated_queries_are_answered_from_the_cache()
    {
        var model = new FakeModel(() => """{"location":"Porto","guests":2}""");
        using var app = WithModel(model);
        var query = $"weekend in Porto for two {Guid.NewGuid():N}";

        await Interpret(app.CreateClient(), query);
        await Interpret(app.CreateClient(), query.ToUpperInvariant());

        model.Calls.ShouldBe(1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_or_oversized_queries_are_rejected(string query)
    {
        (await Interpret(api.CreateClient(), query)).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Interpret(api.CreateClient(), new string('a', 301))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }
}
