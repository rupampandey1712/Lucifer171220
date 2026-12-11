using StaySphere.Domain.Common;

namespace StaySphere.Domain.Catalog;

public enum CalendarSyncStatus { Pending, Ok, Failing }

/// <summary>
/// Another site's iCal feed for a listing (Airbnb, Booking.com, Vrbo, a personal calendar). Its bookings become blocked
/// dates here. The feed URL is a secret on most sites, so it is stored encrypted (the ciphertext is produced outside the
/// domain). A failed fetch never releases dates: the last good sync stays in force until the next one succeeds.
/// </summary>
public sealed class CalendarImport : AggregateRoot
{
    public const int MaxPerProperty = 5;
    public const int MaxNameLength = 60;
    /// <summary>After this many failures in a row the host is told the calendar has stopped syncing.</summary>
    public const int FailuresBeforeAlert = 3;
    public static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(30);
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(12);

    private CalendarImport() { }

    public Guid PropertyId { get; private set; }
    public string Name { get; private set; } = default!;
    public string UrlCipher { get; private set; } = default!;
    /// <summary>The feed's host name only (e.g. "www.airbnb.com"): safe to show without revealing the secret URL.</summary>
    public string UrlHost { get; private set; } = default!;
    public CalendarSyncStatus Status { get; private set; }
    public DateTimeOffset? LastAttemptAt { get; private set; }
    public DateTimeOffset? LastSyncedAt { get; private set; }
    public string? LastError { get; private set; }
    public int ConsecutiveFailures { get; private set; }
    public int EventCount { get; private set; }
    public int BlockedNights { get; private set; }
    public string? ETag { get; private set; }
    public DateTimeOffset? RemoteLastModified { get; private set; }
    /// <summary>The overlaps with StaySphere reservations the host was last told about, so each is reported once.</summary>
    public string? NotifiedConflicts { get; private set; }

    public static Result<CalendarImport> Create(Guid propertyId, string name, string urlHost, string urlCipher, DateTimeOffset now)
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxNameLength)
            return Error.Validation("calendar.name", $"Give the calendar a name of up to {MaxNameLength} characters.");
        return new CalendarImport
        {
            PropertyId = propertyId, Name = name, UrlHost = urlHost, UrlCipher = urlCipher, Status = CalendarSyncStatus.Pending,
            CreatedAt = now, UpdatedAt = now,
        };
    }

    /// <summary>When the job should next fetch it: every 30 minutes, backing off (up to 12 hours) while it keeps failing.</summary>
    public DateTimeOffset NextSyncAt =>
        LastAttemptAt is null ? DateTimeOffset.MinValue
        : LastAttemptAt.Value + (ConsecutiveFailures == 0 ? SyncInterval
            : TimeSpan.FromTicks(Math.Min(MaxBackoff.Ticks, SyncInterval.Ticks * (1L << Math.Min(ConsecutiveFailures, 10)))));

    public void Synced(int events, int blockedNights, string? etag, DateTimeOffset? lastModified, DateTimeOffset now)
    {
        Status = CalendarSyncStatus.Ok;
        LastAttemptAt = LastSyncedAt = UpdatedAt = now;
        LastError = null;
        ConsecutiveFailures = 0;
        EventCount = events;
        BlockedNights = blockedNights;
        ETag = etag;
        RemoteLastModified = lastModified;
    }

    /// <summary>The feed hasn't changed since the last sync (HTTP 304).</summary>
    public void Unchanged(DateTimeOffset now)
    {
        Status = CalendarSyncStatus.Ok;
        LastAttemptAt = LastSyncedAt = UpdatedAt = now;
        LastError = null;
        ConsecutiveFailures = 0;
    }

    /// <summary>Records a failed fetch. Returns true exactly when the host should now be told it has stopped syncing.</summary>
    public bool Failed(string error, DateTimeOffset now)
    {
        Status = CalendarSyncStatus.Failing;
        LastAttemptAt = UpdatedAt = now;
        LastError = error.Length > 300 ? error[..300] : error;
        ConsecutiveFailures++;
        return ConsecutiveFailures == FailuresBeforeAlert;
    }

    /// <summary>Remembers the reported overlaps; returns true when they changed and there is something new to tell.</summary>
    public bool ShouldReportConflicts(string conflictKey)
    {
        if (conflictKey == (NotifiedConflicts ?? "")) return false;
        NotifiedConflicts = conflictKey.Length == 0 ? null : conflictKey;
        return conflictKey.Length > 0;
    }
}

/// <summary>
/// The listing's own iCal feed for other sites to import. The feed URL carries a random token: only its SHA-256 hash is
/// used to look it up, and the token itself is kept encrypted so the host can copy the URL again. Rotating it cuts off
/// every site using the old URL.
/// </summary>
public sealed class CalendarExport
{
    private CalendarExport() { }

    public Guid PropertyId { get; private set; }
    public string TokenHash { get; private set; } = default!;
    public string TokenCipher { get; private set; } = default!;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? LastFetchedAt { get; private set; }

    public static CalendarExport For(Guid propertyId, string tokenHash, string tokenCipher, DateTimeOffset now) =>
        new() { PropertyId = propertyId, TokenHash = tokenHash, TokenCipher = tokenCipher, CreatedAt = now };

    public void Rotate(string tokenHash, string tokenCipher, DateTimeOffset now)
    {
        TokenHash = tokenHash;
        TokenCipher = tokenCipher;
        CreatedAt = now;
        LastFetchedAt = null;
    }

    public void Fetched(DateTimeOffset now) => LastFetchedAt = now;
}
