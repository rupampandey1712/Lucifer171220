using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StaySphere.Api.Common;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;

namespace StaySphere.Api.Controllers;

/// <summary>Shared wishlists: plan with friends, add places and vote. Only members can see a list (404 otherwise).</summary>
[Route("api/v{version:apiVersion}/wishlists")]
[Authorize]
public sealed class WishlistsController(IWishlistService wishlists) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WishlistSummaryDto>>> Mine(CancellationToken ct) => Ok(await wishlists.ListMineAsync(ct));

    [HttpPost]
    public async Task<ActionResult<WishlistDto>> Create(CreateWishlistRequest request, CancellationToken ct) =>
        Created(await wishlists.CreateAsync(request, ct), w => $"/api/v1/wishlists/{w.Id}");

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<WishlistDto>> Get(Guid id, CancellationToken ct) => FromResult(await wishlists.GetAsync(id, ct));

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<WishlistDto>> Rename(Guid id, RenameWishlistRequest request, CancellationToken ct) => FromResult(await wishlists.RenameAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) => FromResult(await wishlists.DeleteAsync(id, ct));

    /// <summary>Adds a listing (counts as the adder's 👍).</summary>
    [HttpPost("{id:guid}/items")]
    public async Task<ActionResult<WishlistDto>> AddItem(Guid id, AddWishlistItemRequest request, CancellationToken ct) => FromResult(await wishlists.AddItemAsync(id, request, ct));

    [HttpDelete("{id:guid}/items/{propertyId:guid}")]
    public async Task<ActionResult<WishlistDto>> RemoveItem(Guid id, Guid propertyId, CancellationToken ct) => FromResult(await wishlists.RemoveItemAsync(id, propertyId, ct));

    /// <summary>Vote +1 or −1 on a place; 0 clears your vote.</summary>
    [HttpPut("{id:guid}/items/{propertyId:guid}/vote")]
    public async Task<ActionResult<WishlistDto>> Vote(Guid id, Guid propertyId, WishlistVoteRequest request, CancellationToken ct) =>
        FromResult(await wishlists.VoteAsync(id, propertyId, request, ct));

    /// <summary>What an invite link is for, before joining.</summary>
    [HttpGet("invites/{token}")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<WishlistInvitePreviewDto>> PreviewInvite(string token, CancellationToken ct) => FromResult(await wishlists.PreviewInviteAsync(token, ct));

    [HttpPost("join")]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<WishlistDto>> Join(JoinWishlistRequest request, CancellationToken ct) => FromResult(await wishlists.JoinAsync(request, ct));

    [HttpDelete("{id:guid}/members/me")]
    public async Task<IActionResult> Leave(Guid id, CancellationToken ct) => FromResult(await wishlists.LeaveAsync(id, ct));

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<ActionResult<WishlistDto>> RemoveMember(Guid id, Guid userId, CancellationToken ct) => FromResult(await wishlists.RemoveMemberAsync(id, userId, ct));

    /// <summary>Owner only: a new invite link; the old one stops working.</summary>
    [HttpPost("{id:guid}/invite/rotate")]
    public async Task<ActionResult<WishlistDto>> RotateInvite(Guid id, CancellationToken ct) => FromResult(await wishlists.RotateInviteAsync(id, ct));
}
