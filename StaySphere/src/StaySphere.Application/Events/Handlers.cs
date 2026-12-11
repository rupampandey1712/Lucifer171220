using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Admin;
using StaySphere.Application.Common;
using StaySphere.Application.Engagement;
using StaySphere.Application.Payments;
using StaySphere.Application.Reviews;
using StaySphere.Application.Trust;
using StaySphere.Contracts.Events;

namespace StaySphere.Application.Events;

/// <summary>Turns business events into in-app, real-time and email notifications.</summary>
public sealed class NotificationEventHandler(INotificationService notifications, IAppDbContext db) :
    IIntegrationEventHandler<UserRegisteredEvent>,
    IIntegrationEventHandler<ReservationConfirmedEvent>,
    IIntegrationEventHandler<ReservationCancelledEvent>,
    IIntegrationEventHandler<ReservationExpiredEvent>,
    IIntegrationEventHandler<PaymentFailedEvent>,
    IIntegrationEventHandler<RefundCompletedEvent>,
    IIntegrationEventHandler<ReservationCompletedEvent>,
    IIntegrationEventHandler<ReviewCreatedEvent>,
    IIntegrationEventHandler<MessageSentEvent>,
    IIntegrationEventHandler<PropertyPublishedEvent>,
    IIntegrationEventHandler<ReservationRequestedEvent>,
    IIntegrationEventHandler<ReservationDeclinedEvent>,
    IIntegrationEventHandler<PayoutPaidEvent>
{
    public Task HandleAsync(UserRegisteredEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.UserId, "welcome", "Welcome to StaySphere", $"Hi {e.DisplayName}, start exploring stays around the world.", "/search", ct);

    public async Task HandleAsync(ReservationConfirmedEvent e, CancellationToken ct)
    {
        var info = await InfoAsync(e.ReservationId, ct);
        await notifications.NotifyAsync(e.GuestId, "reservation.confirmed", "Your booking is confirmed",
            $"{info.Title} · {info.Dates}. Total paid {Money(e.Total, e.Currency)}.", $"/trips/{e.ReservationId}", ct, email: true);
        await notifications.NotifyAsync(e.HostId, "host.booking_received", "New booking received",
            $"{info.Guest} booked {info.Title} for {info.Dates}.", "/host/reservations", ct, email: true);
    }

    public async Task HandleAsync(ReservationCancelledEvent e, CancellationToken ct)
    {
        var info = await InfoAsync(e.ReservationId, ct);
        var refund = e.RefundAmount > 0 ? $" A refund of {Money(e.RefundAmount, e.Currency)} is on its way." : string.Empty;
        await notifications.NotifyAsync(e.GuestId, "reservation.cancelled", "Reservation cancelled", $"{info.Title} · {info.Dates} was cancelled.{refund}",
            $"/trips/{e.ReservationId}", ct, email: true);
        await notifications.NotifyAsync(e.HostId, "host.reservation_cancelled", "A reservation was cancelled",
            $"{info.Guest}'s stay at {info.Title} ({info.Dates}) was cancelled.", "/host/reservations", ct);
    }

    public Task HandleAsync(ReservationExpiredEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.GuestId, "reservation.expired", "Your hold expired",
            "We released the dates because payment wasn't completed in time. You can try booking again.", $"/trips/{e.ReservationId}", ct);

    public Task HandleAsync(PaymentFailedEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.PayerId, "payment.failed", "Payment failed", $"Your payment could not be completed: {e.Reason}", $"/trips/{e.ReservationId}", ct);

    public Task HandleAsync(RefundCompletedEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.PayerId, "refund.processed", "Refund processed",
            $"We refunded {Money(e.Amount, e.Currency)} to your original payment method.", $"/trips/{e.ReservationId}", ct, email: true);

    public async Task HandleAsync(ReservationCompletedEvent e, CancellationToken ct)
    {
        var link = $"/trips/{e.ReservationId}";
        // The review-reminder job may already have sent this (same type + link) if this event was delayed.
        if (await db.Notifications.AnyAsync(n => n.UserId == e.GuestId && n.Type == "review.reminder" && n.Link == link, ct)) return;
        var info = await InfoAsync(e.ReservationId, ct);
        await notifications.NotifyAsync(e.GuestId, "review.reminder", "How was your stay?",
            $"Share your experience at {info.Title} to help other travellers.", $"/trips/{e.ReservationId}", ct, email: true);
    }

    public async Task HandleAsync(ReviewCreatedEvent e, CancellationToken ct)
    {
        if (e.HostId == Guid.Empty) return; // Moderation re-publish, not a new review.
        var title = await db.Properties.Where(p => p.Id == e.PropertyId).Select(p => p.Title).FirstOrDefaultAsync(ct);
        await notifications.NotifyAsync(e.HostId, "host.review_received", "You received a new review",
            $"A guest rated {title} {e.Overall}/5.", "/host/reviews", ct);
    }

    public async Task HandleAsync(MessageSentEvent e, CancellationToken ct)
    {
        var sender = await db.Users.Where(u => u.Id == e.SenderId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        await notifications.NotifyAsync(e.RecipientId, "message", $"New message from {sender}", "Open your inbox to reply.",
            $"/messages/{e.ConversationId}", ct);
    }

    public Task HandleAsync(PropertyPublishedEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.HostId, "host.property_published", "Your listing is live", "Guests can now find and book your place.",
            $"/property/{e.PropertyId}", ct);

    public async Task HandleAsync(ReservationRequestedEvent e, CancellationToken ct)
    {
        var info = await InfoAsync(e.ReservationId, ct);
        await notifications.NotifyAsync(e.HostId, "host.booking_request", "New booking request — please respond",
            $"{info.Guest} wants to stay at {info.Title} for {info.Dates}. Accept or decline within 24 hours.", "/host/reservations?scope=requests", ct, email: true);
        await notifications.NotifyAsync(e.GuestId, "reservation.requested", "Request sent to the host",
            $"Your card is authorized but not charged. {info.Title} · {info.Dates}. The host has 24 hours to respond.", $"/trips/{e.ReservationId}", ct);
    }

    public async Task HandleAsync(ReservationDeclinedEvent e, CancellationToken ct)
    {
        var info = await InfoAsync(e.ReservationId, ct);
        await notifications.NotifyAsync(e.GuestId, "reservation.declined", e.Expired ? "Your request expired" : "Your request was declined",
            $"{info.Title} · {info.Dates}. You were not charged — the card authorization was released.", "/search", ct, email: true);
    }

    public Task HandleAsync(PayoutPaidEvent e, CancellationToken ct) =>
        notifications.NotifyAsync(e.HostId, "host.payout_paid", "Payout sent",
            $"We sent {Money(e.Amount, e.Currency)} to your payout account.", "/host/earnings", ct, email: true);

    private async Task<(string Title, string Dates, string Guest)> InfoAsync(Guid reservationId, CancellationToken ct)
    {
        var r = await db.Reservations.AsNoTracking().Where(x => x.Id == reservationId)
            .Select(x => new
            {
                x.CheckIn, x.CheckOut,
                Title = db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Title).First(),
                Guest = db.Users.Where(u => u.Id == x.GuestId).Select(u => u.DisplayName).First(),
            }).FirstAsync(ct);
        return (r.Title, $"{r.CheckIn:d MMM} – {r.CheckOut:d MMM yyyy}", r.Guest);
    }

    private static string Money(decimal amount, string currency) => string.Create(CultureInfo.InvariantCulture, $"{currency} {amount:N2}");
}

/// <summary>Payments context reacting to cancellations: issues the refund computed by the cancellation policy.</summary>
public sealed class RefundOnCancellationHandler(IPaymentService payments, Booking.IBookingRequestService requests) : IIntegrationEventHandler<ReservationCancelledEvent>
{
    public async Task HandleAsync(ReservationCancelledEvent e, CancellationToken ct)
    {
        await requests.VoidAuthorizationAsync(e.ReservationId, ct); // guest withdrew a pending request: release the card hold
        if (e.RefundAmount <= 0) return;
        var result = await payments.RefundForCancelledReservationAsync(e.ReservationId, ct);
        if (result.IsFailure) throw new InvalidOperationException($"Refund failed: {result.Error!.Message}"); // retried by the bus
    }
}

public sealed class ReviewStatsHandler(IReviewService reviews) : IIntegrationEventHandler<ReviewCreatedEvent>
{
    public Task HandleAsync(ReviewCreatedEvent e, CancellationToken ct) => reviews.RecalculatePropertyRatingAsync(e.PropertyId, ct);
}

/// <summary>Search/caching side effects of catalog changes (the "search indexer" for the SQL search provider is cache invalidation).</summary>
public sealed class SearchIndexHandler(ICacheService cache) :
    IIntegrationEventHandler<PropertyPublishedEvent>, IIntegrationEventHandler<PropertyChangedEvent>
{
    public async Task HandleAsync(PropertyPublishedEvent e, CancellationToken ct)
    {
        await cache.RemoveAsync(CacheKeys.Property(e.PropertyId), ct);
        await cache.RemoveAsync(CacheKeys.Destinations, ct);
    }

    public Task HandleAsync(PropertyChangedEvent e, CancellationToken ct) => cache.RemoveAsync(CacheKeys.Property(e.PropertyId), ct);
}

public sealed class FraudEventHandler(IFraudService fraud) :
    IIntegrationEventHandler<PaymentFailedEvent>,
    IIntegrationEventHandler<ReservationHeldEvent>,
    IIntegrationEventHandler<ReservationCancelledEvent>,
    IIntegrationEventHandler<UserRegisteredEvent>,
    IIntegrationEventHandler<ReservationConfirmedEvent>,
    IIntegrationEventHandler<ReservationRequestedEvent>,
    IIntegrationEventHandler<PropertyPhotoAddedEvent>
{
    // A booking is scored once the guest commits (paid, or asked the host to accept) — not for abandoned holds.
    public Task HandleAsync(ReservationConfirmedEvent e, CancellationToken ct) => fraud.EvaluateBookingAsync(e.ReservationId, ct);
    public Task HandleAsync(ReservationRequestedEvent e, CancellationToken ct) => fraud.EvaluateBookingAsync(e.ReservationId, ct);
    public Task HandleAsync(PropertyPhotoAddedEvent e, CancellationToken ct) => fraud.ReviewListingPhotoAsync(e.PropertyId, e.ImageId, e.HostId, ct);
    public Task HandleAsync(PaymentFailedEvent e, CancellationToken ct) => fraud.EvaluateUserAsync(e.PayerId, "payment_failed", ct);
    public Task HandleAsync(ReservationHeldEvent e, CancellationToken ct) => fraud.EvaluateUserAsync(e.GuestId, "held", ct);
    public Task HandleAsync(ReservationCancelledEvent e, CancellationToken ct) => fraud.EvaluateUserAsync(e.GuestId, "cancelled", ct);
    public Task HandleAsync(UserRegisteredEvent e, CancellationToken ct) => fraud.EvaluateUserAsync(e.UserId, "registered", ct);
}

/// <summary>Split-the-cost notifications: invitations (in-app, or by email for people without an account) and payments.</summary>
public sealed class SplitPaymentNotificationHandler(
    INotificationService notifications,
    IAppDbContext db,
    IEmailSender email,
    Microsoft.Extensions.Options.IOptions<Identity.AppOptions> options) :
    IIntegrationEventHandler<SplitShareInvitedEvent>,
    IIntegrationEventHandler<SplitSharePaidEvent>,
    IIntegrationEventHandler<SplitShareRefundedEvent>
{
    private const string MySharesLink = "/split-payments";

    public async Task HandleAsync(SplitShareInvitedEvent e, CancellationToken ct)
    {
        var trip = await TripAsync(e.ReservationId, ct);
        var organizer = await db.Users.AsNoTracking().Where(u => u.Id == e.OrganizerId).Select(u => u.DisplayName).FirstAsync(ct);
        var firstName = organizer.Split(' ')[0];
        var title = $"{firstName} split a trip with you";
        var body = $"{firstName} booked {trip.Title} ({trip.Dates}) and asked you to pay your share: {Money(e.Amount, e.Currency)}.";

        var normalized = e.Email.ToUpperInvariant();
        var userId = await db.Users.AsNoTracking().Where(u => u.NormalizedEmail == normalized && u.Status == Domain.Identity.UserStatus.Active)
            .Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        if (userId is not null)
        {
            await notifications.NotifyAsync(userId.Value, "split.invited", title, body, MySharesLink, ct, email: true);
            return;
        }

        // No account yet: they sign up with this address and the share is waiting for them.
        var url = $"{options.Value.PublicWebUrl.TrimEnd('/')}/register?returnTo={System.Net.WebUtility.UrlEncode(MySharesLink)}";
        await email.SendAsync(new EmailMessage(e.Email, title, Identity.EmailTemplates.Layout(title,
            $"<p>{System.Net.WebUtility.HtmlEncode(body)}</p><p>Create a StaySphere account with this email address to pay securely.</p>",
            url, "Pay my share")), ct);
    }

    public async Task HandleAsync(SplitSharePaidEvent e, CancellationToken ct)
    {
        var trip = await TripAsync(e.ReservationId, ct);
        var payer = await db.Users.AsNoTracking().Where(u => u.Id == e.PayerId).Select(u => u.DisplayName).FirstAsync(ct);
        await notifications.NotifyAsync(e.OrganizerId, "split.paid", $"{payer.Split(' ')[0]} paid their share",
            $"{Money(e.Amount, e.Currency)} for {trip.Title} is on its way back to your card.", $"/trips/{e.ReservationId}", ct);
    }

    public async Task HandleAsync(SplitShareRefundedEvent e, CancellationToken ct)
    {
        var trip = await TripAsync(e.ReservationId, ct);
        await notifications.NotifyAsync(e.PayerId, "split.refunded", "Your share was refunded",
            $"{trip.Title} ({trip.Dates}) was cancelled. We refunded {Money(e.Amount, e.Currency)} to your card.", MySharesLink, ct, email: true);
    }

    private async Task<(string Title, string Dates)> TripAsync(Guid reservationId, CancellationToken ct)
    {
        var r = await db.Reservations.AsNoTracking().Where(x => x.Id == reservationId)
            .Select(x => new { x.CheckIn, x.CheckOut, Title = db.Properties.Where(p => p.Id == x.PropertyId).Select(p => p.Title).First() })
            .FirstAsync(ct);
        return (r.Title, $"{r.CheckIn:d MMM} – {r.CheckOut:d MMM yyyy}");
    }

    private static string Money(decimal amount, string currency) => string.Create(CultureInfo.InvariantCulture, $"{currency} {amount:N2}");
}

/// <summary>Price alert news: the watched stay got cheaper, or its dates opened up.</summary>
public sealed class PriceAlertNotificationHandler(INotificationService notifications, IAppDbContext db) : IIntegrationEventHandler<PriceAlertTriggeredEvent>
{
    public async Task HandleAsync(PriceAlertTriggeredEvent e, CancellationToken ct)
    {
        var title = await db.Properties.AsNoTracking().Where(p => p.Id == e.PropertyId).Select(p => p.Title).FirstOrDefaultAsync(ct);
        if (title is null) return;
        var dates = $"{e.CheckIn:d MMM} – {e.CheckOut:d MMM yyyy}";
        var link = $"/property/{e.PropertyId}?checkIn={e.CheckIn:yyyy-MM-dd}&checkOut={e.CheckOut:yyyy-MM-dd}&guests={e.Guests}";
        var total = string.Create(CultureInfo.InvariantCulture, $"{e.Currency} {e.NewTotal:N2}");
        if (e.Trigger == "PriceDrop")
        {
            var was = string.Create(CultureInfo.InvariantCulture, $"{e.Currency} {e.PreviousTotal:N2}");
            await notifications.NotifyAsync(e.UserId, "price.dropped", $"Price drop: {title}",
                $"Your stay ({dates}) is now {total}, down from {was}. Prices can change, so book soon if it suits you.", link, ct, email: true);
        }
        else
        {
            await notifications.NotifyAsync(e.UserId, "price.available", $"Your dates opened up: {title}",
                $"{dates} can be booked again, for {total}.", link, ct, email: true);
        }
    }
}
