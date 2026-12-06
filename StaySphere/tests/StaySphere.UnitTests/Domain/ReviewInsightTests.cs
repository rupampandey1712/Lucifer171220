using StaySphere.Application.Reviews;
using StaySphere.Domain.Reviews;

namespace StaySphere.UnitTests.Domain;

public sealed class ReviewInsightTests
{
    private static ReviewForSummary R(string comment, int overall = 5, int clean = 5, int location = 5, int comms = 5, int checkIn = 5, int value = 5) =>
        new(comment, overall, clean, 5, comms, location, checkIn, value);

    [Fact]
    public void Rules_summariser_finds_what_guests_love_and_what_is_worth_knowing()
    {
        var digest = RuleReviewSummarizer.Summarize([
            R("Spotless and in a great location, walking distance to everything."),
            R("Immaculate flat, great location. A little noise at night though.", overall: 4),
            R("Very clean, the host was incredibly helpful. Wi-Fi was a bit slow for video calls.", overall: 4, location: 4),
            R("Peaceful and spotless. Host was very responsive."),
        ]);

        digest.Highlights.ShouldContain("How clean it is");
        digest.Highlights.ShouldContain("The location");
        digest.Tags.ShouldContain("spotless");
        digest.Tags.ShouldContain("great-location");
        digest.Tags.ShouldNotContain("quiet", "one 'peaceful' against one complaint about noise isn't enough");
        digest.Considerations.ShouldContain("One guest mentioned noise at night");
        digest.Considerations.ShouldContain("One guest mentioned slow Wi-Fi for video calls");
        digest.Summary.ShouldStartWith("Guests rate this place 4.5 out of 5 across 4 reviews.");
        digest.Summary.ShouldContain("They especially mention how clean it is");
    }

    [Fact]
    public void Repeated_complaints_are_counted_and_block_the_matching_tag()
    {
        var digest = RuleReviewSummarizer.Summarize([R("Quiet street."), R("Noisy at night."), R("Very loud bar below."), R("Lovely but noisy.")]);
        digest.Tags.ShouldNotContain("quiet");
        digest.Considerations.ShouldContain("3 guests mention noise at night");
    }

    [Fact]
    public void Stored_digests_are_plain_text_limited_and_only_use_known_tags()
    {
        var insight = ReviewInsight.Create(Guid.NewGuid());
        insight.Update("<script>alert(1)</script>Great\nplace " + new string('x', 600), ["One", "one", "Two", "Three", "Four", "Five"],
            ["<b>Noise</b>"], ["spotless", "SPOTLESS", "free-money", "quiet"], "Gemini", 5, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        insight.Summary.ShouldNotContain("<");
        insight.Summary.Length.ShouldBeLessThanOrEqualTo(ReviewInsight.MaxSummaryLength);
        insight.Highlights.ShouldBe(["One", "Two", "Three", "Four"], "deduplicated and capped at four");
        insight.Considerations.ShouldBe(["bNoise/b"]);
        insight.Tags.ShouldBe(["spotless", "quiet"]);
        insight.IsStale(5, DateTimeOffset.UnixEpoch).ShouldBeFalse();
        insight.IsStale(6, DateTimeOffset.UnixEpoch).ShouldBeTrue();
    }
}
