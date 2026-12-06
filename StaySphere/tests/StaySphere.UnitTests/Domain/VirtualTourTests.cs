using StaySphere.Domain.Catalog;

namespace StaySphere.UnitTests.Domain;

public sealed class VirtualTourTests
{
    private static Property Listing() => Property.CreateDraft(Guid.NewGuid(), PropertyType.House, RoomType.EntirePlace, DateTimeOffset.UnixEpoch);

    private static TourScene Add(Property p, string name) => p.AddTourScene(name, $"/t/{name}.jpg", $"/t/{name}_t.jpg", null, 4096, 2048).Value;

    [Fact]
    public void Rooms_link_to_each_other_through_doorways()
    {
        var p = Listing();
        var hall = Add(p, "Hall");
        var lounge = Add(p, "Lounge");

        p.UpdateTourScene(hall.Id, "Entrance hall", 30, [new TourHotspot(lounge.Id, -42, -5)]).IsSuccess.ShouldBeTrue();

        hall.Name.ShouldBe("Entrance hall");
        hall.InitialYaw.ShouldBe(30);
        hall.Hotspots.Single().TargetSceneId.ShouldBe(lounge.Id);
        lounge.SortOrder.ShouldBe(1);
    }

    [Fact]
    public void Only_real_360_photos_and_valid_doorways_are_accepted()
    {
        var p = Listing();
        p.AddTourScene("Flat photo", "/x.jpg", "/x_t.jpg", null, 4000, 3000).Error!.Code.ShouldBe("tour.not_360");
        var hall = Add(p, "Hall");

        p.UpdateTourScene(hall.Id, "Hall", 0, [new TourHotspot(hall.Id, 0, 0)]).Error!.Code.ShouldBe("tour.hotspot_target", "a door back into the same room");
        p.UpdateTourScene(hall.Id, "Hall", 0, [new TourHotspot(Guid.NewGuid(), 0, 0)]).Error!.Code.ShouldBe("tour.hotspot_target", "a door to a room that doesn't exist");
        var lounge = Add(p, "Lounge");
        p.UpdateTourScene(hall.Id, "Hall", 0, [new TourHotspot(lounge.Id, 200, 0)]).Error!.Code.ShouldBe("tour.hotspot_position");
        p.UpdateTourScene(hall.Id, "Hall", 0, [new TourHotspot(lounge.Id, 0, 95)]).Error!.Code.ShouldBe("tour.hotspot_position");
        p.UpdateTourScene(hall.Id, "  ", 0, []).Error!.Code.ShouldBe("tour.name");
    }

    [Fact]
    public void Removing_a_room_removes_the_doorways_that_led_to_it()
    {
        var p = Listing();
        var hall = Add(p, "Hall");
        var lounge = Add(p, "Lounge");
        var bath = Add(p, "Bath");
        p.UpdateTourScene(hall.Id, "Hall", 0, [new TourHotspot(lounge.Id, 0, 0), new TourHotspot(bath.Id, 90, 0)]);

        p.RemoveTourScene(lounge.Id).IsSuccess.ShouldBeTrue();

        p.TourScenes.Select(s => s.Name).ShouldBe(["Hall", "Bath"]);
        hall.Hotspots.Select(h => h.TargetSceneId).ShouldBe([bath.Id]);
    }

    [Fact]
    public void Tours_are_limited_and_can_be_reordered()
    {
        var p = Listing();
        var scenes = Enumerable.Range(0, TourScene.MaxScenes).Select(i => Add(p, $"Room {i}")).ToList();
        p.AddTourScene("One too many", "/x.jpg", "/x_t.jpg", null, 4096, 2048).Error!.Code.ShouldBe("tour.full");

        var reversed = scenes.Select(s => s.Id).Reverse().ToList();
        p.ReorderTourScenes(reversed).IsSuccess.ShouldBeTrue();
        scenes[^1].SortOrder.ShouldBe(0);
        p.ReorderTourScenes(reversed.Skip(1).ToList()).IsFailure.ShouldBeTrue("every room must be listed");
    }
}
