using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.FeatureManagement;
using StaySphere.Api.Common;
using StaySphere.Application.Booking;
using StaySphere.Application.Payments;
using StaySphere.Contracts;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Payments;
using StaySphere.Domain.Common;

namespace StaySphere.Api.Controllers;

[Route("api/v{version:apiVersion}/reservations")]
[Authorize]
public sealed class ReservationsController(IReservationService reservations, IPaymentService payments, ITripPlanService tripPlans,
    ISplitPaymentService splits, Application.Catalog.IArrivalGuideService arrival, IFeatureManager features) : ApiControllerBase
{
    /// <summary>Day-by-day plan for a confirmed, upcoming stay (generated on first view), with bookable experiences when that feature is on.</summary>
    [HttpGet("{id:guid}/trip-plan")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<TripPlanDto>> TripPlan(Guid id, CancellationToken ct) =>
        FromResult(await tripPlans.GetAsync(id, await features.IsEnabledAsync("Experiences"), ct));

    /// <summary>Plans the stay again (e.g. after the forecast or available experiences changed).</summary>
    [HttpPost("{id:guid}/trip-plan/regenerate")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<TripPlanDto>> RegenerateTripPlan(Guid id, CancellationToken ct) =>
        FromResult(await tripPlans.RegenerateAsync(id, await features.IsEnabledAsync("Experiences"), ct));

    /// <summary>
    /// Creates a 10-minute hold. Requires an Idempotency-Key and the signed quote token from POST /properties/{id}/quote.
    /// Returns 409 if the dates were taken concurrently (database-enforced) or the price changed.
    /// </summary>
    [HttpPost]
    [Idempotent("reservations.create")]
    [ProducesResponseType(typeof(ReservationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReservationDto>> Create(CreateReservationRequest request, CancellationToken ct) =>
        Created(await reservations.CreateHoldAsync(request, ct), r => $"/api/v1/reservations/{r.Id}");

    [HttpGet]
    public async Task<ActionResult<PagedResult<ReservationDto>>> Mine([FromQuery] string? scope, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) => Ok(await reservations.ListMineAsync(scope, page, pageSize, ct));

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ReservationDto>> Get(Guid id, CancellationToken ct) => FromResult(await reservations.GetAsync(id, ct));

    [HttpPost("{id:guid}/cancel/preview")]
    public async Task<ActionResult<CancellationPreviewDto>> PreviewCancel(Guid id, CancellationToken ct) =>
        FromResult(await reservations.PreviewCancellationAsync(id, ct));

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = Policies.CanManageReservation)]
    [Idempotent("reservations.cancel")]
    public async Task<ActionResult<ReservationDto>> Cancel(Guid id, CancelReservationRequest request, CancellationToken ct) =>
        FromResult(await reservations.CancelAsync(id, request.Reason, ct));

    /// <summary>
    /// Pays for a held reservation with a provider token (e.g. tok_4242). Idempotency-Key is mandatory: the same key never
    /// charges twice and replays the original response. 402 = declined; 200 with status Pending = awaiting provider.
    /// </summary>
    [HttpPost("{id:guid}/payment")]
    [Idempotent("reservations.payment")]
    [EnableRateLimiting(RateLimitPolicies.Payment)]
    [ProducesResponseType(typeof(PaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status402PaymentRequired)]
    public async Task<ActionResult<PaymentDto>> Pay(Guid id, PayReservationRequest request, CancellationToken ct) =>
        FromResult(await payments.PayAsync(id, request, Request.Headers[IdempotentAttribute.HeaderName].ToString(), ct));

    [HttpGet("{id:guid}/payment")]
    public async Task<ActionResult<PaymentDto>> GetPayment(Guid id, CancellationToken ct) => FromResult(await payments.GetForReservationAsync(id, ct));

    /// <summary>
    /// Splits the cost of a paid, confirmed booking with friends (by email). Shares are an even split computed server-side;
    /// the organizer is reimbursed as each friend pays. The booking itself never depends on friends paying.
    /// </summary>
    [HttpPost("{id:guid}/split")]
    [EnableRateLimiting(RateLimitPolicies.Payment)]
    [ProducesResponseType(typeof(SplitPaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SplitPaymentDto>> Split(Guid id, CreateSplitPaymentRequest request, CancellationToken ct) =>
        FromResult(await splits.CreateAsync(id, request, ct));

    /// <summary>The organizer's view of the split; 204 when the cost isn't split.</summary>
    [HttpGet("{id:guid}/split")]
    [ProducesResponseType(typeof(SplitPaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<SplitPaymentDto>> GetSplit(Guid id, CancellationToken ct)
    {
        var result = await splits.GetAsync(id, ct);
        if (result.IsSuccess && result.Value is null) return NoContent();
        return FromResult(result.IsSuccess ? Result<SplitPaymentDto>.Ok(result.Value!) : Result<SplitPaymentDto>.Failure(result.Error!));
    }

    /// <summary>
    /// Digital check-in for the guest of a confirmed stay: directions and parking from a week before, the door code and
    /// Wi-Fi password from the day before check-in until checkout. Each code view is audited.
    /// </summary>
    [HttpGet("{id:guid}/arrival-guide")]
    [ProducesResponseType(typeof(Contracts.Properties.ArrivalGuideDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<Contracts.Properties.ArrivalGuideDto>> ArrivalGuide(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store"; // contains the door code
        return FromResult(await arrival.GetForReservationAsync(id, ct));
    }

    /// <summary>Withdraws an unpaid invitation; the organizer keeps covering that part.</summary>
    [HttpDelete("{id:guid}/split/shares/{shareId:guid}")]
    public async Task<ActionResult<SplitPaymentDto>> CancelSplitShare(Guid id, Guid shareId, CancellationToken ct) =>
        FromResult(await splits.CancelShareAsync(id, shareId, ct));
}

/// <summary>Shares of split bookings that friends asked the current user to pay.</summary>
[Route("api/v{version:apiVersion}/split-shares")]
[Authorize]
public sealed class SplitSharesController(ISplitPaymentService splits) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<MySplitShareDto>>> Mine(CancellationToken ct) => Ok(await splits.ListMineAsync(ct));

    /// <summary>Pays a share with a provider token. 402 = declined (try another card); status Processing = awaiting the provider.</summary>
    [HttpPost("{shareId:guid}/pay")]
    [EnableRateLimiting(RateLimitPolicies.Payment)]
    [ProducesResponseType(typeof(MySplitShareDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status402PaymentRequired)]
    public async Task<ActionResult<MySplitShareDto>> Pay(Guid shareId, PaySplitShareRequest request, CancellationToken ct) =>
        FromResult(await splits.PayShareAsync(shareId, request, ct));
}

[Route("api/v{version:apiVersion}/payments")]
public sealed class PaymentsController(IPaymentService payments) : ApiControllerBase
{
    /// <summary>Provider webhook. Authenticated by HMAC signature + timestamp (no JWT); duplicate events are ignored.</summary>
    [HttpPost("webhook/{provider}")]
    [AllowAnonymous]
    [Consumes("application/json")]
    public async Task<IActionResult> Webhook(string provider, CancellationToken ct)
    {
        using var reader = new StreamReader(Request.Body);
        var payload = await reader.ReadToEndAsync(ct);
        if (payload.Length > 64 * 1024) return StatusCode(StatusCodes.Status413PayloadTooLarge);
        var signature = Request.Headers["X-Fake-Signature"].ToString();
        _ = long.TryParse(Request.Headers["X-Fake-Timestamp"].ToString(), out var timestamp);
        var result = await payments.HandleWebhookAsync(provider, payload, signature, timestamp, ct);
        return result.IsSuccess ? Ok() : Problem(result.Error!);
    }
}
