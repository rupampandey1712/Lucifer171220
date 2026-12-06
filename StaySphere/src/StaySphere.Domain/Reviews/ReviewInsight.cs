namespace StaySphere.Domain.Reviews;

/// <summary>Positive themes guests can filter search by ("Guests say: spotless"). A fixed list, so tags stay comparable.</summary>
public static class ReviewTags
{
    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>
    {
        ["great-location"] = "Great location",
        ["spotless"] = "Spotless",
        ["quiet"] = "Quiet",
        ["great-host"] = "Great host",
        ["good-value"] = "Good value",
        ["great-view"] = "Great view",
        ["comfy-beds"] = "Comfy beds",
        ["fast-wifi"] = "Fast Wi-Fi",
        ["easy-check-in"] = "Easy check-in",
        ["family-friendly"] = "Family-friendly",
        ["well-equipped-kitchen"] = "Well-equipped kitchen",
    };

    public static bool IsKnown(string tag) => Labels.ContainsKey(tag);
}

/// <summary>
/// A digest of a listing's reviews: a short summary, what guests love, what's worth knowing, and filterable tags.
/// Regenerated in the background when the listing's visible reviews change (tracked by count and newest review time).
/// </summary>
public sealed class ReviewInsight
{
    public const int MinReviews = 3;
    public const int MaxHighlights = 4;
    public const int MaxConsiderations = 3;
    public const int MaxItemLength = 80;
    public const int MaxSummaryLength = 400;

    private ReviewInsight() { }

    public Guid PropertyId { get; private set; }
    public string Summary { get; private set; } = default!;
    public List<string> Highlights { get; private set; } = [];
    public List<string> Considerations { get; private set; } = [];
    public List<string> Tags { get; private set; } = [];
    /// <summary>"Rules" or the AI provider that wrote it (shown as "AI summary").</summary>
    public string Engine { get; private set; } = default!;
    public int ReviewCount { get; private set; }
    public DateTimeOffset LatestReviewAt { get; private set; }
    public DateTimeOffset GeneratedAt { get; private set; }

    public static ReviewInsight Create(Guid propertyId) => new() { PropertyId = propertyId };

    /// <summary>True when the reviews it was built from no longer match the listing's visible reviews.</summary>
    public bool IsStale(int reviewCount, DateTimeOffset latestReviewAt) => ReviewCount != reviewCount || LatestReviewAt != latestReviewAt;

    /// <summary>Stores a digest, enforcing the limits whichever engine produced it (model output is untrusted).</summary>
    public void Update(string summary, IEnumerable<string> highlights, IEnumerable<string> considerations, IEnumerable<string> tags, string engine,
        int reviewCount, DateTimeOffset latestReviewAt, DateTimeOffset now)
    {
        static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
        static List<string> Items(IEnumerable<string> items, int count) => items.Select(i => Clean(i)).Where(i => i.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(count).Select(i => Clip(i, MaxItemLength)).ToList();

        Summary = Clip(Clean(summary), MaxSummaryLength);
        Highlights = Items(highlights, MaxHighlights);
        Considerations = Items(considerations, MaxConsiderations);
        Tags = tags.Select(t => t.Trim().ToLowerInvariant()).Where(ReviewTags.IsKnown).Distinct().ToList();
        Engine = engine;
        ReviewCount = reviewCount;
        LatestReviewAt = latestReviewAt;
        GeneratedAt = now;
    }

    // Plain text only: no markup or control characters, collapsed whitespace.
    private static string Clean(string s) =>
        string.Join(' ', new string(s.Where(c => !char.IsControl(c) && c is not ('<' or '>')).ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}
