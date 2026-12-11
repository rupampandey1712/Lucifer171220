using StaySphere.Domain.Common;

namespace StaySphere.Domain.Engagement;

public enum PriceAlertStatus
{
    Active,
    /// <summary>Check-in has arrived; nothing left to watch.</summary>
    Expired,
    /// <summary>The listing can no longer be booked (unpublished, deleted, or the stay no longer fits it).</summary>
    Ended,
}

public enum PriceAlertTrigger
{
    PriceDrop,
    DatesAvailable,
}

/// <summary>
/// A guest watching one stay (listing + dates + guests). The price is always re-quoted server-side; the guest hears about
/// a meaningful drop (or a fall below their own target) and about unavailable dates opening up, never twice for the same news.
/// </summary>
public sealed class PriceAlert : AggregateRoot
{
    /// <summary>A drop must be at least this much below the last price we told the guest about.</summary>
    public const decimal MinimumDrop = 0.05m;
    public const int MaxActivePerUser = 20;

    private PriceAlert() { }

    public Guid UserId { get; private set; }
    public Guid PropertyId { get; private set; }
    public DateOnly CheckIn { get; private set; }
    public DateOnly CheckOut { get; private set; }
    public int Guests { get; private set; }
    public string Currency { get; private set; } = default!;
    /// <summary>The total when the guest started watching.</summary>
    public decimal BaselineTotal { get; private set; }
    /// <summary>The price the guest last heard about (baseline until the first alert): the next drop is measured from here.</summary>
    public decimal ReferenceTotal { get; private set; }
    public decimal? TargetTotal { get; private set; }
    public decimal CurrentTotal { get; private set; }
    public decimal LowestTotal { get; private set; }
    public bool Available { get; private set; }
    public PriceAlertStatus Status { get; private set; }
    public DateTimeOffset LastCheckedAt { get; private set; }
    public DateTimeOffset? LastNotifiedAt { get; private set; }
    public int NotificationCount { get; private set; }

    public static Result<PriceAlert> Create(Guid userId, Guid propertyId, DateOnly checkIn, DateOnly checkOut, int guests, decimal total,
        string currency, bool available, decimal? targetTotal, DateTimeOffset now)
    {
        if (checkIn <= DateOnly.FromDateTime(now.UtcDateTime))
            return Error.Validation("alert.dates", "Pick dates in the future to watch a price.");
        if (total <= 0) return Error.Validation("alert.total", "This stay has no price to watch.");
        if (targetTotal is { } t && (t <= 0 || t >= total))
            return Error.Validation("alert.target", "A target price must be above zero and below today's total.");

        return new PriceAlert
        {
            UserId = userId,
            PropertyId = propertyId,
            CheckIn = checkIn,
            CheckOut = checkOut,
            Guests = guests,
            Currency = currency,
            BaselineTotal = total,
            ReferenceTotal = total,
            TargetTotal = targetTotal,
            CurrentTotal = total,
            LowestTotal = total,
            Available = available,
            Status = PriceAlertStatus.Active,
            LastCheckedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>Records a fresh quote and returns what (if anything) the guest should be told.</summary>
    public PriceAlertTrigger? Observe(decimal total, string currency, bool available, DateTimeOffset now)
    {
        if (Status != PriceAlertStatus.Active) return null;
        if (DateOnly.FromDateTime(now.UtcDateTime) >= CheckIn)
        {
            Status = PriceAlertStatus.Expired;
            UpdatedAt = now;
            return null;
        }

        var wasAvailable = Available;
        var previous = CurrentTotal;
        LastCheckedAt = now;
        UpdatedAt = now;
        if (!string.Equals(currency, Currency, StringComparison.Ordinal))
        {
            // The host changed the listing's currency: start over from the new price rather than compare apples and pears.
            Currency = currency;
            BaselineTotal = ReferenceTotal = LowestTotal = CurrentTotal = total;
            Available = available;
            return null;
        }

        CurrentTotal = total;
        LowestTotal = Math.Min(LowestTotal, total);
        Available = available;
        if (!available) return null; // a cheaper price for dates you can't book is no news

        PriceAlertTrigger? trigger = null;
        var meaningfulDrop = total <= ReferenceTotal * (1 - MinimumDrop);
        var crossedTarget = TargetTotal is { } target && total <= target && previous > target;
        if (meaningfulDrop || crossedTarget) trigger = PriceAlertTrigger.PriceDrop;
        else if (!wasAvailable) trigger = PriceAlertTrigger.DatesAvailable;
        if (trigger is null) return null;

        var heardBefore = ReferenceTotal;
        ReferenceTotal = total;
        LastNotifiedAt = now;
        NotificationCount++;
        Raise(new PriceAlertTriggeredDomainEvent(Id, UserId, PropertyId, CheckIn, CheckOut, Guests, heardBefore, total, Currency, trigger.Value));
        return trigger;
    }

    public void End(DateTimeOffset now)
    {
        if (Status != PriceAlertStatus.Active) return;
        Status = PriceAlertStatus.Ended;
        UpdatedAt = now;
    }
}

public sealed record PriceAlertTriggeredDomainEvent(Guid AlertId, Guid UserId, Guid PropertyId, DateOnly CheckIn, DateOnly CheckOut, int Guests,
    decimal PreviousTotal, decimal NewTotal, string Currency, PriceAlertTrigger Trigger) : IDomainEvent;
