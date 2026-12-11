using StaySphere.Application.Catalog;
using StaySphere.Domain.Catalog;

namespace StaySphere.UnitTests.Catalog;

public sealed class ListingWriterTests
{
    private static ListingFacts Facts(ListingTone tone = ListingTone.Warm, bool pets = false, string? notes = null, params (string, string)[] amenities) =>
        new(PropertyType.Apartment, RoomType.EntirePlace, "Lisbon", "Portugal", 4, 2, 3, 1.5m,
            amenities.Length > 0 ? amenities : [("wifi", "Wi-Fi"), ("kitchen", "Kitchen"), ("pool", "Pool")],
            pets, new TimeOnly(15, 0), new TimeOnly(11, 0), 2, notes, tone);

    [Fact]
    public void The_rules_writer_describes_only_the_facts_and_passes_its_own_guard()
    {
        var facts = Facts(notes: "- Five minutes from the tram\n- Sunny balcony");
        var draft = RuleListingWriter.Write(facts);

        draft.Title.ShouldBe("Charming apartment in Lisbon with a pool");
        draft.Description.ShouldContain("sleeps up to 4 with 2 bedrooms, 3 beds and 1.5 bathrooms");
        draft.Description.ShouldContain("Five minutes from the tram. Sunny balcony.");
        draft.Description.ShouldContain("pool, wi-fi and kitchen");
        draft.Description.ShouldContain("Check-in is from 15:00 and checkout by 11:00. Minimum stay: 2 nights. Sorry, no pets.");
        draft.Highlights.ShouldBe(["Sleeps 4", "Pool", "Wi-Fi", "Kitchen"]);
        ListingTextGuard.Check(draft, facts).Warnings.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(ListingTone.Professional, "Well-equipped apartment in Lisbon")]
    [InlineData(ListingTone.Lively, "Sun-soaked apartment in Lisbon")]
    public void Tone_changes_the_voice(ListingTone tone, string titleStart) =>
        RuleListingWriter.Write(Facts(tone)).Title.ShouldStartWith(titleStart);

    [Fact]
    public void Contact_details_and_links_are_removed()
    {
        var (draft, warnings) = ListingTextGuard.Check(new ListingDraft("Lovely flat, call +351 912 345 678",
            "Book direct at www.myflat.com or email me@myflat.pt for a discount.", ["See https://x.io"]), Facts());

        draft.Title.ShouldBe("Lovely flat, call");
        draft.Description.ShouldNotContain("myflat");
        draft.Highlights.ShouldBe(["See"]);
        warnings.ShouldContain(w => w.Contains("contact details"));
    }

    [Fact]
    public void Claims_the_facts_dont_support_are_flagged()
    {
        var (_, warnings) = ListingTextGuard.Check(new ListingDraft("Flat with hot tub",
            "Relax in the hot tub, park in the free parking, and bring your dog: pets are welcome. Sleeps 8.", []), Facts(amenities: ("wifi", "Wi-Fi")));

        warnings.ShouldContain(w => w.Contains("a hot tub"));
        warnings.ShouldContain(w => w.Contains("parking"));
        warnings.ShouldContain(w => w.Contains("pets"));
        warnings.ShouldContain("Mentions 8 guests, but the listing sleeps up to 4.");
        warnings.ShouldNotContain(w => w.Contains("Wi-Fi"));
    }

    [Fact]
    public void Limits_are_enforced_at_word_boundaries()
    {
        var (draft, _) = ListingTextGuard.Check(new ListingDraft(string.Join(' ', Enumerable.Repeat("sunny", 40)), new string('a', 6000),
            ["one", "two", "three", "four", "five", "six", "ONE"]), Facts());
        draft.Title.Length.ShouldBeLessThanOrEqualTo(ListingTextGuard.MaxTitle);
        draft.Title.ShouldEndWith("sunny");
        draft.Description.Length.ShouldBe(ListingTextGuard.MaxDescription);
        draft.Highlights.ShouldBe(["one", "two", "three", "four", "five"]);
    }
}
