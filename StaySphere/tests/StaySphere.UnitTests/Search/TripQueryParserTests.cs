using StaySphere.Application.Search;

namespace StaySphere.UnitTests.Search;

public sealed class TripQueryParserTests
{
    private static readonly DateOnly Today = new(2027, 3, 10); // a Wednesday
    private static readonly string[] Places = ["Lisbon", "Portugal", "Porto", "New York", "York", "Paris", "France"];
    private static readonly HashSet<string> Codes = ["wifi", "parking", "pool", "kitchen", "beachfront", "workspace", "hot-tub", "air-conditioning", "step-free"];

    private static Contracts.Search.InterpretedSearchDto Run(string q) =>
        TripQueryParser.Normalize(TripQueryParser.Parse(q, Today, Places), Today, Codes, "Rules");

    [Fact]
    public void Understands_a_full_description()
    {
        var r = Run("Quiet flat in Lisbon for 4, under €150, with parking and wifi, first week of June");
        r.Location.ShouldBe("Lisbon");
        r.Guests.ShouldBe(4);
        r.MaxPrice.ShouldBe(150m);
        r.PropertyTypes.ShouldBe(["Apartment"]);
        r.Amenities.ShouldBe(["wifi", "parking"], ignoreOrder: true);
        (r.CheckIn, r.CheckOut).ShouldBe((new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 8)));
        r.Understood.ShouldContain("Lisbon");
        r.Understood.ShouldContain("4 guests");
        r.Understood.ShouldContain("Up to 150/night");
    }

    [Theory]
    [InlineData("for 4 people", 4)]
    [InlineData("6 guests", 6)]
    [InlineData("family of 5", 5)]
    [InlineData("romantic getaway", 2)]
    [InlineData("for 3 nights", null)]
    [InlineData("for 2 bedrooms", null)]
    [InlineData("for 100 euros", null)]
    [InlineData("for 40 guests", 16)]
    public void Guests(string q, int? expected) => Run(q).Guests.ShouldBe(expected);

    [Theory]
    [InlineData("under 200", null, 200)]
    [InlineData("max $90 a night", null, 90)]
    [InlineData("between 80 and 120", 80, 120)]
    [InlineData("between 120 and 80", 80, 120)]
    [InlineData("at least €100", 100, null)]
    public void Prices(string q, int? min, int? max)
    {
        var r = Run(q);
        r.MinPrice.ShouldBe(min);
        r.MaxPrice.ShouldBe(max);
    }

    [Theory]
    [InlineData("1-7 june", "2027-06-01", "2027-06-07")]
    [InlineData("june 10 to 14", "2027-06-10", "2027-06-14")]
    [InlineData("28th to 3rd of april", "2027-04-28", "2027-05-03")]
    [InlineData("last week of july", "2027-07-25", "2027-08-01")]
    [InlineData("2027-05-01 2027-05-04", "2027-05-01", "2027-05-04")]
    [InlineData("from 12 may for 3 nights", "2027-05-12", "2027-05-15")]
    [InlineData("this weekend", "2027-03-12", "2027-03-14")]
    [InlineData("next weekend", "2027-03-19", "2027-03-21")]
    [InlineData("1-5 february", "2028-02-01", "2028-02-05")] // already past this year → next year
    public void Dates(string q, string checkIn, string checkOut)
    {
        var r = Run(q);
        r.CheckIn.ShouldBe(DateOnly.Parse(checkIn));
        r.CheckOut.ShouldBe(DateOnly.Parse(checkOut));
    }

    [Fact]
    public void Prefers_the_longest_known_place_and_falls_back_to_a_capitalised_name()
    {
        Run("a loft in New York").Location.ShouldBe("New York");
        Run("cabin near Lake Como with a hot tub").Location.ShouldBe("Lake Como");
        Run("something in June").Location.ShouldBeNull("months aren't places");
    }

    [Fact]
    public void Picks_up_types_amenities_pets_and_sorting()
    {
        var r = Run("cheapest pet-friendly villa or cabin with a pool and beach access, instant book");
        r.PropertyTypes.ShouldBe(["Villa", "Cabin"], ignoreOrder: true);
        r.Amenities.ShouldBe(["pool", "beachfront"], ignoreOrder: true);
        r.PetsAllowed.ShouldBe(true);
        r.InstantBook.ShouldBe(true);
        r.Sort.ShouldBe("PriceLowHigh");
        Run("3 bedroom house, best rated").ShouldSatisfyAllConditions(x => x.Bedrooms.ShouldBe(3), x => x.Sort.ShouldBe("Rating"));
    }

    [Fact]
    public void Validation_drops_anything_a_model_could_make_up()
    {
        var hostile = new TripFilters
        {
            Location = "<script>alert(1)</script>Lisbon", CheckIn = Today.AddDays(-5), CheckOut = Today, Guests = 500, MinPrice = -10, MaxPrice = 9_999_999,
            PropertyTypes = ["Castle", "villa"], Amenities = ["pool", "helipad", "'; DROP TABLE"], Bedrooms = 99, Sort = "Distance",
        };

        var r = TripQueryParser.Normalize(hostile, Today, Codes, "Gemini");

        r.Location.ShouldBe("scriptalertscriptLisbon", "markup characters are stripped (and the value is only ever a parameterised search term)");
        (r.CheckIn, r.CheckOut).ShouldBe((null, null), "past dates are dropped");
        r.Guests.ShouldBe(16);
        (r.MinPrice, r.MaxPrice).ShouldBe((null, null));
        r.PropertyTypes.ShouldBe(["Villa"]);
        r.Amenities.ShouldBe(["pool"]);
        r.Bedrooms.ShouldBeNull();
        r.Sort.ShouldBe("Recommended", "distance needs coordinates the interpreter doesn't provide");
    }

    [Fact]
    public void Stays_longer_than_90_nights_are_not_accepted()
    {
        var r = TripQueryParser.Normalize(new TripFilters { CheckIn = Today.AddDays(1), CheckOut = Today.AddDays(200) }, Today, Codes, "Rules");
        r.CheckIn.ShouldBeNull();
    }
}

public sealed class TripQueryParserTagTests
{
    [Fact]
    public void Review_themes_become_tags()
    {
        var today = new DateOnly(2027, 3, 10);
        var r = TripQueryParser.Normalize(TripQueryParser.Parse("somewhere quiet and spotless with a great location and fast wifi", today, []),
            today, new HashSet<string> { "wifi" }, "Rules");
        r.Tags.ShouldBe(["quiet", "spotless", "great-location", "fast-wifi"], ignoreOrder: true);
        r.Understood.ShouldContain("Guests say: quiet");
    }
}
