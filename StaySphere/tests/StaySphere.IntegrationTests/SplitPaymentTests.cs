using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Payments;
using StaySphere.Contracts.Auth;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Payments;
using StaySphere.Domain.Payments;
using StaySphere.Infrastructure.Persistence;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

/// <summary>Split the cost: friends pay their part, the organizer is reimbursed, cancellations refund everyone fairly.</summary>
[Collection(ApiCollection.Name)]
public sealed class SplitPaymentTests(ApiFactory api)
{
    private static int _offset = 1400;

    private static (DateOnly, DateOnly) NextDates()
    {
        var start = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(Interlocked.Add(ref _offset, 10));
        return (start, start.AddDays(3));
    }

    private async Task<(HttpClient Organizer, ReservationDto Reservation)> PaidBookingAsync(decimal price = 100m)
    {
        var (_, host) = await api.RegisterHostAsync();
        var propertyId = await api.CreatePublishedPropertyAsync(host.User.Id, price);
        var (organizer, _) = await api.RegisterAsync("Olivia Organizer");
        var (ci, co) = NextDates();
        var quote = await (await organizer.PostJsonAsync($"/api/v1/properties/{propertyId}/quote", new QuoteRequest(ci, co, 2, null))).ReadAsync<QuoteDto>();
        var held = await (await organizer.PostJsonAsync("/api/v1/reservations", new CreateReservationRequest(propertyId, ci, co, 2, quote.QuoteToken, null),
            Guid.NewGuid().ToString())).ReadAsync<ReservationDto>();
        (await organizer.PostJsonAsync($"/api/v1/reservations/{held.Id}/payment", new PayReservationRequest("tok_4242"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        return (organizer, await (await organizer.GetAsync($"/api/v1/reservations/{held.Id}")).ReadAsync<ReservationDto>());
    }

    private static async Task<SplitPaymentDto> SplitAsync(HttpClient organizer, Guid reservationId, params string[] emails)
    {
        var response = await organizer.PostJsonAsync($"/api/v1/reservations/{reservationId}/split", new CreateSplitPaymentRequest(emails));
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return await response.ReadAsync<SplitPaymentDto>();
    }

    private static async Task<MySplitShareDto> MyShareAsync(HttpClient friend) =>
        (await (await friend.GetAsync("/api/v1/split-shares")).ReadAsync<List<MySplitShareDto>>()).ShouldHaveSingleItem();

    private static Task<HttpResponseMessage> PayAsync(HttpClient friend, Guid shareId, string token) =>
        friend.PostJsonAsync($"/api/v1/split-shares/{shareId}/pay", new PaySplitShareRequest(token));

    private Task<Payment> PaymentAsync(Guid reservationId) =>
        api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Payments.AsNoTracking().Include(p => p.Refunds)
            .SingleAsync(p => p.ReservationId == reservationId));

    [Fact]
    public async Task Friends_pay_their_share_and_the_organizer_is_reimbursed()
    {
        var (organizer, reservation) = await PaidBookingAsync();
        var (alex, alexAuth) = await api.RegisterAsync("Alex Friend");
        var (sam, samAuth) = await api.RegisterAsync("Sam Friend");

        var split = await SplitAsync(organizer, reservation.Id, alexAuth.User.Email.ToUpperInvariant(), samAuth.User.Email);
        var each = Math.Floor(reservation.TotalAmount / 3 * 100m) / 100m;
        split.Total.ShouldBe(reservation.TotalAmount);
        split.Shares.Count.ShouldBe(2);
        split.Shares.ShouldAllBe(s => s.Amount == each && s.Status == "Invited");
        split.OrganizerAmount.ShouldBe(reservation.TotalAmount - 2 * each); // the organizer absorbs the rounding

        // Alex sees the share (the invite email matched case-insensitively) and pays it.
        var alexShare = await MyShareAsync(alex);
        alexShare.Amount.ShouldBe(each);
        alexShare.OrganizerName.ShouldBe("Olivia Organizer");
        var paid = await PayAsync(alex, alexShare.ShareId, "tok_4242");
        paid.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await paid.ReadAsync<MySplitShareDto>()).Status.ShouldBe("Paid");
        (await PayAsync(alex, alexShare.ShareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        // A declined card leaves the share open with the reason; another card then works.
        var samShare = await MyShareAsync(sam);
        (await PayAsync(sam, samShare.ShareId, "tok_declined")).StatusCode.ShouldBe(HttpStatusCode.PaymentRequired);
        (await MyShareAsync(sam)).ShouldSatisfyAllConditions(s => s.Status.ShouldBe("Invited"), s => s.FailureReason.ShouldNotBeNull());
        (await PayAsync(sam, samShare.ShareId, "tok_visa")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var after = await (await organizer.GetAsync($"/api/v1/reservations/{reservation.Id}/split")).ReadAsync<SplitPaymentDto>();
        after.CollectedAmount.ShouldBe(2 * each);
        after.ReimbursedAmount.ShouldBe(2 * each);
        after.Shares.ShouldAllBe(s => s.Status == "Paid" && s.Reimbursed);

        // The organizer got both shares back from the original payment; the booking itself is untouched.
        var payment = await PaymentAsync(reservation.Id);
        payment.RefundedAmount.ShouldBe(2 * each);
        payment.Refunds.ShouldAllBe(r => r.IsReimbursement);
        (await (await organizer.GetAsync($"/api/v1/reservations/{reservation.Id}")).ReadAsync<ReservationDto>()).Status.ShouldBe("Confirmed");

        var notified = await HttpExtensions.EventuallyAsync(
            async () => (await (await organizer.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items
                .Count(n => n.Type == "split.paid"),
            n => n == 2);
        notified.ShouldBe(2);
        var invited = await HttpExtensions.EventuallyAsync(
            async () => (await (await alex.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items
                .Any(n => n.Type == "split.invited" && n.Link == "/split-payments"),
            any => any);
        invited.ShouldBeTrue();
    }

    [Fact]
    public async Task Only_the_invited_friend_can_pay_and_only_the_organizer_can_split()
    {
        var (organizer, reservation) = await PaidBookingAsync();
        var (friend, friendAuth) = await api.RegisterAsync();
        var (stranger, _) = await api.RegisterAsync();

        (await stranger.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/split", new CreateSplitPaymentRequest([friendAuth.User.Email])))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await organizer.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/split", new CreateSplitPaymentRequest([])))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await organizer.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/split",
            new CreateSplitPaymentRequest(Enumerable.Range(0, 10).Select(i => $"f{i}@test.local").ToList()))).StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await organizer.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/split", new CreateSplitPaymentRequest(["a@test.local", "A@test.local"])))
            .StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity); // same friend twice (a business rule, not a format error)
        (await organizer.GetAsync($"/api/v1/reservations/{reservation.Id}/split")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await SplitAsync(organizer, reservation.Id, friendAuth.User.Email);
        (await organizer.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/split", new CreateSplitPaymentRequest(["other@test.local"])))
            .StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await stranger.GetAsync($"/api/v1/reservations/{reservation.Id}/split")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var share = await MyShareAsync(friend);
        (await (await stranger.GetAsync("/api/v1/split-shares")).ReadAsync<List<MySplitShareDto>>()).ShouldBeEmpty();
        (await PayAsync(stranger, share.ShareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PayAsync(organizer, share.ShareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await PayAsync(friend, share.ShareId, "4242424242424242")).StatusCode.ShouldBe(HttpStatusCode.BadRequest); // never raw card numbers
    }

    [Fact]
    public async Task The_organizer_can_split_with_people_who_have_no_account_yet_and_withdraw_unpaid_invitations()
    {
        var (organizer, reservation) = await PaidBookingAsync();
        var newcomer = $"{Guid.NewGuid():N}@test.local";
        var split = await SplitAsync(organizer, reservation.Id, newcomer, $"{Guid.NewGuid():N}@test.local");
        var shareId = split.Shares.Single(s => s.Email == newcomer).Id;

        // They sign up later with the invited address and find the share waiting.
        var client = api.CreateClient();
        var auth = await (await client.PostJsonAsync("/api/v1/auth/register", new RegisterRequest(newcomer, "Passw0rd!Test", "New Comer"))).ReadAsync<AuthResponse>();
        client.DefaultRequestHeaders.Authorization = new("Bearer", auth.AccessToken);
        (await MyShareAsync(client)).ShareId.ShouldBe(shareId);

        var withdrawn = await organizer.DeleteAsync($"/api/v1/reservations/{reservation.Id}/split/shares/{shareId}");
        withdrawn.StatusCode.ShouldBe(HttpStatusCode.OK);
        var after = await withdrawn.ReadAsync<SplitPaymentDto>();
        after.Shares.Single(s => s.Id == shareId).Status.ShouldBe("Cancelled");
        after.OrganizerAmount.ShouldBe(reservation.TotalAmount - after.Shares.Single(s => s.Id != shareId).Amount);
        (await (await client.GetAsync("/api/v1/split-shares")).ReadAsync<List<MySplitShareDto>>()).ShouldBeEmpty();
        (await PayAsync(client, shareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Cancelling_a_split_trip_refunds_everyone_in_proportion_to_what_they_paid()
    {
        var (organizer, reservation) = await PaidBookingAsync();
        var (friend, friendAuth) = await api.RegisterAsync();
        await SplitAsync(organizer, reservation.Id, friendAuth.User.Email, $"{Guid.NewGuid():N}@test.local");
        var share = await MyShareAsync(friend);
        (await PayAsync(friend, share.ShareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.OK);

        var preview = await (await organizer.PostAsync($"/api/v1/reservations/{reservation.Id}/cancel/preview", null)).ReadAsync<CancellationPreviewDto>();
        (await organizer.PostJsonAsync($"/api/v1/reservations/{reservation.Id}/cancel", new CancelReservationRequest("plans changed"), Guid.NewGuid().ToString()))
            .StatusCode.ShouldBe(HttpStatusCode.OK);

        var status = await HttpExtensions.EventuallyAsync(
            async () => (await (await organizer.GetAsync($"/api/v1/reservations/{reservation.Id}")).ReadAsync<ReservationDto>()).Status,
            s => s == "Refunded");
        status.ShouldBe("Refunded");

        var refundTotal = preview.RefundAmount;
        var ratio = refundTotal / reservation.TotalAmount;
        var friendPart = Math.Round(share.Amount * ratio, 2, MidpointRounding.ToZero);
        var mine = await MyShareAsync(friend);
        mine.Status.ShouldBe("Refunded");

        var split = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().SplitPayments.AsNoTracking().Include(s => s.Shares)
            .SingleAsync(s => s.ReservationId == reservation.Id));
        split.Shares.Single(s => s.Id == share.ShareId).RefundedAmount.ShouldBe(friendPart);
        split.Shares.Single(s => s.Id != share.ShareId).Status.ShouldBe(SplitShareStatus.Cancelled); // never paid: closed

        // Organizer: reimbursed for the friend's share, then refunded the rest of the policy amount.
        var payment = await PaymentAsync(reservation.Id);
        payment.Refunds.Where(r => !r.IsReimbursement && r.Status == RefundStatus.Succeeded).Sum(r => r.Amount).ShouldBe(refundTotal - friendPart);
        payment.Refunds.Where(r => r.IsReimbursement).Sum(r => r.Amount).ShouldBe(share.Amount);

        // The host's books see a single refund of the policy amount, exactly like an unsplit booking.
        var refundLedger = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().LedgerEntries
            .Where(l => l.ReservationId == reservation.Id && l.Account == LedgerAccount.Refund).SumAsync(l => l.Amount));
        refundLedger.ShouldBe(-refundTotal);

        (await HttpExtensions.EventuallyAsync(
            async () => (await (await friend.GetAsync("/api/v1/notifications")).ReadAsync<Contracts.PagedResult<NotificationDto>>()).Items
                .Any(n => n.Type == "split.refunded"),
            any => any)).ShouldBeTrue();
    }

    [Fact]
    public async Task A_charge_the_provider_confirms_later_is_settled_by_reconciliation()
    {
        var (organizer, reservation) = await PaidBookingAsync();
        var (friend, friendAuth) = await api.RegisterAsync();
        await SplitAsync(organizer, reservation.Id, friendAuth.User.Email);
        var share = await MyShareAsync(friend);

        var pending = await PayAsync(friend, share.ShareId, "tok_timeout");
        pending.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await pending.ReadAsync<MySplitShareDto>()).Status.ShouldBe("Processing");
        (await PayAsync(friend, share.ShareId, "tok_4242")).StatusCode.ShouldBe(HttpStatusCode.Conflict); // no second charge meanwhile

        await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE payments.SplitShares SET AttemptStartedAt = {DateTimeOffset.UtcNow.AddMinutes(-5)} WHERE Id = {share.ShareId}"));
        await api.WithScopeAsync(sp => sp.GetRequiredService<ISplitPaymentService>().ReconcileAsync(CancellationToken.None));

        (await MyShareAsync(friend)).Status.ShouldBe("Paid");
        (await PaymentAsync(reservation.Id)).RefundedAmount.ShouldBe(share.Amount);
    }
}
