using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StaySphere.Api.Common;
using StaySphere.Application.Catalog;

namespace StaySphere.Api.Controllers;

/// <summary>
/// A listing's iCal feed, for other booking sites to import. The secret token in the URL is the only credential (as on
/// every booking site); hosts can rotate it. Unknown tokens get a plain 404, the same as a rotated one.
/// </summary>
[ApiController]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.Anonymous)]
public sealed class CalendarFeedController(ICalendarSyncService calendars) : ControllerBase
{
    [HttpGet("/api/v1/calendar/{token}.ics")]
    [Produces("text/calendar")]
    public async Task<IActionResult> Feed(string token, CancellationToken ct)
    {
        var feed = await calendars.GetFeedAsync(token, ct);
        if (feed is null) return NotFound();
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex";
        return Content(feed, "text/calendar; charset=utf-8");
    }
}
