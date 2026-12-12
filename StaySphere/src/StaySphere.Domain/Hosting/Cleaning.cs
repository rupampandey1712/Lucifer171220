using StaySphere.Domain.Common;

namespace StaySphere.Domain.Hosting;

/// <summary>
/// Someone a host sends to clean between stays. Cleaners don't need a StaySphere account: they open their schedule with
/// a private link (the token is stored hashed, and encrypted so the host can copy the link again).
/// </summary>
public sealed class Cleaner : AggregateRoot
{
    public const int MaxPerHost = 20;

    private Cleaner() { }

    public Guid HostId { get; private set; }
    public string Name { get; private set; } = default!;
    public string? Email { get; private set; }
    public string? Phone { get; private set; }
    public string AccessTokenHash { get; private set; } = default!;
    public string AccessTokenCipher { get; private set; } = default!;
    public bool IsActive { get; private set; } = true;

    public static Result<Cleaner> Create(Guid hostId, string name, string? email, string? phone, string tokenHash, string tokenCipher, DateTimeOffset now)
    {
        var cleaner = new Cleaner { HostId = hostId, AccessTokenHash = tokenHash, AccessTokenCipher = tokenCipher, CreatedAt = now, UpdatedAt = now };
        var updated = cleaner.Update(name, email, phone, now);
        return updated.IsFailure ? updated.Error! : cleaner;
    }

    public Result Update(string name, string? email, string? phone, DateTimeOffset now)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length is < 1 or > 80) return Error.Validation("cleaner.name", "Enter a name of up to 80 characters.");
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        if (email is not null && (email.Length > 254 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@')))
            return Error.Validation("cleaner.email", "Enter a valid email address.");
        phone = string.IsNullOrWhiteSpace(phone) ? null : phone.Trim();
        if (phone?.Length > 40) return Error.Validation("cleaner.phone", "Phone numbers can be up to 40 characters.");
        (Name, Email, Phone, UpdatedAt) = (trimmed, email, phone, now);
        return Result.Success();
    }

    /// <summary>A new private link; the old one stops working.</summary>
    public void RotateAccess(string tokenHash, string tokenCipher, DateTimeOffset now) =>
        (AccessTokenHash, AccessTokenCipher, UpdatedAt) = (tokenHash, tokenCipher, now);

    /// <summary>Removed from the team: the link stops working and they get no new jobs. Past jobs keep their name.</summary>
    public void Deactivate(DateTimeOffset now) => (IsActive, UpdatedAt) = (false, now);
}

/// <summary>How a listing is turned over between stays: who cleans by default, how long it takes, what to do and the pay.</summary>
public sealed class CleaningSettings
{
    public const int MaxChecklistItems = 30;
    public const int MaxChecklistItemLength = 120;
    public const int DefaultDurationMinutes = 180;

    private CleaningSettings() { }

    public Guid PropertyId { get; private set; }
    public Guid? DefaultCleanerId { get; private set; }
    public int DurationMinutes { get; private set; } = DefaultDurationMinutes;
    /// <summary>One task per line.</summary>
    public string Checklist { get; private set; } = "";
    /// <summary>Paid per turnover, in the listing's currency.</summary>
    public decimal? Pay { get; private set; }
    public DateTimeOffset UpdatedAt { get; private set; }

    public IReadOnlyList<string> ChecklistItems => Checklist.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static CleaningSettings For(Guid propertyId, DateTimeOffset now) => new() { PropertyId = propertyId, UpdatedAt = now };

    public Result Update(Guid? defaultCleanerId, int durationMinutes, IEnumerable<string>? checklist, decimal? pay, DateTimeOffset now)
    {
        if (durationMinutes is < 30 or > 720) return Error.Validation("cleaning.duration", "A turnover takes between 30 minutes and 12 hours.");
        if (pay is < 0 or > 100_000) return Error.Validation("cleaning.pay", "Pay must be between 0 and 100,000.");
        var items = (checklist ?? []).Select(i => i?.Trim().ReplaceLineEndings(" ") ?? "").Where(i => i.Length > 0).ToList();
        if (items.Count > MaxChecklistItems) return Error.Validation("cleaning.checklist", $"A checklist can have up to {MaxChecklistItems} items.");
        if (items.Any(i => i.Length > MaxChecklistItemLength))
            return Error.Validation("cleaning.checklist", $"Checklist items can be up to {MaxChecklistItemLength} characters.");
        (DefaultCleanerId, DurationMinutes, Checklist, Pay, UpdatedAt) = (defaultCleanerId, durationMinutes, string.Join('\n', items), pay is null ? null : decimal.Round(pay.Value, 2), now);
        return Result.Success();
    }
}

public enum TurnoverStatus { Scheduled, Started, Done, Cancelled }

/// <summary>
/// Cleaning a listing between stays: due on the checkout day, after the checkout time and — when the next guests arrive
/// the same day — before their check-in. Planned automatically from confirmed bookings and from stays imported from other
/// sites' calendars, one per listing per checkout day.
/// </summary>
public sealed class Turnover : AggregateRoot
{
    public const int MaxNoteLength = 1000;

    private Turnover() { }

    public Guid PropertyId { get; private set; }
    public Guid HostId { get; private set; }
    /// <summary>The checkout day.</summary>
    public DateOnly Date { get; private set; }
    /// <summary>The StaySphere booking that checks out (null for a stay imported from another calendar).</summary>
    public Guid? ReservationId { get; private set; }
    /// <summary>The imported calendar the stay came from, when it isn't a StaySphere booking.</summary>
    public Guid? SourceCalendarId { get; private set; }
    /// <summary>When the next guests arrive, if a stay follows within the planning horizon.</summary>
    public DateOnly? NextCheckIn { get; private set; }
    public int? NextGuests { get; private set; }
    public Guid? CleanerId { get; private set; }
    public TurnoverStatus Status { get; private set; }
    public decimal? Pay { get; private set; }
    public string Currency { get; private set; } = default!;
    public string? HostNote { get; private set; }
    public string? IssueNote { get; private set; }
    public DateTimeOffset? IssueReportedAt { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? CompletedAt { get; private set; }
    /// <summary>"cleaner" or "host".</summary>
    public string? CompletedBy { get; private set; }
    public string? CompletionNote { get; private set; }
    /// <summary>When the assigned cleaner was told about this job (null: not yet, or reassigned since).</summary>
    public DateTimeOffset? CleanerNotifiedAt { get; private set; }
    public DateTimeOffset? ReminderSentAt { get; private set; }

    public bool IsOpen => Status is TurnoverStatus.Scheduled or TurnoverStatus.Started;

    public static Turnover Plan(Guid propertyId, Guid hostId, DateOnly date, Guid? reservationId, Guid? sourceCalendarId, Guid? cleanerId,
        decimal? pay, string currency, DateTimeOffset now) => new()
    {
        PropertyId = propertyId,
        HostId = hostId,
        Date = date,
        ReservationId = reservationId,
        SourceCalendarId = sourceCalendarId,
        CleanerId = cleanerId,
        Pay = pay,
        Currency = currency,
        Status = TurnoverStatus.Scheduled,
        CreatedAt = now,
        UpdatedAt = now,
    };

    /// <summary>Keeps the plan in step with the calendar: which stay checks out and who arrives next. True if anything changed.</summary>
    public bool Refresh(Guid? reservationId, Guid? sourceCalendarId, DateOnly? nextCheckIn, int? nextGuests, DateTimeOffset now)
    {
        var reopened = false;
        if (Status == TurnoverStatus.Cancelled)
        {
            Status = TurnoverStatus.Scheduled; // a stay checks out this day again (rebooked, or the import came back)
            reopened = true;
        }
        if (!reopened && ReservationId == reservationId && SourceCalendarId == sourceCalendarId && NextCheckIn == nextCheckIn && NextGuests == nextGuests)
            return false;
        (ReservationId, SourceCalendarId, NextCheckIn, NextGuests, UpdatedAt) = (reservationId, sourceCalendarId, nextCheckIn, nextGuests, now);
        return true;
    }

    /// <summary>No stay checks out this day any more (cancelled, or the imported stay disappeared). Finished cleanings stay.</summary>
    public bool Cancel(DateTimeOffset now)
    {
        if (!IsOpen) return false;
        (Status, UpdatedAt) = (TurnoverStatus.Cancelled, now);
        return true;
    }

    public Result Assign(Guid? cleanerId, DateTimeOffset now)
    {
        if (!IsOpen) return Error.Conflict("turnover.closed", "This cleaning is already done or cancelled.");
        if (CleanerId == cleanerId) return Result.Success();
        (CleanerId, CleanerNotifiedAt, ReminderSentAt, UpdatedAt) = (cleanerId, null, null, now);
        if (Status == TurnoverStatus.Started) { Status = TurnoverStatus.Scheduled; StartedAt = null; }
        return Result.Success();
    }

    public Result SetHostNote(string? note, DateTimeOffset now)
    {
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > MaxNoteLength) return Error.Validation("turnover.note", $"Notes can be up to {MaxNoteLength} characters.");
        (HostNote, UpdatedAt) = (note, now);
        return Result.Success();
    }

    public Result Start(DateOnly today, DateTimeOffset now)
    {
        var allowed = CheckCanWork(today);
        if (allowed.IsFailure) return allowed;
        if (Status == TurnoverStatus.Scheduled) (Status, StartedAt, UpdatedAt) = (TurnoverStatus.Started, now, now);
        return Result.Success();
    }

    /// <param name="by">"cleaner" or "host".</param>
    public Result Complete(string by, string? note, DateOnly today, DateTimeOffset now)
    {
        var allowed = CheckCanWork(today);
        if (allowed.IsFailure) return allowed;
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > MaxNoteLength) return Error.Validation("turnover.note", $"Notes can be up to {MaxNoteLength} characters.");
        StartedAt ??= now;
        (Status, CompletedAt, CompletedBy, CompletionNote, UpdatedAt) = (TurnoverStatus.Done, now, by, note, now);
        return Result.Success();
    }

    public Result ReportIssue(string note, DateTimeOffset now)
    {
        if (Status == TurnoverStatus.Cancelled) return Error.Conflict("turnover.closed", "This cleaning was cancelled.");
        note = note?.Trim() ?? "";
        if (note.Length is < 3 or > MaxNoteLength) return Error.Validation("turnover.issue", $"Describe the problem in 3 to {MaxNoteLength} characters.");
        (IssueNote, IssueReportedAt, UpdatedAt) = (note, now, now);
        return Result.Success();
    }

    /// <summary>The listing's pay changed: open cleanings follow it, finished ones keep what was agreed.</summary>
    public void UpdatePay(decimal? pay, DateTimeOffset now)
    {
        if (IsOpen && Pay != pay) (Pay, UpdatedAt) = (pay, now);
    }

    public void MarkCleanerNotified(DateTimeOffset now) => CleanerNotifiedAt = now;
    public void MarkReminderSent(DateTimeOffset now) => ReminderSentAt = now;

    // The checkout day is in the listing's local time, which can be a day either side of UTC.
    private Result CheckCanWork(DateOnly today)
    {
        if (!IsOpen) return Error.Conflict("turnover.closed", "This cleaning is already done or cancelled.");
        if (today < Date.AddDays(-1))
            return Error.Validation("turnover.too_early", $"This cleaning is on {Date:d MMM yyyy}, after the guests check out.");
        return Result.Success();
    }
}
