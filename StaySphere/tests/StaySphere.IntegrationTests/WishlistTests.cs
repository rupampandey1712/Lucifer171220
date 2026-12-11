using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Engagement;
using StaySphere.Contracts.Engagement;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class WishlistTests(ApiFactory api)
{
    private sealed class CapturingNotifier : IRealtimeNotifier
    {
        public ConcurrentQueue<(Guid UserId, string Method)> Sent { get; } = new();
        public Task SendToUserAsync(Guid userId, string method, object payload, CancellationToken cancellationToken)
        {
            Sent.Enqueue((userId, method));
            return Task.CompletedTask;
        }
    }

    private async Task<(Guid Flat, Guid Villa)> ListingsAsync()
    {
        var (_, host) = await api.RegisterHostAsync();
        return (await api.CreatePublishedPropertyAsync(host.User.Id, price: 120m), await api.CreatePublishedPropertyAsync(host.User.Id, price: 300m));
    }

    [Fact]
    public async Task A_group_plans_together_and_the_list_ranks_by_votes()
    {
        var (flat, villa) = await ListingsAsync();
        var (owner, ownerAuth) = await api.RegisterAsync();
        var (friend, friendAuth) = await api.RegisterAsync();

        var list = await (await owner.PostJsonAsync("/api/v1/wishlists", new CreateWishlistRequest("Lisbon in June"))).ReadAsync<WishlistDto>();
        list.InviteUrl.ShouldStartWith("http://localhost:5173/wishlists/join/");
        var token = list.InviteUrl.Split('/')[^1];

        var preview = await (await friend.GetAsync($"/api/v1/wishlists/invites/{token}")).ReadAsync<WishlistInvitePreviewDto>();
        (preview.Name, preview.AlreadyMember).ShouldBe(("Lisbon in June", false));
        (await friend.PostJsonAsync("/api/v1/wishlists/join", new JoinWishlistRequest(token))).StatusCode.ShouldBe(HttpStatusCode.OK);

        await owner.PostJsonAsync($"/api/v1/wishlists/{list.Id}/items", new AddWishlistItemRequest(flat));
        await friend.PostJsonAsync($"/api/v1/wishlists/{list.Id}/items", new AddWishlistItemRequest(villa));
        await owner.PutAsJsonAsync($"/api/v1/wishlists/{list.Id}/items/{villa}/vote", new WishlistVoteRequest(1));
        var view = await (await friend.PutAsJsonAsync($"/api/v1/wishlists/{list.Id}/items/{flat}/vote", new WishlistVoteRequest(-1))).ReadAsync<WishlistDto>();

        view.Members.Select(m => m.UserId).ShouldBe([ownerAuth.User.Id, friendAuth.User.Id]);
        view.Items.Select(i => i.Property.Id).ShouldBe([villa, flat], "villa: +2, flat: +1 -1 = 0");
        var top = view.Items[0];
        (top.Score, top.Up, top.MyVote, top.CanRemove).ShouldBe((2, 2, 1, true));
        view.Items[1].DislikedBy.ShouldBe([friendAuth.User.DisplayName.Split(' ')[0]]);
        view.Items[1].CanRemove.ShouldBeFalse("the friend didn't add the flat and isn't the owner");

        (await (await friend.GetAsync("/api/v1/wishlists")).ReadAsync<List<WishlistSummaryDto>>())
            .ShouldContain(s => s.Id == list.Id && !s.IsOwner && s.MemberCount == 2 && s.ItemCount == 2);
    }

    [Fact]
    public async Task Every_member_is_told_about_each_change_in_real_time()
    {
        var notifier = new CapturingNotifier();
        using var app = api.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IRealtimeNotifier>(notifier)));
        var (flat, _) = await ListingsAsync();
        var (ownerMain, ownerAuth) = await api.RegisterAsync();
        var (friendMain, friendAuth) = await api.RegisterAsync();
        HttpClient As(HttpClient main) { var c = app.CreateClient(); c.DefaultRequestHeaders.Authorization = main.DefaultRequestHeaders.Authorization; return c; }
        var (owner, friend) = (As(ownerMain), As(friendMain));

        var list = await (await owner.PostJsonAsync("/api/v1/wishlists", new CreateWishlistRequest("Weekend away"))).ReadAsync<WishlistDto>();
        (await friend.PostJsonAsync("/api/v1/wishlists/join", new JoinWishlistRequest(list.InviteUrl.Split('/')[^1]))).StatusCode.ShouldBe(HttpStatusCode.OK);
        notifier.Sent.Clear();

        (await friend.PostJsonAsync($"/api/v1/wishlists/{list.Id}/items", new AddWishlistItemRequest(flat))).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Only the wishlist pushes: the same notifier also carries other real-time messages, such as the welcome
        // notification for a new account, which the outbox delivers in the background and can land at any moment.
        notifier.Sent.Where(s => s.Method == WishlistService.ChangedEvent).Select(s => s.UserId)
            .ShouldBe([ownerAuth.User.Id, friendAuth.User.Id], ignoreOrder: true);
    }

    [Fact]
    public async Task Outsiders_see_nothing_and_old_invite_links_stop_working()
    {
        var (flat, _) = await ListingsAsync();
        var (owner, _) = await api.RegisterAsync();
        var (stranger, _) = await api.RegisterAsync();
        var list = await (await owner.PostJsonAsync("/api/v1/wishlists", new CreateWishlistRequest("Secret plans"))).ReadAsync<WishlistDto>();
        var oldToken = list.InviteUrl.Split('/')[^1];

        (await stranger.GetAsync($"/api/v1/wishlists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.PostJsonAsync($"/api/v1/wishlists/{list.Id}/items", new AddWishlistItemRequest(flat))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await api.CreateClient().GetAsync($"/api/v1/wishlists/invites/{oldToken}")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        var rotated = await (await owner.PostJsonAsync($"/api/v1/wishlists/{list.Id}/invite/rotate", new { })).ReadAsync<WishlistDto>();
        rotated.InviteUrl.ShouldNotEndWith(oldToken);
        (await stranger.PostJsonAsync("/api/v1/wishlists/join", new JoinWishlistRequest(oldToken))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await stranger.PostJsonAsync("/api/v1/wishlists/join", new JoinWishlistRequest(rotated.InviteUrl.Split('/')[^1]))).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Members_can_leave_and_only_the_owner_can_delete()
    {
        var (owner, _) = await api.RegisterAsync();
        var (friend, _) = await api.RegisterAsync();
        var list = await (await owner.PostJsonAsync("/api/v1/wishlists", new CreateWishlistRequest("Maybe Porto"))).ReadAsync<WishlistDto>();
        await friend.PostJsonAsync("/api/v1/wishlists/join", new JoinWishlistRequest(list.InviteUrl.Split('/')[^1]));

        (await friend.DeleteAsync($"/api/v1/wishlists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await friend.DeleteAsync($"/api/v1/wishlists/{list.Id}/members/me")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await friend.GetAsync($"/api/v1/wishlists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await owner.DeleteAsync($"/api/v1/wishlists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await owner.GetAsync($"/api/v1/wishlists/{list.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
