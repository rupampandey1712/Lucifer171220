using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Common;
using StaySphere.Application.Identity;
using StaySphere.Contracts.Engagement;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Common;
using StaySphere.Domain.Engagement;

namespace StaySphere.Application.Engagement;

public interface IWishlistService
{
    Task<IReadOnlyList<WishlistSummaryDto>> ListMineAsync(CancellationToken ct);
    Task<Result<WishlistDto>> CreateAsync(CreateWishlistRequest request, CancellationToken ct);
    Task<Result<WishlistDto>> GetAsync(Guid id, CancellationToken ct);
    Task<Result<WishlistDto>> RenameAsync(Guid id, RenameWishlistRequest request, CancellationToken ct);
    Task<Result> DeleteAsync(Guid id, CancellationToken ct);
    Task<Result<WishlistDto>> AddItemAsync(Guid id, AddWishlistItemRequest request, CancellationToken ct);
    Task<Result<WishlistDto>> RemoveItemAsync(Guid id, Guid propertyId, CancellationToken ct);
    Task<Result<WishlistDto>> VoteAsync(Guid id, Guid propertyId, WishlistVoteRequest request, CancellationToken ct);
    Task<Result<WishlistInvitePreviewDto>> PreviewInviteAsync(string token, CancellationToken ct);
    Task<Result<WishlistDto>> JoinAsync(JoinWishlistRequest request, CancellationToken ct);
    Task<Result> LeaveAsync(Guid id, CancellationToken ct);
    Task<Result<WishlistDto>> RemoveMemberAsync(Guid id, Guid userId, CancellationToken ct);
    Task<Result<WishlistDto>> RotateInviteAsync(Guid id, CancellationToken ct);
}

/// <summary>
/// Shared wishlists. Every read and write checks membership (non-members get 404, so a list's existence isn't revealed).
/// After each change every member's open screens are told to refresh ("WishlistChanged") over the real-time hub; they
/// then re-read through this service, so the push carries no data and needs no extra authorisation.
/// </summary>
public sealed class WishlistService(IAppDbContext db, ICurrentUser currentUser, IRealtimeNotifier realtime, IAuditLogger audit,
    IOptions<AppOptions> options, TimeProvider clock) : IWishlistService
{
    public const string ChangedEvent = "WishlistChanged";
    private static readonly Error NotFound = Error.NotFound("wishlist.not_found", "Wishlist not found.");

    /// <summary>
    /// Loads the aggregate with one query per collection (EF fixes them up into the tracked wishlist); a single query with
    /// three collection includes would return members × items × votes rows.
    /// </summary>
    private async Task<Wishlist?> LoadAsync(Guid id, CancellationToken ct)
    {
        var w = await db.Wishlists.Include(x => x.Members).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return null;
        await db.Wishlists.Where(x => x.Id == id).SelectMany(x => x.Items).LoadAsync(ct);
        await db.Wishlists.Where(x => x.Id == id).SelectMany(x => x.Votes).LoadAsync(ct);
        return w;
    }

    private async Task<Result<Wishlist>> LoadForMemberAsync(Guid id, CancellationToken ct)
    {
        var w = await LoadAsync(id, ct);
        return w is not null && w.IsMember(currentUser.RequireUserId()) ? w : NotFound;
    }

    public async Task<IReadOnlyList<WishlistSummaryDto>> ListMineAsync(CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var rows = await db.Wishlists.AsNoTracking().Where(w => w.Members.Any(m => m.UserId == me))
            .OrderByDescending(w => w.UpdatedAt)
            .Select(w => new
            {
                w.Id, w.Name, w.OwnerId, MemberCount = w.Members.Count, ItemCount = w.Items.Count,
                OwnerName = db.Users.Where(u => u.Id == w.OwnerId).Select(u => u.DisplayName).First(),
                Cover = w.Items.OrderBy(i => i.AddedAt)
                    .SelectMany(i => db.Properties.Where(p => p.Id == i.PropertyId).SelectMany(p => p.Images.OrderBy(im => im.SortOrder).Select(im => im.ThumbnailUrl)))
                    .FirstOrDefault(),
            }).ToListAsync(ct);
        return rows.Select(r => new WishlistSummaryDto(r.Id, r.Name, r.OwnerName, r.OwnerId == me, r.MemberCount, r.ItemCount, r.Cover)).ToList();
    }

    public async Task<Result<WishlistDto>> CreateAsync(CreateWishlistRequest request, CancellationToken ct)
    {
        var created = Wishlist.Create(currentUser.RequireUserId(), request.Name, clock.GetUtcNow());
        if (created.IsFailure) return created.Error!;
        db.Wishlists.Add(created.Value);
        audit.Record("wishlist.created", nameof(Wishlist), created.Value.Id.ToString());
        await db.SaveChangesAsync(ct);
        return await ToDtoAsync(created.Value, ct);
    }

    public async Task<Result<WishlistDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var w = await LoadForMemberAsync(id, ct);
        return w.IsFailure ? w.Error! : await ToDtoAsync(w.Value, ct);
    }

    public Task<Result<WishlistDto>> RenameAsync(Guid id, RenameWishlistRequest request, CancellationToken ct) =>
        ChangeAsync(id, (w, me) => w.Rename(me, request.Name), ct);

    public async Task<Result> DeleteAsync(Guid id, CancellationToken ct)
    {
        var w = await LoadForMemberAsync(id, ct);
        if (w.IsFailure) return w.Error!;
        if (w.Value.OwnerId != currentUser.RequireUserId()) return Error.Forbidden("wishlist.owner_only", "Only the owner can delete the wishlist.");
        var members = w.Value.Members.Select(m => m.UserId).ToList();
        db.Wishlists.Remove(w.Value);
        audit.Record("wishlist.deleted", nameof(Wishlist), id.ToString());
        await db.SaveChangesAsync(ct);
        await NotifyAsync(id, members, ct);
        return Result.Success();
    }

    public async Task<Result<WishlistDto>> AddItemAsync(Guid id, AddWishlistItemRequest request, CancellationToken ct)
    {
        var exists = await db.Properties.AnyAsync(p => p.Id == request.PropertyId && p.Status == PropertyStatus.Published && p.DeletedAt == null, ct);
        if (!exists) return Error.NotFound("property.not_found", "Listing not found.");
        return await ChangeAsync(id, (w, me) => w.AddItem(me, request.PropertyId, clock.GetUtcNow()), ct);
    }

    public Task<Result<WishlistDto>> RemoveItemAsync(Guid id, Guid propertyId, CancellationToken ct) =>
        ChangeAsync(id, (w, me) => w.RemoveItem(me, propertyId), ct);

    public Task<Result<WishlistDto>> VoteAsync(Guid id, Guid propertyId, WishlistVoteRequest request, CancellationToken ct) =>
        ChangeAsync(id, (w, me) => w.Vote(me, propertyId, request.Value), ct);

    public Task<Result<WishlistDto>> RemoveMemberAsync(Guid id, Guid userId, CancellationToken ct) =>
        ChangeAsync(id, (w, me) => w.RemoveMember(me, userId), ct, also: userId);

    public Task<Result<WishlistDto>> RotateInviteAsync(Guid id, CancellationToken ct) =>
        ChangeAsync(id, (w, me) => w.RotateInvite(me), ct);

    public async Task<Result> LeaveAsync(Guid id, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var w = await LoadForMemberAsync(id, ct);
        if (w.IsFailure) return w.Error!;
        var left = w.Value.Leave(me);
        if (left.IsFailure) return left;
        w.Value.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await NotifyAsync(id, w.Value.Members.Select(m => m.UserId), ct);
        return Result.Success();
    }

    public async Task<Result<WishlistInvitePreviewDto>> PreviewInviteAsync(string token, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var w = await db.Wishlists.AsNoTracking().Where(x => x.InviteToken == token)
            .Select(x => new
            {
                x.Id, x.Name, MemberCount = x.Members.Count, ItemCount = x.Items.Count, Member = x.Members.Any(m => m.UserId == me),
                OwnerName = db.Users.Where(u => u.Id == x.OwnerId).Select(u => u.DisplayName).First(),
            }).FirstOrDefaultAsync(ct);
        return w is null ? Error.NotFound("wishlist.invite_invalid", "This invite link is no longer valid. Ask for a new one.")
            : new WishlistInvitePreviewDto(w.Id, w.Name, w.OwnerName.Split(' ')[0], w.MemberCount, w.ItemCount, w.Member);
    }

    public async Task<Result<WishlistDto>> JoinAsync(JoinWishlistRequest request, CancellationToken ct)
    {
        var id = await db.Wishlists.AsNoTracking().Where(x => x.InviteToken == request.Token).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct);
        if (id is null) return Error.NotFound("wishlist.invite_invalid", "This invite link is no longer valid. Ask for a new one.");
        var w = (await LoadAsync(id.Value, ct))!;
        var joined = w.Join(currentUser.RequireUserId(), request.Token, clock.GetUtcNow());
        if (joined.IsFailure) return joined.Error!;
        w.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await NotifyAsync(w.Id, w.Members.Select(m => m.UserId), ct);
        return await ToDtoAsync(w, ct);
    }

    /// <summary>Applies a domain change as the current member, saves, tells every member's screens to refresh.</summary>
    private async Task<Result<WishlistDto>> ChangeAsync(Guid id, Func<Wishlist, Guid, Result> change, CancellationToken ct, Guid? also = null)
    {
        var me = currentUser.RequireUserId();
        var w = await LoadForMemberAsync(id, ct);
        if (w.IsFailure) return w.Error!;
        var result = change(w.Value, me);
        if (result.IsFailure) return result.Error!;
        w.Value.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        var notify = w.Value.Members.Select(m => m.UserId).ToList();
        if (also is { } extra) notify.Add(extra);
        await NotifyAsync(id, notify, ct);
        return await ToDtoAsync(w.Value, ct);
    }

    private async Task NotifyAsync(Guid id, IEnumerable<Guid> members, CancellationToken ct)
    {
        foreach (var userId in members.Distinct())
            await realtime.SendToUserAsync(userId, ChangedEvent, new { wishlistId = id }, ct);
    }

    private async Task<WishlistDto> ToDtoAsync(Wishlist w, CancellationToken ct)
    {
        var me = currentUser.RequireUserId();
        var userIds = w.Members.Select(m => m.UserId).Concat(w.Items.Select(i => i.AddedBy)).Concat(w.Votes.Select(v => v.UserId)).Distinct().ToList();
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.AvatarUrl }).ToDictionaryAsync(u => u.Id, ct);
        string Name(Guid id) => users.TryGetValue(id, out var u) ? u.DisplayName.Split(' ')[0] : "Former member";

        var propertyIds = w.Items.Select(i => i.PropertyId).ToList();
        var cards = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id) && p.DeletedAt == null)
            .Select(p => new
            {
                p.Id, p.Title, p.PropertyType, p.RoomType, City = p.Address!.City, Country = p.Address.Country, p.Latitude, p.Longitude,
                p.BasePrice, p.Currency, p.RatingAverage, p.ReviewCount, p.MaxGuests, p.Bedrooms, p.Beds, p.InstantBook,
                Images = p.Images.OrderBy(i => i.SortOrder).Select(i => i.Url).Take(5).ToList(), AiImages = p.Images.Any(i => i.AiGenerated), HasTour = p.TourScenes.Any(),
            }).ToDictionaryAsync(p => p.Id, ct);

        var items = w.Items.Where(i => cards.ContainsKey(i.PropertyId)).Select(i =>
        {
            var c = cards[i.PropertyId];
            var votes = w.Votes.Where(v => v.PropertyId == i.PropertyId).ToList();
            var card = new PropertyCardDto(c.Id, c.Title, c.PropertyType.ToString(), c.RoomType.ToString(), c.City, c.Country, c.Latitude, c.Longitude,
                c.BasePrice, c.Currency, null, c.RatingAverage, c.ReviewCount, c.MaxGuests, c.Bedrooms, c.Beds, c.InstantBook, c.Images, null, c.AiImages, c.HasTour);
            return new WishlistItemDto(card, votes.Sum(v => v.Value), votes.Count(v => v.Value > 0), votes.Count(v => v.Value < 0),
                votes.FirstOrDefault(v => v.UserId == me)?.Value ?? 0, Name(i.AddedBy),
                votes.Where(v => v.Value > 0).Select(v => Name(v.UserId)).ToList(), votes.Where(v => v.Value < 0).Select(v => Name(v.UserId)).ToList(),
                me == w.OwnerId || me == i.AddedBy);
        }).OrderByDescending(i => i.Score).ThenByDescending(i => i.Up).ThenBy(i => i.Property.Title).ToList();

        var members = w.Members.OrderBy(m => m.JoinedAt).Select(m => new WishlistMemberDto(m.UserId,
            users.TryGetValue(m.UserId, out var u) ? u.DisplayName : "Former member", users.TryGetValue(m.UserId, out var u2) ? u2.AvatarUrl : null,
            m.UserId == w.OwnerId)).ToList();
        return new WishlistDto(w.Id, w.Name, me == w.OwnerId, $"{options.Value.PublicWebUrl.TrimEnd('/')}/wishlists/join/{w.InviteToken}", members, items);
    }
}
