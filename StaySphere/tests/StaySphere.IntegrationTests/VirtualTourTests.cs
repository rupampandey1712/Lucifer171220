using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using StaySphere.Contracts;
using StaySphere.Contracts.Properties;
using StaySphere.Domain.Catalog;
using StaySphere.Infrastructure.Persistence;
using StaySphere.Infrastructure.Seeding;
using StaySphere.IntegrationTests.Infrastructure;

namespace StaySphere.IntegrationTests;

[Collection(ApiCollection.Name)]
public sealed class VirtualTourTests(ApiFactory api)
{
    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(180, 150, 110));
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, 80).ToArray();
    }

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid propertyId, string name, byte[] photo)
    {
        var form = new MultipartFormDataContent { { new StringContent(name), "name" } };
        var file = new ByteArrayContent(photo);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "file", "room.jpg");
        return client.PostAsync($"/api/v1/properties/{propertyId}/tour/scenes", form);
    }

    [Fact]
    public async Task Hosts_build_a_tour_that_guests_see_on_the_listing()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var id = await api.CreatePublishedPropertyAsync(auth.User.Id);

        var hall = await (await UploadAsync(host, id, "Hall", Jpeg(5000, 2500))).ReadAsync<TourSceneDto>();
        var lounge = await (await UploadAsync(host, id, "Lounge", Jpeg(2400, 1200))).ReadAsync<TourSceneDto>();
        hall.Url.ShouldBe($"/api/v1/properties/{id}/tour/scenes/{hall.Id}/full", "same-origin, so the viewer's fetch needs no CORS");
        (await (await host.PutAsJsonAsync($"/api/v1/properties/{id}/tour/scenes/{hall.Id}",
            new UpdateTourSceneRequest("Entrance hall", 20, [new TourHotspotDto(lounge.Id, -42, -5)]))).ReadAsync<TourSceneDto>()).Hotspots.Count.ShouldBe(1);

        var detail = await (await api.CreateClient().GetAsync($"/api/v1/properties/{id}")).ReadAsync<PropertyDetailDto>();
        detail.Tour!.Select(s => s.Name).ShouldBe(["Entrance hall", "Lounge"]);
        detail.Tour![0].Hotspots.Single().ShouldBe(new TourHotspotDto(lounge.Id, -42, -5));
        detail.Tour![0].InitialYaw.ShouldBe(20);

        // Stored at 4096 px wide (or the original if smaller), always exactly 2:1.
        var sizes = await api.WithScopeAsync(sp => sp.GetRequiredService<AppDbContext>().Set<TourScene>().AsNoTracking()
            .Where(s => s.PropertyId == id).OrderBy(s => s.SortOrder).Select(s => new { s.Width, s.Height }).ToListAsync());
        sizes.Select(s => (s.Width, s.Height)).ShouldBe([(4096, 2048), (2400, 1200)]);

        (await host.DeleteAsync($"/api/v1/properties/{id}/tour/scenes/{lounge.Id}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var after = await (await api.CreateClient().GetAsync($"/api/v1/properties/{id}")).ReadAsync<PropertyDetailDto>();
        after.Tour!.Single().Hotspots.ShouldBeEmpty("the doorway to the deleted room went with it");
    }

    [Fact]
    public async Task Tour_images_are_served_same_origin_cached_and_private_for_drafts()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var id = await api.CreatePublishedPropertyAsync(auth.User.Id);
        var scene = await (await UploadAsync(host, id, "Hall", Jpeg(5000, 2500))).ReadAsync<TourSceneDto>();
        var anonymous = api.CreateClient();

        var full = await anonymous.GetAsync(scene.Url);
        full.StatusCode.ShouldBe(HttpStatusCode.OK);
        full.Content.Headers.ContentType!.MediaType.ShouldBe("image/jpeg");
        full.Headers.CacheControl!.ToString().ShouldContain("immutable");
        using (var codec = SKCodec.Create(new MemoryStream(await full.Content.ReadAsByteArrayAsync())))
            (codec.Info.Width, codec.Info.Height).ShouldBe((4096, 2048));
        using (var codec = SKCodec.Create(new MemoryStream(await (await anonymous.GetAsync(scene.ThumbnailUrl)).Content.ReadAsByteArrayAsync())))
            (codec.Info.Width, codec.Info.Height).ShouldBe((640, 320));

        (await host.PostJsonAsync($"/api/v1/properties/{id}/unpublish", new { })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await anonymous.GetAsync(scene.Url)).StatusCode.ShouldBe(HttpStatusCode.NotFound, "a draft's tour is private");
        (await host.GetAsync(scene.Url)).StatusCode.ShouldBe(HttpStatusCode.OK, "but its host can still see it");
        (await anonymous.GetAsync($"/api/v1/properties/{id}/tour/scenes/{Guid.NewGuid()}/full")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Ordinary_photos_and_other_hosts_are_refused()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var id = await api.CreatePublishedPropertyAsync(auth.User.Id);
        var flat = await UploadAsync(host, id, "Kitchen", Jpeg(4000, 3000));
        flat.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await flat.Content.ReadAsStringAsync()).ShouldContain("360");
        (await UploadAsync(host, id, "Tiny", Jpeg(1000, 500))).StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);

        var (otherHost, _) = await api.RegisterHostAsync();
        (await UploadAsync(otherHost, id, "Sneaky", Jpeg(2400, 1200))).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Search_can_show_only_listings_with_a_tour()
    {
        var (host, auth) = await api.RegisterHostAsync();
        var city = $"Tourville{Guid.NewGuid():N}"[..17];
        var withTour = await api.CreatePublishedPropertyAsync(auth.User.Id, city: city);
        var without = await api.CreatePublishedPropertyAsync(auth.User.Id, city: city);
        await UploadAsync(host, withTour, "Room", Jpeg(2400, 1200));

        var all = await (await api.CreateClient().GetAsync($"/api/v1/search/properties?location={city}")).ReadAsync<PagedResult<PropertyCardDto>>();
        all.Items.Single(i => i.Id == withTour).HasTour.ShouldBeTrue();
        all.Items.Single(i => i.Id == without).HasTour.ShouldBeFalse();
        var tours = await (await api.CreateClient().GetAsync($"/api/v1/search/properties?location={city}&hasTour=true")).ReadAsync<PagedResult<PropertyCardDto>>();
        tours.Items.Select(i => i.Id).ShouldBe([withTour]);
    }

    [Fact]
    public void Demo_tour_definitions_match_the_bundled_photos()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Seeding", "Tours");
        Directory.GetFiles(folder, "*.jpg").Length.ShouldBe(11);
        DemoTourSeeder.ValidateDefinitions(folder).ShouldBeEmpty();
        foreach (var file in Directory.GetFiles(folder, "*.jpg"))
        {
            using var codec = SKCodec.Create(file);
            (codec.Info.Width, codec.Info.Height).ShouldBe((4096, 2048), Path.GetFileName(file));
        }
    }
}
