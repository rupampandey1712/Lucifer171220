using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Application.Common;
using StaySphere.Application.Engagement;
using StaySphere.Application.Identity;
using StaySphere.Contracts.Hosting;
using StaySphere.Domain.Common;
using StaySphere.Domain.Hosting;

namespace StaySphere.Application.Hosting;

public interface ICleaningService
{
    Task<IReadOnlyList<CleanerDto>> CleanersAsync(CancellationToken ct);
    Task<Result<CleanerDto>> AddCleanerAsync(SaveCleanerRequest request, CancellationToken ct);
    Task<Result<CleanerDto>> UpdateCleanerAsync(Guid id, SaveCleanerRequest request, CancellationToken ct);
    Task<Result> RemoveCleanerAsync(Guid id, CancellationToken ct);
    Task<Result<CleanerDto>> RotateCleanerLinkAsync(Guid id, CancellationToken ct);

    Task<IReadOnlyList<CleaningSettingsDto>> SettingsAsync(CancellationToken ct);
    Task<Result<CleaningSettingsDto>> SaveSettingsAsync(Guid propertyId, SaveCleaningSettingsRequest request, CancellationToken ct);

    Task<Result<TurnoverScheduleDto>> ScheduleAsync(DateOnly? from, DateOnly? to, Guid? propertyId, CancellationToken ct);
    Task<Result<TurnoverDto>> UpdateTurnoverAsync(Guid id, UpdateTurnoverRequest request, CancellationToken ct);
    Task<Result<TurnoverDto>> CompleteTurnoverAsync(Guid id, TurnoverNoteRequest request, CancellationToken ct);

    /// <summary>The cleaner's own schedule, by their private link; null for an unknown or retired link.</summary>
    Task<CleanerScheduleDto?> CleanerScheduleAsync(string token, CancellationToken ct);
    Task<Result<CleanerJobDto>> CleanerStartAsync(string token, Guid jobId, CancellationToken ct);
    Task<Result<CleanerJobDto>> CleanerCompleteAsync(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct);
    Task<Result<CleanerJobDto>> CleanerReportIssueAsync(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct);
    Task<string?> CleanerCalendarAsync(string token, CancellationToken ct);
}

/// <summary>
/// Cleaning between stays. Hosts keep a small team of cleaners, set each listing's default cleaner, cleaning time, checklist
/// and pay, and see every turnover (planned by <see cref="TurnoverPlanner"/>) with the ones that need attention flagged:
/// nobody assigned, a same-day turnaround shorter than the cleaning takes, or a problem reported. Cleaners work from a
/// private link — no account — where they see their jobs, the address (close to the day), the checklist, and mark progress.
/// </summary>
public sealed class CleaningService(IAppDbContext db, ICurrentUser currentUser, ITurnoverPlanner planner, ISecretProtector protector,
    INotificationService notifications, IAuditLogger audit, IOptions<AppOptions> app, TimeProvider clock) : ICleaningService
{
    public const int MaxScheduleDays = 92;
    /// <summary>The address is shown to the cleaner only this close to the job.</summary>
    public const int AddressDays = 14;

    private static readonly Error CleanerNotFound = Error.NotFound("cleaner.not_found", "Cleaner not found.");
    private static readonly Error TurnoverNotFound = Error.NotFound("turnover.not_found", "Cleaning not found.");
    private static readonly TurnoverStatus[] Open = [TurnoverStatus.Scheduled, TurnoverStatus.Started];

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    // ---------------------------------------------------------------- team

    public async Task<IReadOnlyList<CleanerDto>> CleanersAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var cleaners = await db.Cleaners.AsNoTracking().Where(c => c.HostId == me && c.IsActive).OrderBy(c => c.Name).ToListAsync(ct);
        var ids = cleaners.Select(c => c.Id).ToList();
        var today = Today;
        var upcoming = await db.Turnovers.Where(t => t.CleanerId != null && ids.Contains(t.CleanerId.Value) && Open.Contains(t.Status) && t.Date >= today)
            .GroupBy(t => t.CleanerId!.Value).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        return cleaners.Select(c => ToDto(c, upcoming.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<Result<CleanerDto>> AddCleanerAsync(SaveCleanerRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        if (await db.Cleaners.CountAsync(c => c.HostId == me && c.IsActive, ct) >= Cleaner.MaxPerHost)
            return Error.Conflict("cleaner.limit", $"A team can have up to {Cleaner.MaxPerHost} cleaners.");
        var token = TokenHasher.GenerateToken();
        var created = Cleaner.Create(me, request.Name, request.Email, request.Phone, TokenHasher.Hash(token), protector.Protect(token), clock.GetUtcNow());
        if (created.IsFailure) return created.Error!;
        db.Cleaners.Add(created.Value);
        audit.Record("cleaning.cleaner_added", nameof(Cleaner), created.Value.Id.ToString());
        await db.SaveChangesAsync(ct);
        return ToDto(created.Value, 0);
    }

    public async Task<Result<CleanerDto>> UpdateCleanerAsync(Guid id, SaveCleanerRequest request, CancellationToken ct)
    {
        var cleaner = await OwnCleanerAsync(id, ct);
        if (cleaner is null) return CleanerNotFound;
        var updated = cleaner.Update(request.Name, request.Email, request.Phone, clock.GetUtcNow());
        if (updated.IsFailure) return updated.Error!;
        await db.SaveChangesAsync(ct);
        return (await CleanersAsync(ct)).First(c => c.Id == id);
    }

    public async Task<Result> RemoveCleanerAsync(Guid id, CancellationToken ct)
    {
        var cleaner = await OwnCleanerAsync(id, ct);
        if (cleaner is null) return CleanerNotFound;
        var now = clock.GetUtcNow();
        cleaner.Deactivate(now);
        // Their open jobs go back to the host to reassign; listings stop defaulting to them.
        var today = Today;
        foreach (var t in await db.Turnovers.Where(t => t.CleanerId == id && Open.Contains(t.Status) && t.Date >= today.AddDays(-TurnoverPlanner.LookBackDays)).ToListAsync(ct))
            t.Assign(null, now);
        var propertyIds = await db.CleaningSettings.Where(s => s.DefaultCleanerId == id).Select(s => s.PropertyId).ToListAsync(ct);
        foreach (var settings in await db.CleaningSettings.Where(s => propertyIds.Contains(s.PropertyId)).ToListAsync(ct))
            settings.Update(null, settings.DurationMinutes, settings.ChecklistItems, settings.Pay, now);
        audit.Record("cleaning.cleaner_removed", nameof(Cleaner), id.ToString());
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    public async Task<Result<CleanerDto>> RotateCleanerLinkAsync(Guid id, CancellationToken ct)
    {
        var cleaner = await OwnCleanerAsync(id, ct);
        if (cleaner is null) return CleanerNotFound;
        var token = TokenHasher.GenerateToken();
        cleaner.RotateAccess(TokenHasher.Hash(token), protector.Protect(token), clock.GetUtcNow());
        audit.Record("cleaning.cleaner_link_rotated", nameof(Cleaner), id.ToString());
        await db.SaveChangesAsync(ct);
        return (await CleanersAsync(ct)).First(c => c.Id == id);
    }

    private Task<Cleaner?> OwnCleanerAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        return db.Cleaners.FirstOrDefaultAsync(c => c.Id == id && c.HostId == me && c.IsActive, ct);
    }

    private CleanerDto ToDto(Cleaner c, int upcoming) =>
        new(c.Id, c.Name, c.Email, c.Phone, c.IsActive, $"/cleaning/{protector.Unprotect(c.AccessTokenCipher) ?? ""}", upcoming);

    // ---------------------------------------------------------------- listing settings

    public async Task<IReadOnlyList<CleaningSettingsDto>> SettingsAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var properties = await db.Properties.AsNoTracking().Where(p => p.HostId == me && p.DeletedAt == null).OrderBy(p => p.Title)
            .Select(p => new { p.Id, p.Title, p.Currency, p.CheckOutTime, p.CheckInTime }).ToListAsync(ct);
        var ids = properties.Select(p => p.Id).ToList();
        var settings = await db.CleaningSettings.AsNoTracking().Where(s => ids.Contains(s.PropertyId)).ToDictionaryAsync(s => s.PropertyId, ct);
        return properties.Select(p => ToDto(p.Id, p.Title, p.Currency, p.CheckOutTime, p.CheckInTime, settings.GetValueOrDefault(p.Id))).ToList();
    }

    public async Task<Result<CleaningSettingsDto>> SaveSettingsAsync(Guid propertyId, SaveCleaningSettingsRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var property = await db.Properties.AsNoTracking().FirstOrDefaultAsync(p => p.Id == propertyId && p.DeletedAt == null, ct);
        if (property is null || property.HostId != me) return Error.NotFound("property.not_found", "Listing not found.");
        if (request.DefaultCleanerId is { } cleanerId && !await db.Cleaners.AnyAsync(c => c.Id == cleanerId && c.HostId == me && c.IsActive, ct))
            return Error.Validation("cleaning.cleaner", "Choose a cleaner from your team.");

        var now = clock.GetUtcNow();
        var settings = await db.CleaningSettings.FirstOrDefaultAsync(s => s.PropertyId == propertyId, ct);
        if (settings is null)
        {
            settings = CleaningSettings.For(propertyId, now);
            db.CleaningSettings.Add(settings);
        }
        var previousDefault = settings.DefaultCleanerId;
        var updated = settings.Update(request.DefaultCleanerId, request.DurationMinutes, request.Checklist, request.Pay, now);
        if (updated.IsFailure) return updated.Error!;

        // Upcoming cleanings follow the new pay, and unassigned ones (or those still with the old default) the new default.
        var today = Today;
        foreach (var t in await db.Turnovers.Where(t => t.PropertyId == propertyId && Open.Contains(t.Status) && t.Date >= today).ToListAsync(ct))
        {
            t.UpdatePay(settings.Pay, now);
            if (t.CleanerId is null || (t.CleanerId == previousDefault && t.Status == TurnoverStatus.Scheduled)) t.Assign(settings.DefaultCleanerId, now);
        }

        await db.SaveChangesAsync(ct);
        return ToDto(property.Id, property.Title, property.Currency, property.CheckOutTime, property.CheckInTime, settings);
    }

    private static CleaningSettingsDto ToDto(Guid id, string title, string currency, TimeOnly checkOut, TimeOnly checkIn, CleaningSettings? s) =>
        new(id, title, s?.DefaultCleanerId, s?.DurationMinutes ?? CleaningSettings.DefaultDurationMinutes, s?.ChecklistItems ?? [], s?.Pay, currency,
            Time(checkOut), Time(checkIn));

    // ---------------------------------------------------------------- host schedule

    public async Task<Result<TurnoverScheduleDto>> ScheduleAsync(DateOnly? from, DateOnly? to, Guid? propertyId, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var today = Today;
        var start = from ?? today.AddDays(-1);
        var end = to ?? today.AddDays(30);
        if (end < start || end.DayNumber - start.DayNumber > MaxScheduleDays)
            return Error.Validation("cleaning.range", $"Choose a period of up to {MaxScheduleDays} days.");

        var listings = await db.Properties.AsNoTracking().Where(p => p.HostId == me && p.DeletedAt == null).Select(p => p.Id).ToListAsync(ct);
        if (propertyId is { } pid && !listings.Contains(pid)) return Error.NotFound("property.not_found", "Listing not found.");

        // The planning job runs every few minutes; planning on open as well means the host always sees today's calendar.
        foreach (var id in propertyId is { } one ? [one] : listings.Take(50)) await planner.PlanPropertyAsync(id, ct);

        var query = db.Turnovers.AsNoTracking().Where(t => t.HostId == me && t.Date >= start && t.Date <= end && t.Status != TurnoverStatus.Cancelled);
        if (propertyId is not null) query = query.Where(t => t.PropertyId == propertyId);
        var turnovers = await query.OrderBy(t => t.Date).ThenBy(t => t.PropertyId).Take(1000).ToListAsync(ct);
        var items = await ToDtosAsync(turnovers, ct);

        var monthStart = new DateTimeOffset(clock.GetUtcNow().Year, clock.GetUtcNow().Month, 1, 0, 0, 0, TimeSpan.Zero);
        var paid = await db.Turnovers.AsNoTracking()
            .Where(t => t.HostId == me && t.Status == TurnoverStatus.Done && t.CompletedAt >= monthStart && t.CleanerId != null)
            .GroupBy(t => new { CleanerId = t.CleanerId!.Value, t.Currency })
            .Select(g => new { g.Key.CleanerId, g.Key.Currency, Count = g.Count(), Amount = g.Sum(t => t.Pay ?? 0) }).ToListAsync(ct);
        var paidIds = paid.Select(p => p.CleanerId).Distinct().ToList();
        var names = await db.Cleaners.AsNoTracking().Where(c => paidIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var pay = paid.OrderBy(p => names.GetValueOrDefault(p.CleanerId)).Select(p =>
            new CleanerPayDto(p.CleanerId, names.GetValueOrDefault(p.CleanerId) ?? "Former cleaner", p.Count, p.Amount, p.Currency)).ToList();

        var open = items.Where(t => t.Status is nameof(TurnoverStatus.Scheduled) or nameof(TurnoverStatus.Started)).ToList();
        return new TurnoverScheduleDto(start, end, items, open.Count(t => t.CleanerId is null), open.Count(t => t.Tight),
            items.Count(t => t.IssueNote is not null), pay);
    }

    public async Task<Result<TurnoverDto>> UpdateTurnoverAsync(Guid id, UpdateTurnoverRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var turnover = await db.Turnovers.FirstOrDefaultAsync(t => t.Id == id && t.HostId == me, ct);
        if (turnover is null) return TurnoverNotFound;
        if (request.CleanerId is { } cleanerId && !await db.Cleaners.AnyAsync(c => c.Id == cleanerId && c.HostId == me && c.IsActive, ct))
            return Error.Validation("cleaning.cleaner", "Choose a cleaner from your team.");
        var now = clock.GetUtcNow();
        if (turnover.CleanerId != request.CleanerId)
        {
            var assigned = turnover.Assign(request.CleanerId, now);
            if (assigned.IsFailure) return assigned.Error!;
        }
        var noted = turnover.SetHostNote(request.HostNote, now);
        if (noted.IsFailure) return noted.Error!;
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([turnover], ct))[0];
    }

    public async Task<Result<TurnoverDto>> CompleteTurnoverAsync(Guid id, TurnoverNoteRequest request, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var turnover = await db.Turnovers.FirstOrDefaultAsync(t => t.Id == id && t.HostId == me, ct);
        if (turnover is null) return TurnoverNotFound;
        var done = turnover.Complete("host", request.Note, Today, clock.GetUtcNow());
        if (done.IsFailure) return done.Error!;
        await db.SaveChangesAsync(ct);
        return (await ToDtosAsync([turnover], ct))[0];
    }

    private async Task<IReadOnlyList<TurnoverDto>> ToDtosAsync(IReadOnlyList<Turnover> turnovers, CancellationToken ct)
    {
        var propertyIds = turnovers.Select(t => t.PropertyId).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.CheckOutTime, p.CheckInTime }).ToDictionaryAsync(p => p.Id, ct);
        var durations = await db.CleaningSettings.AsNoTracking().Where(s => propertyIds.Contains(s.PropertyId))
            .ToDictionaryAsync(s => s.PropertyId, s => s.DurationMinutes, ct);
        var cleanerIds = turnovers.Where(t => t.CleanerId != null).Select(t => t.CleanerId!.Value).Distinct().ToList();
        var cleaners = await db.Cleaners.AsNoTracking().Where(c => cleanerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var calendarIds = turnovers.Where(t => t.SourceCalendarId != null).Select(t => t.SourceCalendarId!.Value).Distinct().ToList();
        var calendars = await db.CalendarImports.AsNoTracking().Where(c => calendarIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, ct);
        var reservationIds = turnovers.Where(t => t.ReservationId != null).Select(t => t.ReservationId!.Value).Distinct().ToList();
        var guests = await db.Reservations.AsNoTracking().Where(r => reservationIds.Contains(r.Id))
            .Join(db.Users, r => r.GuestId, u => u.Id, (r, u) => new { r.Id, u.DisplayName }).ToDictionaryAsync(x => x.Id, x => x.DisplayName, ct);

        return turnovers.Select(t =>
        {
            var p = properties[t.PropertyId];
            var window = TurnoverMath.SameDayWindow(t.Date, t.NextCheckIn, p.CheckOutTime, p.CheckInTime);
            var duration = durations.GetValueOrDefault(t.PropertyId, CleaningSettings.DefaultDurationMinutes);
            var source = t.SourceCalendarId is { } cal ? calendars.GetValueOrDefault(cal, "Imported calendar") : "StaySphere";
            return new TurnoverDto(t.Id, t.PropertyId, p.Title, t.Date, Time(p.CheckOutTime), t.NextCheckIn, Time(p.CheckInTime), t.NextGuests,
                window is not null, window, window < duration, source, t.ReservationId is { } r ? guests.GetValueOrDefault(r) : null,
                t.CleanerId, t.CleanerId is { } c ? cleaners.GetValueOrDefault(c) : null, t.Status.ToString(), t.Pay, t.Currency, t.HostNote,
                t.IssueNote, t.IssueReportedAt, t.CompletedAt, t.CompletedBy, t.CompletionNote);
        }).ToList();
    }

    // ---------------------------------------------------------------- cleaner's private link

    private async Task<Cleaner?> CleanerByTokenAsync(string token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100) return null;
        var hash = TokenHasher.Hash(token);
        return await db.Cleaners.AsNoTracking().FirstOrDefaultAsync(c => c.AccessTokenHash == hash && c.IsActive, ct);
    }

    public async Task<CleanerScheduleDto?> CleanerScheduleAsync(string token, CancellationToken ct)
    {
        var cleaner = await CleanerByTokenAsync(token, ct);
        if (cleaner is null) return null;
        var today = Today;
        var jobs = await db.Turnovers.AsNoTracking()
            .Where(t => t.CleanerId == cleaner.Id && t.Status != TurnoverStatus.Cancelled && t.Date >= today.AddDays(-7) && t.Date <= today.AddDays(60))
            .OrderBy(t => t.Date).Take(200).ToListAsync(ct);
        var hostName = await db.Users.Where(u => u.Id == cleaner.HostId).Select(u => u.DisplayName).FirstAsync(ct);
        var calendarUrl = $"{app.Value.PublicWebUrl.TrimEnd('/')}/api/v1/cleaning/{Uri.EscapeDataString(token)}/calendar.ics";
        return new CleanerScheduleDto(cleaner.Name, hostName, await ToJobsAsync(jobs, today, ct), calendarUrl);
    }

    public Task<Result<CleanerJobDto>> CleanerStartAsync(string token, Guid jobId, CancellationToken ct) =>
        CleanerActAsync(token, jobId, (t, now) => t.Start(Today, now), null, ct);

    public Task<Result<CleanerJobDto>> CleanerCompleteAsync(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct) =>
        CleanerActAsync(token, jobId, (t, now) => t.Complete("cleaner", request.Note, Today, now),
            (cleaner, title, t) => notifications.NotifyAsync(t.HostId, "cleaning.done", $"{title} is ready",
                $"{cleaner} finished cleaning{(t.CompletionNote is null ? "." : $": “{Excerpt(t.CompletionNote)}”")}", "/host/cleaning", ct), ct);

    public Task<Result<CleanerJobDto>> CleanerReportIssueAsync(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct) =>
        CleanerActAsync(token, jobId, (t, now) => t.ReportIssue(request.Note ?? "", now),
            (cleaner, title, t) => notifications.NotifyAsync(t.HostId, "cleaning.issue", $"Problem reported at {title}",
                $"{cleaner}: “{Excerpt(t.IssueNote!)}”", "/host/cleaning", ct, email: true), ct);

    private async Task<Result<CleanerJobDto>> CleanerActAsync(string token, Guid jobId, Func<Turnover, DateTimeOffset, Result> act,
        Func<string, string, Turnover, Task>? notifyHost, CancellationToken ct)
    {
        var cleaner = await CleanerByTokenAsync(token, ct);
        if (cleaner is null) return TurnoverNotFound;
        var turnover = await db.Turnovers.FirstOrDefaultAsync(t => t.Id == jobId && t.CleanerId == cleaner.Id, ct);
        if (turnover is null) return TurnoverNotFound;
        var acted = act(turnover, clock.GetUtcNow());
        if (acted.IsFailure) return acted.Error!;
        await db.SaveChangesAsync(ct);
        if (notifyHost is not null)
        {
            var title = await db.Properties.Where(p => p.Id == turnover.PropertyId).Select(p => p.Title).FirstAsync(ct);
            await notifyHost(cleaner.Name, title, turnover);
        }
        return (await ToJobsAsync([turnover], Today, ct))[0];
    }

    public async Task<string?> CleanerCalendarAsync(string token, CancellationToken ct)
    {
        var cleaner = await CleanerByTokenAsync(token, ct);
        if (cleaner is null) return null;
        var today = Today;
        var jobs = await db.Turnovers.AsNoTracking()
            .Where(t => t.CleanerId == cleaner.Id && Open.Contains(t.Status) && t.Date >= today.AddDays(-7) && t.Date <= today.AddDays(TurnoverPlanner.HorizonDays))
            .OrderBy(t => t.Date).ToListAsync(ct);
        var propertyIds = jobs.Select(t => t.PropertyId).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.CheckOutTime, p.CheckInTime }).ToDictionaryAsync(p => p.Id, ct);
        var entries = jobs.Select(t =>
        {
            var p = properties[t.PropertyId];
            var by = t.NextCheckIn == t.Date ? $", done by {Time(p.CheckInTime)}" : "";
            return new ICalendarWriter.Entry($"{t.Id:N}@cleaning.staysphere", t.Date, t.Date.AddDays(1), $"Clean {p.Title} — from {Time(p.CheckOutTime)}{by}");
        });
        return ICalendarWriter.Write($"StaySphere cleaning — {cleaner.Name}", entries, clock.GetUtcNow());
    }

    private async Task<IReadOnlyList<CleanerJobDto>> ToJobsAsync(IReadOnlyList<Turnover> jobs, DateOnly today, CancellationToken ct)
    {
        var propertyIds = jobs.Select(t => t.PropertyId).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.Address, p.CheckOutTime, p.CheckInTime }).ToDictionaryAsync(p => p.Id, ct);
        var settings = await db.CleaningSettings.AsNoTracking().Where(s => propertyIds.Contains(s.PropertyId)).ToDictionaryAsync(s => s.PropertyId, ct);
        return jobs.Select(t =>
        {
            var p = properties[t.PropertyId];
            var s = settings.GetValueOrDefault(t.PropertyId);
            var showAddress = t.IsOpen && t.Date <= today.AddDays(AddressDays) && p.Address is not null;
            var address = showAddress
                ? string.Join(", ", new[] { p.Address!.Line1, p.Address.Line2, $"{p.Address.PostalCode} {p.Address.City}".Trim(), p.Address.Country }
                    .Where(x => !string.IsNullOrWhiteSpace(x)))
                : null;
            return new CleanerJobDto(t.Id, p.Title, address, t.Date, Time(p.CheckOutTime), t.NextCheckIn, Time(p.CheckInTime), t.NextGuests,
                t.NextCheckIn == t.Date, s?.DurationMinutes ?? CleaningSettings.DefaultDurationMinutes, s?.ChecklistItems ?? [], t.HostNote,
                t.Status.ToString(), t.IssueNote, t.CompletedAt, t.Pay, t.Currency);
        }).ToList();
    }

    private static string Time(TimeOnly t) => t.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string Excerpt(string text) => text.Length > 140 ? text[..137] + "..." : text;
}
