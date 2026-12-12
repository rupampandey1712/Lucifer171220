# 4. Database ER Model

SQL Server (Azure SQL in production). There is one database, with **one schema per bounded
context**. All primary keys are UUIDv7 `uniqueidentifier`. Every aggregate root has
`CreatedAt`, `UpdatedAt` (`datetimeoffset(3)`) and `RowVersion` (`rowversion`). Soft delete
(`DeletedAt`) is used only where the brief requires retention, such as users and properties.
Financial tables are **insert-only**.

## ER diagram — core

```mermaid
erDiagram
    USERS ||--o{ USER_ROLES : has
    ROLES ||--o{ USER_ROLES : grants
    USERS ||--|| USER_PROFILES : has
    USERS ||--o{ REFRESH_TOKENS : owns
    USERS ||--o| HOSTS : "may become"
    HOSTS ||--o{ HOST_VERIFICATIONS : submits

    HOSTS ||--o{ PROPERTIES : lists
    PROPERTIES ||--|| ADDRESSES : "located at"
    PROPERTIES ||--o{ PROPERTY_IMAGES : shows
    PROPERTIES ||--o{ PROPERTY_AMENITIES : offers
    AMENITIES ||--o{ PROPERTY_AMENITIES : "is offered"
    PROPERTIES ||--o{ PROPERTY_RULES : enforces
    PROPERTIES ||--|| PROPERTY_POLICIES : "cancellation policy"

    PROPERTIES ||--o{ BLOCKED_DATES : blocks
    PROPERTIES ||--o{ PRICING_RULES : priced_by
    PROPERTIES ||--o{ SEASONAL_PRICING : priced_by

    USERS ||--o{ RESERVATIONS : books
    PROPERTIES ||--o{ RESERVATIONS : "is booked"
    RESERVATIONS ||--|{ RESERVATION_NIGHTS : occupies
    RESERVATIONS ||--o{ RESERVATION_GUESTS : includes
    RESERVATIONS ||--o{ RESERVATION_STATUS_HISTORY : tracks
    RESERVATIONS ||--o{ PAYMENTS : "paid by"
    PAYMENTS ||--o{ PAYMENT_TRANSACTIONS : records
    PAYMENTS ||--o{ REFUNDS : "refunded by"
    RESERVATIONS ||--o{ LEDGER_ENTRIES : produces
    HOSTS ||--o{ HOST_PAYOUTS : receives

    RESERVATIONS ||--o| REVIEWS : "reviewed once"
    REVIEWS ||--o| REVIEW_RESPONSES : "answered by host"

    USERS ||--o{ FAVORITES : saves
    PROPERTIES ||--o{ FAVORITES : "saved as"

    CONVERSATIONS ||--|{ CONVERSATION_PARTICIPANTS : has
    USERS ||--o{ CONVERSATION_PARTICIPANTS : joins
    CONVERSATIONS ||--o{ MESSAGES : contains
    RESERVATIONS |o--o{ CONVERSATIONS : context

    USERS ||--o{ NOTIFICATIONS : receives
    USERS ||--o{ SUPPORT_TICKETS : opens
    RESERVATIONS |o--o{ SUPPORT_TICKETS : about
    USERS ||--o{ REPORTS : files
    COUPONS ||--o{ COUPON_REDEMPTIONS : redeemed
    RESERVATIONS |o--o{ COUPON_REDEMPTIONS : uses
```

## Key tables (abridged columns)

### identity
| Table | Key columns | Constraints / indexes |
|---|---|---|
| Users | Id, Email, NormalizedEmail, PasswordHash, EmailConfirmed, LockoutEnd, AccessFailedCount, Status, SecurityStamp, PreferredCurrency, PreferredLanguage (ISO 639-1, default `en`) | UQ(NormalizedEmail) |
| Roles / UserRoles | Guest, Host, Admin, SupportAgent | PK(UserId, RoleId) |
| RefreshTokens | Id, UserId, TokenHash (SHA-256), FamilyId, ExpiresAt, RevokedAt, ReplacedById, CreatedByIp | UQ(TokenHash); IX(UserId, FamilyId) |
| UserProfiles | UserId (PK/FK), DisplayName, AvatarBlobKey, Bio, PreferredCurrency, Locale | — |
| ConsentRecords | UserId, Purpose, GrantedAt, WithdrawnAt | insert-only |

### catalog
| Table | Key columns | Constraints / indexes |
|---|---|---|
| Properties | Id, HostId, Title, Description, PropertyType, RoomType, MaxGuests, Bedrooms, Beds, Bathrooms (decimal(3,1)), BasePrice, CleaningFee, Currency, AddressId, Location (`geography` point) + Latitude/Longitude, InstantBook, Status (Draft/Published/Unlisted/Suspended), CancellationPolicy, RatingAvg, ReviewCount | CK(MaxGuests BETWEEN 1 AND 50), CK(BasePrice > 0); IX(Status, CityId) INCLUDE(...); spatial index on Location |
| Addresses | Id, Line1, Line2, City, Region, PostalCode, CountryCode | IX(CountryCode, City) |
| PropertyImages | Id, PropertyId, BlobKey, ThumbBlobKey, Width, Height, SortOrder, Status (Pending/Ready/Rejected), Fingerprint (64-bit dHash), AddedAt | UQ(PropertyId, SortOrder) |
| ListingDailyStats | PropertyId, Date, Views, PriceChecks | PK(PropertyId, Date); upserted with one `MERGE … WITH (HOLDLOCK)`; no visitor data |
| Amenities / PropertyAmenities | Code (wifi, pool, parking…), Category | PK(PropertyId, AmenityId) |

### pricing
| Table | Key columns | Notes |
|---|---|---|
| BlockedDates | PropertyId, Date, SourceCalendarId (null = blocked by the host; else the CalendarImport that blocked it) | PK(PropertyId, Date); IX(SourceCalendarId) WHERE NOT NULL |
| CalendarImports | Id, PropertyId, Name, UrlCipher (AES-GCM; the feed URL is a secret), UrlHost, Status (Pending/Ok/Failing), LastAttemptAt, LastSyncedAt, LastError, ConsecutiveFailures, EventCount, BlockedNights, ETag, RemoteLastModified, NotifiedConflicts, RowVersion | IX(PropertyId); IX(LastAttemptAt); FK Property (cascade) |
| CalendarExports | PropertyId, TokenHash (SHA-256, lookup), TokenCipher (AES-GCM, so the host can copy the URL again), CreatedAt, LastFetchedAt | PK(PropertyId); UX(TokenHash); FK Property (cascade) |
| PricingRules | PropertyId, Kind (Weekend/LengthOfStay/LastMinute), Adjustment (percent or amount), Params JSON | |
| ArrivalGuides | Id, PropertyId, Directions, AccessInstructions, Parking, WifiName, WifiPasswordCipher, DoorCodeCipher (AES-GCM `v1.` tokens), RowVersion | UX(PropertyId); FK Property (cascade) |
| SeasonalPricing | PropertyId, StartDate, EndDate, NightlyPrice | CK(EndDate > StartDate) |
| TaxRules | CountryCode, Region, Rate, Kind (Occupancy/VAT) | |
| Coupons / CouponRedemptions | Code, DiscountKind, Value, MaxRedemptions, ValidFrom/To | UQ(Code); UQ(CouponId, UserId) |

### booking — the double-booking guard
| Table | Key columns | Constraints / indexes |
|---|---|---|
| Reservations | Id, PropertyId, GuestId, CheckIn (date), CheckOut (date), Guests, BaseAmount, CleaningFee, ServiceFee, Taxes, Discount, TotalAmount, Currency, Status, HoldExpiresAt, QuoteHash, IdempotencyKey | CK(CheckOut > CheckIn); CK(Guests >= 1); IX(GuestId, CheckIn); IX(Status, HoldExpiresAt) filtered `WHERE Status='Held'`; UQ(GuestId, IdempotencyKey) |
| **ReservationNights** | ReservationId, PropertyId, Night (date), IsActive (bit) | **Filtered unique index `UQ(PropertyId, Night) WHERE IsActive = 1`** |
| ReservationStatusHistory | ReservationId, From, To, At, ActorId, Reason | insert-only |
| ReservationGuests | ReservationId, Adults, Children, Infants, Pets | |

A stay is materialised as one row per night. Two concurrent bookings that overlap by even
one night cannot both commit, because the second hits the unique index and receives a
`2601/2627` error, which we map to `409 Conflict`. This relies on a database constraint, so it
holds across any number of API instances without distributed locks. Cancelling, expiring or
failing a reservation sets `IsActive = 0` on its nights (keeping history) in the same
transaction as the status change. See [ADR-002](../adr/ADR-002-sql-server.md).

### hosting — cleaning & turnovers
| Table | Key columns | Constraints / indexes |
|---|---|---|
| Cleaners | Id, HostId, Name, Email, Phone, AccessTokenHash (SHA-256, lookup), AccessTokenCipher (AES-GCM, so the host can copy the link again), IsActive, RowVersion | UX(AccessTokenHash); IX(HostId, IsActive) |
| CleaningSettings | PropertyId, DefaultCleanerId, DurationMinutes (30–720), Checklist (newline-joined, ≤30 tasks), Pay decimal(18,2) | PK(PropertyId); FK Property (cascade) |
| Turnovers | Id, PropertyId, HostId, Date (checkout day), ReservationId / SourceCalendarId (the stay that ends), NextCheckIn, NextGuests, CleanerId, Status (Scheduled/Started/Done/Cancelled), Pay, Currency, HostNote, IssueNote, IssueReportedAt, StartedAt, CompletedAt, CompletedBy (host/cleaner), CompletionNote, CleanerNotifiedAt, ReminderSentAt, RowVersion | UX(PropertyId, Date) — one cleaning per listing per day; IX(HostId, Date); IX(CleanerId, Date); FK Property (cascade) |

### payments (insert-only ledger)
| Table | Key columns | Notes |
|---|---|---|
| Payments | Id, ReservationId, Amount, Currency, Status, Provider, ProviderPaymentId, IdempotencyKey | UQ(Provider, ProviderPaymentId); UQ(IdempotencyKey) |
| PaymentTransactions | PaymentId, Kind (Authorize/Capture/Fail/Void), Amount, ProviderRef, RawResponseHash | insert-only |
| Refunds | Id, PaymentId, Amount, Reason, Status, ProviderRefundId, IsReimbursement | CK(Amount > 0); IsReimbursement = split-payment payback to the organizer |
| PriceAlerts | Id, UserId, PropertyId, CheckIn, CheckOut, Guests, Currency, BaselineTotal, ReferenceTotal, TargetTotal, CurrentTotal, LowestTotal, Available, Status, LastCheckedAt | UX(UserId, PropertyId, CheckIn, CheckOut) WHERE Active; IX(Status, LastCheckedAt) WHERE Active |
| SplitPayments | Id, ReservationId, PaymentId, OrganizerId, Total, Currency, RowVersion | UX(ReservationId): one split per booking; CK(Total > 0) |
| SplitShares | Id, SplitPaymentId, Email, Amount, Status, PayerId, AttemptId, ProviderPaymentId, Reimbursed, RefundedAmount | IX(Email); UX(AttemptId) filtered; IX(Status, AttemptStartedAt) WHERE Processing |
| WebhookEvents | Provider, EventId, Type, ReceivedAt, ProcessedAt, PayloadHash | **UQ(Provider, EventId)**, used for replay protection |
| LedgerEntries | Id, ReservationId, HostId, Account (GuestPayment/PlatformFee/HostEarning/Refund/Adjustment/Payout), Debit, Credit, Currency, OccurredAt, CorrelationId | insert-only; DENY UPDATE/DELETE to app role |
| HostPayouts | HostId, PeriodStart, PeriodEnd, Amount, Status | |

### reviews / engagement / trust / platform
| Table | Notable constraints |
|---|---|
| Reviews | **UQ(ReservationId)** (one review per stay); six sub-ratings CK(BETWEEN 1 AND 5); Status (Published/Hidden/PendingModeration) |
| ReviewResponses | UQ(ReviewId) |
| Favorites | PK(UserId, PropertyId) |
| Conversations / Participants / Messages | Messages IX(ConversationId, SentAt DESC); Participants.LastReadMessageId for read receipts; Messages.Safety flags (1 contact masked, 2 off-platform payment) with a filtered IX(SenderId, SentAt) WHERE Safety <> 0; Messages.Language (detected, nullable) |
| MessageTranslations | PK(MessageId, Language), SourceLanguage, Text (screened), Safety, Engine, RequestedById, CreatedAt; FK → Messages (cascade); IX(RequestedById, CreatedAt) for the daily cap |
| Notifications | IX(UserId, IsRead, CreatedAt DESC) |
| PushSubscriptions | Endpoint (push service URL, allow-listed hosts only), EndpointHash (SHA-256 hex), P256dh, Auth (browser keys, base64url), Device label, CreatedAt, UpdatedAt, LastSuccessAt, ConsecutiveFailures. **UX(EndpointHash)** (one row per browser); IX(UserId); FK → Users (cascade); deleted on account deletion, 404/410 from the push service, or 5 failures in a row |
| SupportTickets | Status (Open/InProgress/WaitingForUser/Resolved/Closed), Priority, Category, AssigneeId |
| Reports | TargetType, TargetId, Reason, Status |
| FraudChecks / RiskSignals | RuleCode, Score, Subject (User/Reservation/Conversation/Property), Decision, Outcome (Pending/Confirmed/Dismissed), ResolvedById, ResolvedAt, ResolutionNote. IX(Acknowledged, Score, CreatedAt) for the review queue; IX(UserId, RuleCode, CreatedAt) |
| AuditLogs | ActorId, Action, EntityType, EntityId, Changes (JSON, PII-scrubbed), Ip, CorrelationId, At. Insert-only. |
| OutboxMessages | Id, Type, Payload (JSON), OccurredAt, ProcessedAt, Attempts, LastError, LockedUntil. IX filtered `WHERE ProcessedAt IS NULL`. |
| InboxMessages | PK(MessageId, Consumer), used for idempotent consumers |
| IdempotencyRecords | PK(Scope, UserId, Key), RequestHash, ResponseStatus, ResponseBody, ExpiresAt |
| SearchQueries | anonymised query analytics |

## Migrations and seeding
- EF Core migrations live in `StaySphere.Infrastructure/Persistence/Migrations`. All entities
  are configured through `IEntityTypeConfiguration<T>`.
- **Production**: CI produces an **idempotent SQL script** (`dotnet ef migrations script --idempotent`)
  and a migration bundle as build artifacts. They are applied by a gated pipeline step before the
  app rolls out. The app never migrates on startup outside Development. Migrations follow the
  expand/contract approach, so they stay backward compatible with the previous app version.
- **Seeding**: the `StaySphere.Seeder` console uses a fixed-seed Bogus generator to create
  120 properties, 25 hosts, 150 users, reservations and reviews. It is idempotent and runs only
  in Development/Test. Demo accounts: `guest@example.local`, `host@example.local`,
  `admin@example.local`, `support@example.local` with password `Passw0rd!Demo`, valid in dev only.
