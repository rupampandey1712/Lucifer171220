using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Contracts.Payments;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Common;
using StaySphere.Domain.Payments;

namespace StaySphere.Application.Payments;

public interface ISplitPaymentService
{
    Task<Result<SplitPaymentDto>> CreateAsync(Guid reservationId, CreateSplitPaymentRequest request, CancellationToken ct);
    /// <summary>The organizer's split for a booking, or null when the cost isn't split.</summary>
    Task<Result<SplitPaymentDto?>> GetAsync(Guid reservationId, CancellationToken ct);
    Task<Result<SplitPaymentDto>> CancelShareAsync(Guid reservationId, Guid shareId, CancellationToken ct);
    Task<IReadOnlyList<MySplitShareDto>> ListMineAsync(CancellationToken ct);
    Task<Result<MySplitShareDto>> PayShareAsync(Guid shareId, PaySplitShareRequest request, CancellationToken ct);
    /// <summary>Settles charges the provider hadn't answered yet, retries reimbursements and closes stale invitations.</summary>
    Task<int> ReconcileAsync(CancellationToken ct);
    /// <summary>
    /// Part of refunding a cancelled split booking: reimburses the organizer for paid shares still owed, closes open
    /// invitations and refunds each friend their proportional part. Returns those parts' total; the caller refunds the
    /// rest to the organizer. Fails (and the caller's event is retried) while a friend's charge is still in flight.
    /// </summary>
    Task<Result<decimal>> RefundFriendsAsync(SplitPayment split, Payment payment, decimal refundAmount, CancellationToken ct);
}

public sealed class SplitPaymentService(
    IAppDbContext db,
    IPaymentProvider provider,
    ICurrentUser currentUser,
    IAuditLogger audit,
    TimeProvider clock,
    ILogger<SplitPaymentService> logger) : ISplitPaymentService
{
    /// <summary>Friends can still pay their part for a while after the trip; settling up often happens afterwards.</summary>
    public const int PayAfterCheckoutDays = 60;

    private static readonly Error NotFound = Error.NotFound("reservation.not_found", "Reservation not found.");
    private static readonly Error ShareNotFound = Error.NotFound("split.share_not_found", "Share not found.");

    public async Task<Result<SplitPaymentDto>> CreateAsync(Guid reservationId, CreateSplitPaymentRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var reservation = await db.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reservationId, ct);
        if (reservation is null || reservation.GuestId != me) return NotFound;
        if (reservation.Status != ReservationStatus.Confirmed || Today() > reservation.CheckOut)
            return Error.Conflict("split.not_open", "Only confirmed, upcoming or ongoing stays can be split.");
        if (await db.SplitPayments.AnyAsync(s => s.ReservationId == reservationId, ct))
            return Error.Conflict("split.exists", "This booking is already split.");

        var payment = await db.Payments.AsNoTracking().Include(p => p.Refunds)
            .FirstOrDefaultAsync(p => p.ReservationId == reservationId && p.Status == PaymentStatus.Succeeded, ct);
        if (payment is null || payment.Refunds.Count > 0)
            return Error.Conflict("split.payment", "This booking can't be split because its payment has changed.");

        var myEmail = await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstAsync(ct);
        var split = SplitPayment.Create(reservationId, payment.Id, me, myEmail, payment.Amount, payment.Currency, request.Emails, clock.GetUtcNow());
        if (split.IsFailure) return split.Error!;
        db.SplitPayments.Add(split.Value);
        audit.Record("split.created", nameof(SplitPayment), split.Value.Id.ToString(), new { reservationId, friends = request.Emails.Count });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (db.IsUniqueViolation(ex))
        {
            return Error.Conflict("split.exists", "This booking is already split.");
        }

        return ToDto(split.Value, reservation);
    }

    public async Task<Result<SplitPaymentDto?>> GetAsync(Guid reservationId, CancellationToken ct)
    {
        var reservation = await db.Reservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reservationId, ct);
        if (reservation is null || (reservation.GuestId != currentUser.UserId && !currentUser.IsStaff())) return NotFound;
        var split = await db.SplitPayments.AsNoTracking().Include(s => s.Shares).FirstOrDefaultAsync(s => s.ReservationId == reservationId, ct);
        return split is null ? Result<SplitPaymentDto?>.Ok(null) : ToDto(split, reservation);
    }

    public async Task<Result<SplitPaymentDto>> CancelShareAsync(Guid reservationId, Guid shareId, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var split = await db.SplitPayments.Include(s => s.Shares).FirstOrDefaultAsync(s => s.ReservationId == reservationId, ct);
        if (split is null || split.OrganizerId != me) return NotFound;
        var cancelled = split.CancelShare(shareId, me, clock.GetUtcNow());
        if (cancelled.IsFailure) return cancelled.Error!;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("split.changed", "Your friend is paying right now. Refresh and try again.");
        }

        var reservation = await db.Reservations.AsNoTracking().FirstAsync(r => r.Id == reservationId, ct);
        return ToDto(split, reservation);
    }

    public async Task<IReadOnlyList<MySplitShareDto>> ListMineAsync(CancellationToken ct)
    {
        var email = await MyEmailAsync(ct);
        var rows = await (
                from share in db.SplitPayments.SelectMany(s => s.Shares)
                where share.Email == email && share.Status != SplitShareStatus.Cancelled
                join split in db.SplitPayments on share.SplitPaymentId equals split.Id
                join r in db.Reservations on split.ReservationId equals r.Id
                orderby r.CheckIn descending
                select new
                {
                    Share = share,
                    split.Currency,
                    r.Id, r.CheckIn, r.CheckOut,
                    Property = db.Properties.Where(p => p.Id == r.PropertyId).Select(p => new
                    {
                        p.Title, City = p.Address != null ? p.Address.City : "",
                        Image = p.Images.OrderBy(i => i.SortOrder).Select(i => i.ThumbnailUrl).FirstOrDefault(),
                    }).First(),
                    Organizer = db.Users.Where(u => u.Id == split.OrganizerId).Select(u => u.DisplayName).First(),
                })
            .AsNoTracking().Take(100).ToListAsync(ct);
        return rows.Select(x => ToMine(x.Share, x.Id, x.Property.Title, x.Property.Image, x.Property.City, x.CheckIn, x.CheckOut,
            x.Organizer, x.Currency)).ToList();
    }

    public async Task<Result<MySplitShareDto>> PayShareAsync(Guid shareId, PaySplitShareRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var email = await MyEmailAsync(ct);
        var split = await db.SplitPayments.Include(s => s.Shares).FirstOrDefaultAsync(s => s.Shares.Any(x => x.Id == shareId), ct);
        if (split is null) return ShareNotFound;
        var reservation = await db.Reservations.AsNoTracking().FirstAsync(r => r.Id == split.ReservationId, ct);
        if (reservation.Status is not (ReservationStatus.Confirmed or ReservationStatus.Completed) ||
            Today() > reservation.CheckOut.AddDays(PayAfterCheckoutDays))
            return Error.Conflict("split.closed", "This trip can no longer be paid for.");

        var begun = split.BeginPayment(shareId, me, email, clock.GetUtcNow());
        if (begun.IsFailure) return begun.Error!;
        var share = begun.Value;
        try
        {
            await db.SaveChangesAsync(ct); // claims the share: a second card can't be charged for the same part
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("split.processing", "This share is already being paid.");
        }

        ChargeResult charge;
        try
        {
            // The attempt id is the provider's idempotency key: a retry of this attempt can never charge twice.
            charge = await provider.ChargeAsync(new ChargeRequest(share.AttemptId!.Value, share.Amount, split.Currency, request.PaymentMethodToken,
                $"split-{share.AttemptId}"), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Payment provider call failed for split share {ShareId}; leaving it for reconciliation", share.Id);
            charge = new ChargeResult(ChargeStatus.Pending, null, null, null);
        }

        await ApplyChargeAsync(split, share, charge, ct);
        await db.SaveChangesAsync(ct);
        if (charge.Status == ChargeStatus.Declined)
            return new Error("payment.declined", charge.FailureReason ?? "Your card was declined.", ErrorType.PaymentRequired);

        var info = await db.Properties.AsNoTracking().Where(p => p.Id == reservation.PropertyId).Select(p => new
        {
            p.Title, City = p.Address != null ? p.Address.City : "",
            Image = p.Images.OrderBy(i => i.SortOrder).Select(i => i.ThumbnailUrl).FirstOrDefault(),
        }).FirstAsync(ct);
        var organizer = await db.Users.Where(u => u.Id == split.OrganizerId).Select(u => u.DisplayName).FirstAsync(ct);
        return ToMine(share, reservation.Id, info.Title, info.Image, info.City, reservation.CheckIn, reservation.CheckOut, organizer, split.Currency);
    }

    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var changed = 0;

        // 1. Charges the provider didn't answer at once (timeouts, async confirmation).
        var stuckBefore = now.AddMinutes(-1);
        var processing = await db.SplitPayments.Include(s => s.Shares)
            .Where(s => s.Shares.Any(x => x.Status == SplitShareStatus.Processing && x.AttemptStartedAt < stuckBefore))
            .OrderBy(s => s.UpdatedAt).Take(25).ToListAsync(ct);
        foreach (var split in processing)
        {
            foreach (var share in split.Shares.Where(x => x.Status == SplitShareStatus.Processing && x.AttemptStartedAt < stuckBefore).ToList())
            {
                var status = await provider.GetStatusAsync(share.AttemptId!.Value, ct);
                if (status is null || status.Status == ChargeStatus.Pending)
                {
                    if (status is null && share.AttemptStartedAt < now.AddMinutes(-30))
                        status = new ChargeResult(ChargeStatus.Declined, null, "Payment could not be confirmed.", null);
                    else continue;
                }

                await ApplyChargeAsync(split, share, status, ct);
            }

            changed += await SaveQuietlyAsync(ct);
        }

        // 2. Friends paid but the organizer's reimbursement failed at the provider: retry it.
        var owed = await db.SplitPayments.Include(s => s.Shares)
            .Where(s => s.Shares.Any(x => x.Status == SplitShareStatus.Paid && !x.Reimbursed))
            .Where(s => db.Reservations.Any(r => r.Id == s.ReservationId &&
                                                 (r.Status == ReservationStatus.Confirmed || r.Status == ReservationStatus.Completed)))
            .OrderBy(s => s.UpdatedAt).Take(25).ToListAsync(ct);
        foreach (var split in owed)
        {
            var payment = await db.Payments.Include(p => p.Refunds).FirstAsync(p => p.Id == split.PaymentId, ct);
            foreach (var share in split.Shares.Where(x => x.Status == SplitShareStatus.Paid && !x.Reimbursed).ToList())
                await ReimburseAsync(payment, share, ct);
            changed += await SaveQuietlyAsync(ct);
        }

        // 3. Invitations nobody can pay any more: the trip was cancelled, or the payment window closed.
        var lastPayable = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-PayAfterCheckoutDays);
        var stale = await db.SplitPayments.Include(s => s.Shares)
            .Where(s => s.Shares.Any(x => x.Status == SplitShareStatus.Invited))
            .Where(s => db.Reservations.Any(r => r.Id == s.ReservationId &&
                                                 ((r.Status != ReservationStatus.Confirmed && r.Status != ReservationStatus.Completed) || r.CheckOut < lastPayable)))
            .Take(50).ToListAsync(ct);
        foreach (var split in stale) split.CloseOpenShares(now);
        if (stale.Count > 0) changed += await SaveQuietlyAsync(ct);

        return changed;
    }

    public async Task<Result<decimal>> RefundFriendsAsync(SplitPayment split, Payment payment, decimal refundAmount, CancellationToken ct)
    {
        if (split.Shares.Any(s => s.Status == SplitShareStatus.Processing))
            return new Error("split.processing", "A friend's payment is still being confirmed.", ErrorType.Unavailable);

        var now = clock.GetUtcNow();
        split.CloseOpenShares(now);

        // The organizer must have been reimbursed for every paid share first, or the proportional refunds below
        // would hand back money the platform never held for them.
        foreach (var share in split.Shares.Where(s => s.Status == SplitShareStatus.Paid && !s.Reimbursed).ToList())
        {
            if (!await ReimburseAsync(payment, share, ct))
                return new Error("split.reimbursement", "A reimbursement is still being processed.", ErrorType.Unavailable);
        }

        var refunded = 0m;
        foreach (var (share, amount) in split.RefundParts(refundAmount))
        {
            // Deterministic idempotency key: a retried cancellation can't refund a friend twice.
            var result = await provider.RefundAsync(share.ProviderPaymentId!, amount, $"split-refund-{share.Id}", ct);
            if (!result.Succeeded)
            {
                logger.LogError("Refund of split share {ShareId} failed at provider: {Reason}", share.Id, result.FailureReason);
                return new Error("refund.failed", "The refund could not be processed. It will be retried.", ErrorType.Unavailable);
            }

            split.RecordRefund(share.Id, amount, now);
            refunded += amount;
        }

        // Shares refunded on an earlier, partly failed attempt still count towards what friends got back.
        refunded = split.Shares.Where(s => s.Status == SplitShareStatus.Refunded).Sum(s => s.RefundedAmount);
        return refunded;
    }

    private async Task ApplyChargeAsync(SplitPayment split, SplitShare share, ChargeResult charge, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        switch (charge.Status)
        {
            case ChargeStatus.Succeeded:
                if (!split.CompletePayment(share.Id, charge.ProviderPaymentId ?? share.AttemptId!.Value.ToString("N"), charge.CardLast4, now)) return;
                audit.Record("split.share_paid", nameof(SplitPayment), split.Id.ToString(), new { shareId = share.Id, share.Amount }, share.PayerId);
                var reservation = await db.Reservations.AsNoTracking().FirstAsync(r => r.Id == split.ReservationId, ct);
                if (reservation.Status is ReservationStatus.Confirmed or ReservationStatus.Completed)
                {
                    var payment = await db.Payments.Include(p => p.Refunds).FirstAsync(p => p.Id == split.PaymentId, ct);
                    await ReimburseAsync(payment, share, ct);
                }
                else
                {
                    // The trip was cancelled while this charge was in flight: never keep a friend's money for it.
                    var refund = await provider.RefundAsync(share.ProviderPaymentId!, share.Amount, $"split-refund-{share.Id}", ct);
                    if (refund.Succeeded) split.RecordRefund(share.Id, share.Amount, now);
                    else logger.LogError("Refund of split share {ShareId} for a cancelled trip failed: {Reason}", share.Id, refund.FailureReason);
                }

                break;
            case ChargeStatus.Declined:
                split.FailPayment(share.Id, charge.FailureReason ?? "Your card was declined.", now);
                break;
            case ChargeStatus.Pending:
            default:
                break; // stays Processing; ReconcileAsync asks the provider later
        }
    }

    /// <summary>Gives the organizer back what a friend paid, from the original payment.</summary>
    private async Task<bool> ReimburseAsync(Payment payment, SplitShare share, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var refund = payment.RequestRefund(share.Amount, "Split: a friend paid their share", now, reimbursement: true);
        if (refund.IsFailure)
        {
            logger.LogError("Cannot reimburse split share {ShareId}: {Error}", share.Id, refund.Error!.Message);
            return false;
        }

        var result = await provider.RefundAsync(payment.ProviderPaymentId!, share.Amount, $"split-reimburse-{share.Id}", ct);
        if (!result.Succeeded)
        {
            payment.FailRefund(refund.Value.Id);
            logger.LogWarning("Reimbursement for split share {ShareId} failed at provider: {Reason}; will retry", share.Id, result.FailureReason);
            return false;
        }

        payment.CompleteRefund(refund.Value.Id, result.ProviderRefundId!, now);
        share.MarkReimbursed();
        return true;
    }

    private async Task<int> SaveQuietlyAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return 1;
        }
        catch (DbUpdateConcurrencyException)
        {
            db.ResetTracking(); // a request or another replica handled it concurrently; next run picks up what's left
            return 0;
        }
    }

    private async Task<string> MyEmailAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var email = await db.Users.Where(u => u.Id == me).Select(u => u.Email).FirstAsync(ct);
        return email.Trim().ToLowerInvariant();
    }

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private SplitPaymentDto ToDto(SplitPayment s, Reservation r)
    {
        var shares = s.Shares.OrderBy(x => x.Email, StringComparer.Ordinal)
            .Select(x => new SplitShareDto(x.Id, x.Email, x.Amount, x.Status.ToString(), x.PaidAt, x.Reimbursed, x.FailureReason)).ToList();
        var collected = s.Shares.Where(x => x.Status is SplitShareStatus.Paid or SplitShareStatus.Refunded).Sum(x => x.Amount);
        var reimbursed = s.Shares.Where(x => x.Reimbursed).Sum(x => x.Amount);
        return new SplitPaymentDto(s.Id, s.ReservationId, s.Total, s.Currency, s.OrganizerAmount, collected, reimbursed,
            r.Status == ReservationStatus.Confirmed, shares);
    }

    private static MySplitShareDto ToMine(SplitShare s, Guid reservationId, string title, string? image, string city, DateOnly checkIn,
        DateOnly checkOut, string organizer, string currency) =>
        new(s.Id, reservationId, title, image, city, checkIn, checkOut, organizer, s.Amount, currency, s.Status.ToString(), s.FailureReason,
            s.CardLast4, s.PaidAt);
}
