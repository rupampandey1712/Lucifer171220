using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Application.Catalog;
using StaySphere.Domain.Catalog;
using StaySphere.Infrastructure.Persistence;

namespace StaySphere.Infrastructure.Seeding;

/// <summary>
/// Development only: gives a handful of demo listings a working 360° virtual tour from the CC0 panoramas in
/// <c>Seeding/Tours</c> (see its README). Runs once: does nothing if any tour exists. Each photo goes through the same
/// panorama pipeline as host uploads and is stored once, then shared by every listing that uses it.
/// </summary>
public sealed class DemoTourSeeder(AppDbContext db, IImageProcessor images, IFileStorageService storage, TimeProvider clock, ILogger<DemoTourSeeder> logger)
{
    private sealed record Room(string File, string Name, double InitialYaw, (string To, double Yaw, double Pitch)[] Doors);

    private sealed record Tour(string Key, PropertyType[] Types, Room[] Rooms);

    // Doorway positions (yaw/pitch in degrees, 0 = centre of the photo) were read off each panorama.
    private static readonly Tour[] Tours =
    [
        new("country-house", [PropertyType.House, PropertyType.Villa, PropertyType.GuestHouse, PropertyType.BedAndBreakfast],
        [
            new("entrance_hall", "Entrance hall", 0, [("lythwood_lounge", 0, -5), ("veranda", -132, -5), ("lythwood_room", 123, -5)]),
            new("lythwood_lounge", "Living room", 0, [("entrance_hall", -42, -5), ("veranda", 64, -5)]),
            new("lythwood_room", "Bedroom", 30, [("entrance_hall", -74, -5), ("modern_bathroom", 160, -5)]),
            new("modern_bathroom", "Bathroom", 0, [("lythwood_room", 117, -5)]),
            new("veranda", "Veranda", 0, [("lythwood_lounge", -148, -5), ("entrance_hall", 149, -5)]),
        ]),
        new("hotel-suite", [PropertyType.Hotel, PropertyType.Apartment, PropertyType.Resort],
        [
            new("hotel_room", "Suite", 60, [("bathroom", -127, -5), ("aft_lounge", 117, -5)]),
            new("bathroom", "Bathroom", 0, [("hotel_room", -170, -5)]),
            new("aft_lounge", "Lounge bar", 0, [("hotel_room", 0, -5)]),
        ]),
        new("wooden-lodge", [PropertyType.Cabin, PropertyType.Cottage, PropertyType.FarmStay, PropertyType.UniqueStay],
        [
            new("wooden_lounge", "Lounge", 0, [("cabin", -116, -5), ("pine_attic", 85, 5)]),
            new("cabin", "Bedroom", 0, [("wooden_lounge", -53, -5)]),
            new("pine_attic", "Attic", 0, [("wooden_lounge", -159, -10)]),
        ]),
    ];

    /// <summary>Checks the tour definitions against the photo folder: every file exists and every doorway leads to a room of its tour.</summary>
    public static IReadOnlyList<string> ValidateDefinitions(string folder)
    {
        var problems = new List<string>();
        foreach (var tour in Tours)
        {
            var files = tour.Rooms.Select(r => r.File).ToHashSet();
            foreach (var room in tour.Rooms)
            {
                if (!File.Exists(Path.Combine(folder, room.File + ".jpg"))) problems.Add($"{tour.Key}: missing photo {room.File}.jpg");
                if (room.Doors.Length == 0) problems.Add($"{tour.Key}/{room.File}: a room with no way out");
                foreach (var door in room.Doors)
                {
                    if (!files.Contains(door.To) || door.To == room.File) problems.Add($"{tour.Key}/{room.File}: doorway to unknown room {door.To}");
                    if (!TourScene.IsValidAngle(door.Yaw, door.Pitch)) problems.Add($"{tour.Key}/{room.File}: doorway angle out of range");
                }
            }
        }

        return problems;
    }

    /// <summary>How many listings get each tour (the demo host's first, so hosts can try editing one).</summary>
    public const int ListingsPerTour = 3;

    public async Task SeedAsync(CancellationToken ct)
    {
        if (await db.Set<TourScene>().AnyAsync(ct)) return;
        var folder = Path.Combine(AppContext.BaseDirectory, "Seeding", "Tours");
        if (!Directory.Exists(folder)) { logger.LogWarning("Demo tour photos not found in {Folder}", folder); return; }

        var demoHostId = await db.Users.Where(u => u.NormalizedEmail == "HOST@EXAMPLE.LOCAL").Select(u => (Guid?)u.Id).FirstOrDefaultAsync(ct);
        var stored = new Dictionary<string, (string Url, string Thumb, string Key, int W, int H)>();
        var used = new HashSet<Guid>();
        var count = 0;

        foreach (var tour in Tours)
        {
            var listings = await db.Properties.Include(p => p.TourScenes)
                .Where(p => p.Status == PropertyStatus.Published && p.DeletedAt == null && tour.Types.Contains(p.PropertyType) && !used.Contains(p.Id))
                .OrderByDescending(p => p.HostId == demoHostId).ThenByDescending(p => p.ReviewCount).Take(ListingsPerTour).ToListAsync(ct);

            foreach (var property in listings)
            {
                used.Add(property.Id);
                var ids = new Dictionary<string, Guid>();
                foreach (var room in tour.Rooms)
                {
                    if (!stored.TryGetValue(room.File, out var file)) stored[room.File] = file = await StoreAsync(folder, room.File, ct);
                    var scene = property.AddTourScene(room.Name, file.Url, file.Thumb, file.Key, file.W, file.H);
                    if (scene.IsFailure) throw new InvalidOperationException($"Demo tour '{tour.Key}': {scene.Error!.Message}");
                    ids[room.File] = scene.Value.Id;
                }

                foreach (var room in tour.Rooms)
                {
                    var result = property.UpdateTourScene(ids[room.File], room.Name, room.InitialYaw,
                        room.Doors.Select(d => new TourHotspot(ids[d.To], d.Yaw, d.Pitch)).ToList());
                    if (result.IsFailure) throw new InvalidOperationException($"Demo tour '{tour.Key}': {result.Error!.Message}");
                }

                property.UpdatedAt = clock.GetUtcNow();
                count++;
            }
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Added demo 360° virtual tours to {Count} listings", count);
    }

    private async Task<(string Url, string Thumb, string Key, int W, int H)> StoreAsync(string folder, string file, CancellationToken ct)
    {
        await using var input = File.OpenRead(Path.Combine(folder, file + ".jpg"));
        var processed = await images.ProcessPanoramaAsync(input, ct);
        if (processed.IsFailure) throw new InvalidOperationException($"Demo tour photo {file}: {processed.Error!.Message}");
        var p = processed.Value;
        await using var full = new MemoryStream(p.Full);
        await using var thumb = new MemoryStream(p.Thumbnail);
        var storedFull = await storage.UploadAsync(PropertyService.ImageContainer, $"demo-tours/{file}{p.Extension}", full, p.ContentType, ct);
        var storedThumb = await storage.UploadAsync(PropertyService.ImageContainer, $"demo-tours/{file}_thumb{p.Extension}", thumb, p.ContentType, ct);
        return (storedFull.Url, storedThumb.Url, storedFull.Key, p.Width, p.Height);
    }
}
