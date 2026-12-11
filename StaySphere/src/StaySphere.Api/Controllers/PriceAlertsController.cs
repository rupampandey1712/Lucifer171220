using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StaySphere.Api.Common;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;

namespace StaySphere.Api.Controllers;

/// <summary>Price alerts: watch a stay and hear when its total drops or the dates open up. Prices are quoted server-side.</summary>
[Route("api/v{version:apiVersion}/price-alerts")]
[Authorize]
public sealed class PriceAlertsController(IPriceAlertService alerts) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PriceAlertDto>>> Mine(CancellationToken ct) => Ok(await alerts.ListMineAsync(ct));

    /// <summary>Starts watching a stay; watching the same dates again returns the existing alert.</summary>
    [HttpPost]
    public async Task<ActionResult<PriceAlertDto>> Create(CreatePriceAlertRequest request, CancellationToken ct) =>
        FromResult(await alerts.CreateAsync(request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => FromResult(await alerts.DeleteAsync(id, ct));
}
