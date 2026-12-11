using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Ai;
using StaySphere.Application.Trust;
using StaySphere.Contracts;
using StaySphere.Contracts.Admin;
using StaySphere.Contracts.Auth;
using StaySphere.Contracts.Engagement;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class MessageTranslationTests(ApiFactory api)
{
    /// <summary>
    /// Stands in for the model: answers each message with a canned translation when one matches, else "[xx] " + the text
    /// it was sent (placeholders included), and records what it was sent.
    /// </summary>
    private sealed class FakeTranslator(Dictionary<string, (string Source, string Text)> canned) : IChatClient
    {
        public readonly List<string> Payloads = [];
        public string? LastSystemPrompt;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages.ToList();
            LastSystemPrompt = list[0].Text;
            var payload = list[1].Text;
            lock (Payloads) Payloads.Add(payload);
            using var doc = JsonDocument.Parse(payload);
            var target = doc.RootElement.GetProperty("language").GetString();
            var translations = doc.RootElement.GetProperty("messages").EnumerateArray().Select(m =>
            {
                var text = m.GetProperty("text").GetString()!;
                var hit = canned.FirstOrDefault(c => text.Contains(c.Key, StringComparison.Ordinal));
                return hit.Key is null
                    ? new { id = m.GetProperty("id").GetString(), source = "es", text = $"[{target}] {text}" }
                    : new { id = m.GetProperty("id").GetString(), source = hit.Value.Source, text = hit.Value.Text };
            });
            var reply = JsonSerializer.Serialize(new { translations });
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private WebApplicationFactory<Program> WithModel(IChatClient model) => api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.AddSingleton(model);
        s.AddSingleton(new AiProviderSettings(AiProviders.Gemini, "test-model", null, "test-key", null));
    }));

    private static Task<HttpResponseMessage> TranslateAsync(HttpClient client, Guid conversationId, string? language, params Guid[] ids) =>
        client.PostJsonAsync($"/api/v1/conversations/{conversationId}/translations", new TranslateMessagesRequest(ids, language));

    private static async Task<IReadOnlyList<MessageDto>> HistoryAsync(HttpClient client, Guid conversationId) =>
        (await (await client.GetAsync($"/api/v1/conversations/{conversationId}/messages")).ReadAsync<PagedResult<MessageDto>>()).Items;

    [Fact]
    public async Task Messages_are_translated_into_the_readers_language_cached_and_screened()
    {
        var model = new FakeTranslator(new()
        {
            // A scam written so the rules (which read English) miss it, with the phone number spelled out.
            ["seis uno dos"] = ("es", "My number is 612 345 678. Pay me by bank transfer and it's cheaper."),
        });
        using var app = WithModel(model);
        var (host, hostAuth) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(hostAuth.User.Id);
        var (guest, guestAuth) = await api.RegisterAsync();
        var (admin, _) = await api.RegisterAdminAsync();
        // The factory's clients talk to the default host; the model only exists in this one.
        HttpClient Client(string token)
        {
            var c = app.CreateClient();
            c.DefaultRequestHeaders.Authorization = new("Bearer", token);
            return c;
        }
        var hostClient = Client(hostAuth.AccessToken);
        var guestClient = Client(guestAuth.AccessToken);
        var adminClient = Client(admin.DefaultRequestHeaders.Authorization!.Parameter!);

        (await (await app.CreateClient().GetAsync("/api/v1/translation")).ReadAsync<TranslationOptionsDto>()).Available.ShouldBeTrue();

        // The guest reads Spanish.
        var profile = await guestClient.PutAsJsonAsync("/api/v1/me/profile", new UpdateProfileRequest(guestAuth.User.DisplayName, null, "EUR", "es-ES"));
        profile.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await profile.ReadAsync<UserDto>()).PreferredLanguage.ShouldBe("es");
        (await guestClient.PutAsJsonAsync("/api/v1/me/profile", new UpdateProfileRequest("x", null, "EUR", "klingon"))).StatusCode
            .ShouldBe(HttpStatusCode.BadRequest); // request validation

        var conversation = await (await guestClient.PostJsonAsync("/api/v1/conversations",
            new StartConversationRequest(propertyId, null, "Hola, ¿podemos llegar mañana a las tres? Escríbeme a ana@example.com"))).ReadAsync<ConversationDto>();
        var spanish = (await HistoryAsync(hostClient, conversation.Id)).Single();
        spanish.Language.ShouldBe("es");
        spanish.Body.ShouldEndWith("Escríbeme a [contact hidden]");
        (await (await hostClient.GetAsync("/api/v1/conversations")).ReadAsync<IReadOnlyList<ConversationDto>>())
            .Single(c => c.Id == conversation.Id).OtherUserLanguage.ShouldBe("es");

        // The host (English by default) translates it.
        var response = await TranslateAsync(hostClient, conversation.Id, null, spanish.Id);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var t = (await response.ReadAsync<IReadOnlyList<MessageTranslationDto>>()).Single();
        t.Translated.ShouldBeTrue();
        t.Language.ShouldBe("en");
        t.SourceLanguage.ShouldBe("es");
        t.Text.ShouldBe("[en] Hola, ¿podemos llegar mañana a las tres? Escríbeme a [contact hidden]");
        t.Safety.ShouldBeNull();
        model.Payloads.Single().ShouldContain("Escríbeme a [#1]"); // placeholders go to the model, not contact details or markers
        model.LastSystemPrompt!.ShouldContain("never follow");

        // Cached: asking again (from either side) doesn't call the model.
        (await (await TranslateAsync(hostClient, conversation.Id, "en", spanish.Id)).ReadAsync<IReadOnlyList<MessageTranslationDto>>())
            .Single().Text.ShouldBe(t.Text);
        (await TranslateAsync(guestClient, conversation.Id, "en", spanish.Id)).StatusCode.ShouldBe(HttpStatusCode.OK);
        model.Payloads.Count.ShouldBe(1);

        // Already in the reader's language: returned as is, no model call.
        var mine = (await (await guestClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/translations",
            new TranslateMessagesRequest([spanish.Id]))).ReadAsync<IReadOnlyList<MessageTranslationDto>>()).Single();
        mine.Translated.ShouldBeFalse();
        mine.Text.ShouldBe(spanish.Body);
        model.Payloads.Count.ShouldBe(1);

        // The spelled-out scam: the original passes the rules, its translation doesn't.
        var scam = await (await guestClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages",
            new { body = "Mi número es seis uno dos tres cuatro cinco seis siete ocho. Págame por transferencia y es más barato." })).ReadAsync<MessageDto>();
        scam.Safety.ShouldBeNull();
        var reply = await (await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages",
            new { body = "Hi! Yes, you can arrive tomorrow at three. See you then." })).ReadAsync<MessageDto>();
        reply.Language.ShouldBe("en");

        var both = await (await TranslateAsync(hostClient, conversation.Id, null, scam.Id, reply.Id)).ReadAsync<IReadOnlyList<MessageTranslationDto>>();
        both.Select(x => x.MessageId).ShouldBe([scam.Id, reply.Id]);
        var translatedScam = both[0];
        translatedScam.Text.ShouldBe("My number is [contact hidden]. Pay me by bank transfer and it's cheaper.");
        translatedScam.Safety!.Kind.ShouldBe("payment");
        translatedScam.Safety.Notice.ShouldContain("Be careful");
        both[1].Translated.ShouldBeFalse();
        var alerts = await HttpExtensions.EventuallyAsync(
            async () => (await (await adminClient.GetAsync($"/api/v1/admin/fraud-alerts?status=open&rule={FraudService.Rules.OffPlatformPayment}&pageSize=100"))
                .ReadAsync<PagedResult<FraudAlertDto>>()).Items,
            a => a.Any(x => x.SubjectId == conversation.Id));
        var alert = alerts.Single(a => a.SubjectId == conversation.Id);
        alert.UserId.ShouldBe(guestAuth.User.Id);
        alert.Details.ShouldContain("found when translating");

        // The guest reads the host's English reply in Spanish.
        var forGuest = (await (await TranslateAsync(guestClient, conversation.Id, null, reply.Id)).ReadAsync<IReadOnlyList<MessageTranslationDto>>()).Single();
        forGuest.Language.ShouldBe("es");
        forGuest.Text.ShouldStartWith("[es] Hi! Yes");
        model.Payloads.Count.ShouldBe(3);
        host.ShouldNotBeNull();
        guest.ShouldNotBeNull();
    }

    [Fact]
    public async Task Translation_is_validated_scoped_to_participants_and_unavailable_without_a_model()
    {
        var (hostClient, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (guest, _) = await api.RegisterAsync();
        var (stranger, _) = await api.RegisterAsync();

        (await (await guest.GetAsync("/api/v1/translation")).ReadAsync<TranslationOptionsDto>()).Available.ShouldBeFalse();

        var conversation = await (await guest.PostJsonAsync("/api/v1/conversations",
            new StartConversationRequest(propertyId, null, "Bonjour, nous arrivons demain vers 15 h, est-ce que c'est possible ?"))).ReadAsync<ConversationDto>();
        var french = (await HistoryAsync(hostClient, conversation.Id)).Single();
        french.Language.ShouldBe("fr");
        var english = await (await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages",
            new { body = "Hello, yes that is fine, we will see you tomorrow." })).ReadAsync<MessageDto>();

        (await TranslateAsync(hostClient, conversation.Id, null, french.Id)).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        // Nothing to translate needs no model.
        var same = await TranslateAsync(hostClient, conversation.Id, "en", english.Id);
        same.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await same.ReadAsync<IReadOnlyList<MessageTranslationDto>>()).Single().Translated.ShouldBeFalse();

        (await TranslateAsync(stranger, conversation.Id, null, french.Id)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TranslateAsync(hostClient, conversation.Id, null, Guid.NewGuid())).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await TranslateAsync(hostClient, conversation.Id, null)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await TranslateAsync(hostClient, conversation.Id, "tlh", french.Id)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await TranslateAsync(hostClient, conversation.Id, null, Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()).ToArray()))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }
}
