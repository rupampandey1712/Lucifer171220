using System.Globalization;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Application.Events;
using StaySphere.Application.Identity;
using StaySphere.Contracts.Events;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Hosting;

namespace StaySphere.Application.Hosting;

/// <summary>A stay that occupies a listing: a StaySphere booking, or a run of nights imported from another site's calendar.</summary>
public sealed record PlannedStay(DateOnly CheckIn, DateOnly CheckOut, int? Guests, Guid? ReservationId, Guid? SourceCalendarId);

/// <summary>What one checkout day needs: the stay that leaves and who arrives next.</summary>
public sealed record TurnoverPlan(DateOnly Date, PlannedStay Leaving, DateOnly? NextCheckIn, int? NextGuests);

public static class TurnoverMath
{
    /// <summary>
    /// One turnover per checkout day in [from, to]. A StaySphere booking wins over an imported stay leaving the same day
    /// (the import is usually our own booking echoed back by the other site).
    /// </summary>
    public static IReadOnlyList<TurnoverPlan> Plan(IEnumerable<PlannedStay> stays, DateOnly from, DateOnly to)
    {
        var all = stays.Where(s => s.CheckOut > s.CheckIn).OrderBy(s => s.CheckIn).ToList();
        return all.Where(s => s.CheckOut >= from && s.CheckOut <= to)
            .GroupBy(s => s.CheckOut)
            .Select(g =>
            {
                var leaving = g.OrderBy(s => s.ReservationId is null).First();
                var next = all.Where(s => s.CheckIn >= g.Key && s != leaving).OrderBy(s => s.CheckIn).ThenBy(s => s.ReservationId is null).FirstOrDefault();
                return new TurnoverPlan(g.Key, leaving, next?.CheckIn, next?.Guests);
            })
            .OrderBy(p => p.Date)
            .ToList();
    }

    /// <summary>Minutes between checkout and the next check-in when both are on the same day.</summary>
    public static int? SameDayWindow(DateOnly date, DateOnly? nextCheckIn, TimeOnly checkOut, TimeOnly checkIn) =>
        nextCheckIn == date ? Math.Max(0, (int)(checkIn - checkOut).TotalMinutes) : null;
}

public interface ITurnoverPlanner
{
    /// <summary>Brings one listing's turnovers in step with its calendar. Idempotent.</summary>
    Task<int> PlanPropertyAsync(Guid propertyId, CancellationToken ct);

    /// <summary>Scheduled job: plans every listing with stays coming up, tells cleaners about new jobs and reminds them the day before.</summary>
    Task<int> RunAsync(CancellationToken ct);
}

public sealed class TurnoverPlanner(IAppDbContext db, IEmailSender email, ISecretProtector protector, IOptions<AppOptions> app, TimeProvider clock,
    ILogger<TurnoverPlanner> logger) : ITurnoverPlanner
{
    /// <summary>Turnovers are planned for checkouts up to this many days ahead.</summary>
    public const int HorizonDays = 90;
    /// <summary>…and kept up to date this many days back, so a cleaning that ran late can still be finished.</summary>
    public const int LookBackDays = 2;
    /// <summary>Cleaners are told about jobs this far ahead.</summary>
    public const int NoticeDays = 30;

    private static readonly ReservationStatus[] Stayed = [ReservationStatus.Confirmed, ReservationStatus.Completed];

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<int> PlanPropertyAsync(Guid propertyId, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await PlanOnceAsync(propertyId, ct);
            }
            catch (DbUpdateException ex) when (attempt < 3)
            {
                // Planned at the same time elsewhere (the job and a host opening the schedule): start again from what's saved.
                logger.LogDebug(ex, "Turnover planning for {PropertyId} raced; retrying", propertyId);
                db.ChangeTracker.Clear();
            }
        }
    }

    private async Task<int> PlanOnceAsync(Guid propertyId, CancellationToken ct)
    {
        var today = Today;
        var from = today.AddDays(-LookBackDays);
        var to = today.AddDays(HorizonDays);
        var now = clock.GetUtcNow();

        var property = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId)
            .Select(p => new { p.Id, p.HostId, p.Currency, p.DeletedAt }).FirstOrDefaultAsync(ct);
        if (property is null) return 0;

        var stays = new List<PlannedStay>();
        if (property.DeletedAt is null)
        {
            // Stays checking in up to 30 days past the horizon still tell us who arrives after the last planned checkout.
            var bookings = await db.Reservations.AsNoTracking()
                .Where(r => r.PropertyId == propertyId && Stayed.Contains(r.Status) && r.CheckOut >= from && r.CheckIn <= to.AddDays(30))
                .Select(r => new { r.Id, r.CheckIn, r.CheckOut, r.Guests }).ToListAsync(ct);
            stays.AddRange(bookings.Select(b => new PlannedStay(b.CheckIn, b.CheckOut, b.Guests, b.Id, null)));

            // Imported stays: consecutive nights blocked by the same imported calendar (looking back far enough to see where a
            // long stay began).
            var imported = await db.Properties.AsNoTracking().Where(p => p.Id == propertyId).SelectMany(p => p.BlockedDates)
                .Where(b => b.SourceCalendarId != null && b.Date >= from.AddDays(-60) && b.Date <= to.AddDays(30))
                .Select(b => new { b.SourceCalendarId, b.Date }).ToListAsync(ct);
            foreach (var calendar in imported.GroupBy(b => b.SourceCalendarId!.Value))
                stays.AddRange(ICalendarWriter.Ranges(calendar.Select(b => b.Date))
                    .Select(r => new PlannedStay(r.Start, r.End, null, null, calendar.Key)));
        }

        var plans = TurnoverMath.Plan(stays, from, to).ToDictionary(p => p.Date);
        var existing = await db.Turnovers.Where(t => t.PropertyId == propertyId && t.Date >= from && t.Date <= to).ToListAsync(ct);
        var settings = await db.CleaningSettings.AsNoTracking().FirstOrDefaultAsync(s => s.PropertyId == propertyId, ct);
        Guid? defaultCleaner = settings?.DefaultCleanerId is { } id && await db.Cleaners.AnyAsync(c => c.Id == id && c.IsActive, ct) ? id : null;

        var changes = 0;
        foreach (var turnover in existing)
        {
            if (plans.TryGetValue(turnover.Date, out var plan))
            {
                if (turnover.Refresh(plan.Leaving.ReservationId, plan.Leaving.SourceCalendarId, plan.NextCheckIn, plan.NextGuests, now)) changes++;
                plans.Remove(turnover.Date);
            }
            else if (turnover.Cancel(now))
            {
                changes++;
            }
        }

        foreach (var plan in plans.Values)
        {
            var turnover = Turnover.Plan(propertyId, property.HostId, plan.Date, plan.Leaving.ReservationId, plan.Leaving.SourceCalendarId,
                defaultCleaner, settings?.Pay, property.Currency, now);
            turnover.Refresh(plan.Leaving.ReservationId, plan.Leaving.SourceCalendarId, plan.NextCheckIn, plan.NextGuests, now);
            db.Turnovers.Add(turnover);
            changes++;
        }

        if (changes > 0) await db.SaveChangesAsync(ct);
        return changes;
    }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var today = Today;
        var from = today.AddDays(-LookBackDays);
        var to = today.AddDays(HorizonDays);

        var propertyIds = await db.Reservations.Where(r => Stayed.Contains(r.Status) && r.CheckOut >= from && r.CheckOut <= to).Select(r => r.PropertyId)
            .Union(db.Properties.Where(p => p.BlockedDates.Any(b => b.SourceCalendarId != null && b.Date >= from.AddDays(-1) && b.Date <= to)).Select(p => p.Id))
            .Union(db.Turnovers.Where(t => t.Date >= from && t.Date <= to && (t.Status == TurnoverStatus.Scheduled || t.Status == TurnoverStatus.Started))
                .Select(t => t.PropertyId))
            .Distinct().Take(5000).ToListAsync(ct);

        var work = 0;
        foreach (var id in propertyIds)
        {
            try
            {
                work += await PlanPropertyAsync(id, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Turnover planning failed for listing {PropertyId}", id);
                db.ChangeTracker.Clear();
            }
        }

        work += await NotifyCleanersAsync(today, ct);
        return work;
    }

    /// <summary>One email per cleaner listing their new jobs, and one the day before each job.</summary>
    private async Task<int> NotifyCleanersAsync(DateOnly today, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var open = new[] { TurnoverStatus.Scheduled, TurnoverStatus.Started };
        var pending = await db.Turnovers
            .Where(t => t.CleanerId != null && open.Contains(t.Status) && t.Date >= today && t.Date <= today.AddDays(NoticeDays)
                        && (t.CleanerNotifiedAt == null || (t.ReminderSentAt == null && t.Date <= today.AddDays(1))))
            .OrderBy(t => t.Date).Take(2000).ToListAsync(ct);
        if (pending.Count == 0) return 0;

        var cleanerIds = pending.Select(t => t.CleanerId!.Value).Distinct().ToList();
        var cleaners = await db.Cleaners.AsNoTracking().Where(c => cleanerIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);
        var propertyIds = pending.Select(t => t.PropertyId).Distinct().ToList();
        var properties = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Title, p.CheckOutTime, p.CheckInTime }).ToDictionaryAsync(p => p.Id, ct);
        var web = app.Value.PublicWebUrl.TrimEnd('/');

        string Line(Turnover t)
        {
            var p = properties[t.PropertyId];
            var by = t.NextCheckIn == t.Date ? string.Create(CultureInfo.InvariantCulture, $", done by {p.CheckInTime:HH\\:mm} (next guests arrive)") : "";
            return string.Create(CultureInfo.InvariantCulture, $"<li><strong>{WebUtility.HtmlEncode(p.Title)}</strong> — {t.Date:ddd d MMM}, from {p.CheckOutTime:HH\\:mm}{by}</li>");
        }

        var sent = 0;
        foreach (var group in pending.GroupBy(t => t.CleanerId!.Value))
        {
            if (!cleaners.TryGetValue(group.Key, out var cleaner) || !cleaner.IsActive) continue;
            var fresh = group.Where(t => t.CleanerNotifiedAt == null).ToList();
            var due = group.Where(t => t.CleanerNotifiedAt != null && t.ReminderSentAt == null && t.Date <= today.AddDays(1)).ToList();
            // A job that is both new and due tomorrow needs only the one email.
            foreach (var t in fresh.Where(t => t.Date <= today.AddDays(1))) t.MarkReminderSent(now);

            if (cleaner.Email is not null && (fresh.Count > 0 || due.Count > 0) && protector.Unprotect(cleaner.AccessTokenCipher) is { } token)
            {
                var link = $"{web}/cleaning/{Uri.EscapeDataString(token)}";
                var heading = fresh.Count > 0 ? (fresh.Count == 1 ? "A new cleaning job" : $"{fresh.Count} new cleaning jobs") : "Cleaning tomorrow";
                var body = $"<p>Hi {WebUtility.HtmlEncode(cleaner.Name)},</p>"
                           + (fresh.Count > 0 ? $"<p>You've been booked to clean:</p><ul>{string.Concat(fresh.Select(Line))}</ul>" : "")
                           + (due.Count > 0 ? $"<p>A reminder for tomorrow:</p><ul>{string.Concat(due.Select(Line))}</ul>" : "")
                           + "<p>Your schedule has the address, the checklist and a button to mark each job done.</p>";
                try
                {
                    await email.SendAsync(new EmailMessage(cleaner.Email, $"StaySphere: {heading.ToLowerInvariant()}",
                        EmailTemplates.Layout(heading, body, link, "Open my schedule",
                            "You are receiving this email because a StaySphere host added you to their cleaning team.")), ct);
                    sent++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Couldn't email cleaner {CleanerId}", cleaner.Id);
                    continue; // try again on the next run
                }
            }

            foreach (var t in fresh) t.MarkCleanerNotified(now);
            foreach (var t in due) t.MarkReminderSent(now);
        }

        await db.SaveChangesAsync(ct);
        return sent;
    }
}

/// <summary>Bookings confirmed or cancelled change who checks out when: re-plan that listing's turnovers.</summary>
public sealed class TurnoverPlanningHandler(ITurnoverPlanner planner) :
    IIntegrationEventHandler<ReservationConfirmedEvent>,
    IIntegrationEventHandler<ReservationCancelledEvent>
{
    public Task HandleAsync(ReservationConfirmedEvent e, CancellationToken ct) => planner.PlanPropertyAsync(e.PropertyId, ct);
    public Task HandleAsync(ReservationCancelledEvent e, CancellationToken ct) => planner.PlanPropertyAsync(e.PropertyId, ct);
}
