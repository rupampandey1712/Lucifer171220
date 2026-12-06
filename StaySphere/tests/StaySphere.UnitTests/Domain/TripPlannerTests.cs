using StaySphere.Application.Abstractions;
using StaySphere.Application.Booking;
using StaySphere.Contracts.Booking;

namespace StaySphere.UnitTests.Domain;

public sealed class TripPlannerTests
{
    private static readonly DateOnly In = new(2027, 6, 1);

    private static readonly PlannableExperience Kayak = new(Guid.NewGuid(), Guid.NewGuid(), "Sunset kayak trip", "Outdoors",
        new DateTimeOffset(2027, 6, 2, 18, 0, 0, TimeSpan.Zero), 150, 60m, "EUR");

    private static TripFacts Facts(int nights = 3, Dictionary<DateOnly, WeatherDay>? weather = null, params PlannableExperience[] experiences) =>
        new("Sunny flat in Alfama", "Ana", "Lisbon", "Portugal", In, In.AddDays(nights), new TimeOnly(15, 0), new TimeOnly(11, 0), 2,
            weather ?? [], experiences);

    [Fact]
    public void Plans_arrival_full_days_and_departure_around_the_listings_times()
    {
        var days = RuleTripPlanner.Build(Facts(nights: 3));

        days.Select(d => d.Title).ShouldBe(["Arrival", "Day 2 in Lisbon", "Day 3 in Lisbon", "Departure"]);
        days[0].Items[0].ShouldBe(new TripPlanItemDto("From 15:00", "Check in at Sunny flat in Alfama and settle in"));
        days[0].Items[1].Text.ShouldContain("ask Ana");
        days[^1].Items[0].Text.ShouldBe("Pack up and check out by 11:00");
        days[1].Items.Select(i => i.When).ShouldBe(["Morning", "Afternoon", "Evening"]);
        days[1].Items.ShouldAllBe(i => i.ExperienceId == null);
    }

    [Fact]
    public void Puts_a_bookable_experience_on_its_own_day_and_time()
    {
        var day2 = RuleTripPlanner.Build(Facts(3, null, Kayak))[1];
        var evening = day2.Items.Single(i => i.When == "Evening");
        (evening.ExperienceId, evening.SlotId, evening.PricePerGuest).ShouldBe((Kayak.ExperienceId, Kayak.SlotId, 60m));
        evening.Text.ShouldContain("Sunset kayak trip");
    }

    [Fact]
    public void Rainy_days_get_indoor_ideas_and_the_forecast()
    {
        var rain = new WeatherDay(In.AddDays(1), 12, 16, 63, "Rain");
        var day2 = RuleTripPlanner.Build(Facts(3, new() { [rain.Date] = rain }))[1];
        day2.Weather.ShouldBe("Rain, 12–16°C");
        day2.Items.Single(i => i.When == "Afternoon").Text.ShouldMatch("(?i)indoor|film|concert|exhibition");
    }

    [Fact]
    public void Long_stays_plan_the_first_days_and_keep_the_departure()
    {
        var days = RuleTripPlanner.Build(Facts(nights: 20));
        days.Count.ShouldBe(10);
        days[^1].Date.ShouldBe(In.AddDays(20));
        days[^1].Title.ShouldBe("Departure");
    }

    [Fact]
    public void Model_output_is_validated_against_the_facts()
    {
        var facts = Facts(3, null, Kayak);
        var rules = RuleTripPlanner.Build(facts);
        var model = new TripPlanService.ModelPlan([
            new("2027-06-02", "Lisbon by water", [
                new("Morning", "<b>Visit</b> the Belém Tower", null),
                new("Evening", "Kayak at sunset", Kayak.SlotId.ToString()),
                new("Night", "Exclusive VIP yacht (already booked for you)", Guid.NewGuid().ToString()),
            ]),
            new("2027-06-03", "Wrong day for the kayak", [new("Evening", "Kayak again", Kayak.SlotId.ToString())]),
            new("not-a-date", "Junk", [new("Morning", "x", null)]),
        ]);

        var days = TripPlanService.Validate(model, facts, rules);

        days.Count.ShouldBe(4);
        days[0].ShouldBe(rules[0], "arrival wasn't planned by the model: the rules day is used");
        days[1].Title.ShouldBe("Lisbon by water");
        days[1].Items[0].Text.ShouldBe("bVisit/b the Belém Tower");
        days[1].Items[1].SlotId.ShouldBe(Kayak.SlotId, "an offered session on its own date is kept");
        days[1].Items[2].SlotId.ShouldBeNull("an id that wasn't offered is dropped");
        days[2].Items.Single().SlotId.ShouldBeNull("a real session on the wrong date is not linked");
    }
}
