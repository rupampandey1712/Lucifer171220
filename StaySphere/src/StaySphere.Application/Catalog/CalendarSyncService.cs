using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Application.Engagement;
using StaySphere.Application.Identity;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;

namespace StaySphere.Application.Catalog;

public interface ICalendarSyncService
{
    Task<Result<CalendarSyncDto>> GetAsync(Guid propertyId, CancellationToken ct);
    Task<Result<CalendarSyncDto>> RotateExportAsync(Guid propertyId, CancellationToken ct);
    Task<Result<CalendarSyncDto>> AddImportAsync(Guid propertyId, AddCalendarImportRequest request, CancellationToken ct);
    Task<Result<CalendarSyncDto>> RemoveImportAsync(Guid propertyId, Guid importId, CancellationToken ct);
    Task<Result<CalendarSyncDto>> SyncNowAsync(Guid propertyId, Guid importId, CancellationToken ct);
    /// <summary>The listing's iCal feed for a valid export token, or null (unknown or rotated token, deleted listing).</summary>
    Task<string?> GetFeedAsync(string token, CancellationToken ct);
    /// <summary>Background job: syncs imported calendars that are due. Returns how many were fetched.</summary>
    Task<int> SyncDueAsync(CancellationToken ct);
}

/// <summary>
/// iCal calendar sync with other booking sites, so a host listing in several places isn't double-booked.
/// Import: each feed's busy periods become blocked dates tagged with that feed, which every availability check (search,
/// quotes, booking) already honours; a failed fetch or a response that isn't a calendar never releases dates.
/// Export: a secret, rotatable feed of StaySphere bookings and the host's own blocks (imported blocks are left out, so two
/// sites importing each other can't keep dates blocked forever). Feeds never include guest names.
/// </summary>
public sealed class CalendarSyncService(
    IAppDbContext db,
    ICurrentUser currentUser,
    ICalendarFetcher fetcher,
    ISecretProtector secrets,
    INotificationService notifications,
    ICacheService cache,
    IAuditLogger audit,
    IOptions<AppOptions> app,
    TimeProvider clock,
    ILogger<CalendarSyncService> logger) : ICalendarSyncService
{
    /// <summary>How far ahead imported bookings block dates, and how far the exported feed reaches.</summary>
    public const int HorizonDays = 730;
    public const int ExportPastDays = 30;
    public const int BatchSize = 100;
    public static readonly TimeSpan ManualSyncCooldown = TimeSpan.FromMinutes(1);
    public const string FailingNotice = "calendar.sync_failing";
    public const string ConflictNotice = "calendar.conflict";

    private static readonly Error PropertyNotFound = Error.NotFound("property.not_found", "Listing not found.");
    private static readonly Error ImportNotFound = Error.NotFound("calendar.not_found", "Calendar not found.");

    public async Task<Result<CalendarSyncDto>> GetAsync(Guid propertyId, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        return await ToDtoAsync(propertyId, ct);
    }

    public async Task<Result<CalendarSyncDto>> RotateExportAsync(Guid propertyId, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        var export = await db.CalendarExports.FirstOrDefaultAsync(e => e.PropertyId == propertyId, ct);
        var (hash, cipher) = NewToken();
        if (export is null) db.CalendarExports.Add(CalendarExport.For(propertyId, hash, cipher, clock.GetUtcNow()));
        else export.Rotate(hash, cipher, clock.GetUtcNow());
        audit.Record("calendar.export_rotated", nameof(Property), propertyId.ToString());
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(propertyId, ct);
    }

    public async Task<Result<CalendarSyncDto>> AddImportAsync(Guid propertyId, AddCalendarImportRequest request, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        var (url, error) = OutboundUrlPolicy.Validate(request.Url);
        if (url is null) return Error.Validation("calendar.url", error!);
        if (await db.CalendarImports.CountAsync(c => c.PropertyId == propertyId, ct) >= CalendarImport.MaxPerProperty)
            return Error.Conflict("calendar.limit", $"A listing can sync with up to {CalendarImport.MaxPerProperty} calendars.");

        var created = CalendarImport.Create(propertyId, request.Name ?? "", url.Host.ToLowerInvariant(), secrets.Protect(url.AbsoluteUri), clock.GetUtcNow());
        if (created.IsFailure) return created.Error!;
        db.CalendarImports.Add(created.Value);
        audit.Record("calendar.import_added", nameof(Property), propertyId.ToString(), new { host = created.Value.UrlHost });
        await db.SaveChangesAsync(ct);

        await SyncAsync(created.Value, ct); // first sync straight away, so the host sees at once whether the address works
        return await ToDtoAsync(propertyId, ct);
    }

    public async Task<Result<CalendarSyncDto>> RemoveImportAsync(Guid propertyId, Guid importId, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        var import = await db.CalendarImports.FirstOrDefaultAsync(c => c.Id == importId && c.PropertyId == propertyId, ct);
        if (import is null) return ImportNotFound;

        var property = await db.Properties.Include(p => p.BlockedDates).FirstAsync(p => p.Id == propertyId, ct);
        property.ReleaseImportedNights(import.Id);
        db.CalendarImports.Remove(import);
        audit.Record("calendar.import_removed", nameof(Property), propertyId.ToString(), new { host = import.UrlHost });
        await db.SaveChangesAsync(ct);
        await InvalidateAsync(propertyId, ct);
        return await ToDtoAsync(propertyId, ct);
    }

    public async Task<Result<CalendarSyncDto>> SyncNowAsync(Guid propertyId, Guid importId, CancellationToken ct)
    {
        var access = await CheckHostAsync(propertyId, ct);
        if (access.IsFailure) return access.Error!;
        var import = await db.CalendarImports.FirstOrDefaultAsync(c => c.Id == importId && c.PropertyId == propertyId, ct);
        if (import is null) return ImportNotFound;
        if (import.LastAttemptAt > clock.GetUtcNow() - ManualSyncCooldown)
            return new Error("calendar.cooldown", "This calendar was just synced. Try again in a minute.", ErrorType.TooManyRequests);
        await SyncAsync(import, ct);
        return await ToDtoAsync(propertyId, ct);
    }

    public async Task<int> SyncDueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var cutoff = now - CalendarImport.SyncInterval;
        // Candidates by the base interval in SQL; the per-calendar backoff is applied in memory.
        var due = (await db.CalendarImports
                .Where(c => c.LastAttemptAt == null || c.LastAttemptAt <= cutoff)
                .Where(c => db.Properties.Any(p => p.Id == c.PropertyId && p.DeletedAt == null))
                .OrderBy(c => c.LastAttemptAt).Take(BatchSize * 2).ToListAsync(ct))
            .Where(c => c.NextSyncAt <= now).Take(BatchSize).ToList();
        foreach (var import in due)
        {
            try
            {
                await SyncAsync(import, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Calendar sync failed unexpectedly. CalendarImportId={CalendarImportId}", import.Id);
                db.ResetTracking();
            }
        }

        return due.Count;
    }

    public async Task<string?> GetFeedAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) return null;
        var hash = Hash(token);
        var export = await db.CalendarExports.FirstOrDefaultAsync(e => e.TokenHash == hash, ct);
        if (export is null) return null;
        var property = await db.Properties.AsNoTracking().Where(p => p.Id == export.PropertyId && p.DeletedAt == null)
            .Select(p => new { p.Id, p.Title }).FirstOrDefaultAsync(ct);
        if (property is null) return null;

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var (from, to) = (today.AddDays(-ExportPastDays), today.AddDays(HorizonDays));
        var booked = await db.ReservationNights.AsNoTracking()
            .Where(n => n.PropertyId == property.Id && n.IsActive && n.Night >= from && n.Night < to)
            .Select(n => new { n.ReservationId, n.Night }).ToListAsync(ct);
        var blocked = await db.Properties.AsNoTracking().Where(p => p.Id == property.Id)
            .SelectMany(p => p.BlockedDates).Where(b => b.SourceCalendarId == null && b.Date >= from && b.Date < to)
            .Select(b => b.Date).ToListAsync(ct);

        var entries = booked.GroupBy(n => n.ReservationId)
            .SelectMany(g => ICalendarWriter.Ranges(g.Select(n => n.Night)).Select((r, i) =>
                new ICalendarWriter.Entry($"{g.Key:N}{(i == 0 ? "" : $"-{i}")}@staysphere", r.Start, r.End, "Reserved (StaySphere)")))
            .Concat(ICalendarWriter.Ranges(blocked).Select(r =>
                new ICalendarWriter.Entry($"block-{property.Id:N}-{r.Start:yyyyMMdd}@staysphere", r.Start, r.End, "Not available")))
            .OrderBy(e => e.Start).ToList();

        // Throttled bookkeeping: other sites poll often; one write per hour is plenty to show "last fetched".
        if (export.LastFetchedAt is null || export.LastFetchedAt < clock.GetUtcNow().AddHours(-1))
        {
            export.Fetched(clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }

        return ICalendarWriter.Write($"{property.Title} (StaySphere)", entries, clock.GetUtcNow());
    }

    /// <summary>Fetches one feed and applies it. Never throws for feed problems: they're recorded on the import.</summary>
    private async Task SyncAsync(CalendarImport import, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rawUrl = secrets.Unprotect(import.UrlCipher);
        if (rawUrl is null || !Uri.TryCreate(rawUrl, UriKind.Absolute, out var url))
        {
            await FailAsync(import, "The saved address can't be read any more. Remove this calendar and add it again.", ct);
            return;
        }

        var fetched = await fetcher.FetchAsync(url, import.ETag, import.RemoteLastModified, ct);
        if (!fetched.Success)
        {
            await FailAsync(import, fetched.Error ?? "The calendar couldn't be fetched.", ct);
            return;
        }
        if (fetched.NotModified)
        {
            import.Unchanged(now);
            await db.SaveChangesAsync(ct);
            return;
        }

        var parsed = ICalendarReader.Parse(fetched.Body ?? "");
        if (!parsed.IsValid)
        {
            await FailAsync(import, parsed.Error!, ct);
            return;
        }

        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var horizon = today.AddDays(HorizonDays);
        var nights = new HashSet<DateOnly>();
        foreach (var e in parsed.Events)
            for (var d = e.Start < today ? today : e.Start; d < e.End && d < horizon; d = d.AddDays(1))
                nights.Add(d);

        var property = await db.Properties.Include(p => p.BlockedDates).FirstAsync(p => p.Id == import.PropertyId, ct);
        var (added, removed) = property.SyncImportedNights(import.Id, nights);
        import.Synced(parsed.Events.Count, nights.Count, fetched.ETag, fetched.LastModified, now);

        // Busy elsewhere on nights already booked here: a double booking that has to be sorted out by hand.
        var conflicts = ICalendarWriter.Ranges(await db.ReservationNights.AsNoTracking()
            .Where(n => n.PropertyId == import.PropertyId && n.IsActive && nights.Contains(n.Night)).Select(n => n.Night).ToListAsync(ct)).ToList();
        var conflictKey = string.Join(",", conflicts.Select(c => $"{c.Start:yyyyMMdd}-{c.End:yyyyMMdd}"));
        var report = import.ShouldReportConflicts(conflictKey);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Most likely the host blocked one of these dates at the same moment; the next sync picks it up cleanly.
            logger.LogWarning(ex, "Calendar sync couldn't save. CalendarImportId={CalendarImportId}", import.Id);
            db.ResetTracking();
            return;
        }

        if (added + removed > 0) await InvalidateAsync(import.PropertyId, ct);
        logger.LogInformation("Calendar synced. CalendarImportId={CalendarImportId}, Events={Events}, Added={Added}, Removed={Removed}, Conflicts={Conflicts}",
            import.Id, parsed.Events.Count, added, removed, conflicts.Count);

        if (report)
        {
            var hostId = property.HostId;
            var dates = string.Join("; ", conflicts.Take(5).Select(c => $"{c.Start:d MMM yyyy} to {c.End:d MMM yyyy}"));
            await notifications.NotifyAsync(hostId, ConflictNotice, $"Possible double booking: {property.Title}",
                $"\"{import.Name}\" shows a booking for {dates}, but these nights are also booked on StaySphere. Contact the guests to sort it out.",
                SyncLink(import.PropertyId), ct, email: true);
        }
    }

    private async Task FailAsync(CalendarImport import, string error, CancellationToken ct)
    {
        var alert = import.Failed(error, clock.GetUtcNow());
        await db.SaveChangesAsync(ct);
        logger.LogWarning("Calendar sync failed. CalendarImportId={CalendarImportId}, Host={Host}, Error={Error}", import.Id, import.UrlHost, error);
        if (!alert) return;
        var property = await db.Properties.AsNoTracking().Where(p => p.Id == import.PropertyId).Select(p => new { p.HostId, p.Title }).FirstAsync(ct);
        await notifications.NotifyAsync(property.HostId, FailingNotice, $"Calendar sync stopped: {property.Title}",
            $"We couldn't read \"{import.Name}\" ({import.UrlHost}) the last {CalendarImport.FailuresBeforeAlert} times: {error} Dates it blocked stay blocked until it works again.",
            SyncLink(import.PropertyId), ct, email: true);
    }

    private async Task<CalendarSyncDto> ToDtoAsync(Guid propertyId, CancellationToken ct)
    {
        var export = await db.CalendarExports.FirstOrDefaultAsync(e => e.PropertyId == propertyId, ct);
        string token;
        if (export is null || secrets.Unprotect(export.TokenCipher) is not { } existing)
        {
            // First visit (or the encryption key changed): issue a feed URL.
            var (hash, cipher) = NewToken(out token);
            if (export is null) db.CalendarExports.Add(CalendarExport.For(propertyId, hash, cipher, clock.GetUtcNow()));
            else export.Rotate(hash, cipher, clock.GetUtcNow());
            await db.SaveChangesAsync(ct);
        }
        else token = existing;

        var imports = await db.CalendarImports.AsNoTracking().Where(c => c.PropertyId == propertyId).OrderBy(c => c.CreatedAt).ToListAsync(ct);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var importedNights = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId).SelectMany(p => p.BlockedDates)
            .Where(b => b.SourceCalendarId != null && b.Date >= today).Select(b => new { b.SourceCalendarId, b.Date }).ToListAsync(ct);
        var booked = (await db.ReservationNights.AsNoTracking().Where(n => n.PropertyId == propertyId && n.IsActive && n.Night >= today)
            .Select(n => n.Night).ToListAsync(ct)).ToHashSet();

        var dtos = imports.Select(c => new CalendarImportDto(c.Id, c.Name, c.UrlHost, c.Status.ToString(), c.LastSyncedAt, c.LastAttemptAt, c.LastError,
            c.EventCount, c.BlockedNights,
            ICalendarWriter.Ranges(importedNights.Where(n => n.SourceCalendarId == c.Id && booked.Contains(n.Date)).Select(n => n.Date))
                .Select(r => new CalendarRangeDto(r.Start, r.End)).ToList())).ToList();
        return new CalendarSyncDto(propertyId, FeedUrl(token), export?.LastFetchedAt, dtos);
    }

    private string FeedUrl(string token) => $"{app.Value.PublicWebUrl.TrimEnd('/')}/api/v1/calendar/{token}.ics";

    private static string SyncLink(Guid propertyId) => $"/host/properties/{propertyId}/calendar-sync";

    private (string Hash, string Cipher) NewToken() => NewToken(out _);

    private (string Hash, string Cipher) NewToken(out string token)
    {
        token = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (Hash(token), secrets.Protect(token));
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private async Task InvalidateAsync(Guid propertyId, CancellationToken ct)
    {
        await cache.RemoveAsync(CacheKeys.Property(propertyId), ct);
        await cache.RemoveAsync(CacheKeys.Availability(propertyId), ct);
    }

    private async Task<Result> CheckHostAsync(Guid propertyId, CancellationToken ct)
    {
        var property = await db.Properties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == propertyId && p.DeletedAt == null, ct);
        if (property is null) return PropertyNotFound;
        return AccessRules.CanManageProperty(currentUser, property)
            ? Result.Success()
            : Error.Forbidden("property.forbidden", "You can only manage your own listings.");
    }
}
