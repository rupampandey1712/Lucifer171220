using System.Security.Cryptography;
using StaySphere.Domain.Common;

namespace StaySphere.Domain.Engagement;

/// <summary>
/// A wishlist shared by a group planning a trip together. Anyone holding the invite link can join (after signing in);
/// members add listings and vote on them, and the list ranks by score. The owner can rename it, rotate the invite link
/// (which stops the old one working) and remove members.
/// </summary>
public sealed class Wishlist : AggregateRoot
{
    public const int MaxMembers = 20;
    public const int MaxItems = 60;
    public const int MaxNameLength = 80;

    private readonly List<WishlistMember> _members = [];
    private readonly List<WishlistItem> _items = [];
    private readonly List<WishlistVote> _votes = [];

    private Wishlist() { }

    public Guid OwnerId { get; private set; }
    public string Name { get; private set; } = default!;
    /// <summary>Capability in the invite link; random, URL-safe, rotated by the owner.</summary>
    public string InviteToken { get; private set; } = default!;
    public IReadOnlyCollection<WishlistMember> Members => _members;
    public IReadOnlyCollection<WishlistItem> Items => _items;
    public IReadOnlyCollection<WishlistVote> Votes => _votes;

    public static Result<Wishlist> Create(Guid ownerId, string name, DateTimeOffset now)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameLength) return Error.Validation("wishlist.name", $"Give the wishlist a name of up to {MaxNameLength} characters.");
        var w = new Wishlist { OwnerId = ownerId, Name = trimmed, InviteToken = NewToken(), CreatedAt = now, UpdatedAt = now };
        w._members.Add(new WishlistMember(w.Id, ownerId, now));
        return w;
    }

    private static string NewToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(18)).Replace('+', '-').Replace('/', '_');

    public bool IsMember(Guid userId) => _members.Any(m => m.UserId == userId);

    public Result Join(Guid userId, string token, DateTimeOffset now)
    {
        if (!CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(token), System.Text.Encoding.UTF8.GetBytes(InviteToken)))
            return Error.NotFound("wishlist.invite_invalid", "This invite link is no longer valid. Ask for a new one.");
        if (IsMember(userId)) return Result.Success();
        if (_members.Count >= MaxMembers) return Error.Validation("wishlist.full", $"A wishlist can have up to {MaxMembers} people.");
        _members.Add(new WishlistMember(Id, userId, now));
        return Result.Success();
    }

    public Result Leave(Guid userId)
    {
        if (userId == OwnerId) return Error.Validation("wishlist.owner_leave", "The owner can't leave; delete the wishlist instead.");
        var member = _members.FirstOrDefault(m => m.UserId == userId);
        if (member is null) return Error.NotFound("wishlist.not_member", "You're not in this wishlist.");
        _members.Remove(member);
        _votes.RemoveAll(v => v.UserId == userId);
        return Result.Success();
    }

    public Result RemoveMember(Guid actorId, Guid userId) =>
        actorId != OwnerId ? Error.Forbidden("wishlist.owner_only", "Only the owner can remove people.") : Leave(userId);

    public Result Rename(Guid actorId, string name)
    {
        if (actorId != OwnerId) return Error.Forbidden("wishlist.owner_only", "Only the owner can rename the wishlist.");
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameLength) return Error.Validation("wishlist.name", $"Give the wishlist a name of up to {MaxNameLength} characters.");
        Name = trimmed;
        return Result.Success();
    }

    public Result RotateInvite(Guid actorId)
    {
        if (actorId != OwnerId) return Error.Forbidden("wishlist.owner_only", "Only the owner can reset the invite link.");
        InviteToken = NewToken();
        return Result.Success();
    }

    public Result AddItem(Guid actorId, Guid propertyId, DateTimeOffset now)
    {
        if (!IsMember(actorId)) return Error.Forbidden("wishlist.not_member", "Join the wishlist to add places.");
        if (_items.Any(i => i.PropertyId == propertyId)) return Result.Success();
        if (_items.Count >= MaxItems) return Error.Validation("wishlist.items_full", $"A wishlist can hold up to {MaxItems} places.");
        _items.Add(new WishlistItem(Id, propertyId, actorId, now));
        // Adding something counts as liking it.
        _votes.Add(new WishlistVote(Id, propertyId, actorId, 1));
        return Result.Success();
    }

    public Result RemoveItem(Guid actorId, Guid propertyId)
    {
        var item = _items.FirstOrDefault(i => i.PropertyId == propertyId);
        if (item is null) return Error.NotFound("wishlist.item_not_found", "That place isn't in this wishlist.");
        if (actorId != OwnerId && actorId != item.AddedBy) return Error.Forbidden("wishlist.remove_forbidden", "Only the owner or whoever added it can remove it.");
        _items.Remove(item);
        _votes.RemoveAll(v => v.PropertyId == propertyId);
        return Result.Success();
    }

    /// <summary>+1 like, −1 dislike, 0 clears the vote. One vote per member per place.</summary>
    public Result Vote(Guid actorId, Guid propertyId, int value)
    {
        if (!IsMember(actorId)) return Error.Forbidden("wishlist.not_member", "Join the wishlist to vote.");
        if (value is < -1 or > 1) return Error.Validation("wishlist.vote", "A vote is +1, -1 or 0.");
        if (_items.All(i => i.PropertyId != propertyId)) return Error.NotFound("wishlist.item_not_found", "That place isn't in this wishlist.");
        // Change the existing row in place (one vote per member and place), so a changed vote is an update, not delete + insert.
        var existing = _votes.FirstOrDefault(v => v.PropertyId == propertyId && v.UserId == actorId);
        if (value == 0) { if (existing is not null) _votes.Remove(existing); }
        else if (existing is not null) existing.Set(value);
        else _votes.Add(new WishlistVote(Id, propertyId, actorId, value));
        return Result.Success();
    }

    public int Score(Guid propertyId) => _votes.Where(v => v.PropertyId == propertyId).Sum(v => v.Value);
}

public sealed class WishlistMember
{
    private WishlistMember() { }
    internal WishlistMember(Guid wishlistId, Guid userId, DateTimeOffset joinedAt) { WishlistId = wishlistId; UserId = userId; JoinedAt = joinedAt; }
    public Guid WishlistId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTimeOffset JoinedAt { get; private set; }
}

public sealed class WishlistItem
{
    private WishlistItem() { }
    internal WishlistItem(Guid wishlistId, Guid propertyId, Guid addedBy, DateTimeOffset addedAt) { WishlistId = wishlistId; PropertyId = propertyId; AddedBy = addedBy; AddedAt = addedAt; }
    public Guid WishlistId { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid AddedBy { get; private set; }
    public DateTimeOffset AddedAt { get; private set; }
}

public sealed class WishlistVote
{
    private WishlistVote() { }
    internal WishlistVote(Guid wishlistId, Guid propertyId, Guid userId, int value) { WishlistId = wishlistId; PropertyId = propertyId; UserId = userId; Value = value; }
    public Guid WishlistId { get; private set; }
    public Guid PropertyId { get; private set; }
    public Guid UserId { get; private set; }
    public int Value { get; private set; }
    internal void Set(int value) => Value = value;
}
