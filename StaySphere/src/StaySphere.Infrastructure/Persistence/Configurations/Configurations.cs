using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StaySphere.Domain.Booking;
using StaySphere.Domain.Catalog;
using StaySphere.Domain.Engagement;
using StaySphere.Domain.Identity;
using StaySphere.Domain.Payments;
using StaySphere.Domain.Platform;
using StaySphere.Domain.Pricing;
using StaySphere.Domain.Reviews;
using StaySphere.Domain.Trust;

namespace StaySphere.Infrastructure.Persistence.Configurations;

// One schema per bounded context keeps module data boundaries explicit and extractable (ADR-001).

internal sealed class UserConfiguration : IEntityTypeConfiguration<User>
{
    public void Configure(EntityTypeBuilder<User> b)
    {
        b.ToTable("Users", "identity");
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.NormalizedEmail).HasMaxLength(256);
        b.HasIndex(x => x.NormalizedEmail).IsUnique();
        b.Property(x => x.PasswordHash).HasMaxLength(512);
        b.Property(x => x.DisplayName).HasMaxLength(80);
        b.Property(x => x.Bio).HasMaxLength(1000);
        b.Property(x => x.AvatarUrl).HasMaxLength(1000);
        b.Property(x => x.PreferredCurrency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.PreferredLanguage).HasMaxLength(8).HasDefaultValue("en");
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.SecurityStamp).HasMaxLength(64);
        b.Property(x => x.HostVerification).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.HostVerificationLegalName).HasMaxLength(120);
        b.Property(x => x.HostVerificationNote).HasMaxLength(1000);
        b.Property(x => x.IdentitySessionId).HasMaxLength(100);
        b.HasIndex(x => x.HostVerification).HasFilter("[HostVerification] = 'Pending'");
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasMany(x => x.Roles).WithOne().HasForeignKey(r => r.UserId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Roles).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class UserRoleConfiguration : IEntityTypeConfiguration<UserRole>
{
    public void Configure(EntityTypeBuilder<UserRole> b)
    {
        b.ToTable("UserRoles", "identity");
        b.HasKey(x => new { x.UserId, x.Role });
        b.Property(x => x.Role).HasMaxLength(20);
    }
}

internal sealed class ConsentRecordConfiguration : IEntityTypeConfiguration<ConsentRecord>
{
    public void Configure(EntityTypeBuilder<ConsentRecord> b)
    {
        b.ToTable("ConsentRecords", "identity");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.PolicyVersion).HasMaxLength(20);
        b.Property(x => x.IpAddress).HasMaxLength(45);
        b.HasIndex(x => new { x.UserId, x.Purpose, x.RecordedAt });
    }
}

internal sealed class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("RefreshTokens", "identity");
        b.Property(x => x.TokenHash).HasMaxLength(64);
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.HasIndex(x => new { x.UserId, x.FamilyId });
        b.Property(x => x.CreatedByIp).HasMaxLength(64);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class UserTokenConfiguration : IEntityTypeConfiguration<UserToken>
{
    public void Configure(EntityTypeBuilder<UserToken> b)
    {
        b.ToTable("UserTokens", "identity");
        b.Property(x => x.TokenHash).HasMaxLength(64);
        b.Property(x => x.Purpose).HasConversion<string>().HasMaxLength(30);
        b.HasIndex(x => new { x.UserId, x.Purpose, x.TokenHash });
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ExternalLoginConfiguration : IEntityTypeConfiguration<ExternalLogin>
{
    public void Configure(EntityTypeBuilder<ExternalLogin> b)
    {
        b.ToTable("ExternalLogins", "identity");
        b.Property(x => x.Provider).HasMaxLength(20);
        b.Property(x => x.Subject).HasMaxLength(ExternalLogin.MaxSubjectLength);
        b.Property(x => x.Email).HasMaxLength(256);
        // One StaySphere account per provider identity; a user may link several providers but each only once.
        b.HasIndex(x => new { x.Provider, x.Subject }).IsUnique();
        b.HasIndex(x => new { x.UserId, x.Provider }).IsUnique();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PropertyConfiguration : IEntityTypeConfiguration<Property>
{
    public void Configure(EntityTypeBuilder<Property> b)
    {
        b.ToTable("Properties", "catalog", t =>
        {
            t.HasCheckConstraint("CK_Properties_MaxGuests", "[MaxGuests] BETWEEN 1 AND 50");
            t.HasCheckConstraint("CK_Properties_BasePrice", "[BasePrice] >= 0");
            t.HasCheckConstraint("CK_Properties_CleaningFee", "[CleaningFee] >= 0");
        });
        b.Property(x => x.Title).HasMaxLength(120);
        b.Property(x => x.Description).HasMaxLength(5000);
        b.Property(x => x.HouseRules).HasMaxLength(2000);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.PropertyType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.RoomType).HasConversion<string>().HasMaxLength(30);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CancellationPolicy).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Bathrooms).HasPrecision(4, 1);
        b.Property(x => x.WeekendAdjustmentPercent).HasPrecision(6, 2);
        b.Property(x => x.WeeklyDiscountPercent).HasPrecision(5, 2);
        b.Property(x => x.MonthlyDiscountPercent).HasPrecision(5, 2);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.OwnsOne(x => x.Address, a =>
        {
            a.Property(p => p.Line1).HasMaxLength(200).HasColumnName("AddressLine1");
            a.Property(p => p.Line2).HasMaxLength(200).HasColumnName("AddressLine2");
            a.Property(p => p.City).HasMaxLength(100).HasColumnName("City");
            a.Property(p => p.Region).HasMaxLength(100).HasColumnName("Region");
            a.Property(p => p.PostalCode).HasMaxLength(20).HasColumnName("PostalCode");
            a.Property(p => p.CountryCode).HasMaxLength(2).HasColumnName("CountryCode");
            a.Property(p => p.Country).HasMaxLength(100).HasColumnName("Country");
            a.HasIndex(p => new { p.CountryCode, p.City });
        });
        b.HasOne<User>().WithMany().HasForeignKey(x => x.HostId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.Status, x.BasePrice });
        b.HasIndex(x => new { x.Status, x.RatingAverage });
        b.HasIndex(x => new { x.Latitude, x.Longitude });
        b.HasIndex(x => x.HostId);
        b.HasIndex(x => new { x.Status, x.PublishedAt });

        b.HasMany(x => x.Images).WithOne().HasForeignKey(i => i.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.TourScenes).WithOne().HasForeignKey(t => t.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.Amenities).WithOne().HasForeignKey(a => a.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.SeasonalPrices).WithOne().HasForeignKey(s => s.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.BlockedDates).WithOne().HasForeignKey(s => s.PropertyId).OnDelete(DeleteBehavior.Cascade);
        foreach (var nav in new[] { nameof(Property.Images), nameof(Property.Amenities), nameof(Property.SeasonalPrices), nameof(Property.BlockedDates), nameof(Property.TourScenes) })
            b.Navigation(nav).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.IsBookable);
    }
}

internal sealed class PropertyImageConfiguration : IEntityTypeConfiguration<PropertyImage>
{
    public void Configure(EntityTypeBuilder<PropertyImage> b)
    {
        b.ToTable("PropertyImages", "catalog");
        b.Property(x => x.Url).HasMaxLength(1000);
        b.Property(x => x.ThumbnailUrl).HasMaxLength(1000);
        b.Property(x => x.BlobKey).HasMaxLength(300);
        b.HasIndex(x => new { x.PropertyId, x.SortOrder });
    }
}

internal sealed class TourSceneConfiguration : IEntityTypeConfiguration<TourScene>
{
    public void Configure(EntityTypeBuilder<TourScene> b)
    {
        b.ToTable("TourScenes", "catalog");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(TourScene.MaxNameLength);
        b.Property(x => x.Url).HasMaxLength(1000);
        b.Property(x => x.ThumbnailUrl).HasMaxLength(1000);
        b.Property(x => x.BlobKey).HasMaxLength(300);
        b.HasIndex(x => new { x.PropertyId, x.SortOrder });
        // Doorway links live with their room as a JSON column: they're always read and replaced together.
        b.OwnsMany(x => x.Hotspots, h => h.ToJson());
    }
}

internal sealed class PropertyAmenityConfiguration : IEntityTypeConfiguration<PropertyAmenity>
{
    public void Configure(EntityTypeBuilder<PropertyAmenity> b)
    {
        b.ToTable("PropertyAmenities", "catalog");
        b.HasKey(x => new { x.PropertyId, x.AmenityCode });
        b.Property(x => x.AmenityCode).HasMaxLength(40);
        b.HasOne<Amenity>().WithMany().HasForeignKey(x => x.AmenityCode).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.AmenityCode);
    }
}

internal sealed class AmenityConfiguration : IEntityTypeConfiguration<Amenity>
{
    public void Configure(EntityTypeBuilder<Amenity> b)
    {
        b.ToTable("Amenities", "catalog");
        b.HasKey(x => x.Code);
        b.Property(x => x.Code).HasMaxLength(40);
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Category).HasMaxLength(40);
        b.Property(x => x.Icon).HasMaxLength(40);
        b.HasData(AmenityCatalog.All);
    }
}

internal sealed class SeasonalPriceConfiguration : IEntityTypeConfiguration<SeasonalPrice>
{
    public void Configure(EntityTypeBuilder<SeasonalPrice> b)
    {
        b.ToTable("SeasonalPricing", "pricing", t => t.HasCheckConstraint("CK_SeasonalPricing_Dates", "[End] > [Start]"));
        b.HasIndex(x => new { x.PropertyId, x.Start });
    }
}

internal sealed class BlockedDateConfiguration : IEntityTypeConfiguration<BlockedDate>
{
    public void Configure(EntityTypeBuilder<BlockedDate> b)
    {
        b.ToTable("BlockedDates", "pricing");
        b.HasKey(x => new { x.PropertyId, x.Date });
        b.HasIndex(x => x.SourceCalendarId).HasFilter("[SourceCalendarId] IS NOT NULL");
    }
}

internal sealed class PromotionConfiguration : IEntityTypeConfiguration<Promotion>
{
    public void Configure(EntityTypeBuilder<Promotion> b)
    {
        b.ToTable("Promotions", "pricing", t =>
        {
            t.HasCheckConstraint("CK_Promotions_Percent", "[PercentOff] > 0 AND [PercentOff] <= 50");
            t.HasCheckConstraint("CK_Promotions_Window", "[ValidTo] > [ValidFrom]");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(80).IsRequired();
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.PercentOff).HasPrecision(5, 2);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.Ignore(x => x.DomainEvents);
        // Pricing looks up active promotions per host and per listing on every quote.
        b.HasIndex(x => new { x.HostId, x.PropertyId }).HasFilter("[IsActive] = 1").HasDatabaseName("IX_Promotions_Active");
    }
}

internal sealed class CouponConfiguration : IEntityTypeConfiguration<Coupon>
{
    public void Configure(EntityTypeBuilder<Coupon> b)
    {
        b.ToTable("Coupons", "pricing", t => t.HasCheckConstraint("CK_Coupons_Percent", "[PercentOff] BETWEEN 0 AND 100"));
        b.Property(x => x.Code).HasMaxLength(40);
        b.HasIndex(x => x.Code).IsUnique();
        b.Property(x => x.Currency).HasMaxLength(3);
        b.Property(x => x.PercentOff).HasPrecision(5, 2);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class ReservationConfiguration : IEntityTypeConfiguration<Reservation>
{
    public void Configure(EntityTypeBuilder<Reservation> b)
    {
        b.ToTable("Reservations", "booking", t =>
        {
            t.HasCheckConstraint("CK_Reservations_Dates", "[CheckOut] > [CheckIn]");
            t.HasCheckConstraint("CK_Reservations_Guests", "[Guests] >= 1");
            t.HasCheckConstraint("CK_Reservations_Total", "[TotalAmount] >= 0");
        });
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.CouponCode).HasMaxLength(40);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CancellationPolicy).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.CancellationReason).HasMaxLength(500);
        b.Property(x => x.FailureReason).HasMaxLength(500);
        b.Property(x => x.DeclineReason).HasMaxLength(500);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.Status, x.ApprovalDeadline }).HasFilter("[Status] = 'AwaitingApproval'");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.GuestId, x.CheckIn });
        b.HasIndex(x => new { x.HostId, x.CheckIn });
        b.HasIndex(x => new { x.PropertyId, x.Status });
        b.HasIndex(x => new { x.Status, x.HoldExpiresAt }).HasFilter("[Status] IN ('Held','PaymentPending')");
        b.HasMany(x => x.NightRows).WithOne().HasForeignKey(n => n.ReservationId).OnDelete(DeleteBehavior.Cascade);
        b.HasMany(x => x.History).WithOne().HasForeignKey(h => h.ReservationId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.NightRows).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.History).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.HoldsInventory);
    }
}

internal sealed class ReservationNightConfiguration : IEntityTypeConfiguration<ReservationNight>
{
    public void Configure(EntityTypeBuilder<ReservationNight> b)
    {
        b.ToTable("ReservationNights", "booking");
        b.HasKey(x => new { x.ReservationId, x.Night });
        // THE double-booking guard: at most one active reservation may occupy a property-night.
        b.HasIndex(x => new { x.PropertyId, x.Night }).IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_ReservationNights_ActivePropertyNight");
    }
}

internal sealed class ReservationStatusChangeConfiguration : IEntityTypeConfiguration<ReservationStatusChange>
{
    public void Configure(EntityTypeBuilder<ReservationStatusChange> b)
    {
        b.ToTable("ReservationStatusHistory", "booking");
        b.Property(x => x.From).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.To).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(500);
    }
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> b)
    {
        b.ToTable("Payments", "payments", t => t.HasCheckConstraint("CK_Payments_Amount", "[Amount] >= 0"));
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Provider).HasMaxLength(40);
        b.Property(x => x.ProviderPaymentId).HasMaxLength(100);
        b.Property(x => x.CardLast4).HasMaxLength(4);
        b.Property(x => x.FailureReason).HasMaxLength(500);
        b.Property(x => x.IdempotencyKey).HasMaxLength(100);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.Provider, x.ProviderPaymentId }).IsUnique().HasFilter("[ProviderPaymentId] IS NOT NULL");
        b.HasIndex(x => new { x.PayerId, x.IdempotencyKey }).IsUnique();
        // At most one live (pending or succeeded) payment per reservation.
        b.HasIndex(x => x.ReservationId).IsUnique().HasFilter("[Status] IN ('Pending','Authorized','Succeeded','PartiallyRefunded','Refunded')")
            .HasDatabaseName("UX_Payments_LiveReservation");
        b.HasIndex(x => new { x.Status, x.CreatedAt });
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Transactions).WithOne().HasForeignKey(t => t.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Refunds).WithOne().HasForeignKey(t => t.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.Navigation(x => x.Transactions).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Navigation(x => x.Refunds).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.RefundedAmount);
    }
}

internal sealed class PaymentTransactionConfiguration : IEntityTypeConfiguration<PaymentTransaction>
{
    public void Configure(EntityTypeBuilder<PaymentTransaction> b)
    {
        b.ToTable("PaymentTransactions", "payments");
        b.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProviderReference).HasMaxLength(100);
    }
}

internal sealed class SplitPaymentConfiguration : IEntityTypeConfiguration<SplitPayment>
{
    public void Configure(EntityTypeBuilder<SplitPayment> b)
    {
        b.ToTable("SplitPayments", "payments", t => t.HasCheckConstraint("CK_SplitPayments_Total", "[Total] > 0"));
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => x.ReservationId).IsUnique(); // one split per booking
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Payment>().WithMany().HasForeignKey(x => x.PaymentId).OnDelete(DeleteBehavior.Restrict);
        b.HasMany(x => x.Shares).WithOne().HasForeignKey(s => s.SplitPaymentId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Shares).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.OrganizerAmount);
    }
}

internal sealed class SplitShareConfiguration : IEntityTypeConfiguration<SplitShare>
{
    public void Configure(EntityTypeBuilder<SplitShare> b)
    {
        b.ToTable("SplitShares", "payments", t => t.HasCheckConstraint("CK_SplitShares_Amount", "[Amount] > 0"));
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ProviderPaymentId).HasMaxLength(100);
        b.Property(x => x.CardLast4).HasMaxLength(4);
        b.Property(x => x.FailureReason).HasMaxLength(300);
        b.HasIndex(x => x.Email); // "shares I've been asked to pay"
        b.HasIndex(x => new { x.Status, x.AttemptStartedAt }).HasFilter("[Status] = 'Processing'");
        b.HasIndex(x => x.AttemptId).IsUnique().HasFilter("[AttemptId] IS NOT NULL");
    }
}

internal sealed class RefundConfiguration : IEntityTypeConfiguration<Refund>
{
    public void Configure(EntityTypeBuilder<Refund> b)
    {
        b.ToTable("Refunds", "payments", t => t.HasCheckConstraint("CK_Refunds_Amount", "[Amount] > 0"));
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.ProviderRefundId).HasMaxLength(100);
    }
}

internal sealed class LedgerEntryConfiguration : IEntityTypeConfiguration<LedgerEntry>
{
    public void Configure(EntityTypeBuilder<LedgerEntry> b)
    {
        b.ToTable("LedgerEntries", "payments");
        b.Property(x => x.Account).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Description).HasMaxLength(200);
        b.HasIndex(x => new { x.HostId, x.OccurredAt });
        b.HasIndex(x => x.ReservationId);
    }
}

internal sealed class PayoutAccountConfiguration : IEntityTypeConfiguration<PayoutAccount>
{
    public void Configure(EntityTypeBuilder<PayoutAccount> b)
    {
        b.ToTable("PayoutAccounts", "payments");
        b.HasIndex(x => x.HostId).IsUnique();
        b.Property(x => x.AccountHolder).HasMaxLength(100);
        b.Property(x => x.MaskedAccount).HasMaxLength(40);
        b.Property(x => x.Country).HasMaxLength(2);
        b.Property(x => x.ProviderAccountId).HasMaxLength(64);
        b.Ignore(x => x.Destination);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.HostId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class HostPayoutConfiguration : IEntityTypeConfiguration<HostPayout>
{
    public void Configure(EntityTypeBuilder<HostPayout> b)
    {
        b.ToTable("HostPayouts", "payments", t => t.HasCheckConstraint("CK_HostPayouts_Amount", "[Amount] > 0"));
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Destination).HasMaxLength(40);
        b.Property(x => x.ProviderPayoutId).HasMaxLength(100);
        b.Property(x => x.FailureReason).HasMaxLength(500);
        b.Property(x => x.RowVersion).IsRowVersion();
        // Never two payouts in flight for the same host + currency (prevents double payment under concurrency).
        b.HasIndex(x => new { x.HostId, x.Currency }).IsUnique().HasFilter("[Status] = 'Processing'").HasDatabaseName("UX_HostPayouts_OneProcessing");
        b.HasIndex(x => new { x.HostId, x.CreatedAt });
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.PayoutId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class HostPayoutItemConfiguration : IEntityTypeConfiguration<HostPayoutItem>
{
    public void Configure(EntityTypeBuilder<HostPayoutItem> b)
    {
        b.ToTable("HostPayoutItems", "payments");
        b.HasIndex(x => x.ReservationId);
    }
}

internal sealed class WebhookEventConfiguration : IEntityTypeConfiguration<WebhookEvent>
{
    public void Configure(EntityTypeBuilder<WebhookEvent> b)
    {
        b.ToTable("WebhookEvents", "payments");
        b.Property(x => x.Provider).HasMaxLength(40);
        b.Property(x => x.EventId).HasMaxLength(100);
        b.Property(x => x.Type).HasMaxLength(60);
        b.Property(x => x.Payload).HasMaxLength(8000);
        b.HasIndex(x => new { x.Provider, x.EventId }).IsUnique(); // replay protection
    }
}

internal sealed class ReviewConfiguration : IEntityTypeConfiguration<Review>
{
    public void Configure(EntityTypeBuilder<Review> b)
    {
        b.ToTable("Reviews", "reviews", t =>
        {
            foreach (var c in new[] { "Overall", "Cleanliness", "Accuracy", "Communication", "Location", "CheckIn", "Value" })
                t.HasCheckConstraint($"CK_Reviews_{c}", $"[{c}] BETWEEN 1 AND 5");
        });
        b.HasIndex(x => x.ReservationId).IsUnique(); // one review per stay
        b.HasIndex(x => new { x.PropertyId, x.Status, x.CreatedAt });
        b.Property(x => x.Comment).HasMaxLength(2000);
        b.Property(x => x.HostResponse).HasMaxLength(1000);
        b.Property(x => x.ModerationNote).HasMaxLength(500);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne<Reservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class FavoriteConfiguration : IEntityTypeConfiguration<Favorite>
{
    public void Configure(EntityTypeBuilder<Favorite> b)
    {
        b.ToTable("Favorites", "engagement");
        b.HasKey(x => new { x.UserId, x.PropertyId });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ConversationConfiguration : IEntityTypeConfiguration<Conversation>
{
    public void Configure(EntityTypeBuilder<Conversation> b)
    {
        b.ToTable("Conversations", "engagement");
        b.HasIndex(x => new { x.GuestId, x.LastMessageAt });
        b.HasIndex(x => new { x.HostId, x.LastMessageAt });
        b.HasIndex(x => new { x.PropertyId, x.GuestId }).IsUnique();
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Messages).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> b)
    {
        b.ToTable("Messages", "engagement");
        b.Property(x => x.Body).HasMaxLength(4000);
        b.HasIndex(x => new { x.SenderId, x.SentAt }).HasFilter("[Safety] <> 0"); // trust rules count flagged messages per sender
        b.OwnsOne(x => x.Attachment, a =>
        {
            a.Property(p => p.StorageKey).HasColumnName("AttachmentKey").HasMaxLength(200);
            a.Property(p => p.FileName).HasColumnName("AttachmentName").HasMaxLength(200);
            a.Property(p => p.ContentType).HasColumnName("AttachmentContentType").HasMaxLength(100);
            a.Property(p => p.SizeBytes).HasColumnName("AttachmentSize");
        });
        b.Property(x => x.Language).HasMaxLength(8);
        b.HasIndex(x => new { x.ConversationId, x.SentAt });
    }
}

internal sealed class MessageTranslationConfiguration : IEntityTypeConfiguration<MessageTranslation>
{
    public void Configure(EntityTypeBuilder<MessageTranslation> b)
    {
        b.ToTable("MessageTranslations", "engagement");
        b.HasKey(x => new { x.MessageId, x.Language });
        b.Property(x => x.Language).HasMaxLength(8);
        b.Property(x => x.SourceLanguage).HasMaxLength(8);
        b.Property(x => x.Text).HasMaxLength(MessageTranslation.MaxTextLength);
        b.Property(x => x.Engine).HasMaxLength(40);
        b.HasOne<Message>().WithMany().HasForeignKey(x => x.MessageId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.RequestedById, x.CreatedAt }); // daily cap per user
    }
}

internal sealed class PushSubscriptionConfiguration : IEntityTypeConfiguration<PushSubscription>
{
    public void Configure(EntityTypeBuilder<PushSubscription> b)
    {
        b.ToTable("PushSubscriptions", "engagement");
        b.Property(x => x.Endpoint).HasMaxLength(Application.Engagement.PushRules.MaxEndpointLength);
        b.Property(x => x.EndpointHash).HasMaxLength(64);
        b.Property(x => x.P256dh).HasMaxLength(100);
        b.Property(x => x.Auth).HasMaxLength(40);
        b.Property(x => x.Device).HasMaxLength(Application.Engagement.PushRules.MaxDeviceLength);
        b.HasIndex(x => x.EndpointHash).IsUnique();
        b.HasIndex(x => x.UserId);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("Notifications", "engagement");
        b.Property(x => x.Type).HasMaxLength(60);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Body).HasMaxLength(1000);
        b.Property(x => x.Link).HasMaxLength(300);
        b.HasIndex(x => new { x.UserId, x.IsRead, x.CreatedAt });
    }
}

internal sealed class SupportTicketConfiguration : IEntityTypeConfiguration<SupportTicket>
{
    public void Configure(EntityTypeBuilder<SupportTicket> b)
    {
        b.ToTable("SupportTickets", "trust");
        b.Property(x => x.Category).HasMaxLength(50);
        b.Property(x => x.Subject).HasMaxLength(200);
        b.Property(x => x.Description).HasMaxLength(4000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Priority).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.Status, x.Priority });
        b.HasIndex(x => x.UserId);
        b.HasMany(x => x.Messages).WithOne().HasForeignKey(m => m.TicketId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Messages).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class TicketMessageConfiguration : IEntityTypeConfiguration<TicketMessage>
{
    public void Configure(EntityTypeBuilder<TicketMessage> b)
    {
        b.ToTable("TicketMessages", "trust");
        b.Property(x => x.Body).HasMaxLength(4000);
    }
}

internal sealed class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> b)
    {
        b.ToTable("Reports", "trust");
        b.Property(x => x.TargetType).HasMaxLength(30);
        b.Property(x => x.Reason).HasMaxLength(1000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => new { x.Status, x.CreatedAt });
    }
}

internal sealed class FraudCheckConfiguration : IEntityTypeConfiguration<FraudCheck>
{
    public void Configure(EntityTypeBuilder<FraudCheck> b)
    {
        b.ToTable("FraudChecks", "trust");
        b.Property(x => x.SubjectType).HasMaxLength(30);
        b.Property(x => x.RuleCode).HasMaxLength(60);
        b.Property(x => x.Details).HasMaxLength(500);
        b.Property(x => x.Decision).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Outcome).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.ResolutionNote).HasMaxLength(FraudCheck.MaxNoteLength);
        b.HasIndex(x => new { x.SubjectId, x.RuleCode, x.CreatedAt });
        b.HasIndex(x => new { x.Acknowledged, x.Score, x.CreatedAt }); // the review queue
        b.HasIndex(x => new { x.UserId, x.RuleCode, x.CreatedAt });
    }
}

internal sealed class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
{
    public void Configure(EntityTypeBuilder<AuditLog> b)
    {
        b.ToTable("AuditLogs", "platform");
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).UseIdentityColumn();
        b.Property(x => x.Action).HasMaxLength(80);
        b.Property(x => x.EntityType).HasMaxLength(60);
        b.Property(x => x.EntityId).HasMaxLength(60);
        b.Property(x => x.Details).HasMaxLength(4000);
        b.Property(x => x.IpAddress).HasMaxLength(64);
        b.Property(x => x.CorrelationId).HasMaxLength(64);
        b.HasIndex(x => new { x.Action, x.At });
        b.HasIndex(x => new { x.ActorId, x.At });
    }
}

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> b)
    {
        b.ToTable("OutboxMessages", "platform");
        b.HasKey(x => x.Id);
        b.Property(x => x.Type).HasMaxLength(100);
        b.Property(x => x.Payload).HasMaxLength(-1);
        b.Property(x => x.CorrelationId).HasMaxLength(64);
        b.Property(x => x.LastError).HasMaxLength(2000);
        b.Property<DateTimeOffset?>("LockedUntil");
        b.HasIndex(x => x.OccurredAt).HasFilter("[ProcessedAt] IS NULL AND [FailedAt] IS NULL").HasDatabaseName("IX_OutboxMessages_Pending");
    }
}

internal sealed class InboxMessageConfiguration : IEntityTypeConfiguration<InboxMessage>
{
    public void Configure(EntityTypeBuilder<InboxMessage> b)
    {
        b.ToTable("InboxMessages", "platform");
        b.HasKey(x => new { x.MessageId, x.Consumer });
        b.Property(x => x.Consumer).HasMaxLength(100);
    }
}

internal sealed class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<IdempotencyRecord> b)
    {
        b.ToTable("IdempotencyRecords", "platform");
        b.HasKey(x => new { x.Scope, x.UserId, x.Key });
        b.Property(x => x.Scope).HasMaxLength(100);
        b.Property(x => x.Key).HasMaxLength(100);
        b.Property(x => x.RequestHash).HasMaxLength(64);
        b.Property(x => x.ResponseBody).HasMaxLength(-1);
        b.HasIndex(x => x.ExpiresAt);
        b.Ignore(x => x.IsCompleted);
    }
}

internal sealed class AiPendingActionConfiguration : IEntityTypeConfiguration<AiPendingAction>
{
    public void Configure(EntityTypeBuilder<AiPendingAction> b)
    {
        b.ToTable("AiPendingActions", "platform");
        b.HasKey(x => x.Id);
        b.Property(x => x.ToolName).HasMaxLength(60);
        b.Property(x => x.ArgumentsJson).HasMaxLength(2000);
        b.Property(x => x.Summary).HasMaxLength(500);
        b.Property(x => x.ResultJson).HasMaxLength(2000);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.HasIndex(x => new { x.UserId, x.CreatedAt });
    }
}

public static class AmenityCatalog
{
    public static readonly Amenity[] All =
    [
        new("wifi", "Wi-Fi", "Essentials", "wifi"),
        new("kitchen", "Kitchen", "Essentials", "chef-hat"),
        new("washer", "Washing machine", "Essentials", "washing-machine"),
        new("dryer", "Dryer", "Essentials", "wind"),
        new("air-conditioning", "Air conditioning", "Essentials", "snowflake"),
        new("heating", "Heating", "Essentials", "flame"),
        new("workspace", "Dedicated workspace", "Essentials", "laptop"),
        new("tv", "TV", "Essentials", "tv"),
        new("parking", "Free parking", "Parking", "car"),
        new("ev-charger", "EV charger", "Parking", "plug-zap"),
        new("pool", "Pool", "Outdoor", "waves"),
        new("hot-tub", "Hot tub", "Outdoor", "bath"),
        new("bbq", "BBQ grill", "Outdoor", "beef"),
        new("garden", "Garden", "Outdoor", "trees"),
        new("beachfront", "Beachfront", "Location", "umbrella"),
        new("lake-access", "Lake access", "Location", "sailboat"),
        new("ski-in-out", "Ski-in/ski-out", "Location", "mountain-snow"),
        new("gym", "Gym", "Facilities", "dumbbell"),
        new("elevator", "Elevator", "Facilities", "arrow-up-down"),
        new("fireplace", "Indoor fireplace", "Facilities", "flame-kindling"),
        new("crib", "Crib", "Family", "baby"),
        new("high-chair", "High chair", "Family", "baby"),
        new("step-free", "Step-free access", "Accessibility", "accessibility"),
        new("smoke-alarm", "Smoke alarm", "Safety", "siren"),
        new("first-aid", "First aid kit", "Safety", "cross"),
        new("self-check-in", "Self check-in", "Services", "key-round"),
    ];
}

internal sealed class ListingDailyStatConfiguration : IEntityTypeConfiguration<ListingDailyStat>
{
    public void Configure(EntityTypeBuilder<ListingDailyStat> b)
    {
        b.ToTable("ListingDailyStats", "catalog");
        b.HasKey(x => new { x.PropertyId, x.Date });
    }
}

internal sealed class SearchQueryLogConfiguration : IEntityTypeConfiguration<SearchQueryLog>
{
    public void Configure(EntityTypeBuilder<SearchQueryLog> b)
    {
        b.ToTable("SearchQueryLogs", "catalog");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Location).HasMaxLength(SearchQueryLog.MaxLocationLength);
        b.HasIndex(x => x.SearchedAt);
    }
}

internal sealed class ExperienceConfiguration : IEntityTypeConfiguration<Domain.Experiences.Experience>
{
    public void Configure(EntityTypeBuilder<Domain.Experiences.Experience> b)
    {
        b.ToTable("Experiences", "experiences");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Title).HasMaxLength(120);
        b.Property(x => x.Description).HasMaxLength(4000);
        b.Property(x => x.Category).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.City).HasMaxLength(100);
        b.Property(x => x.CountryCode).HasMaxLength(2).IsFixedLength();
        b.Property(x => x.MeetingPoint).HasMaxLength(300);
        b.Property(x => x.PricePerGuest).HasPrecision(18, 2);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.ImageUrl).HasMaxLength(1000);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.Status, x.City });
        b.HasIndex(x => x.HostId);
        b.HasMany(x => x.Slots).WithOne().HasForeignKey(s => s.ExperienceId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Slots).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.HostId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ExperienceSlotConfiguration : IEntityTypeConfiguration<Domain.Experiences.ExperienceSlot>
{
    public void Configure(EntityTypeBuilder<Domain.Experiences.ExperienceSlot> b)
    {
        b.ToTable("ExperienceSlots", "experiences", t => t.HasCheckConstraint("CK_ExperienceSlots_Booked", "[Booked] >= 0 AND [Booked] <= [Capacity]"));
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Ignore(x => x.Remaining);
        b.HasIndex(x => new { x.ExperienceId, x.StartsAt });
    }
}

internal sealed class ExperienceBookingConfiguration : IEntityTypeConfiguration<Domain.Experiences.ExperienceBooking>
{
    public void Configure(EntityTypeBuilder<Domain.Experiences.ExperienceBooking> b)
    {
        b.ToTable("ExperienceBookings", "experiences");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Total).HasPrecision(18, 2);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.GuestId, x.StartsAt });
        b.HasIndex(x => x.SlotId);
        b.HasOne<Domain.Experiences.ExperienceSlot>().WithMany().HasForeignKey(x => x.SlotId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.GuestId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ReviewInsightConfiguration : IEntityTypeConfiguration<ReviewInsight>
{
    public void Configure(EntityTypeBuilder<ReviewInsight> b)
    {
        b.ToTable("ReviewInsights", "reviews");
        b.HasKey(x => x.PropertyId);
        b.Property(x => x.Summary).HasMaxLength(ReviewInsight.MaxSummaryLength);
        b.Property(x => x.Engine).HasMaxLength(30);
        // Lists are stored as JSON columns; Tags is queried with OPENJSON by the search filter.
        b.PrimitiveCollection(x => x.Highlights).HasMaxLength(1000);
        b.PrimitiveCollection(x => x.Considerations).HasMaxLength(1000);
        b.PrimitiveCollection(x => x.Tags).HasMaxLength(500);
        b.HasOne<Property>().WithOne().HasForeignKey<ReviewInsight>(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TripPlanConfiguration : IEntityTypeConfiguration<TripPlan>
{
    public void Configure(EntityTypeBuilder<TripPlan> b)
    {
        b.ToTable("TripPlans", "booking");
        b.HasKey(x => x.ReservationId);
        b.Property(x => x.PlanJson).HasMaxLength(20_000);
        b.Property(x => x.Engine).HasMaxLength(30);
        b.HasOne<Reservation>().WithOne().HasForeignKey<TripPlan>(x => x.ReservationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ArrivalGuideConfiguration : IEntityTypeConfiguration<ArrivalGuide>
{
    public void Configure(EntityTypeBuilder<ArrivalGuide> b)
    {
        b.ToTable("ArrivalGuides", "catalog");
        b.HasIndex(x => x.PropertyId).IsUnique();
        b.Property(x => x.Directions).HasMaxLength(ArrivalGuide.MaxTextLength);
        b.Property(x => x.AccessInstructions).HasMaxLength(ArrivalGuide.MaxTextLength);
        b.Property(x => x.Parking).HasMaxLength(ArrivalGuide.MaxTextLength);
        b.Property(x => x.WifiName).HasMaxLength(ArrivalGuide.MaxSecretLength);
        b.Property(x => x.WifiPasswordCipher).HasMaxLength(400); // ciphertext of at most MaxSecretLength characters
        b.Property(x => x.DoorCodeCipher).HasMaxLength(400);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class PriceAlertConfiguration : IEntityTypeConfiguration<PriceAlert>
{
    public void Configure(EntityTypeBuilder<PriceAlert> b)
    {
        b.ToTable("PriceAlerts", "engagement", t => t.HasCheckConstraint("CK_PriceAlerts_Dates", "[CheckOut] > [CheckIn]"));
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.RowVersion).IsRowVersion();
        // One live watch per stay per user; the job walks active alerts oldest-checked first.
        b.HasIndex(x => new { x.UserId, x.PropertyId, x.CheckIn, x.CheckOut }).IsUnique().HasFilter("[Status] = 'Active'");
        b.HasIndex(x => new { x.Status, x.LastCheckedAt }).HasFilter("[Status] = 'Active'");
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class WishlistConfiguration : IEntityTypeConfiguration<Wishlist>
{
    public void Configure(EntityTypeBuilder<Wishlist> b)
    {
        b.ToTable("Wishlists", "engagement");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Name).HasMaxLength(Wishlist.MaxNameLength);
        b.Property(x => x.InviteToken).HasMaxLength(40);
        b.HasIndex(x => x.InviteToken).IsUnique();
        b.HasIndex(x => x.OwnerId);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne<User>().WithMany().HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);

        b.HasMany(x => x.Members).WithOne().HasForeignKey(m => m.WishlistId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Members).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Items).WithOne().HasForeignKey(i => i.WishlistId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        b.HasMany(x => x.Votes).WithOne().HasForeignKey(v => v.WishlistId).OnDelete(DeleteBehavior.Cascade);
        b.Navigation(x => x.Votes).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class WishlistMemberConfiguration : IEntityTypeConfiguration<WishlistMember>
{
    public void Configure(EntityTypeBuilder<WishlistMember> b)
    {
        b.ToTable("WishlistMembers", "engagement");
        b.HasKey(x => new { x.WishlistId, x.UserId });
        b.HasIndex(x => x.UserId);
        b.HasOne<User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class WishlistItemConfiguration : IEntityTypeConfiguration<WishlistItem>
{
    public void Configure(EntityTypeBuilder<WishlistItem> b)
    {
        b.ToTable("WishlistItems", "engagement");
        b.HasKey(x => new { x.WishlistId, x.PropertyId });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.NoAction);
    }
}

internal sealed class WishlistVoteConfiguration : IEntityTypeConfiguration<WishlistVote>
{
    public void Configure(EntityTypeBuilder<WishlistVote> b)
    {
        b.ToTable("WishlistVotes", "engagement", t => t.HasCheckConstraint("CK_WishlistVotes_Value", "[Value] IN (-1, 1)"));
        b.HasKey(x => new { x.WishlistId, x.PropertyId, x.UserId });
    }
}

internal sealed class CalendarImportConfiguration : IEntityTypeConfiguration<CalendarImport>
{
    public void Configure(EntityTypeBuilder<CalendarImport> b)
    {
        b.ToTable("CalendarImports", "catalog");
        b.HasIndex(x => x.PropertyId);
        b.HasIndex(x => x.LastAttemptAt);
        b.Property(x => x.Name).HasMaxLength(CalendarImport.MaxNameLength);
        b.Property(x => x.UrlCipher).HasMaxLength(3000); // ciphertext of a URL of up to 2000 characters
        b.Property(x => x.UrlHost).HasMaxLength(255);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.LastError).HasMaxLength(300);
        b.Property(x => x.ETag).HasMaxLength(200);
        b.Property(x => x.NotifiedConflicts).HasMaxLength(2000);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.Ignore(x => x.NextSyncAt);
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class CalendarExportConfiguration : IEntityTypeConfiguration<CalendarExport>
{
    public void Configure(EntityTypeBuilder<CalendarExport> b)
    {
        b.ToTable("CalendarExports", "catalog");
        b.HasKey(x => x.PropertyId);
        b.HasIndex(x => x.TokenHash).IsUnique();
        b.Property(x => x.TokenHash).HasMaxLength(64).IsFixedLength();
        b.Property(x => x.TokenCipher).HasMaxLength(200);
        b.HasOne<Property>().WithOne().HasForeignKey<CalendarExport>(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class CleanerConfiguration : IEntityTypeConfiguration<Domain.Hosting.Cleaner>
{
    public void Configure(EntityTypeBuilder<Domain.Hosting.Cleaner> b)
    {
        b.ToTable("Cleaners", "hosting");
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Email).HasMaxLength(254);
        b.Property(x => x.Phone).HasMaxLength(40);
        b.Property(x => x.AccessTokenHash).HasMaxLength(64);
        b.Property(x => x.AccessTokenCipher).HasMaxLength(500);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => x.AccessTokenHash).IsUnique();
        b.HasIndex(x => new { x.HostId, x.IsActive });
        b.Ignore(x => x.DomainEvents);
    }
}

internal sealed class CleaningSettingsConfiguration : IEntityTypeConfiguration<Domain.Hosting.CleaningSettings>
{
    public void Configure(EntityTypeBuilder<Domain.Hosting.CleaningSettings> b)
    {
        b.ToTable("CleaningSettings", "hosting");
        b.HasKey(x => x.PropertyId);
        b.Property(x => x.Checklist).HasMaxLength(4000);
        b.Property(x => x.Pay).HasPrecision(18, 2);
        b.Ignore(x => x.ChecklistItems);
        b.HasOne<Property>().WithOne().HasForeignKey<Domain.Hosting.CleaningSettings>(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class TurnoverConfiguration : IEntityTypeConfiguration<Domain.Hosting.Turnover>
{
    public void Configure(EntityTypeBuilder<Domain.Hosting.Turnover> b)
    {
        b.ToTable("Turnovers", "hosting");
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
        b.Property(x => x.Pay).HasPrecision(18, 2);
        b.Property(x => x.Currency).HasMaxLength(3).IsFixedLength();
        b.Property(x => x.HostNote).HasMaxLength(Domain.Hosting.Turnover.MaxNoteLength);
        b.Property(x => x.IssueNote).HasMaxLength(Domain.Hosting.Turnover.MaxNoteLength);
        b.Property(x => x.CompletionNote).HasMaxLength(Domain.Hosting.Turnover.MaxNoteLength);
        b.Property(x => x.CompletedBy).HasMaxLength(10);
        b.Property(x => x.RowVersion).IsRowVersion();
        b.HasIndex(x => new { x.PropertyId, x.Date }).IsUnique(); // one turnover per listing per checkout day
        b.HasIndex(x => new { x.HostId, x.Date });
        b.HasIndex(x => new { x.CleanerId, x.Date });
        b.HasOne<Property>().WithMany().HasForeignKey(x => x.PropertyId).OnDelete(DeleteBehavior.Cascade);
        b.Ignore(x => x.DomainEvents);
        b.Ignore(x => x.IsOpen);
    }
}
