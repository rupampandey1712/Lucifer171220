using StaySphere.Application.Trust;
using StaySphere.Domain.Engagement;
using StaySphere.Domain.Trust;

namespace StaySphere.UnitTests.Trust;

public sealed class MessageScreeningTests
{
    [Theory]
    [InlineData("Can you pay by Western Union instead?", "Western Union")]
    [InlineData("I'll send my bank details, a bank transfer is easier", "bank transfer")]
    [InlineData("Please buy two Steam cards and send me the codes", "gift card")]
    [InlineData("You can pay me directly and we skip the service fee", "pay directly")]
    [InlineData("Book with me directly, it's cheaper", "book directly")]
    [InlineData("Let's arrange it outside the app", "outside the platform")]
    [InlineData("My IBAN is below", "IBAN/SWIFT")]
    [InlineData("Pay the deposit with Bitcoin please", "crypto")]
    [InlineData("Can I send the money through Zelle?", "Zelle")]
    public void Flags_requests_to_pay_outside_the_platform(string text, string signal)
    {
        var screen = MessageScreening.Screen(text, maskContacts: false);

        Assert.True(screen.AsksOffPlatformPayment);
        Assert.Contains(signal, screen.PaymentSignals);
        Assert.True(screen.Safety.HasFlag(MessageSafety.OffPlatformPayment));
        Assert.Equal(text, screen.Text); // payment wording itself is never altered
    }

    [Theory]
    [InlineData("Is the flat close to the metro? We arrive around 14:00.")]
    [InlineData("I work in crypto, so I'll need good wifi for calls.")] // a payment app mentioned, but not about paying
    [InlineData("We'll check in 2030-05-01 2030-05-04 with 2 guests.")]
    [InlineData("Is the total price 1,250.00 including cleaning?")]
    [InlineData("Our booking reference is 12345678.")]
    [InlineData("Here's the listing: https://staysphere.example/properties/abc")]
    public void Leaves_ordinary_messages_alone(string text)
    {
        var screen = MessageScreening.Screen(text, maskContacts: true);

        Assert.Equal(MessageSafety.None, screen.Safety);
        Assert.Equal(text, screen.Text);
        Assert.Empty(screen.PaymentSignals);
    }

    [Theory]
    [InlineData("Email me at jo.smith+trip@gmail.com", "email")]
    [InlineData("Write to jo (at) gmail (dot) com", "email")]
    [InlineData("Call me on +44 7700 900123", "phone")]
    [InlineData("Text me: (555) 123-4567 ext", "phone")]
    [InlineData("See my other place at www.cheap-stays.biz/flat", "link")]
    [InlineData("Book here https://example.org/rooms/1 instead", "link")]
    [InlineData("Find us on cheapflats.ru", "link")]
    public void Masks_contact_details_before_a_booking(string text, string kind)
    {
        var screen = MessageScreening.Screen(text, maskContacts: true);

        Assert.Contains(kind, screen.ContactKinds);
        Assert.Contains(MessageScreening.Hidden, screen.Text);
        Assert.True(screen.Safety.HasFlag(MessageSafety.ContactMasked));
        Assert.DoesNotContain("gmail", screen.Text);
        Assert.DoesNotContain("7700", screen.Text);
    }

    [Fact]
    public void Keeps_contact_details_once_masking_is_off_but_still_reports_them()
    {
        const string text = "Here's my number for check-in: +1 415 555 0134";
        var screen = MessageScreening.Screen(text, maskContacts: false);

        Assert.Equal(text, screen.Text);
        Assert.Equal(["phone"], screen.ContactKinds);
        Assert.Equal(MessageSafety.None, screen.Safety);
    }

    [Fact]
    public void Combines_both_signals()
    {
        var screen = MessageScreening.Screen("Send a wire transfer to scam@mail.com and I'll confirm", maskContacts: true);

        Assert.Equal(MessageSafety.ContactMasked | MessageSafety.OffPlatformPayment, screen.Safety);
        Assert.Equal("Send a wire transfer to [contact hidden] and I'll confirm", screen.Text);
    }

    [Fact]
    public void Notices_differ_for_sender_and_recipient()
    {
        var both = MessageSafety.ContactMasked | MessageSafety.OffPlatformPayment;
        Assert.Contains("Be careful", MessageScreening.NoticeFor(both, viewerIsSender: false));
        Assert.Contains("must go through StaySphere", MessageScreening.NoticeFor(both, viewerIsSender: true));
        Assert.Contains("hidden until a booking", MessageScreening.NoticeFor(MessageSafety.ContactMasked, viewerIsSender: false));
        Assert.Contains("once a booking is confirmed", MessageScreening.NoticeFor(MessageSafety.ContactMasked, viewerIsSender: true));
        Assert.Null(MessageScreening.NoticeFor(MessageSafety.None, viewerIsSender: false));
    }

    [Fact]
    public void Handles_long_input_quickly()
    {
        var text = string.Concat(Enumerable.Repeat("1-2 a@b ", 500));
        var screen = MessageScreening.Screen(text, maskContacts: true);
        Assert.NotNull(screen.Text);
    }
}

public sealed class PhotoFingerprintTests
{
    private static double[] Gradient(Func<int, int, double> f) =>
        Enumerable.Range(0, PhotoFingerprint.Width * PhotoFingerprint.Height)
            .Select(i => f(i % PhotoFingerprint.Width, i / PhotoFingerprint.Width)).ToArray();

    [Fact]
    public void Same_picture_with_different_brightness_hashes_the_same()
    {
        var picture = Gradient((x, y) => Math.Sin(x * 1.3 + y) * 100 + 128);
        var brighter = picture.Select(v => v * 1.1 + 12).ToArray();

        Assert.Equal(PhotoFingerprint.Compute(picture), PhotoFingerprint.Compute(brighter));
    }

    [Fact]
    public void Different_pictures_are_far_apart()
    {
        var a = PhotoFingerprint.Compute(Gradient((x, y) => Math.Sin(x * 1.3 + y) * 100 + 128));
        var b = PhotoFingerprint.Compute(Gradient((x, y) => Math.Cos(x * 0.7 - y * 2.1) * 100 + 128));

        Assert.True(PhotoFingerprint.Distance(a, b) > PhotoFingerprint.MatchDistance);
    }

    [Fact]
    public void Flat_images_are_not_distinctive()
    {
        Assert.False(PhotoFingerprint.IsDistinctive(PhotoFingerprint.Compute(Gradient((_, _) => 50))));
        Assert.False(PhotoFingerprint.IsDistinctive(-1)); // all ones
        Assert.True(PhotoFingerprint.IsDistinctive(PhotoFingerprint.Compute(Gradient((x, y) => (x * 7 + y * 3) % 5))));
    }

    [Fact]
    public void Close_hashes_always_share_a_band()
    {
        var random = new Random(42);
        for (var i = 0; i < 1000; i++)
        {
            var hash = random.NextInt64();
            var near = hash;
            foreach (var bit in Enumerable.Range(0, 3).Select(_ => random.Next(64))) near ^= 1L << bit;

            Assert.Contains(PhotoFingerprint.BandMasks, m => (hash & m) == (near & m));
        }
    }

    [Fact]
    public void Rejects_a_grid_of_the_wrong_size() =>
        Assert.Throws<ArgumentException>(() => PhotoFingerprint.Compute(new double[10]));
}

public sealed class FraudCheckTests
{
    private static readonly DateTimeOffset Now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static FraudCheck Alert() =>
        FraudCheck.Raise("User", Guid.NewGuid(), Guid.NewGuid(), "OFF_PLATFORM_PAYMENT", 80, RiskDecision.Review, "details", Now);

    [Fact]
    public void Starts_pending_and_resolves_once()
    {
        var alert = Alert();
        Assert.Equal(FraudOutcome.Pending, alert.Outcome);

        var admin = Guid.NewGuid();
        Assert.True(alert.Resolve(FraudOutcome.Dismissed, admin, "  false positive  ", Now.AddHours(1)).IsSuccess);
        Assert.Equal(FraudOutcome.Dismissed, alert.Outcome);
        Assert.True(alert.Acknowledged);
        Assert.Equal(admin, alert.ResolvedById);
        Assert.Equal("false positive", alert.ResolutionNote);

        var again = alert.Resolve(FraudOutcome.Confirmed, admin, null, Now.AddHours(2));
        Assert.Equal("fraud.resolved", again.Error!.Code);
    }

    [Fact]
    public void Validates_outcome_and_note()
    {
        Assert.Equal("fraud.outcome", Alert().Resolve(FraudOutcome.Pending, Guid.NewGuid(), null, Now).Error!.Code);
        Assert.Equal("fraud.note", Alert().Resolve(FraudOutcome.Confirmed, Guid.NewGuid(), new string('x', 501), Now).Error!.Code);
    }

    [Fact]
    public void Clamps_score_and_truncates_details()
    {
        var alert = FraudCheck.Raise("User", Guid.NewGuid(), null, "X", 140, RiskDecision.Review, new string('d', 900), Now);
        Assert.Equal(100, alert.Score);
        Assert.Equal(500, alert.Details.Length);
    }
}
