using StaySphere.Domain.Catalog;

namespace StaySphere.UnitTests.Domain;

public sealed class ArrivalGuideTests
{
    private static readonly DateOnly CheckIn = new(2026, 7, 10);
    private static readonly DateOnly CheckOut = new(2026, 7, 14);

    [Theory]
    [InlineData(-8, false, false)] // too early for anything
    [InlineData(-7, true, false)]  // a week before: directions, parking
    [InlineData(-2, true, false)]
    [InlineData(-1, true, true)]   // the day before: the door code too
    [InlineData(0, true, true)]
    [InlineData(4, true, true)]    // checkout day
    [InlineData(5, false, false)]  // after the stay
    public void Guide_and_codes_are_revealed_in_stages(int daysFromCheckIn, bool guide, bool secrets)
    {
        var today = CheckIn.AddDays(daysFromCheckIn);
        ArrivalGuidePolicy.CanSeeGuide(CheckIn, CheckOut, today).ShouldBe(guide);
        ArrivalGuidePolicy.CanSeeSecrets(CheckIn, CheckOut, today).ShouldBe(secrets);
    }

    [Fact]
    public void Secrets_are_kept_unless_replaced_or_cleared()
    {
        var now = DateTimeOffset.UtcNow;
        var guide = ArrivalGuide.For(Guid.NewGuid(), now);
        guide.SetSecrets("v1.code", "v1.wifi", now);
        guide.SetSecrets(null, null, now);
        guide.DoorCodeCipher.ShouldBe("v1.code");
        guide.SetSecrets("", null, now);
        guide.DoorCodeCipher.ShouldBeNull();
        guide.WifiPasswordCipher.ShouldBe("v1.wifi");
    }

    [Fact]
    public void Text_is_trimmed_blank_becomes_empty_and_length_is_capped()
    {
        var guide = ArrivalGuide.For(Guid.NewGuid(), DateTimeOffset.UtcNow);
        guide.Update("  Take tram 28  ", "   ", null, "HomeNet", DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
        guide.Directions.ShouldBe("Take tram 28");
        guide.AccessInstructions.ShouldBeNull();
        guide.Update(new string('x', ArrivalGuide.MaxTextLength + 1), null, null, null, DateTimeOffset.UtcNow).Error!.Code.ShouldBe("arrival.length");
    }
}
