using Microsoft.EntityFrameworkCore;
using StaySphere.Application.Catalog;
using StaySphere.Domain.Catalog;
using StaySphere.Infrastructure.Persistence;

namespace StaySphere.Infrastructure.Analytics;

/// <summary>
/// One atomic upsert per counted event. It runs outside the change tracker, so it can't flush (or lose) whatever the
/// request's unit of work holds, and HOLDLOCK makes concurrent first-of-the-day events increment instead of colliding.
/// </summary>
public sealed class SqlListingActivityStore(AppDbContext db) : IListingActivityStore
{
    public Task IncrementAsync(Guid propertyId, DateOnly date, ListingActivity activity, CancellationToken ct)
    {
        var (views, checks) = activity == ListingActivity.View ? (1, 0) : (0, 1);
        var day = date.ToDateTime(TimeOnly.MinValue);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            MERGE [catalog].[ListingDailyStats] WITH (HOLDLOCK) AS t
            USING (SELECT {propertyId} AS PropertyId, CAST({day} AS date) AS [Date]) AS s
                ON t.PropertyId = s.PropertyId AND t.[Date] = s.[Date]
            WHEN MATCHED THEN UPDATE SET Views = t.Views + {views}, PriceChecks = t.PriceChecks + {checks}
            WHEN NOT MATCHED THEN INSERT (PropertyId, [Date], Views, PriceChecks) VALUES (s.PropertyId, s.[Date], {views}, {checks});
            """, ct);
    }
}
