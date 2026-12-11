namespace StaySphere.Contracts.Payments;

/// <summary>A tokenised card from the (fake) provider's client SDK, e.g. "tok_4242". Raw card numbers are never accepted.</summary>
public sealed record PayReservationRequest(string PaymentMethodToken);

public sealed record PaymentDto(Guid Id, Guid ReservationId, decimal Amount, string Currency, string Status, string Provider,
    string? CardLast4, string? FailureReason, decimal RefundedAmount, DateTimeOffset CreatedAt, string ReservationStatus);

public sealed record RefundRequest(decimal Amount, string Reason);

public sealed record EarningsSummaryDto(string Currency, decimal Gross, decimal PlatformFees, decimal Refunds, decimal Net,
    IReadOnlyList<LedgerLineDto> Lines);

public sealed record LedgerLineDto(Guid ReservationId, string Account, decimal Amount, string Currency, DateTimeOffset OccurredAt, string Description);

public sealed record FakeWebhookPayload(string EventId, string Type, string PaymentIntentId, Guid PaymentId, decimal Amount, string Currency, string? FailureReason);

public sealed record PayoutAccountRequest(string AccountHolder, string Iban, string Country);

/// <param name="PayoutsEnabled">False while provider onboarding (identity, bank account) is incomplete.</param>
/// <param name="Requirement">What the host still needs to do at the provider, if anything.</param>
public sealed record PayoutAccountDto(string AccountHolder, string MaskedAccount, string Country, bool PayoutsEnabled = true, string? Requirement = null);

public sealed record PayoutOnboardingDto(string Url);

public sealed record CurrencyBalanceDto(string Currency, decimal Available, decimal Pending, decimal PaidOut);

public sealed record PayoutDto(Guid Id, Guid HostId, string? HostName, decimal Amount, string Currency, string Status, string Destination,
    bool Automatic, string? FailureReason, DateTimeOffset CreatedAt, DateTimeOffset? PaidAt, int ReservationCount);

/// <param name="HostedOnboarding">True when bank details are collected by the payout provider (Stripe Connect) rather than a form here.</param>
public sealed record PayoutSummaryDto(PayoutAccountDto? Account, IReadOnlyList<CurrencyBalanceDto> Balances, IReadOnlyList<PayoutDto> Payouts,
    string Schedule, bool HostedOnboarding = false);

/// <summary>Split the cost of a paid booking with friends: one email per friend; shares are computed server-side.</summary>
public sealed record CreateSplitPaymentRequest(IReadOnlyList<string> Emails);

public sealed record SplitShareDto(Guid Id, string Email, decimal Amount, string Status, DateTimeOffset? PaidAt, bool Reimbursed,
    string? FailureReason);

/// <summary>The organizer's view of a split.</summary>
public sealed record SplitPaymentDto(Guid Id, Guid ReservationId, decimal Total, string Currency, decimal OrganizerAmount,
    decimal CollectedAmount, decimal ReimbursedAmount, bool CanChange, IReadOnlyList<SplitShareDto> Shares);

/// <summary>A share someone asked the current user to pay.</summary>
public sealed record MySplitShareDto(Guid ShareId, Guid ReservationId, string PropertyTitle, string? PropertyImageUrl, string City,
    DateOnly CheckIn, DateOnly CheckOut, string OrganizerName, decimal Amount, string Currency, string Status, string? FailureReason,
    string? CardLast4, DateTimeOffset? PaidAt);

public sealed record PaySplitShareRequest(string PaymentMethodToken);
