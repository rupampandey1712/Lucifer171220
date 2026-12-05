using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StaySphere.Application.Abstractions;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Experiences;

namespace StaySphere.Application.Catalog;

/// <summary>One image to generate: a stable key, the style group it belongs to and the shot it shows.</summary>
public sealed record DemoImageSpec(string Key, string Group, string Shot, string Prompt);

/// <summary>A generated, stored illustration (one line of the manifest).</summary>
public sealed record DemoImageEntry(string Key, string Group, string Shot, string Url, string ThumbnailUrl, string BlobKey, int Width, int Height);

public sealed record DemoImageReport(int Generated, int Skipped, IReadOnlyList<string> Failed);

public sealed record DemoImageApplyReport(int Listings, int Images, int Experiences);

/// <summary>
/// The prompts for the demo illustrations: six style groups of nine shots (three exteriors, two living spaces, two
/// bedrooms, a kitchen and a bathroom) plus one image per experience category. About 60 images in total.
/// </summary>
public static class DemoImageCatalog
{
    private const string Style = "Professional real-estate photograph for a vacation rental listing. Natural daylight, wide-angle lens, " +
        "realistic materials and textures, tidy and tastefully styled, true-to-life colours. No people, no text, no watermark, no logos. " +
        "Photorealistic, editorial travel-magazine quality.";

    private static readonly Dictionary<string, (string Name, string[] Exteriors, string[] Living, string[] Bedrooms, string Kitchen, string Bathroom)> Groups = new()
    {
        ["apartment"] = ("city apartment",
            ["the facade of a renovated 19th-century European apartment building with wrought-iron balconies on a quiet street",
             "a modern apartment block with large windows and planted balconies at golden hour",
             "a sunny apartment balcony with a small bistro table overlooking city rooftops"],
            ["a bright open-plan living room with a linen sofa, oak floors and tall windows", "a cosy loft living area with exposed brick, a reading chair and plants"],
            ["a calm bedroom with a made double bed, white linen and a city view", "a compact Scandinavian-style bedroom with wooden furniture and soft lighting"],
            "a small modern kitchen with white cabinets, a wooden worktop and a breakfast bar",
            "a clean bathroom with a walk-in shower, white tiles and fresh towels"),
        ["townhouse"] = ("family townhouse",
            ["a colourful traditional townhouse with a blue front door on a cobbled lane",
             "a whitewashed house with terracotta roof tiles and a small front garden",
             "a stone cottage-style townhouse with flower boxes under the windows"],
            ["a welcoming living room with a fireplace, a large sofa and bookshelves", "a sunlit dining and living area opening onto a garden"],
            ["a spacious main bedroom with a queen bed, wooden beams and patterned rug", "a twin bedroom with two single beds and pastel decor"],
            "a farmhouse kitchen with a large wooden table, open shelves and ceramic tiles",
            "a bathroom with a freestanding bathtub and patterned floor tiles"),
        ["villa"] = ("luxury villa",
            ["a white modern villa with an infinity pool overlooking the sea", "a Mediterranean villa with a terracotta roof, olive trees and a pool terrace",
             "a tropical villa with a thatched roof, palm trees and a lounge deck"],
            ["a high-ceilinged villa living room with glass doors open to the pool", "an outdoor lounge with daybeds under a pergola at sunset"],
            ["a luxurious villa bedroom with a king bed and a sea view", "a bright villa bedroom with a four-poster bed and white curtains"],
            "a large marble kitchen with an island and pendant lights",
            "a spa-like bathroom with a rain shower, stone walls and a garden view"),
        ["cabin"] = ("countryside cabin",
            ["a wooden cabin among pine trees with a covered porch", "a stone cottage with a slate roof surrounded by green hills",
             "a farmhouse with a red barn and fields in the background"],
            ["a rustic cabin living room with a wood-burning stove and wool blankets", "a cottage sitting room with a sofa, armchair and countryside view"],
            ["a cosy cabin bedroom with a wooden bed and checked blankets", "an attic bedroom with sloped ceilings and a skylight"],
            "a rustic kitchen with a cast-iron stove and copper pans",
            "a rustic bathroom with a wooden vanity and stone sink"),
        ["hotel"] = ("boutique hotel",
            ["the entrance of a boutique hotel with a canopy and potted plants", "a historic hotel facade with lit windows at dusk",
             "a hotel rooftop terrace with loungers and a city skyline"],
            ["a stylish hotel lobby lounge with velvet armchairs", "a hotel suite seating area with a sofa and city view"],
            ["a boutique hotel room with a king bed and a designer headboard", "a hotel twin room with crisp white bedding"],
            "a hotel breakfast room with set tables and morning light",
            "a modern hotel bathroom with double sinks and a large mirror"),
        ["unique"] = ("unique stay",
            ["a treehouse among tall trees connected by a rope bridge", "a glass-roofed dome cabin in a snowy forest",
             "a converted windmill in a meadow"],
            ["a treehouse interior with curved wooden walls and a reading nook", "a dome cabin interior with a bed under the glass roof"],
            ["a loft bed in a treehouse with fairy lights", "a bedroom inside a converted windmill with round walls"],
            "a compact tiny-house kitchen with clever storage",
            "a small eco bathroom with a wooden tub"),
    };

    private static readonly Dictionary<ExperienceCategory, string> ExperienceSubjects = new()
    {
        [ExperienceCategory.Food] = "a table set with colourful local tapas, bread and wine at a street-food market, travel food photography, no people",
        [ExperienceCategory.Culture] = "a historic old-town street with a cathedral and lanterns at dusk, travel photography, no people",
        [ExperienceCategory.Outdoors] = "kayaks on a calm turquoise bay with cliffs at sunset, travel photography, no people",
        [ExperienceCategory.Wellness] = "yoga mats on a wooden deck by the beach at sunrise, travel photography, no people",
        [ExperienceCategory.Art] = "a pottery studio with hand-painted ceramic tiles and brushes on a workbench, no people",
        [ExperienceCategory.Nightlife] = "a cosy rooftop bar with string lights over a city at night, no people",
    };

    /// <summary>Which style group a property type uses.</summary>
    public static string GroupFor(PropertyType type) => type switch
    {
        PropertyType.Apartment or PropertyType.Hostel => "apartment",
        PropertyType.House or PropertyType.GuestHouse or PropertyType.BedAndBreakfast => "townhouse",
        PropertyType.Villa or PropertyType.Resort => "villa",
        PropertyType.Cabin or PropertyType.Cottage or PropertyType.FarmStay => "cabin",
        PropertyType.Hotel => "hotel",
        _ => "unique",
    };

    public static string ExperienceKey(ExperienceCategory category) => $"experience-{category.ToString().ToLowerInvariant()}";

    public static IReadOnlyList<DemoImageSpec> All()
    {
        var specs = new List<DemoImageSpec>();
        foreach (var (group, g) in Groups)
        {
            void Add(string shot, int n, string subject) =>
                specs.Add(new DemoImageSpec($"{group}-{shot}-{n}", group, shot, $"{Style} Subject: {subject} ({g.Name}). Landscape 4:3 framing."));
            for (var i = 0; i < g.Exteriors.Length; i++) Add("exterior", i + 1, g.Exteriors[i]);
            for (var i = 0; i < g.Living.Length; i++) Add("living", i + 1, g.Living[i]);
            for (var i = 0; i < g.Bedrooms.Length; i++) Add("bedroom", i + 1, g.Bedrooms[i]);
            Add("kitchen", 1, g.Kitchen);
            Add("bathroom", 1, g.Bathroom);
        }
        foreach (var (category, subject) in ExperienceSubjects)
            specs.Add(new DemoImageSpec(ExperienceKey(category), "experience", category.ToString().ToLowerInvariant(),
                $"Photorealistic travel photograph: {subject}. Natural light, vivid but realistic colours, no text, no watermark. Landscape 4:3 framing."));
        return specs;
    }

    /// <summary>
    /// Five illustrations for one listing (exterior, living, bedroom, kitchen, bathroom), varied deterministically by the
    /// listing id so listings of the same type don't all look identical.
    /// </summary>
    public static IReadOnlyList<DemoImageEntry> PickFor(Guid propertyId, string group, IReadOnlyDictionary<string, DemoImageEntry> manifest)
    {
        var h = (int)(BitConverter.ToUInt32(propertyId.ToByteArray(), 12) % 1000);
        string[] keys = [$"{group}-exterior-{h % 3 + 1}", $"{group}-living-{h % 2 + 1}", $"{group}-bedroom-{h / 2 % 2 + 1}", $"{group}-kitchen-1", $"{group}-bathroom-1"];
        return keys.Where(manifest.ContainsKey).Select(k => manifest[k]).ToList();
    }
}

public interface IDemoImageService
{
    /// <summary>Generates every missing illustration (or all of them with <paramref name="force"/>) and stores them with a manifest.</summary>
    Task<DemoImageReport> GenerateAsync(bool force, Action<string>? progress, CancellationToken ct);

    /// <summary>Replaces placeholder photos on seeded listings and experiences with the stored illustrations. Host uploads are never touched.</summary>
    Task<DemoImageApplyReport> ApplyAsync(CancellationToken ct);
}

public sealed class DemoImageService(ITextToImageGenerator generator, IImageProcessor processor, IFileStorageService storage, IAppDbContext db,
    ILogger<DemoImageService> logger) : IDemoImageService
{
    public const string Folder = "demo-ai";
    private const string ManifestKey = Folder + "/manifest.json";

    /// <summary>Seed data uses picsum.photos placeholders; only those are ever replaced.</summary>
    public static bool IsPlaceholder(string? url) => url is not null && url.StartsWith("https://picsum.photos/", StringComparison.OrdinalIgnoreCase);

    public async Task<DemoImageReport> GenerateAsync(bool force, Action<string>? progress, CancellationToken ct)
    {
        if (generator.DisabledReason is { } reason) throw new InvalidOperationException(reason);
        var manifest = force ? new Dictionary<string, DemoImageEntry>() : (await ReadManifestAsync(ct)).ToDictionary(e => e.Key);
        int generated = 0, skipped = 0;
        var failed = new List<string>();
        var specs = DemoImageCatalog.All();
        foreach (var (spec, index) in specs.Select((s, i) => (s, i + 1)))
        {
            if (manifest.ContainsKey(spec.Key)) { skipped++; continue; }
            progress?.Invoke($"[{index}/{specs.Count}] {spec.Key}");
            try
            {
                manifest[spec.Key] = await GenerateOneAsync(spec, ct);
                generated++;
                await WriteManifestAsync(manifest.Values, ct); // after each image, so an interrupted run resumes where it stopped
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Demo image {Key} failed", spec.Key);
                failed.Add($"{spec.Key}: {ex.Message}");
            }
        }

        return new DemoImageReport(generated, skipped, failed);
    }

    private async Task<DemoImageEntry> GenerateOneAsync(DemoImageSpec spec, CancellationToken ct)
    {
        var image = await generator.GenerateAsync(spec.Prompt, "4:3", ct);
        // Same pipeline as host uploads: decode, size limits, re-encode (drops metadata), thumbnail.
        var processed = await processor.ProcessAsync(new MemoryStream(image.Bytes), ct);
        if (processed.IsFailure) throw new InvalidOperationException($"The model returned an unusable image: {processed.Error!.Message}");
        var p = processed.Value;
        await using var full = new MemoryStream(p.Full);
        await using var thumb = new MemoryStream(p.Thumbnail);
        var storedFull = await storage.UploadAsync(PropertyService.ImageContainer, $"{Folder}/{spec.Key}{p.Extension}", full, p.ContentType, ct);
        var storedThumb = await storage.UploadAsync(PropertyService.ImageContainer, $"{Folder}/{spec.Key}_thumb{p.Extension}", thumb, p.ContentType, ct);
        return new DemoImageEntry(spec.Key, spec.Group, spec.Shot, storedFull.Url, storedThumb.Url, storedFull.Key, p.Width, p.Height);
    }

    public async Task<DemoImageApplyReport> ApplyAsync(CancellationToken ct)
    {
        var manifest = (await ReadManifestAsync(ct)).ToDictionary(e => e.Key);
        if (manifest.Count == 0) return new DemoImageApplyReport(0, 0, 0);

        int listings = 0, images = 0;
        var ids = await db.Properties.Where(p => p.Images.Any(i => i.Url.StartsWith("https://picsum.photos/"))).Select(p => p.Id).ToListAsync(ct);
        foreach (var batch in ids.Chunk(50))
        {
            var properties = await db.Properties.Include(p => p.Images).Where(p => batch.Contains(p.Id)).ToListAsync(ct);
            foreach (var property in properties)
            {
                var picks = DemoImageCatalog.PickFor(property.Id, DemoImageCatalog.GroupFor(property.PropertyType), manifest);
                var replaced = property.ReplacePlaceholderImages(i => IsPlaceholder(i.Url),
                    picks.Select(e => (e.Url, e.ThumbnailUrl, e.BlobKey, e.Width, e.Height)).ToList());
                if (replaced > 0) { listings++; images += picks.Count; }
            }

            await db.SaveChangesAsync(ct);
        }

        var experiences = 0;
        foreach (var experience in await db.Experiences.Where(e => e.ImageUrl != null && e.ImageUrl.StartsWith("https://picsum.photos/")).ToListAsync(ct))
        {
            if (!manifest.TryGetValue(DemoImageCatalog.ExperienceKey(experience.Category), out var entry)) continue;
            experience.SetImage(entry.Url, aiGenerated: true);
            experiences++;
        }

        await db.SaveChangesAsync(ct);
        return new DemoImageApplyReport(listings, images, experiences);
    }

    private async Task<IReadOnlyList<DemoImageEntry>> ReadManifestAsync(CancellationToken ct)
    {
        await using var stream = await storage.DownloadAsync(PropertyService.ImageContainer, ManifestKey, ct);
        if (stream is null) return [];
        return await JsonSerializer.DeserializeAsync<List<DemoImageEntry>>(stream, cancellationToken: ct) ?? [];
    }

    private async Task WriteManifestAsync(IEnumerable<DemoImageEntry> entries, CancellationToken ct)
    {
        await using var json = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(entries.OrderBy(e => e.Key).ToList()));
        await storage.UploadAsync(PropertyService.ImageContainer, ManifestKey, json, "application/json", ct);
    }
}
