using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.FeatureManagement;
using Microsoft.FeatureManagement.Mvc;
using StaySphere.Api.Common;
using StaySphere.Application.Admin;
using StaySphere.Application.Ai;
using StaySphere.Application.Booking;
using StaySphere.Application.Catalog;
using StaySphere.Application.Engagement;
using StaySphere.Application.Identity;
using StaySphere.Application.Payments;
using StaySphere.Application.Reviews;
using StaySphere.Application.Support;
using StaySphere.Contracts;
using StaySphere.Contracts.Admin;
using StaySphere.Contracts.Ai;
using StaySphere.Contracts.Auth;
using StaySphere.Contracts.Booking;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Payments;
using StaySphere.Contracts.Properties;
using StaySphere.Contracts.Reviews;
using StaySphere.Contracts.Support;

using StaySphere.Domain.Common;

namespace StaySphere.Api.Controllers;

[Route("api/v{version:apiVersion}/reviews")]
public sealed class ReviewsController(IReviewService reviews, ISupportService support) : ApiControllerBase
{
    /// <summary>Guests may review only their own completed stays, after checkout, once per reservation.</summary>
    [HttpPost]
    [Authorize]
    [ProducesResponseType(typeof(ReviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReviewDto>> Create(CreateReviewRequest request, CancellationToken ct) => FromResult(await reviews.CreateAsync(request, ct));

    [HttpPost("{id:guid}/response")]
    [Authorize(Policy = Policies.CanManageProperty)]
    public async Task<IActionResult> Respond(Guid id, ReviewResponseRequest request, CancellationToken ct) =>
        FromResult(await reviews.RespondAsync(id, request.Response, ct));

    [HttpPost("{id:guid}/report")]
    [Authorize]
    public async Task<IActionResult> Report(Guid id, [FromBody] CreateReportRequest request, CancellationToken ct) =>
        FromResult(await support.FileReportAsync(request with { TargetType = "Review", TargetId = id }, ct));
}

[Route("api/v{version:apiVersion}/favorites")]
[Authorize]
public sealed class FavoritesController(IFavoriteService favorites) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PropertyCardDto>>> List(CancellationToken ct) => Ok(await favorites.ListAsync(ct));

    [HttpGet("ids")]
    public async Task<ActionResult<IReadOnlyList<Guid>>> Ids(CancellationToken ct) => Ok(await favorites.ListIdsAsync(ct));

    /// <summary>Idempotent: favoriting twice is a no-op.</summary>
    [HttpPut("{propertyId:guid}")]
    [HttpPost("{propertyId:guid}")]
    public async Task<IActionResult> Add(Guid propertyId, CancellationToken ct) => FromResult(await favorites.AddAsync(propertyId, ct));

    [HttpDelete("{propertyId:guid}")]
    public async Task<IActionResult> Remove(Guid propertyId, CancellationToken ct)
    {
        await favorites.RemoveAsync(propertyId, ct);
        return NoContent();
    }
}

/// <summary>Message translation: whether it's available and the languages it supports (also the preferred-language choices).</summary>
[Route("api/v{version:apiVersion}/translation")]
[AllowAnonymous]
public sealed class TranslationController(IMessageTranslationService translation) : ApiControllerBase
{
    [HttpGet]
    [ResponseCache(Duration = 300)]
    public ActionResult<TranslationOptionsDto> Options() => Ok(translation.GetOptions());
}

[Route("api/v{version:apiVersion}/conversations")]
[Authorize]
public sealed class ConversationsController(IMessagingService messaging) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ConversationDto>>> List(CancellationToken ct) => Ok(await messaging.ListConversationsAsync(ct));

    [HttpGet("unread-count")]
    public async Task<ActionResult<int>> Unread(CancellationToken ct) => Ok(await messaging.UnreadCountAsync(ct));

    [HttpPost]
    [EnableRateLimiting(RateLimitPolicies.Messaging)]
    public async Task<ActionResult<ConversationDto>> Start(StartConversationRequest request, CancellationToken ct) => FromResult(await messaging.StartAsync(request, ct));

    [HttpGet("{id:guid}/messages")]
    public async Task<ActionResult<PagedResult<MessageDto>>> Messages(Guid id, [FromQuery] DateTimeOffset? before, [FromQuery] int pageSize = 50,
        CancellationToken ct = default) => FromResult(await messaging.GetMessagesAsync(id, before, pageSize, ct));

    [HttpPost("{id:guid}/messages")]
    [EnableRateLimiting(RateLimitPolicies.Messaging)]
    public async Task<ActionResult<MessageDto>> Send(Guid id, SendMessageRequest request, CancellationToken ct) => FromResult(await messaging.SendAsync(id, request.Body, ct));

    /// <summary>
    /// Translates up to 20 messages into the given language (default: your preferred language). Cached per message and
    /// language; contact details are never sent to the model; 503 when no model is configured, 429 over the daily cap.
    /// </summary>
    [HttpPost("{id:guid}/translations")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<IReadOnlyList<MessageTranslationDto>>> Translate(Guid id, TranslateMessagesRequest request,
        [FromServices] Application.Engagement.IMessageTranslationService translation, CancellationToken ct) =>
        FromResult(await translation.TranslateAsync(id, request, ct));

    /// <summary>Attach an image (JPEG/PNG/WebP, re-encoded) or a PDF (no scripts/actions) up to 5 MB, with an optional caption.</summary>
    [HttpPost("{id:guid}/attachments")]
    [EnableRateLimiting(RateLimitPolicies.Upload)]
    [RequestSizeLimit(6 * 1024 * 1024)]
    [Consumes("multipart/form-data")]
    public async Task<ActionResult<MessageDto>> Attach(Guid id, IFormFile file, [FromForm] string? caption, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        return FromResult(await messaging.SendAttachmentAsync(id, stream, file.FileName, caption, ct));
    }

    /// <summary>Download an attachment. Participants only; stored privately and never publicly addressable.</summary>
    [HttpGet("{id:guid}/messages/{messageId:guid}/attachment")]
    public async Task<IActionResult> Attachment(Guid id, Guid messageId, CancellationToken ct)
    {
        var result = await messaging.DownloadAttachmentAsync(id, messageId, ct);
        if (result.IsFailure) return Problem(result.Error!);
        // Sandboxed and never cached by shared proxies; PDFs download rather than render inside our origin.
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'; img-src 'self'";
        var a = result.Value;
        var inline = a.ContentType.StartsWith("image/", StringComparison.Ordinal);
        return File(a.Content, a.ContentType, inline ? null : a.FileName);
    }

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct) => FromResult(await messaging.MarkReadAsync(id, ct));

    [HttpPost("{id:guid}/report")]
    public async Task<IActionResult> Report(Guid id, CreateReportRequest request, CancellationToken ct) => FromResult(await messaging.ReportAsync(id, request.Reason, ct));
}

[Route("api/v{version:apiVersion}/notifications")]
[Authorize]
public sealed class NotificationsController(INotificationService notifications) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<PagedResult<NotificationDto>>> List([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await notifications.ListAsync(page, pageSize, ct));

    [HttpGet("unread-count")]
    public async Task<ActionResult<int>> Unread(CancellationToken ct) => Ok(await notifications.UnreadCountAsync(ct));

    [HttpPost("{id:guid}/read")]
    public async Task<IActionResult> Read(Guid id, CancellationToken ct)
    {
        await notifications.MarkReadAsync(id, ct);
        return NoContent();
    }

    [HttpPost("read-all")]
    public async Task<IActionResult> ReadAll(CancellationToken ct)
    {
        await notifications.MarkAllReadAsync(ct);
        return NoContent();
    }
}

[Route("api/v{version:apiVersion}/support")]
[Authorize]
public sealed class SupportController(ISupportService support) : ApiControllerBase
{
    [HttpPost("tickets")]
    public async Task<ActionResult<TicketDto>> Create(CreateTicketRequest request, CancellationToken ct) => FromResult(await support.CreateAsync(request, ct));

    /// <summary>Users see their own tickets; support agents see the queue.</summary>
    [HttpGet("tickets")]
    public async Task<ActionResult<PagedResult<TicketDto>>> List([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) => Ok(await support.ListAsync(status, page, pageSize, ct));

    [HttpGet("tickets/{id:guid}")]
    public async Task<ActionResult<TicketDto>> Get(Guid id, CancellationToken ct) => FromResult(await support.GetAsync(id, ct));

    [HttpPost("tickets/{id:guid}/messages")]
    public async Task<ActionResult<TicketDto>> Message(Guid id, TicketMessageRequest request, CancellationToken ct) =>
        FromResult(await support.AddMessageAsync(id, request.Body, ct));

    [HttpPatch("tickets/{id:guid}")]
    [Authorize(Policy = Policies.CanHandleSupport)]
    public async Task<ActionResult<TicketDto>> Update(Guid id, UpdateTicketRequest request, CancellationToken ct) => FromResult(await support.UpdateAsync(id, request, ct));

    [HttpPost("~/api/v{version:apiVersion}/reports")]
    public async Task<IActionResult> Report(CreateReportRequest request, CancellationToken ct) => FromResult(await support.FileReportAsync(request, ct));
}

[Route("api/v{version:apiVersion}/host")]
[Authorize(Policy = Policies.CanManageProperty)]
public sealed class HostController(IPropertyService properties, IReservationService reservations, IPaymentService payments, IReviewService reviews,
    IHostDashboardService dashboard, IBookingRequestService requests, IPayoutService payouts, IPromotionService promotions, IHostVerificationService verification, IPricingAdvisorService pricing,
    Application.Catalog.IArrivalGuideService arrival, Application.Catalog.IListingWriterService writer,
    Application.Catalog.ICalendarSyncService calendars) : ApiControllerBase
{
    /// <summary>Calendar sync: the listing's export feed URL and the calendars imported from other sites (with possible double bookings).</summary>
    [HttpGet("properties/{id:guid}/calendar-sync")]
    public async Task<ActionResult<Contracts.Properties.CalendarSyncDto>> CalendarSync(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await calendars.GetAsync(id, ct));
    }

    /// <summary>Issues a new export URL; sites using the old one stop receiving updates.</summary>
    [HttpPost("properties/{id:guid}/calendar-sync/export/rotate")]
    public async Task<ActionResult<Contracts.Properties.CalendarSyncDto>> RotateCalendarExport(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await calendars.RotateExportAsync(id, ct));
    }

    /// <summary>Imports another site's iCal feed (HTTPS, public addresses only; up to 5 per listing) and syncs it straight away.</summary>
    [HttpPost("properties/{id:guid}/calendar-sync/imports")]
    [EnableRateLimiting(RateLimitPolicies.Upload)]
    public async Task<ActionResult<Contracts.Properties.CalendarSyncDto>> AddCalendarImport(Guid id, Contracts.Properties.AddCalendarImportRequest request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await calendars.AddImportAsync(id, request, ct));
    }

    /// <summary>Stops importing a calendar and releases the dates it blocked.</summary>
    [HttpDelete("properties/{id:guid}/calendar-sync/imports/{importId:guid}")]
    public async Task<ActionResult<Contracts.Properties.CalendarSyncDto>> RemoveCalendarImport(Guid id, Guid importId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await calendars.RemoveImportAsync(id, importId, ct));
    }

    /// <summary>Syncs one imported calendar now (at most once a minute; it also syncs every 30 minutes on its own).</summary>
    [HttpPost("properties/{id:guid}/calendar-sync/imports/{importId:guid}/sync")]
    [EnableRateLimiting(RateLimitPolicies.Upload)]
    public async Task<ActionResult<Contracts.Properties.CalendarSyncDto>> SyncCalendarImport(Guid id, Guid importId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await calendars.SyncNowAsync(id, importId, ct));
    }

    /// <summary>
    /// AI listing writer: drafts a title, description and highlights from the listing's saved facts and your notes.
    /// Nothing is saved; warnings flag claims the facts don't support. Limited per host per day (429 when used up).
    /// </summary>
    [HttpPost("properties/{id:guid}/listing-writer")]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<Contracts.Properties.ListingDraftDto>> WriteListing(Guid id, Contracts.Properties.ListingWriterRequest request, CancellationToken ct) =>
        FromResult(await writer.WriteAsync(id, request, ct));

    /// <summary>The listing's digital check-in guide (204 when there isn't one). Includes the decrypted codes: it's your listing.</summary>
    [HttpGet("properties/{id:guid}/arrival-guide")]
    public async Task<ActionResult<Contracts.Properties.HostArrivalGuideDto>> ArrivalGuide(Guid id, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var result = await arrival.GetForHostAsync(id, ct);
        if (result.IsSuccess && result.Value is null) return NoContent();
        return FromResult(result.IsSuccess ? Result<Contracts.Properties.HostArrivalGuideDto>.Ok(result.Value!) : Result<Contracts.Properties.HostArrivalGuideDto>.Failure(result.Error!));
    }

    /// <summary>Creates or updates the guide. Door code / Wi-Fi password: omit (null) to keep, "" to clear. Stored encrypted.</summary>
    [HttpPut("properties/{id:guid}/arrival-guide")]
    public async Task<ActionResult<Contracts.Properties.HostArrivalGuideDto>> SaveArrivalGuide(Guid id, Contracts.Properties.ArrivalGuideRequest request, CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return FromResult(await arrival.SaveAsync(id, request, ct));
    }

    /// <summary>Smart pricing: an explainable suggested base price and weekend adjustment, with a 60-day calendar. Advisory only.</summary>
    [HttpGet("properties/{id:guid}/pricing-suggestion")]
    [FeatureGate("DynamicPricing")]
    public async Task<ActionResult<PricingSuggestionDto>> PricingSuggestion(Guid id, CancellationToken ct) => FromResult(await pricing.SuggestAsync(id, ct));

    /// <summary>Applies a base price and weekend adjustment (usually the suggestion) through the normal pricing rules.</summary>
    [HttpPost("properties/{id:guid}/pricing-suggestion/apply")]
    [FeatureGate("DynamicPricing")]
    public async Task<ActionResult<PricingSuggestionDto>> ApplyPricing(Guid id, ApplyPricingRequest request, CancellationToken ct) =>
        FromResult(await pricing.ApplyAsync(id, request, ct));

    /// <summary>Your host verification status (None, Pending, Verified, Rejected).</summary>
    [HttpGet("verification")]
    public async Task<ActionResult<HostVerificationDto>> Verification(CancellationToken ct) => FromResult(await verification.GetMineAsync(ct));

    /// <summary>Verify with an ID document (when an identity provider is configured): returns the provider's capture URL.</summary>
    [HttpPost("verification/identity")]
    public async Task<ActionResult<IdentityCheckDto>> StartIdentityCheck(CancellationToken ct) => FromResult(await verification.StartDocumentCheckAsync(ct));

    /// <summary>Reads the ID check's outcome after returning from the provider.</summary>
    [HttpPost("verification/identity/refresh")]
    public async Task<ActionResult<HostVerificationDto>> RefreshIdentityCheck(CancellationToken ct) => FromResult(await verification.RefreshDocumentCheckAsync(ct));

    /// <summary>Ask an admin to verify you. Requires a confirmed email; 409 while a request is pending or once verified.</summary>
    [HttpPost("verification")]
    public async Task<ActionResult<HostVerificationDto>> RequestVerification(RequestHostVerificationRequest request, CancellationToken ct) =>
        FromResult(await verification.RequestAsync(request, ct));

    /// <summary>The host's own promotions (automatic discounts: early bird, last minute, long stay, flash sale).</summary>
    [HttpGet("promotions")]
    public async Task<ActionResult<IReadOnlyList<PromotionDto>>> Promotions(CancellationToken ct) => Ok(await promotions.ListMineAsync(false, ct));

    /// <summary>Create a promotion for one of your listings (propertyId) or all of them (propertyId = null).</summary>
    [HttpPost("promotions")]
    public async Task<ActionResult<PromotionDto>> CreatePromotion(CreatePromotionRequest request, CancellationToken ct) =>
        FromResult(await promotions.CreateAsync(request, false, ct));

    [HttpPost("promotions/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivatePromotion(Guid id, CancellationToken ct) => FromResult(await promotions.DeactivateAsync(id, ct));

    /// <summary>Accept a request-to-book: captures the authorized payment and confirms the stay.</summary>
    [HttpPost("reservations/{id:guid}/accept")]
    [Idempotent("host.accept")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ReservationDto>> Accept(Guid id, CancellationToken ct) => FromResult(await requests.ApproveAsync(id, ct));

    /// <summary>Decline a request-to-book: the card authorization is voided and the dates are released.</summary>
    [HttpPost("reservations/{id:guid}/decline")]
    [Idempotent("host.decline")]
    public async Task<ActionResult<ReservationDto>> Decline(Guid id, DeclineRequest request, CancellationToken ct) =>
        FromResult(await requests.DeclineAsync(id, request.Reason, ct));

    /// <summary>Balances (available / pending / paid per currency), payout account and payout history.</summary>
    [HttpGet("payouts")]
    public async Task<ActionResult<PayoutSummaryDto>> Payouts(CancellationToken ct) => Ok(await payouts.GetSummaryAsync(ct));

    [HttpPut("payout-account")]
    public async Task<ActionResult<PayoutAccountDto>> SetPayoutAccount(PayoutAccountRequest request, CancellationToken ct) =>
        FromResult(await payouts.SetAccountAsync(request, ct));

    /// <summary>Pay out all currently available earnings now (one payout per currency).</summary>
    /// <summary>Stripe Connect: returns a link to the provider's onboarding (identity + bank details are entered there, never here).</summary>
    [HttpPost("payouts/onboarding")]
    public async Task<ActionResult<PayoutOnboardingDto>> StartPayoutOnboarding(CancellationToken ct) => FromResult(await payouts.StartOnboardingAsync(ct));

    /// <summary>Re-reads the connected account after the host returns from onboarding.</summary>
    [HttpPost("payouts/account/refresh")]
    public async Task<ActionResult<PayoutAccountDto>> RefreshPayoutAccount(CancellationToken ct) => FromResult(await payouts.RefreshAccountAsync(ct));

    [HttpPost("payouts")]
    [Idempotent("host.payout")]
    [EnableRateLimiting(RateLimitPolicies.Payment)]
    public async Task<ActionResult<IReadOnlyList<PayoutDto>>> RequestPayout(CancellationToken ct) => FromResult(await payouts.RequestPayoutAsync(ct));

    [HttpGet("dashboard")]
    public async Task<ActionResult<HostDashboardDto>> Dashboard(CancellationToken ct) => Ok(await dashboard.GetAsync(ct));

    /// <summary>
    /// Performance for the last <paramref name="days"/> (30, 90 or 365) days, optionally for one listing: KPIs vs the
    /// previous period, a time series, the view → price check → booking funnel, market comparison, responsiveness and tips.
    /// </summary>
    [HttpGet("performance")]
    public async Task<ActionResult<Contracts.Hosting.HostPerformanceDto>> Performance([FromServices] Application.Hosting.IHostPerformanceService performance,
        [FromQuery] int days = 30, [FromQuery] Guid? propertyId = null, CancellationToken ct = default) =>
        FromResult(await performance.GetAsync(days, propertyId, ct));

    [HttpGet("properties")]
    public async Task<ActionResult<IReadOnlyList<HostPropertyListItemDto>>> Properties(CancellationToken ct) => Ok(await properties.ListForHostAsync(ct));

    [HttpGet("reservations")]
    public async Task<ActionResult<PagedResult<ReservationDto>>> Reservations([FromQuery] string? scope, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
        CancellationToken ct = default) => Ok(await reservations.ListForHostAsync(scope, page, pageSize, ct));

    [HttpGet("earnings")]
    public async Task<ActionResult<EarningsSummaryDto>> Earnings([FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct) =>
        Ok(await payments.GetHostEarningsAsync(from, to, ct));

    [HttpGet("reviews")]
    public async Task<ActionResult<PagedResult<ReviewDto>>> Reviews([FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default) =>
        Ok(await reviews.ListForHostAsync(page, pageSize, ct));
}

[Route("api/v{version:apiVersion}/admin")]
[Authorize(Policy = Policies.CanViewAdminDashboard)]
public sealed class AdminController(IAdminService admin, IReviewService reviews, IPaymentService payments, IPromotionService promotions,
    IHostVerificationService verification, Application.Search.ISearchService search) : ApiControllerBase
{
    /// <summary>Anonymised search demand: top destinations and searches that found nothing (last 1–90 days).</summary>
    [HttpGet("search-insights")]
    [Authorize(Policy = Policies.CanViewAdminDashboard)]
    public async Task<ActionResult<Contracts.Search.SearchInsightsDto>> SearchInsights([FromQuery] int days = 30, CancellationToken ct = default) =>
        Ok(await search.InsightsAsync(days, ct));

    /// <summary>Host verification requests, oldest first (status defaults to Pending).</summary>
    [HttpGet("host-verifications")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<ActionResult<PagedResult<HostVerificationDto>>> HostVerifications([FromQuery] string? status, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, CancellationToken ct = default) => Ok(await verification.ListAsync(status, page, pageSize, ct));

    /// <summary>Approve or reject (with a reason) a pending verification request; the host is notified.</summary>
    [HttpPost("host-verifications/{userId:guid}")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<ActionResult<HostVerificationDto>> ReviewHostVerification(Guid userId, ReviewHostVerificationRequest request, CancellationToken ct) =>
        FromResult(await verification.ReviewAsync(userId, request, ct));

    [HttpGet("dashboard")]
    public async Task<ActionResult<AdminDashboardDto>> Dashboard(CancellationToken ct) => Ok(await admin.DashboardAsync(ct));

    [HttpGet("users")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<ActionResult<PagedResult<AdminUserDto>>> Users([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => Ok(await admin.UsersAsync(search, page, pageSize, ct));

    [HttpPost("users/{id:guid}/suspend")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<IActionResult> Suspend(Guid id, CancellationToken ct) => FromResult(await admin.SetUserSuspendedAsync(id, true, ct));

    [HttpPost("users/{id:guid}/reinstate")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<IActionResult> Reinstate(Guid id, CancellationToken ct) => FromResult(await admin.SetUserSuspendedAsync(id, false, ct));

    [HttpPost("users/{id:guid}/roles/{role}")]
    [Authorize(Policy = Policies.CanManageUsers)]
    public async Task<IActionResult> GrantRole(Guid id, string role, CancellationToken ct) => FromResult(await admin.SetUserRoleAsync(id, role, ct));

    [HttpGet("properties")]
    public async Task<ActionResult<PagedResult<AdminPropertyDto>>> Properties([FromQuery] string? search, [FromQuery] string? status, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, CancellationToken ct = default) => Ok(await admin.PropertiesAsync(search, status, page, pageSize, ct));

    [HttpPost("properties/{id:guid}/suspend")]
    public async Task<IActionResult> SuspendProperty(Guid id, CancellationToken ct) => FromResult(await admin.SuspendPropertyAsync(id, ct));

    [HttpGet("reservations")]
    public async Task<ActionResult<PagedResult<ReservationDto>>> Reservations([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => Ok(await admin.ReservationsAsync(status, page, pageSize, ct));

    [HttpGet("payments")]
    public async Task<ActionResult<PagedResult<PaymentDto>>> Payments([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => Ok(await admin.PaymentsAsync(status, page, pageSize, ct));

    [HttpPost("payments/{id:guid}/refund")]
    [Authorize(Policy = Policies.CanProcessRefund)]
    [Idempotent("admin.refund")]
    public async Task<ActionResult<PaymentDto>> Refund(Guid id, RefundRequest request, CancellationToken ct) =>
        FromResult(await payments.RefundAsync(id, request.Amount, request.Reason, ct));

    [HttpGet("payouts")]
    public async Task<ActionResult<PagedResult<PayoutDto>>> Payouts([FromServices] IPayoutService payoutService, [FromQuery] string? status,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        Ok(await payoutService.ListAllAsync(status, page, pageSize, ct));

    [HttpGet("reviews")]
    [Authorize(Policy = Policies.CanModerateReview)]
    public async Task<ActionResult<PagedResult<ReviewDto>>> Reviews([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => Ok(await reviews.ListAllAsync(status, page, pageSize, ct));

    [HttpPost("reviews/{id:guid}/moderate")]
    [Authorize(Policy = Policies.CanModerateReview)]
    public async Task<IActionResult> Moderate(Guid id, ModerateReviewRequest request, CancellationToken ct) => FromResult(await reviews.ModerateAsync(id, request, ct));

    [HttpGet("reports")]
    public async Task<ActionResult<PagedResult<ReportDto>>> Reports([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25,
        CancellationToken ct = default) => Ok(await admin.ReportsAsync(status, page, pageSize, ct));

    [HttpPost("reports/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveReport(Guid id, [FromQuery] bool actioned, CancellationToken ct) => FromResult(await admin.ResolveReportAsync(id, actioned, ct));

    /// <summary>The trust &amp; safety review queue. <paramref name="status"/>: open (default), resolved or all.</summary>
    [HttpGet("fraud-alerts")]
    public async Task<ActionResult<PagedResult<FraudAlertDto>>> FraudAlerts([FromQuery] string? status, [FromQuery] string? rule, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25, CancellationToken ct = default) =>
        Ok(await admin.FraudAlertsAsync(status, rule, page, pageSize, ct));

    [HttpGet("fraud-alerts/summary")]
    public async Task<ActionResult<FraudQueueSummaryDto>> FraudSummary(CancellationToken ct) => Ok(await admin.FraudSummaryAsync(ct));

    /// <summary>Confirms or dismisses an alert, optionally suspending the flagged user or listing.</summary>
    [HttpPost("fraud-alerts/{id:guid}/resolve")]
    public async Task<ActionResult<FraudAlertDto>> ResolveFraudAlert(Guid id, ResolveFraudAlertRequest request, CancellationToken ct) =>
        FromResult(await admin.ResolveFraudAlertAsync(id, request, ct));

    [HttpPost("fraud-alerts/{id:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(Guid id, CancellationToken ct) => FromResult(await admin.AcknowledgeFraudAlertAsync(id, ct));

    [HttpGet("audit")]
    [Authorize(Policy = Policies.CanViewAudit)]
    public async Task<ActionResult<PagedResult<AuditLogDto>>> Audit([FromQuery] string? action, [FromQuery] Guid? actorId, [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50, CancellationToken ct = default) => Ok(await admin.AuditAsync(action, actorId, page, pageSize, ct));

    [HttpGet("coupons")]
    public async Task<ActionResult<IReadOnlyList<CouponDto>>> Coupons(CancellationToken ct) => Ok(await admin.CouponsAsync(ct));

    [HttpPost("coupons")]
    public async Task<ActionResult<CouponDto>> CreateCoupon(CreateCouponRequest request, CancellationToken ct) => FromResult(await admin.CreateCouponAsync(request, ct));

    [HttpPost("coupons/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivateCoupon(Guid id, CancellationToken ct) => FromResult(await admin.DeactivateCouponAsync(id, ct));

    /// <summary>Platform-wide promotions (apply to every listing).</summary>
    [HttpGet("promotions")]
    public async Task<ActionResult<IReadOnlyList<PromotionDto>>> Promotions(CancellationToken ct) => Ok(await promotions.ListMineAsync(true, ct));

    [HttpPost("promotions")]
    public async Task<ActionResult<PromotionDto>> CreatePromotion(CreatePromotionRequest request, CancellationToken ct) =>
        FromResult(await promotions.CreateAsync(request, true, ct));

    [HttpPost("promotions/{id:guid}/deactivate")]
    public async Task<IActionResult> DeactivatePromotion(Guid id, CancellationToken ct) => FromResult(await promotions.DeactivateAsync(id, ct));
}

[Route("api/v{version:apiVersion}/ai")]
[FeatureGate("AiAssistant")]
public sealed class AiController(IAssistantService assistant) : ApiControllerBase
{
    /// <summary>Chat with the travel assistant. Anonymous users can search; booking proposals require sign-in.</summary>
    [HttpPost("messages")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<AssistantReplyDto>> Send(AssistantMessageRequest request, CancellationToken ct) => FromResult(await assistant.SendAsync(request, ct));

    /// <summary>The assistants the caller may use (travel and recommendations for everyone; support when signed in; host and admin by role).</summary>
    [HttpGet("agents")]
    [AllowAnonymous]
    public ActionResult<IReadOnlyList<AgentInfoDto>> Agents() => Ok(assistant.AvailableAgents());

    /// <summary>Human-in-the-loop gate: executes (or rejects) an action the assistant proposed.</summary>
    [HttpPost("actions/{actionId:guid}/confirm")]
    [Authorize]
    [EnableRateLimiting(RateLimitPolicies.Ai)]
    public async Task<ActionResult<ConfirmActionResultDto>> Confirm(Guid actionId, ConfirmActionRequest request, CancellationToken ct) =>
        FromResult(await assistant.ConfirmAsync(actionId, request.Approve, ct));
}

[Route("api/v{version:apiVersion}/features")]
[AllowAnonymous]
public sealed class FeaturesController(IVariantFeatureManager features) : ApiControllerBase
{
    private static readonly string[] Known = ["AiAssistant", "NewSearch", "DynamicPricing", "Experiences"];

    /// <summary>Feature flags for the SPA (UI hints only — the API enforces flags itself).</summary>
    [HttpGet]
    public async Task<ActionResult<Dictionary<string, bool>>> Get(CancellationToken ct)
    {
        var result = new Dictionary<string, bool>();
        foreach (var f in Known) result[f] = await features.IsEnabledAsync(f, ct);
        return Ok(result);
    }
}
