using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Ai;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Engagement;
using StaySphere.Domain.Payments;
using StaySphere.Domain.Trust;

namespace StaySphere.Application.Trust;

/// <summary>
/// Rule-based fraud and scam signals. Every rule only queues a <see cref="FraudCheck"/> for the trust team's review
/// queue (admin → Trust &amp; safety); nothing is blocked automatically, and each rule explains itself in plain words.
/// </summary>
public interface IFraudService
{
    Task EvaluateUserAsync(Guid userId, string trigger, CancellationToken ct);

    /// <summary>Scores a guest's first booking (new account, unverified email, high value, last-minute, …).</summary>
    Task EvaluateBookingAsync(Guid reservationId, CancellationToken ct);

    /// <summary>
    /// Screens a message before it's stored: masks contact details while there's no confirmed booking between the two,
    /// and flags requests to pay outside the platform. Alerts are added to the unit of work, saved with the message.
    /// </summary>
    Task<MessageScreen> ScreenMessageAsync(Conversation conversation, Guid senderId, string text, CancellationToken ct);

    /// <summary>
    /// Screens a translation of a message the same way: contact details are hidden until the two have a confirmed booking
    /// (a translation can turn "five five five…" into digits), and a payment scam that only shows up in translation
    /// (written in a language the rules don't read) is queued for review like any other.
    /// </summary>
    Task<MessageScreen> ScreenTranslationAsync(Conversation conversation, Message original, string translated, CancellationToken ct);

    /// <summary>Looks for the same photo on another host's listing — a sign of a copied (fake) listing.</summary>
    Task ReviewListingPhotoAsync(Guid propertyId, Guid imageId, Guid hostId, CancellationToken ct);
}

public sealed class FraudService(IAppDbContext db, ICurrencyService currency, TimeProvider clock) : IFraudService
{
    public static class Rules
    {
        public const string RepeatedPaymentFailures = "REPEATED_PAYMENT_FAILURES";
        public const string BookingVelocity = "BOOKING_VELOCITY";
        public const string RapidCancellations = "RAPID_CANCELLATIONS";
        public const string MultipleAccountsSameIp = "MULTIPLE_ACCOUNTS_SAME_IP";
        public const string RiskyFirstBooking = "RISKY_FIRST_BOOKING";
        public const string OffPlatformPayment = "OFF_PLATFORM_PAYMENT";
        public const string OffPlatformContact = "OFF_PLATFORM_CONTACT";
        public const string DuplicateListingPhoto = "DUPLICATE_LISTING_PHOTO";
    }

    /// <summary>A first booking scoring at least this much goes to the review queue.</summary>
    public const int RiskyBookingThreshold = 50;

    /// <summary>Contact details shared before booking in this many messages within a day is reported.</summary>
    public const int ContactSharingThreshold = 3;

    private static readonly ReservationStatus[] StayedStatuses = [ReservationStatus.Confirmed, ReservationStatus.Completed];

    public async Task EvaluateUserAsync(Guid userId, string trigger, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var hourAgo = now.AddHours(-1);

        var failedPayments = await db.Payments.CountAsync(p => p.PayerId == userId && p.Status == PaymentStatus.Failed && p.CreatedAt >= hourAgo, ct);
        if (failedPayments >= 3)
            await RaiseOnceAsync("User", userId, userId, Rules.RepeatedPaymentFailures, 70, $"{failedPayments} failed payments in the last hour.", ct);

        var holds = await db.Reservations.CountAsync(r => r.GuestId == userId && r.CreatedAt >= hourAgo, ct);
        if (holds >= 6)
            await RaiseOnceAsync("User", userId, userId, Rules.BookingVelocity, 60, $"{holds} reservation attempts in the last hour.", ct);

        var monthAgo = now.AddDays(-30);
        var cancellations = await db.Reservations.CountAsync(r => r.GuestId == userId && r.CancelledAt >= monthAgo, ct);
        if (cancellations >= 3)
            await RaiseOnceAsync("User", userId, userId, Rules.RapidCancellations, 50, $"{cancellations} cancellations in the last 30 days.", ct);

        if (trigger == "registered")
        {
            var ip = await db.AuditLogs.Where(a => a.Action == "user.registered" && a.ActorId == userId).Select(a => a.IpAddress).FirstOrDefaultAsync(ct);
            if (ip is not null)
            {
                var dayAgo = now.AddDays(-1);
                var sameIp = await db.AuditLogs.CountAsync(a => a.Action == "user.registered" && a.IpAddress == ip && a.At >= dayAgo, ct);
                if (sameIp >= 5)
                    await RaiseOnceAsync("User", userId, userId, Rules.MultipleAccountsSameIp, 40, $"{sameIp} accounts registered from the same IP in 24h.", ct);
            }
        }
    }

    public async Task EvaluateBookingAsync(Guid reservationId, CancellationToken ct)
    {
        var r = await db.Reservations.AsNoTracking().Where(x => x.Id == reservationId)
            .Select(x => new { x.Id, x.GuestId, x.CheckIn, x.Nights, x.TotalAmount, x.Currency }).FirstOrDefaultAsync(ct);
        if (r is null) return;
        // Guests who have stayed before have a track record; the rule is about strangers' first booking.
        if (await db.Reservations.AnyAsync(x => x.GuestId == r.GuestId && x.Id != r.Id && StayedStatuses.Contains(x.Status), ct)) return;
        var guest = await db.Users.AsNoTracking().Where(u => u.Id == r.GuestId).Select(u => new { u.CreatedAt, u.EmailConfirmed }).FirstOrDefaultAsync(ct);
        if (guest is null) return;

        var now = clock.GetUtcNow();
        var signals = new List<(int Score, string Reason)>();

        var accountAge = now - guest.CreatedAt;
        if (accountAge < TimeSpan.FromDays(1))
            signals.Add((25, accountAge < TimeSpan.FromHours(1) ? "account created under an hour ago" : $"account created {(int)accountAge.TotalHours} h ago"));
        if (!guest.EmailConfirmed) signals.Add((20, "email not verified"));

        var rates = await currency.GetRatesAsync("USD", ct);
        var usd = rates.Rates.TryGetValue(r.Currency.Trim(), out var rate) && rate > 0 ? r.TotalAmount / rate : r.TotalAmount;
        if (usd >= 5000) signals.Add((30, $"high value ({Money(r.TotalAmount, r.Currency)})"));
        else if (usd >= 1500) signals.Add((20, $"high value ({Money(r.TotalAmount, r.Currency)})"));

        var daysAhead = r.CheckIn.DayNumber - DateOnly.FromDateTime(now.UtcDateTime).DayNumber;
        if (daysAhead <= 1) signals.Add((15, daysAhead <= 0 ? "same-day check-in" : "check-in tomorrow"));
        if (r.Nights >= 21) signals.Add((10, $"{r.Nights}-night stay"));

        var dayAgo = now.AddDays(-1);
        var failed = await db.Payments.CountAsync(p => p.PayerId == r.GuestId && p.Status == PaymentStatus.Failed && p.CreatedAt >= dayAgo, ct);
        if (failed > 0) signals.Add((20, failed == 1 ? "a declined payment in the last day" : $"{failed} declined payments in the last day"));

        var monthAgo = now.AddDays(-30);
        if (await db.FraudChecks.AnyAsync(f => f.UserId == r.GuestId && f.RuleCode == Rules.OffPlatformPayment && f.CreatedAt >= monthAgo, ct))
            signals.Add((30, "asked a host to pay or be paid outside StaySphere"));

        var score = signals.Sum(s => s.Score);
        if (score < RiskyBookingThreshold) return;
        // A request that the host later accepts is evaluated twice; one alert per reservation is enough.
        if (await db.FraudChecks.AnyAsync(f => f.SubjectId == r.Id && f.RuleCode == Rules.RiskyFirstBooking, ct)) return;
        await RaiseOnceAsync("Reservation", r.Id, r.GuestId, Rules.RiskyFirstBooking, score,
            "First booking: " + string.Join(" · ", signals.OrderByDescending(s => s.Score).Select(s => s.Reason)) + ".", ct);
    }

    public async Task<MessageScreen> ScreenMessageAsync(Conversation conversation, Guid senderId, string text, CancellationToken ct)
    {
        var screen = MessageScreening.Screen(text, maskContacts: false);
        if (screen.HasContact && !await HaveConfirmedBookingAsync(conversation.GuestId, conversation.HostId, ct))
            screen = MessageScreening.Screen(text, maskContacts: true);

        if (screen.AsksOffPlatformPayment)
            await QueueOnceAsync("Conversation", conversation.Id, senderId, Rules.OffPlatformPayment, 80,
                $"Asked to pay outside StaySphere ({string.Join(", ", screen.PaymentSignals)}): “{Excerpt(screen.Text)}”", ct);

        if (screen.Safety.HasFlag(MessageSafety.ContactMasked))
        {
            var dayAgo = clock.GetUtcNow().AddDays(-1);
            var earlier = await db.Messages.CountAsync(m => m.SenderId == senderId && m.SentAt >= dayAgo && m.Safety.HasFlag(MessageSafety.ContactMasked), ct);
            if (earlier + 1 >= ContactSharingThreshold)
                await QueueOnceAsync("User", senderId, senderId, Rules.OffPlatformContact, 40,
                    $"Shared contact details before a booking in {earlier + 1} messages in 24 h ({string.Join(", ", screen.ContactKinds)}).", ct);
        }

        return screen;
    }

    public async Task<MessageScreen> ScreenTranslationAsync(Conversation conversation, Message original, string translated, CancellationToken ct)
    {
        var mask = original.Safety.HasFlag(MessageSafety.ContactMasked) || !await HaveConfirmedBookingAsync(conversation.GuestId, conversation.HostId, ct);
        var screen = MessageScreening.Screen(translated, mask);
        if (screen.AsksOffPlatformPayment && !original.Safety.HasFlag(MessageSafety.OffPlatformPayment))
            await QueueOnceAsync("Conversation", conversation.Id, original.SenderId, Rules.OffPlatformPayment, 80,
                $"Asked to pay outside StaySphere ({string.Join(", ", screen.PaymentSignals)}), found when translating a message: “{Excerpt(screen.Text)}”", ct);
        return screen;
    }

    public async Task ReviewListingPhotoAsync(Guid propertyId, Guid imageId, Guid hostId, CancellationToken ct)
    {
        var photo = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId)
            .SelectMany(p => p.Images).Where(i => i.Id == imageId).Select(i => new { i.Fingerprint, i.AddedAt }).FirstOrDefaultAsync(ct);
        if (photo?.Fingerprint is not { } hash || !PhotoFingerprint.IsDistinctive(hash)) return;
        // This runs from the outbox, possibly after a copy was uploaded: only an earlier photo can be the original.
        var addedAt = photo.AddedAt ?? DateTimeOffset.MaxValue;

        // Candidates share at least one 16-bit band with the new photo (any photo within 3 bits always does); the
        // exact distance is checked in memory. Same-host matches are fine: hosts reuse photos across their own listings.
        long m0 = PhotoFingerprint.BandMasks[0], m1 = PhotoFingerprint.BandMasks[1], m2 = PhotoFingerprint.BandMasks[2], m3 = PhotoFingerprint.BandMasks[3];
        long b0 = hash & m0, b1 = hash & m1, b2 = hash & m2, b3 = hash & m3;
        var candidates = await db.Properties.AsNoTracking()
            .Where(p => p.HostId != hostId && p.DeletedAt == null)
            .SelectMany(p => p.Images.Select(i => new { p.Id, p.Title, i.Fingerprint, i.AddedAt }))
            .Where(x => x.Fingerprint != null && x.AddedAt < addedAt &&
                        ((x.Fingerprint & m0) == b0 || (x.Fingerprint & m1) == b1 || (x.Fingerprint & m2) == b2 || (x.Fingerprint & m3) == b3))
            .Take(500).ToListAsync(ct);

        var match = candidates.Select(c => new { c.Id, c.Title, Distance = PhotoFingerprint.Distance(c.Fingerprint!.Value, hash) })
            .Where(c => c.Distance <= PhotoFingerprint.MatchDistance).OrderBy(c => c.Distance).FirstOrDefault();
        if (match is null) return;

        await RaiseOnceAsync("Property", propertyId, hostId, Rules.DuplicateListingPhoto, match.Distance <= 2 ? 75 : 60,
            $"A new photo matches one on another host's listing “{match.Title}” ({match.Id}); {match.Distance} of 64 fingerprint bits differ.", ct);
    }

    private Task<bool> HaveConfirmedBookingAsync(Guid guestId, Guid hostId, CancellationToken ct) =>
        db.Reservations.AnyAsync(r => r.GuestId == guestId && r.HostId == hostId && StayedStatuses.Contains(r.Status), ct);

    private static string Excerpt(string text)
    {
        var redacted = AssistantService.RedactPii(text).ReplaceLineEndings(" ");
        return redacted.Length > 200 ? redacted[..197] + "..." : redacted;
    }

    private static string Money(decimal amount, string currency) =>
        string.Create(CultureInfo.InvariantCulture, $"{amount:N0} {currency.Trim()}");

    private async Task RaiseOnceAsync(string subjectType, Guid subjectId, Guid? userId, string rule, int score, string details, CancellationToken ct)
    {
        if (await QueueOnceAsync(subjectType, subjectId, userId, rule, score, details, ct)) await db.SaveChangesAsync(ct);
    }

    /// <summary>Adds an alert unless the same rule fired for the same subject in the last day. Doesn't save.</summary>
    private async Task<bool> QueueOnceAsync(string subjectType, Guid subjectId, Guid? userId, string rule, int score, string details, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var dayAgo = now.AddDays(-1);
        if (db.FraudChecks.Local.Any(f => f.SubjectId == subjectId && f.RuleCode == rule)) return false;
        if (await db.FraudChecks.AnyAsync(f => f.SubjectId == subjectId && f.RuleCode == rule && f.CreatedAt >= dayAgo, ct)) return false;
        db.FraudChecks.Add(FraudCheck.Raise(subjectType, subjectId, userId, rule, score, RiskDecision.Review, details, now));
        return true;
    }
}
