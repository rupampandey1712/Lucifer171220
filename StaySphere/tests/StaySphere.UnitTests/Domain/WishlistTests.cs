using StaySphere.Domain.Engagement;

namespace StaySphere.UnitTests.Domain;

public sealed class WishlistTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _owner = Guid.NewGuid(), _friend = Guid.NewGuid(), _stranger = Guid.NewGuid(), _flat = Guid.NewGuid(), _villa = Guid.NewGuid();

    private Wishlist Group()
    {
        var w = Wishlist.Create(_owner, "  Lisbon in June ", Now).Value;
        w.Join(_friend, w.InviteToken, Now).IsSuccess.ShouldBeTrue();
        return w;
    }

    [Fact]
    public void Members_join_with_the_invite_token_only()
    {
        var w = Group();
        w.Name.ShouldBe("Lisbon in June");
        w.Members.Select(m => m.UserId).ShouldBe([_owner, _friend]);
        w.Join(_stranger, "guess", Now).Error!.Code.ShouldBe("wishlist.invite_invalid");
        w.Join(_friend, w.InviteToken, Now).IsSuccess.ShouldBeTrue("joining twice is harmless");
        w.Members.Count.ShouldBe(2);
    }

    [Fact]
    public void Adding_counts_as_a_like_and_votes_rank_the_list()
    {
        var w = Group();
        w.AddItem(_owner, _flat, Now);
        w.AddItem(_friend, _villa, Now);
        w.Vote(_friend, _flat, 1);
        w.Vote(_owner, _villa, -1);

        w.Score(_flat).ShouldBe(2);
        w.Score(_villa).ShouldBe(0);
        w.Vote(_owner, _villa, 1);
        w.Score(_villa).ShouldBe(2, "a changed vote replaces the old one");
        w.Vote(_owner, _villa, 0);
        w.Score(_villa).ShouldBe(1, "0 clears it");
        w.Votes.Count(v => v.UserId == _owner && v.PropertyId == _villa).ShouldBe(0);
    }

    [Fact]
    public void Non_members_cannot_add_or_vote_and_only_owner_or_adder_can_remove()
    {
        var w = Group();
        w.AddItem(_stranger, _flat, Now).Error!.Code.ShouldBe("wishlist.not_member");
        w.AddItem(_friend, _flat, Now);
        w.Vote(_stranger, _flat, 1).Error!.Code.ShouldBe("wishlist.not_member");
        w.Vote(_friend, _flat, 5).IsFailure.ShouldBeTrue();

        w.AddItem(_owner, _villa, Now);
        w.RemoveItem(_friend, _villa).Error!.Code.ShouldBe("wishlist.remove_forbidden");
        w.RemoveItem(_owner, _flat).IsSuccess.ShouldBeTrue("the owner can tidy up");
        w.Votes.ShouldNotContain(v => v.PropertyId == _flat, "votes go with the item");
    }

    [Fact]
    public void Rotating_the_invite_stops_the_old_link_and_only_the_owner_manages_the_list()
    {
        var w = Group();
        var old = w.InviteToken;
        w.RotateInvite(_friend).Error!.Code.ShouldBe("wishlist.owner_only");
        w.RotateInvite(_owner).IsSuccess.ShouldBeTrue();
        w.InviteToken.ShouldNotBe(old);
        w.Join(_stranger, old, Now).IsFailure.ShouldBeTrue();

        w.Rename(_friend, "Mine now").IsFailure.ShouldBeTrue();
        w.Leave(_owner).Error!.Code.ShouldBe("wishlist.owner_leave");
        w.AddItem(_friend, _flat, Now);
        w.Leave(_friend).IsSuccess.ShouldBeTrue();
        w.Votes.ShouldNotContain(v => v.UserId == _friend, "a leaving member's votes go with them");
    }

    [Fact]
    public void Limits_are_enforced()
    {
        var w = Wishlist.Create(_owner, "Big trip", Now).Value;
        for (var i = 1; i < Wishlist.MaxMembers; i++) w.Join(Guid.NewGuid(), w.InviteToken, Now).IsSuccess.ShouldBeTrue();
        w.Join(Guid.NewGuid(), w.InviteToken, Now).Error!.Code.ShouldBe("wishlist.full");
        Wishlist.Create(_owner, "   ", Now).IsFailure.ShouldBeTrue();
    }
}
