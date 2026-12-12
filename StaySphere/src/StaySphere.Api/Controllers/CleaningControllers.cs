using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StaySphere.Api.Common;
using StaySphere.Application.Hosting;
using StaySphere.Contracts.Hosting;

namespace StaySphere.Api.Controllers;

/// <summary>Cleaning between stays: the turnover schedule, the host's cleaning team and each listing's cleaning settings.</summary>
[Route("api/v{version:apiVersion}/host/cleaning")]
[Authorize(Policy = Policies.CanManageProperty)]
public sealed class HostCleaningController(ICleaningService cleaning) : ApiControllerBase
{
    /// <summary>Turnovers between <paramref name="from"/> and <paramref name="to"/> (default: yesterday to 30 days ahead; up to 92 days).</summary>
    [HttpGet("turnovers")]
    public async Task<ActionResult<TurnoverScheduleDto>> Schedule([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] Guid? propertyId,
        CancellationToken ct) => FromResult(await cleaning.ScheduleAsync(from, to, propertyId, ct));

    /// <summary>Assign a cleaner (null: nobody) and leave a note for them.</summary>
    [HttpPut("turnovers/{id:guid}")]
    public async Task<ActionResult<TurnoverDto>> Update(Guid id, UpdateTurnoverRequest request, CancellationToken ct) =>
        FromResult(await cleaning.UpdateTurnoverAsync(id, request, ct));

    [HttpPost("turnovers/{id:guid}/complete")]
    public async Task<ActionResult<TurnoverDto>> Complete(Guid id, TurnoverNoteRequest request, CancellationToken ct) =>
        FromResult(await cleaning.CompleteTurnoverAsync(id, request, ct));

    /// <summary>The team, with each cleaner's private schedule link.</summary>
    [HttpGet("cleaners")]
    public async Task<ActionResult<IReadOnlyList<CleanerDto>>> Cleaners(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return Ok(await cleaning.CleanersAsync(ct));
    }

    [HttpPost("cleaners")]
    public async Task<ActionResult<CleanerDto>> AddCleaner(SaveCleanerRequest request, CancellationToken ct) =>
        FromResult(await cleaning.AddCleanerAsync(request, ct));

    [HttpPut("cleaners/{id:guid}")]
    public async Task<ActionResult<CleanerDto>> UpdateCleaner(Guid id, SaveCleanerRequest request, CancellationToken ct) =>
        FromResult(await cleaning.UpdateCleanerAsync(id, request, ct));

    /// <summary>Removes a cleaner: their link stops working and their open jobs become unassigned.</summary>
    [HttpDelete("cleaners/{id:guid}")]
    public async Task<IActionResult> RemoveCleaner(Guid id, CancellationToken ct) => FromResult(await cleaning.RemoveCleanerAsync(id, ct));

    /// <summary>A new private link for the cleaner; the old one stops working.</summary>
    [HttpPost("cleaners/{id:guid}/link/rotate")]
    public async Task<ActionResult<CleanerDto>> RotateLink(Guid id, CancellationToken ct) => FromResult(await cleaning.RotateCleanerLinkAsync(id, ct));

    [HttpGet("settings")]
    public async Task<ActionResult<IReadOnlyList<CleaningSettingsDto>>> Settings(CancellationToken ct) => Ok(await cleaning.SettingsAsync(ct));

    /// <summary>A listing's default cleaner, cleaning time, checklist and pay. Upcoming cleanings follow the new pay and default.</summary>
    [HttpPut("settings/{propertyId:guid}")]
    public async Task<ActionResult<CleaningSettingsDto>> SaveSettings(Guid propertyId, SaveCleaningSettingsRequest request, CancellationToken ct) =>
        FromResult(await cleaning.SaveSettingsAsync(propertyId, request, ct));
}

/// <summary>
/// A cleaner's schedule, opened with the private link their host shares (no account). The token in the URL is the only
/// credential; an unknown, rotated or removed link is a plain 404.
/// </summary>
[Route("api/v{version:apiVersion}/cleaning/{token}")]
[AllowAnonymous]
[EnableRateLimiting(RateLimitPolicies.Anonymous)]
public sealed class CleanerScheduleController(ICleaningService cleaning) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<CleanerScheduleDto>> Schedule(string token, CancellationToken ct)
    {
        NoStore();
        var schedule = await cleaning.CleanerScheduleAsync(token, ct);
        return schedule is null ? NotFound() : Ok(schedule);
    }

    [HttpPost("jobs/{jobId:guid}/start")]
    public async Task<ActionResult<CleanerJobDto>> Start(string token, Guid jobId, CancellationToken ct)
    {
        NoStore();
        return FromResult(await cleaning.CleanerStartAsync(token, jobId, ct));
    }

    [HttpPost("jobs/{jobId:guid}/complete")]
    public async Task<ActionResult<CleanerJobDto>> Complete(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct)
    {
        NoStore();
        return FromResult(await cleaning.CleanerCompleteAsync(token, jobId, request, ct));
    }

    /// <summary>Tell the host about a problem (something broken, missing or dirty beyond a normal clean). The host is emailed.</summary>
    [HttpPost("jobs/{jobId:guid}/issue")]
    public async Task<ActionResult<CleanerJobDto>> Issue(string token, Guid jobId, TurnoverNoteRequest request, CancellationToken ct)
    {
        NoStore();
        return FromResult(await cleaning.CleanerReportIssueAsync(token, jobId, request, ct));
    }

    /// <summary>The cleaner's upcoming jobs as an iCal feed for their phone's calendar.</summary>
    [HttpGet("calendar.ics")]
    [Produces("text/calendar")]
    public async Task<IActionResult> Calendar(string token, CancellationToken ct)
    {
        NoStore();
        var feed = await cleaning.CleanerCalendarAsync(token, ct);
        return feed is null ? NotFound() : Content(feed, "text/calendar; charset=utf-8");
    }

    private void NoStore()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Robots-Tag"] = "noindex";
        Response.Headers["Referrer-Policy"] = "no-referrer";
    }
}
