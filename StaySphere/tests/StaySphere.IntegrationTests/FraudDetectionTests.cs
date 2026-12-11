using System.Net;
using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using StaySphere.Application.Trust;
using StaySphere.Contracts;
using StaySphere.Contracts.Admin;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Engagement;
using StaySphere.Infrastructure.Persistence;
using StaySphere.Infrastructure.Storage;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class FraudDetectionTests(ApiFactory api)
{
    private static int _offset = 400;

    private async Task<IReadOnlyList<FraudAlertDto>> AlertsAsync(HttpClient admin, string rule, string status = "all") =>
        (await (await admin.GetAsync($"/api/v1/admin/fraud-alerts?status={status}&rule={rule}&pageSize=100")).ReadAsync<PagedResult<FraudAlertDto>>()).Items;

    private Task<IReadOnlyList<FraudAlertDto>> EventuallyAlertsAsync(HttpClient admin, string rule, Func<FraudAlertDto, bool> match) =>
        HttpExtensions.EventuallyAsync(() => AlertsAsync(admin, rule), a => a.Any(match));

    [Fact]
    public async Task Contact_details_are_hidden_before_booking_and_payment_requests_are_flagged_and_warned()
    {
        var (hostClient, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (guest, guestAuth) = await api.RegisterAsync();
        var (admin, _) = await api.RegisterAdminAsync();

        var start = await guest.PostJsonAsync("/api/v1/conversations",
            new StartConversationRequest(propertyId, null, "Hi! Is it free in May? Email me at guest.person@gmail.com"));
        start.StatusCode.ShouldBe(HttpStatusCode.OK);
        var conversation = await start.ReadAsync<ConversationDto>();
        conversation.LastMessage.ShouldBe("Hi! Is it free in May? Email me at [contact hidden]");

        var scam = await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages",
            new { body = "It's 20% cheaper if you pay me directly by bank transfer. Call +351 912 345 678" });
        scam.StatusCode.ShouldBe(HttpStatusCode.OK);
        var sent = await scam.ReadAsync<MessageDto>();
        sent.Body.ShouldNotContain("912");
        sent.Safety!.Kind.ShouldBe("payment");
        sent.Safety.Notice.ShouldContain("must go through StaySphere"); // what the sender sees

        var history = await (await guest.GetAsync($"/api/v1/conversations/{conversation.Id}/messages")).ReadAsync<PagedResult<MessageDto>>();
        history.Items[0].Safety!.Kind.ShouldBe("contact");
        history.Items[0].Safety!.Notice.ShouldContain("once a booking is confirmed"); // the guest sent this one
        var warning = history.Items[1].Safety!;
        warning.Kind.ShouldBe("payment");
        warning.Notice.ShouldContain("Be careful"); // what the recipient sees

        var alert = (await AlertsAsync(admin, FraudService.Rules.OffPlatformPayment, "open")).Single(a => a.SubjectId == conversation.Id);
        alert.UserId.ShouldBe(host.User.Id);
        alert.SubjectType.ShouldBe("Conversation");
        alert.Details.ShouldContain("bank transfer");
        alert.Details.ShouldNotContain("912 345");

        // A second request in the same conversation the same day doesn't add another alert.
        await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages", new { body = "Or Western Union is fine" });
        (await AlertsAsync(admin, FraudService.Rules.OffPlatformPayment)).Count(a => a.SubjectId == conversation.Id).ShouldBe(1);
        guestAuth.User.Id.ShouldNotBe(host.User.Id);
    }

    [Fact]
    public async Task Contact_details_flow_freely_once_the_stay_is_booked()
    {
        var (hostClient, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (guest, _) = await api.RegisterAsync();
        await BookAsync(guest, propertyId, daysAhead: Interlocked.Add(ref _offset, 10));

        var conversation = await (await guest.PostJsonAsync("/api/v1/conversations",
            new StartConversationRequest(propertyId, null, "We land at 9. My number is +44 7700 900123"))).ReadAsync<ConversationDto>();
        conversation.LastMessage.ShouldBe("We land at 9. My number is +44 7700 900123");
        var reply = await (await hostClient.PostJsonAsync($"/api/v1/conversations/{conversation.Id}/messages",
            new { body = "Great, text me on +351 912 345 678 when you arrive" })).ReadAsync<MessageDto>();
        reply.Body.ShouldContain("912 345 678");
        reply.Safety.ShouldBeNull();
    }

    [Fact]
    public async Task Repeated_contact_sharing_before_booking_is_reported()
    {
        var (_, host) = await api.RegisterHostAsync();
        var (guest, guestAuth) = await api.RegisterAsync();
        var (admin, _) = await api.RegisterAdminAsync();
        for (var i = 0; i < FraudService.ContactSharingThreshold; i++)
        {
            var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
            (await guest.PostJsonAsync("/api/v1/conversations", new StartConversationRequest(propertyId, null, $"Reach me at me{i}@example.com")))
                .StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        var alert = (await AlertsAsync(admin, FraudService.Rules.OffPlatformContact)).Single(a => a.SubjectId == guestAuth.User.Id);
        alert.Details.ShouldContain("3 messages");
        alert.Details.ShouldContain("email");
    }

    [Fact]
    public async Task A_risky_first_booking_lands_in_the_review_queue_and_an_ordinary_one_does_not()
    {
        var (_, host) = await api.RegisterHostAsync();
        var (admin, _) = await api.RegisterAdminAsync();

        // New account, unverified email, high value, arriving tomorrow.
        var luxury = await api.CreatePublishedPropertyAsync(host.User.Id, price: 2500m);
        var (risky, riskyAuth) = await api.RegisterAsync();
        var riskyStay = await BookAsync(risky, luxury, daysAhead: 1);

        // Same new, unverified account profile — but an ordinary stay months ahead stays below the threshold.
        var flat = await api.CreatePublishedPropertyAsync(host.User.Id, price: 90m);
        var (ordinary, _) = await api.RegisterAsync();
        var ordinaryStay = await BookAsync(ordinary, flat, daysAhead: Interlocked.Add(ref _offset, 10));

        var alerts = await EventuallyAlertsAsync(admin, FraudService.Rules.RiskyFirstBooking, a => a.SubjectId == riskyStay);
        var alert = alerts.Single(a => a.SubjectId == riskyStay);
        alert.UserId.ShouldBe(riskyAuth.User.Id);
        alert.Score.ShouldBeGreaterThanOrEqualTo(FraudService.RiskyBookingThreshold);
        alert.Details.ShouldContain("high value");
        alert.Details.ShouldContain("email not verified");
        alert.Details.ShouldContain("check-in tomorrow");
        alert.UserName.ShouldBe("Test User");

        // Both confirmations went through the outbox together; give the second a moment, then check it wasn't flagged.
        await Task.Delay(1500);
        (await AlertsAsync(admin, FraudService.Rules.RiskyFirstBooking)).ShouldNotContain(a => a.SubjectId == ordinaryStay);
    }

    [Fact]
    public async Task A_photo_copied_from_another_hosts_listing_is_flagged()
    {
        var (originalClient, original) = await api.RegisterHostAsync();
        var (copierClient, copier) = await api.RegisterHostAsync();
        var (admin, _) = await api.RegisterAdminAsync();
        var seed = Random.Shared.Next();

        var originalListing = await api.CreatePublishedPropertyAsync(original.User.Id);
        (await UploadAsync(originalClient, originalListing, Photo(seed, 1600, 1200, 92))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // The same host reusing their photo on another of their listings is fine.
        var secondOwnListing = await api.CreatePublishedPropertyAsync(original.User.Id);
        (await UploadAsync(originalClient, secondOwnListing, Photo(seed, 1600, 1200, 92))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Another host uploads it re-encoded at a lower quality and size.
        var copiedListing = await api.CreatePublishedPropertyAsync(copier.User.Id);
        (await UploadAsync(copierClient, copiedListing, Photo(seed, 1000, 750, 60))).StatusCode.ShouldBe(HttpStatusCode.OK);
        // …and an unrelated photo on a third listing isn't flagged.
        var honestListing = await api.CreatePublishedPropertyAsync(copier.User.Id);
        (await UploadAsync(copierClient, honestListing, Photo(seed + 1, 1600, 1200, 92))).StatusCode.ShouldBe(HttpStatusCode.OK);

        var alerts = await EventuallyAlertsAsync(admin, FraudService.Rules.DuplicateListingPhoto, a => a.SubjectId == copiedListing);
        var alert = alerts.Single(a => a.SubjectId == copiedListing);
        alert.SubjectType.ShouldBe("Property");
        alert.UserId.ShouldBe(copier.User.Id);
        // It points at one of the original host's listings (both carry the photo).
        (alert.Details.Contains(originalListing.ToString()) || alert.Details.Contains(secondOwnListing.ToString())).ShouldBeTrue(alert.Details);

        await Task.Delay(1500);
        var all = await AlertsAsync(admin, FraudService.Rules.DuplicateListingPhoto);
        all.ShouldNotContain(a => a.SubjectId == secondOwnListing || a.SubjectId == honestListing || a.SubjectId == originalListing);

        // The admin confirms it and suspends the copied listing in one step.
        var resolved = await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve",
            new ResolveFraudAlertRequest("Confirmed", "Photos lifted from another listing", "suspend_listing"));
        resolved.StatusCode.ShouldBe(HttpStatusCode.OK);
        var stored = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Properties.AsNoTracking()
            .Where(p => p.Id == copiedListing).Select(p => p.Status.ToString()).FirstAsync());
        stored.ShouldBe("Suspended");
    }

    [Fact]
    public async Task Admins_review_alerts_and_can_suspend_the_flagged_user()
    {
        var (hostClient, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id);
        var (guest, guestAuth) = await api.RegisterAsync();
        var (admin, adminAuth) = await api.RegisterAdminAsync();
        var conversation = await (await guest.PostJsonAsync("/api/v1/conversations",
            new StartConversationRequest(propertyId, null, "Can I pay you with gift cards instead?"))).ReadAsync<ConversationDto>();
        var alert = (await AlertsAsync(admin, FraudService.Rules.OffPlatformPayment, "open")).Single(a => a.SubjectId == conversation.Id);
        alert.Outcome.ShouldBe("Pending");

        // Only admins see or act on the queue.
        (await hostClient.GetAsync("/api/v1/admin/fraud-alerts")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await guest.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve", new ResolveFraudAlertRequest("Dismissed", null, null)))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Actions need a confirmed outcome, and listing actions need a listing alert.
        (await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve", new ResolveFraudAlertRequest("Dismissed", null, "suspend_user")))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve", new ResolveFraudAlertRequest("Confirmed", null, "suspend_listing")))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve", new ResolveFraudAlertRequest("Maybe", null, null)))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var summaryBefore = await (await admin.GetAsync("/api/v1/admin/fraud-alerts/summary")).ReadAsync<FraudQueueSummaryDto>();
        summaryBefore.OpenByRule.ShouldContain(r => r.RuleCode == FraudService.Rules.OffPlatformPayment && r.Count > 0);

        var response = await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve",
            new ResolveFraudAlertRequest("Confirmed", "Gift-card scam attempt", "suspend_user"));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var resolved = await response.ReadAsync<FraudAlertDto>();
        resolved.Outcome.ShouldBe("Confirmed");
        resolved.ResolvedByName.ShouldBe("Test Admin");
        resolved.ResolutionNote.ShouldBe("Gift-card scam attempt");
        resolved.UserStatus.ShouldBe("Suspended");

        // Suspension revokes the user's sessions (refresh tokens), so they can't stay signed in.
        (await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().RefreshTokens
            .AnyAsync(t => t.UserId == guestAuth.User.Id && t.RevokedAt == null))).ShouldBeFalse();

        (await admin.PostJsonAsync($"/api/v1/admin/fraud-alerts/{alert.Id}/resolve", new ResolveFraudAlertRequest("Dismissed", null, null)))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await AlertsAsync(admin, FraudService.Rules.OffPlatformPayment, "open")).ShouldNotContain(a => a.Id == alert.Id);
        (await AlertsAsync(admin, FraudService.Rules.OffPlatformPayment, "resolved")).ShouldContain(a => a.Id == alert.Id);
        adminAuth.User.Id.ShouldNotBe(guestAuth.User.Id);
    }

    [Fact]
    public void Fingerprint_survives_re_encoding_and_resizing_but_tells_photos_apart()
    {
        long Hash(byte[] bytes)
        {
            using var bitmap = SKBitmap.Decode(bytes);
            return SkiaImageProcessor.Fingerprint(bitmap);
        }

        var original = Hash(Photo(7, 1600, 1200, 95));
        var copy = Hash(Photo(7, 800, 600, 50));
        var other = Hash(Photo(8, 1600, 1200, 95));

        PhotoFingerprint.IsDistinctive(original).ShouldBeTrue();
        PhotoFingerprint.Distance(original, copy).ShouldBeLessThanOrEqualTo(PhotoFingerprint.MatchDistance);
        PhotoFingerprint.Distance(original, other).ShouldBeGreaterThan(PhotoFingerprint.MatchDistance);
    }

    /// <summary>A synthetic "photo": a seeded arrangement of coloured shapes, rendered at any size and JPEG quality.</summary>
    private static byte[] Photo(int seed, int width, int height, int quality)
    {
        var random = new Random(seed);
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        canvas.Scale(width / 1600f, height / 1200f);
        canvas.Clear(new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        using var paint = new SKPaint { IsAntialias = true };
        for (var i = 0; i < 40; i++)
        {
            paint.Color = new SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
            canvas.DrawRect(random.Next(1600), random.Next(1200), random.Next(100, 600), random.Next(100, 500), paint);
            canvas.DrawCircle(random.Next(1600), random.Next(1200), random.Next(40, 250), paint);
        }

        using var image = surface.Snapshot();
        return image.Encode(SKEncodedImageFormat.Jpeg, quality).ToArray();
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid propertyId, byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "photo.jpg");
        return client.PostAsync($"/api/v1/properties/{propertyId}/images", form);
    }

    private static async Task<Guid> BookAsync(HttpClient guest, Guid propertyId, int daysAhead)
    {
        var checkIn = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(daysAhead);
        var quote = await (await guest.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(checkIn, checkIn.AddDays(3), 2, null)))
            .ReadAsync<QuoteDto>();
        quote.Available.ShouldBeTrue();
        var reservation = await (await guest.PostJsonAsync("/api/v1/reservations",
            new CreateReservationRequest(propertyId, checkIn, checkIn.AddDays(3), 2, quote.QuoteToken, null), Guid.NewGuid().ToString()))
            .ReadAsync<ReservationDto>();
        var pay = await guest.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString());
        (await pay.ReadAsync<PaymentDto>()).ReservationStatus.ShouldBe("Confirmed");
        return reservation.Id;
    }
}
