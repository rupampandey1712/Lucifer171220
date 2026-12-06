using StaySphere.Domain.Pricing;

namespace StaySphere.UnitTests.Domain;

public sealed class PriceAdvisorTests
{
    private static readonly DateOnly Today = new(2027, 3, 10); // a Wednesday

    private static MarketSnapshot Market(decimal current = 100, decimal[]? comps = null, double? area = 0.4, double? weekend = null, double? weekday = null,
        double own = 0.4, double? demand = null, double rating = 4.6, int reviews = 10, double compRating = 4.6, decimal weekendPct = 0, DateOnly[]? booked = null) =>
        new(current, weekendPct, "EUR", "Lisbon", comps ?? [100, 100, 100, 100, 100], compRating, area, weekend, weekday, own, demand, rating, reviews,
            (booked ?? []).ToHashSet(), Today);

    [Fact]
    public void A_neutral_market_leaves_the_price_alone()
    {
        var advice = PriceAdvisor.Advise(Market());
        advice.SuggestedBasePrice.ShouldBe(100);
        advice.Factors.Where(f => f.ImpactPercent != 0).ShouldBeEmpty();
        advice.Confidence.ShouldBe("Medium");
    }

    [Fact]
    public void Moves_toward_what_similar_places_charge()
    {
        PriceAdvisor.Advise(Market(current: 100, comps: [140, 150, 150, 160, 170])).SuggestedBasePrice.ShouldBe(140, "the 40% cap");
        PriceAdvisor.Advise(Market(current: 100, comps: [120, 120, 120, 120, 120])).SuggestedBasePrice.ShouldBe(120);
        PriceAdvisor.Advise(Market(current: 100, comps: [120, 120, 120])).SuggestedBasePrice.ShouldBe(110, "only 3 comparables: weighted at half");
        var few = PriceAdvisor.Advise(Market(current: 100, comps: [200, 200]));
        few.SuggestedBasePrice.ShouldBe(100);
        few.Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Hot_demand_full_area_and_great_reviews_compound_and_every_factor_is_explained()
    {
        var advice = PriceAdvisor.Advise(Market(demand: 1.5, area: 0.75, own: 0.75, rating: 4.9, reviews: 20, compRating: 4.6));
        advice.SuggestedBasePrice.ShouldBe(Math.Round(100m * 1.08m * 1.08m * 1.05m)); // 122
        advice.Factors.Select(f => f.Label).ShouldBe(["Similar places nearby", "Search demand", "Area bookings", "Reviews"]);
        advice.Factors.Single(f => f.Label == "Search demand").Explanation.ShouldBe("Searches for Lisbon are 50% above the average city this month.");
        advice.Factors.Single(f => f.Label == "Area bookings").Explanation.ShouldBe("Similar places are 75% booked for the next 30 days.");
    }

    [Fact]
    public void Weak_signals_suggest_lowering_and_new_listings_start_below_market()
    {
        PriceAdvisor.Advise(Market(demand: 0.5, area: 0.2, own: 0.0)).SuggestedBasePrice.ShouldBe(Math.Round(100m * 0.95m * 0.95m * 0.95m));
        PriceAdvisor.Advise(Market(reviews: 0, rating: 0)).Factors.ShouldContain(f => f.Label == "Reviews" && f.ImpactPercent == -5);
    }

    [Fact]
    public void Too_little_booking_data_is_reported_instead_of_lowering_the_price()
    {
        var advice = PriceAdvisor.Advise(Market(area: null, own: 0));
        advice.SuggestedBasePrice.ShouldBe(100);
        advice.Factors.ShouldContain(f => f.Label == "Area bookings" && f.ImpactPercent == 0 && f.Explanation.StartsWith("Not enough upcoming bookings"));
        advice.Factors.ShouldNotContain(f => f.Label == "Your booking pace");
    }

    [Fact]
    public void Never_moves_more_than_40_percent_and_says_so()
    {
        var advice = PriceAdvisor.Advise(Market(current: 100, comps: [40, 40, 40, 40, 40], demand: 0.5, area: 0.1, own: 0, reviews: 0, rating: 0));
        advice.SuggestedBasePrice.ShouldBe(60);
        advice.Factors.ShouldContain(f => f.Label == "Limit");
    }

    [Fact]
    public void Suggests_a_weekend_premium_only_when_weekends_fill_better()
    {
        PriceAdvisor.Advise(Market(weekend: 0.8, weekday: 0.5)).SuggestedWeekendAdjustmentPercent.ShouldBe(10);
        PriceAdvisor.Advise(Market(weekend: 0.5, weekday: 0.5)).SuggestedWeekendAdjustmentPercent.ShouldBe(0);
        PriceAdvisor.Advise(Market(weekend: 0.8, weekday: 0.5, weekendPct: 25)).SuggestedWeekendAdjustmentPercent.ShouldBe(25, "keeps a higher premium the host chose");
    }

    [Fact]
    public void Calendar_marks_booked_nights_weekends_and_last_minute_gaps()
    {
        var advice = PriceAdvisor.Advise(Market(weekend: 0.8, weekday: 0.5, booked: [Today.AddDays(1)]));
        advice.Calendar.Count.ShouldBe(PriceAdvisor.CalendarDays);
        advice.Calendar[0].ShouldBe(new PricedDay(Today, 90, false, "Last minute"));            // Wednesday, within a week
        advice.Calendar[1].ShouldBe(new PricedDay(Today.AddDays(1), null, true, "Booked"));
        advice.Calendar[2].ShouldBe(new PricedDay(Today.AddDays(2), 99, false, "Weekend, last minute")); // Friday: 110 then -10%
        advice.Calendar[9].ShouldBe(new PricedDay(Today.AddDays(9), 110, false, "Weekend"));             // the next Friday
        advice.Calendar[12].ShouldBe(new PricedDay(Today.AddDays(12), 100, false, null));                // Monday
    }
}
