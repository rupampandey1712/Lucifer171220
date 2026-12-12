using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StaySphere.Api.Common;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;

namespace StaySphere.Api.Controllers;

/// <summary>Browser push notifications: the key to subscribe with, and the service worker's subscription renewal.</summary>
[Route("api/v{version:apiVersion}/push")]
[AllowAnonymous]
public sealed class PushController(IPushService push) : ApiControllerBase
{
    /// <summary>Whether push is set up on this server, and the VAPID public key browsers subscribe with.</summary>
    [HttpGet]
    [ResponseCache(Duration = 300)]
    public ActionResult<PushConfigDto> Config() => Ok(push.Config());

    /// <summary>
    /// Called by the service worker (which has no access token) when the browser's push service replaces a subscription.
    /// Knowing the old endpoint, a secret capability URL, is what proves it's the same device.
    /// </summary>
    [HttpPost("renew")]
    [EnableRateLimiting(RateLimitPolicies.Anonymous)]
    public async Task<IActionResult> Renew(RenewPushSubscriptionRequest request, CancellationToken ct) => FromResult(await push.RenewAsync(request, ct));
}

/// <summary>The signed-in user's devices with push notifications turned on.</summary>
[Route("api/v{version:apiVersion}/me/push-subscriptions")]
[Authorize]
public sealed class MyPushSubscriptionsController(IPushService push) : ApiControllerBase
{
    /// <summary>Turn on push for this browser (or refresh it). The latest account to subscribe on a device owns it.</summary>
    [HttpPut]
    public async Task<IActionResult> Save(SavePushSubscriptionRequest request, CancellationToken ct) => FromResult(await push.SaveAsync(request, ct));

    /// <summary>Turn off push for this browser.</summary>
    [HttpDelete]
    public async Task<IActionResult> Remove(RemovePushSubscriptionRequest request, CancellationToken ct)
    {
        await push.RemoveAsync(request, ct);
        return NoContent();
    }
}
