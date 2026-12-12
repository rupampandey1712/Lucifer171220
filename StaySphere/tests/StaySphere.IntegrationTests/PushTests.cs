using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class PushTests(ApiFactory api)
{
    private static readonly (string Public, string Private) Vapid = WebPushCrypto.GenerateVapidKeys();

    private sealed class FakePushService : IPushSender
    {
        public readonly List<(PushTarget Target, PushPayload Payload, bool Urgent)> Sent = [];
        public readonly Dictionary<string, PushOutcome> Outcomes = [];

        public Task<PushOutcome> SendAsync(PushTarget target, PushPayload payload, bool urgent, CancellationToken ct)
        {
            lock (Sent) Sent.Add((target, payload, urgent));
            return Task.FromResult(Outcomes.GetValueOrDefault(target.Endpoint, PushOutcome.Delivered));
        }

        public List<(PushTarget Target, PushPayload Payload, bool Urgent)> Snapshot() { lock (Sent) return [.. Sent]; }
    }

    private WebApplicationFactory<Program> WithPush(FakePushService sender) => api.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.PostConfigure<PushOptions>(o => (o.PublicKey, o.PrivateKey) = (Vapid.Public, Vapid.Private));
        s.AddSingleton<IPushSender>(sender);
    }));

    private static HttpClient As(WebApplicationFactory<Program> app, string token)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static SavePushSubscriptionRequest Subscription(string? endpoint = null)
    {
        using var key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        return new SavePushSubscriptionRequest(endpoint ?? $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}",
            WebPushCrypto.ToBase64Url(WebPushCrypto.PublicPoint(key)), WebPushCrypto.ToBase64Url(RandomNumberGenerator.GetBytes(16)), "Chrome on Android");
    }

    private Task<List<Domain.Engagement.PushSubscription>> RowsAsync(string endpoint) => api.WithScopeAsync(async sp =>
    {
        var hash = PushRules.Hash(endpoint);
        return await sp.GetRequiredService<AppDbContext>().PushSubscriptions.AsNoTracking().Where(s => s.EndpointHash == hash).ToListAsync();
    });

    private static Task NotifyAsync(WebApplicationFactory<Program> app, Guid userId, string type = "booking.confirmed") =>
        Task.Run(async () =>
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<INotificationService>()
                .NotifyAsync(userId, type, "Booking confirmed", "Your stay in Lisbon is booked.", "/trips", CancellationToken.None);
        });

    [Fact]
    public async Task Push_is_off_until_vapid_keys_are_configured()
    {
        var config = await (await api.CreateClient().GetAsync("/api/v1/push")).ReadAsync<PushConfigDto>();
        config.ShouldBe(new PushConfigDto(false, null));
        var (client, _) = await api.RegisterAsync();
        (await client.PutAsJsonAsync("/api/v1/me/push-subscriptions", Subscription())).StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Fact]
    public async Task A_device_that_turns_push_on_gets_notifications_while_the_user_is_away()
    {
        var sender = new FakePushService();
        using var app = WithPush(sender);
        (await (await app.CreateClient().GetAsync("/api/v1/push")).ReadAsync<PushConfigDto>()).ShouldBe(new PushConfigDto(true, Vapid.Public));

        var (_, auth) = await api.RegisterAsync("Pia Push");
        var client = As(app, auth.AccessToken);
        var phone = Subscription();
        (await client.PutAsJsonAsync("/api/v1/me/push-subscriptions", phone)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.PutAsJsonAsync("/api/v1/me/push-subscriptions", phone)).StatusCode.ShouldBe(HttpStatusCode.NoContent); // idempotent
        (await RowsAsync(phone.Endpoint)).Single().Device.ShouldBe("Chrome on Android");

        await NotifyAsync(app, auth.User.Id);
        var sent = await HttpExtensions.EventuallyAsync(() => Task.FromResult(sender.Snapshot().Where(s => s.Target.Endpoint == phone.Endpoint).ToList()), l => l.Count > 0);
        var push = sent.ShouldHaveSingleItem();
        (push.Payload.Title, push.Payload.Link, push.Payload.Type, push.Urgent).ShouldBe(("Booking confirmed", "/trips", "booking.confirmed", false));
        push.Payload.Id.ShouldNotBeNull();
        (push.Target.P256dh, push.Target.Auth).ShouldBe((phone.P256dh, phone.Auth));
        (await RowsAsync(phone.Endpoint)).Single().LastSuccessAt.ShouldNotBeNull();

        // Messages are sent with high urgency.
        await NotifyAsync(app, auth.User.Id, "message");
        await HttpExtensions.EventuallyAsync(() => Task.FromResult(sender.Snapshot().Count(s => s.Target.Endpoint == phone.Endpoint)), n => n == 2);
        sender.Snapshot().Last(s => s.Target.Endpoint == phone.Endpoint).Urgent.ShouldBeTrue();

        // Turning it off stops delivery to that device.
        var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/me/push-subscriptions") { Content = JsonContent.Create(new RemovePushSubscriptionRequest(phone.Endpoint)) };
        (await client.SendAsync(delete)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RowsAsync(phone.Endpoint)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Subscriptions_are_validated_and_belong_to_whoever_signed_in_last()
    {
        var sender = new FakePushService();
        using var app = WithPush(sender);
        var (_, first) = await api.RegisterAsync();
        var (_, second) = await api.RegisterAsync();
        var a = As(app, first.AccessToken);
        var b = As(app, second.AccessToken);

        foreach (var bad in new[] { Subscription("https://169.254.169.254/latest/meta-data"), Subscription("http://fcm.googleapis.com/fcm/send/x"),
                     Subscription() with { P256dh = "nope" } })
            (await a.PutAsJsonAsync("/api/v1/me/push-subscriptions", bad)).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await app.CreateClient().PutAsJsonAsync("/api/v1/me/push-subscriptions", Subscription())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // One shared tablet: the second person signing in takes the device over.
        var tablet = Subscription();
        (await a.PutAsJsonAsync("/api/v1/me/push-subscriptions", tablet)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await b.PutAsJsonAsync("/api/v1/me/push-subscriptions", tablet with { Device = null })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var row = (await RowsAsync(tablet.Endpoint)).ShouldHaveSingleItem();
        (row.UserId, row.Device).ShouldBe((second.User.Id, "Chrome on Android"));

        // Someone else can't switch off a device that isn't theirs.
        var delete = new HttpRequestMessage(HttpMethod.Delete, "/api/v1/me/push-subscriptions") { Content = JsonContent.Create(new RemovePushSubscriptionRequest(tablet.Endpoint)) };
        (await a.SendAsync(delete)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await RowsAsync(tablet.Endpoint)).ShouldHaveSingleItem();

        // At most 10 devices per user: the oldest drops off.
        var endpoints = new List<string>();
        for (var i = 0; i < 11; i++)
        {
            var s = Subscription();
            endpoints.Add(s.Endpoint);
            (await a.PutAsJsonAsync("/api/v1/me/push-subscriptions", s)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
        var count = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().PushSubscriptions.CountAsync(s => s.UserId == first.User.Id));
        count.ShouldBe(10);
        (await RowsAsync(endpoints[0])).ShouldBeEmpty();
    }

    [Fact]
    public async Task Expired_devices_are_forgotten_and_renewed_ones_keep_working()
    {
        var sender = new FakePushService();
        using var app = WithPush(sender);
        var (_, auth) = await api.RegisterAsync();
        var client = As(app, auth.AccessToken);
        var gone = Subscription();
        var flaky = Subscription();
        var renewed = Subscription();
        foreach (var s in new[] { gone, flaky, renewed })
            (await client.PutAsJsonAsync("/api/v1/me/push-subscriptions", s)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        sender.Outcomes[gone.Endpoint] = PushOutcome.Gone;
        sender.Outcomes[flaky.Endpoint] = PushOutcome.Failed;

        // The service worker reports a replacement subscription without an access token; the old endpoint proves it.
        var replacement = Subscription();
        var anonymous = app.CreateClient();
        (await anonymous.PostJsonAsync("/api/v1/push/renew", new RenewPushSubscriptionRequest(renewed.Endpoint, replacement.Endpoint, replacement.P256dh, replacement.Auth)))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await anonymous.PostJsonAsync("/api/v1/push/renew", new RenewPushSubscriptionRequest(renewed.Endpoint, replacement.Endpoint, replacement.P256dh, replacement.Auth)))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound); // the old one no longer exists
        (await anonymous.PostJsonAsync("/api/v1/push/renew", new RenewPushSubscriptionRequest(replacement.Endpoint, "https://localhost/x", replacement.P256dh, replacement.Auth)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await RowsAsync(replacement.Endpoint)).Single().UserId.ShouldBe(auth.User.Id);

        await NotifyAsync(app, auth.User.Id);
        await HttpExtensions.EventuallyAsync(() => RowsAsync(gone.Endpoint), rows => rows.Count == 0);
        (await RowsAsync(gone.Endpoint)).ShouldBeEmpty();
        (await RowsAsync(flaky.Endpoint)).Single().ConsecutiveFailures.ShouldBe(1);
        sender.Snapshot().ShouldContain(s => s.Target.Endpoint == replacement.Endpoint);
        sender.Snapshot().ShouldNotContain(s => s.Target.Endpoint == renewed.Endpoint);

        // Five failures in a row and the device is dropped.
        for (var i = 0; i < 4; i++) await NotifyAsync(app, auth.User.Id);
        await HttpExtensions.EventuallyAsync(() => RowsAsync(flaky.Endpoint), rows => rows.Count == 0);
        (await RowsAsync(flaky.Endpoint)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Deleting_the_account_removes_its_devices()
    {
        using var app = WithPush(new FakePushService());
        var (_, auth) = await api.RegisterAsync();
        var client = As(app, auth.AccessToken);
        var phone = Subscription();
        (await client.PutAsJsonAsync("/api/v1/me/push-subscriptions", phone)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await client.DeleteAsync("/api/v1/me")).IsSuccessStatusCode.ShouldBeTrue();
        (await RowsAsync(phone.Endpoint)).ShouldBeEmpty();
    }
}
