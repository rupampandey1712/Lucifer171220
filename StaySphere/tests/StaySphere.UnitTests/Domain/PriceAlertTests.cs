using StaySphere.Domain.Engagement;

namespace StaySphere.UnitTests.Domain;

public sealed class PriceAlertTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly CheckIn = new(2026, 7, 1);

    private static PriceAlert Alert(decimal total = 1000m, bool available = true, decimal? target = null) =>
        PriceAlert.Create(Guid.NewGuid(), Guid.NewGuid(), CheckIn, CheckIn.AddDays(3), 2, total, "EUR", available, target, Now).Value;

    [Fact]
    public void Only_a_drop_of_at_least_five_percent_from_the_last_announced_price_is_news()
    {
        var alert = Alert();
        alert.Observe(960m, "EUR", true, Now).ShouldBeNull();      // -4%
        alert.Observe(950m, "EUR", true, Now).ShouldBe(PriceAlertTrigger.PriceDrop);
        alert.Observe(950m, "EUR", true, Now).ShouldBeNull();      // same news
        alert.Observe(1100m, "EUR", true, Now).ShouldBeNull();     // went up
        alert.Observe(930m, "EUR", true, Now).ShouldBeNull();      // only 2% below what we last announced
        alert.Observe(900m, "EUR", true, Now).ShouldBe(PriceAlertTrigger.PriceDrop);
        alert.NotificationCount.ShouldBe(2);
        alert.LowestTotal.ShouldBe(900m);
        alert.DomainEvents.OfType<PriceAlertTriggeredDomainEvent>().Last().PreviousTotal.ShouldBe(950m);
    }

    [Fact]
    public void Crossing_the_target_counts_even_for_a_small_drop()
    {
        var alert = Alert(target: 990m);
        alert.Observe(995m, "EUR", true, Now).ShouldBeNull();
        alert.Observe(989m, "EUR", true, Now).ShouldBe(PriceAlertTrigger.PriceDrop);
        alert.Observe(985m, "EUR", true, Now).ShouldBeNull(); // already under the target
    }

    [Fact]
    public void Freed_up_dates_are_news_but_a_cheaper_price_for_unavailable_dates_is_not()
    {
        var alert = Alert(available: false);
        alert.Observe(500m, "EUR", false, Now).ShouldBeNull();
        alert.Observe(1000m, "EUR", true, Now).ShouldBe(PriceAlertTrigger.DatesAvailable);
        alert.Observe(1000m, "EUR", true, Now).ShouldBeNull();
    }

    [Fact]
    public void Alerts_expire_at_check_in_and_reset_on_a_currency_change()
    {
        var alert = Alert();
        alert.Observe(500m, "USD", true, Now).ShouldBeNull();
        alert.BaselineTotal.ShouldBe(500m);
        alert.Currency.ShouldBe("USD");

        alert.Observe(100m, "USD", true, new DateTimeOffset(CheckIn.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)).ShouldBeNull();
        alert.Status.ShouldBe(PriceAlertStatus.Expired);
        alert.Observe(100m, "USD", true, Now).ShouldBeNull();
    }

    [Fact]
    public void Invalid_alerts_are_rejected()
    {
        PriceAlert.Create(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 3), 2, 100m, "EUR", true, null, Now)
            .Error!.Code.ShouldBe("alert.dates");
        PriceAlert.Create(Guid.NewGuid(), Guid.NewGuid(), CheckIn, CheckIn.AddDays(2), 2, 100m, "EUR", true, 100m, Now).Error!.Code.ShouldBe("alert.target");
    }
}
