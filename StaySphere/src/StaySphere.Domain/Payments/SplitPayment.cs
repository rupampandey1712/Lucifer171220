using StaySphere.Domain.Common;

namespace StaySphere.Domain.Payments;

public enum SplitShareStatus
{
    /// <summary>Waiting for the invited friend to pay.</summary>
    Invited,
    /// <summary>A charge is in flight (or awaiting the provider's answer).</summary>
    Processing,
    Paid,
    /// <summary>The organizer withdrew the invitation; the organizer keeps covering this part.</summary>
    Cancelled,
    /// <summary>The trip was cancelled and the friend got their part of the refund.</summary>
    Refunded,
}

/// <summary>
/// "Split the cost" for a confirmed booking. The organizer has already paid the whole stay, so the host and the
/// booking never depend on friends paying. Each friend pays their share by card and the organizer is reimbursed
/// that amount from the original payment. Shares are an even split computed here, never sent by the client.
/// </summary>
public sealed class SplitPayment : AggregateRoot
{
    public const int MaxInvitees = 9;
    private readonly List<SplitShare> _shares = [];

    private SplitPayment() { }

    public Guid ReservationId { get; private set; }
    public Guid PaymentId { get; private set; }
    public Guid OrganizerId { get; private set; }
    public decimal Total { get; private set; }
    public string Currency { get; private set; } = default!;
    public IReadOnlyCollection<SplitShare> Shares => _shares;

    /// <summary>The organizer's own part: the total minus every friend's share still in the split (withdrawn ones fall back to them).</summary>
    public decimal OrganizerAmount => Total - _shares.Where(s => s.Status != SplitShareStatus.Cancelled).Sum(s => s.Amount);

    public static Result<SplitPayment> Create(Guid reservationId, Guid paymentId, Guid organizerId, string organizerEmail, decimal total,
        string currency, IReadOnlyCollection<string> inviteeEmails, DateTimeOffset now)
    {
        var emails = inviteeEmails.Select(e => e.Trim().ToLowerInvariant()).ToList();
        if (emails.Count is 0 or > MaxInvitees)
            return Error.Validation("split.size", $"Invite between 1 and {MaxInvitees} friends.");
        if (emails.Any(e => e.Length is < 3 or > 256 || !e.Contains('@', StringComparison.Ordinal)))
            return Error.Validation("split.email", "Enter valid email addresses.");
        if (emails.Distinct().Count() != emails.Count)
            return Error.Validation("split.duplicate", "Each friend can only be invited once.");
        if (emails.Contains(organizerEmail.Trim().ToLowerInvariant()))
            return Error.Validation("split.self", "You're already part of the split — invite your friends.");
        if (total <= 0) return Error.Validation("split.total", "Nothing to split.");

        // Even split rounded down to the cent; the organizer's part absorbs the remainder so the parts always add up.
        var people = emails.Count + 1;
        var each = Math.Floor(total / people * 100m) / 100m;
        if (each < 1m) return Error.Validation("split.too_small", "Each share must be at least 1.00.");

        var split = new SplitPayment
        {
            ReservationId = reservationId,
            PaymentId = paymentId,
            OrganizerId = organizerId,
            Total = total,
            Currency = currency,
            CreatedAt = now,
            UpdatedAt = now,
        };
        foreach (var email in emails) split._shares.Add(new SplitShare(split.Id, email, each));
        foreach (var share in split._shares) split.Raise(new SplitShareInvitedDomainEvent(split.Id, share.Id, reservationId, organizerId, share.Email, share.Amount, currency));
        return split;
    }

    public SplitShare? Find(Guid shareId) => _shares.FirstOrDefault(s => s.Id == shareId);

    public Result<SplitShare> BeginPayment(Guid shareId, Guid payerId, string payerEmail, DateTimeOffset now)
    {
        var share = Find(shareId);
        if (share is null || !string.Equals(share.Email, payerEmail.Trim(), StringComparison.OrdinalIgnoreCase))
            return Error.NotFound("split.share_not_found", "Share not found.");
        if (payerId == OrganizerId) return Error.Validation("split.self", "The organizer has already paid.");
        return share.Status switch
        {
            SplitShareStatus.Invited => Result<SplitShare>.Ok(share.Begin(payerId, now)),
            SplitShareStatus.Processing => Error.Conflict("split.processing", "This share is already being paid."),
            SplitShareStatus.Paid => Error.Conflict("split.paid", "This share is already paid."),
            _ => Error.Conflict("split.closed", "This share is no longer open."),
        };
    }

    public bool CompletePayment(Guid shareId, string providerPaymentId, string? cardLast4, DateTimeOffset now)
    {
        var share = Find(shareId);
        if (share is null || !share.MarkPaid(providerPaymentId, cardLast4, now)) return false;
        UpdatedAt = now;
        Raise(new SplitSharePaidDomainEvent(Id, share.Id, ReservationId, OrganizerId, share.PayerId!.Value, share.Amount, Currency));
        return true;
    }

    public bool FailPayment(Guid shareId, string reason, DateTimeOffset now)
    {
        var share = Find(shareId);
        if (share is null || !share.MarkFailed(reason)) return false;
        UpdatedAt = now;
        return true;
    }

    public Result CancelShare(Guid shareId, Guid actorId, DateTimeOffset now)
    {
        if (actorId != OrganizerId) return Error.Forbidden("split.not_organizer", "Only the organizer can change the split.");
        var share = Find(shareId);
        if (share is null) return Error.NotFound("split.share_not_found", "Share not found.");
        if (share.Status != SplitShareStatus.Invited) return Error.Conflict("split.share_locked", "Only unpaid invitations can be withdrawn.");
        share.Cancel();
        UpdatedAt = now;
        return Result.Success();
    }

    /// <summary>Unpaid invitations close when the trip is cancelled or has started.</summary>
    public void CloseOpenShares(DateTimeOffset now)
    {
        foreach (var share in _shares.Where(s => s.Status == SplitShareStatus.Invited)) share.Cancel();
        UpdatedAt = now;
    }

    public void RecordRefund(Guid shareId, decimal amount, DateTimeOffset now)
    {
        var share = Find(shareId);
        if (share is null || share.Status != SplitShareStatus.Paid) return;
        share.MarkRefunded(amount);
        UpdatedAt = now;
        Raise(new SplitShareRefundedDomainEvent(Id, share.Id, ReservationId, share.PayerId!.Value, amount, Currency));
    }

    /// <summary>
    /// Shares a cancellation refund in proportion to what each person paid. Returns each paid friend's part; the
    /// organizer gets the rest, so rounding never loses or invents a cent.
    /// </summary>
    public IReadOnlyList<(SplitShare Share, decimal Amount)> RefundParts(decimal refundAmount)
    {
        if (refundAmount <= 0 || Total <= 0) return [];
        var ratio = Math.Min(1m, refundAmount / Total);
        return _shares.Where(s => s.Status == SplitShareStatus.Paid)
            .Select(s => (s, Math.Round(s.Amount * ratio, 2, MidpointRounding.ToZero)))
            .Where(p => p.Item2 > 0)
            .ToList();
    }
}

public sealed class SplitShare : Entity
{
    private SplitShare() { }

    internal SplitShare(Guid splitPaymentId, string email, decimal amount)
    {
        SplitPaymentId = splitPaymentId;
        Email = email;
        Amount = amount;
        Status = SplitShareStatus.Invited;
    }

    public Guid SplitPaymentId { get; private set; }
    public string Email { get; private set; } = default!;
    public decimal Amount { get; private set; }
    public SplitShareStatus Status { get; private set; }
    public Guid? PayerId { get; private set; }
    /// <summary>Provider idempotency key and lookup id for the current charge attempt.</summary>
    public Guid? AttemptId { get; private set; }
    public DateTimeOffset? AttemptStartedAt { get; private set; }
    public string? ProviderPaymentId { get; private set; }
    public string? CardLast4 { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTimeOffset? PaidAt { get; private set; }
    /// <summary>True once the organizer got this share back from the original payment.</summary>
    public bool Reimbursed { get; private set; }
    public decimal RefundedAmount { get; private set; }

    internal SplitShare Begin(Guid payerId, DateTimeOffset now)
    {
        Status = SplitShareStatus.Processing;
        PayerId = payerId;
        AttemptId = Guid.CreateVersion7();
        AttemptStartedAt = now;
        FailureReason = null;
        return this;
    }

    internal bool MarkPaid(string providerPaymentId, string? cardLast4, DateTimeOffset now)
    {
        if (Status != SplitShareStatus.Processing) return false;
        Status = SplitShareStatus.Paid;
        ProviderPaymentId = providerPaymentId;
        CardLast4 = cardLast4;
        PaidAt = now;
        return true;
    }

    internal bool MarkFailed(string reason)
    {
        if (Status != SplitShareStatus.Processing) return false;
        Status = SplitShareStatus.Invited; // the friend can try another card
        FailureReason = reason.Length > 300 ? reason[..300] : reason;
        AttemptId = null;
        AttemptStartedAt = null;
        return true;
    }

    internal void Cancel() => Status = SplitShareStatus.Cancelled;

    public void MarkReimbursed() => Reimbursed = true;

    internal void MarkRefunded(decimal amount)
    {
        if (Status != SplitShareStatus.Paid) return;
        Status = SplitShareStatus.Refunded;
        RefundedAmount = amount;
    }
}

public sealed record SplitShareInvitedDomainEvent(Guid SplitPaymentId, Guid ShareId, Guid ReservationId, Guid OrganizerId, string Email, decimal Amount, string Currency) : IDomainEvent;
public sealed record SplitSharePaidDomainEvent(Guid SplitPaymentId, Guid ShareId, Guid ReservationId, Guid OrganizerId, Guid PayerId, decimal Amount, string Currency) : IDomainEvent;
public sealed record SplitShareRefundedDomainEvent(Guid SplitPaymentId, Guid ShareId, Guid ReservationId, Guid PayerId, decimal Amount, string Currency) : IDomainEvent;
