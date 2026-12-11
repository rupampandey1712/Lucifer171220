using StaySphere.Domain.Payments;

namespace StaySphere.UnitTests.Domain;

public sealed class SplitPaymentTests
{
    private static readonly DateTimeOffset Now = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Organizer = Guid.NewGuid();

    private static SplitPayment Split(decimal total, params string[] emails) =>
        SplitPayment.Create(Guid.NewGuid(), Guid.NewGuid(), Organizer, "me@x.test", total, "EUR", emails, Now).Value;

    [Fact]
    public void Shares_are_an_even_split_and_the_organizer_absorbs_the_rounding()
    {
        var split = Split(100m, "a@x.test", "b@x.test");
        split.Shares.ShouldAllBe(s => s.Amount == 33.33m && s.Status == SplitShareStatus.Invited);
        split.OrganizerAmount.ShouldBe(33.34m);
        split.DomainEvents.OfType<SplitShareInvitedDomainEvent>().Count().ShouldBe(2);
    }

    [Theory]
    [InlineData(new string[0], "split.size")]
    [InlineData(new[] { "a@x.test", "A@X.test" }, "split.duplicate")]
    [InlineData(new[] { "ME@x.test" }, "split.self")]
    [InlineData(new[] { "not-an-email" }, "split.email")]
    public void Invalid_invitations_are_rejected(string[] emails, string code) =>
        SplitPayment.Create(Guid.NewGuid(), Guid.NewGuid(), Organizer, "me@x.test", 100m, "EUR", emails, Now).Error!.Code.ShouldBe(code);

    [Fact]
    public void At_most_nine_friends_and_shares_of_at_least_one_unit()
    {
        var ten = Enumerable.Range(0, 10).Select(i => $"f{i}@x.test").ToArray();
        SplitPayment.Create(Guid.NewGuid(), Guid.NewGuid(), Organizer, "me@x.test", 1000m, "EUR", ten, Now).Error!.Code.ShouldBe("split.size");
        SplitPayment.Create(Guid.NewGuid(), Guid.NewGuid(), Organizer, "me@x.test", 1.5m, "EUR", ["a@x.test"], Now).Error!.Code.ShouldBe("split.too_small");
    }

    [Fact]
    public void Only_the_invited_email_can_pay_once_and_a_decline_reopens_the_share()
    {
        var split = Split(90m, "a@x.test");
        var share = split.Shares.Single();
        var friend = Guid.NewGuid();

        split.BeginPayment(share.Id, Guid.NewGuid(), "other@x.test", Now).Error!.Code.ShouldBe("split.share_not_found");
        split.BeginPayment(share.Id, Organizer, "a@x.test", Now).Error!.Code.ShouldBe("split.self");

        split.BeginPayment(share.Id, friend, " A@x.test ", Now).IsSuccess.ShouldBeTrue();
        split.BeginPayment(share.Id, friend, "a@x.test", Now).Error!.Code.ShouldBe("split.processing");

        split.FailPayment(share.Id, "Declined", Now).ShouldBeTrue();
        share.Status.ShouldBe(SplitShareStatus.Invited);
        share.AttemptId.ShouldBeNull();

        split.BeginPayment(share.Id, friend, "a@x.test", Now);
        split.CompletePayment(share.Id, "pi_1", "4242", Now).ShouldBeTrue();
        split.CompletePayment(share.Id, "pi_1", "4242", Now).ShouldBeFalse(); // duplicate confirmation is a no-op
        split.BeginPayment(share.Id, friend, "a@x.test", Now).Error!.Code.ShouldBe("split.paid");
        split.DomainEvents.OfType<SplitSharePaidDomainEvent>().ShouldHaveSingleItem().PayerId.ShouldBe(friend);
    }

    [Fact]
    public void Only_the_organizer_can_withdraw_and_only_unpaid_invitations()
    {
        var split = Split(90m, "a@x.test", "b@x.test");
        var (a, b) = (split.Shares.First(), split.Shares.Last());
        split.CancelShare(a.Id, Guid.NewGuid(), Now).Error!.Code.ShouldBe("split.not_organizer");

        split.BeginPayment(b.Id, Guid.NewGuid(), b.Email, Now);
        split.CancelShare(b.Id, Organizer, Now).Error!.Code.ShouldBe("split.share_locked");
        split.CancelShare(a.Id, Organizer, Now).IsSuccess.ShouldBeTrue();
        a.Status.ShouldBe(SplitShareStatus.Cancelled);
        split.OrganizerAmount.ShouldBe(60m); // the withdrawn part is the organizer's again
    }

    [Fact]
    public void Cancellation_refunds_are_proportional_and_rounded_towards_the_organizer()
    {
        var split = Split(100m, "a@x.test", "b@x.test");
        var paid = split.Shares.First();
        split.BeginPayment(paid.Id, Guid.NewGuid(), paid.Email, Now);
        split.CompletePayment(paid.Id, "pi_1", null, Now);

        // 50% refund policy: the friend gets half of their 33.33, rounded down; the organizer gets the remainder.
        var parts = split.RefundParts(50m);
        parts.ShouldHaveSingleItem().Amount.ShouldBe(16.66m);
        split.RefundParts(0m).ShouldBeEmpty();
        split.RefundParts(100m).Single().Amount.ShouldBe(33.33m);

        split.RecordRefund(paid.Id, 16.66m, Now);
        paid.Status.ShouldBe(SplitShareStatus.Refunded);
        split.RefundParts(50m).ShouldBeEmpty(); // a retried cancellation can't refund the friend twice
    }

    [Fact]
    public void Reimbursement_refunds_do_not_announce_a_refund_to_the_payer()
    {
        var payment = Payment.Start(Guid.NewGuid(), Organizer, 100m, "EUR", "fake", "k", null, Now);
        payment.MarkSucceeded("pi", Now);
        payment.ClearDomainEvents();

        var refund = payment.RequestRefund(30m, "split", Now, reimbursement: true).Value;
        payment.CompleteRefund(refund.Id, "re_1", Now);
        payment.DomainEvents.ShouldBeEmpty();
        payment.Status.ShouldBe(PaymentStatus.PartiallyRefunded);

        var failed = payment.RequestRefund(70m, "split", Now, reimbursement: true).Value;
        payment.FailRefund(failed.Id);
        payment.RequestRefund(70m, "cancelled", Now).IsSuccess.ShouldBeTrue(); // a failed refund no longer holds back the balance
    }
}
