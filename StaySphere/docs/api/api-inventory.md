# 5. API Inventory (v1)

Base path `/api/v1`. All responses are JSON and all errors are RFC 9457 ProblemDetails with
`traceId`. Auth uses `Authorization: Bearer <access JWT>`. The refresh token travels in an
HttpOnly cookie.

Legend for the access column:
- **Anon**: anonymous
- **User**: any authenticated user
- **Owner**: resource-based check (owning user or host)
- Policy names refer to the policies listed in [05-security.md](../architecture/05-security.md)

The **Idem.** column marks endpoints that require an `Idempotency-Key` header.
The **RL** column gives the rate-limit policy.

## Auth & identity
| Method | Path | Access | Idem. | RL |
|---|---|---|---|---|
| POST | /auth/register | Anon | | `auth-strict` |
| POST | /auth/login | Anon | | `auth-strict` |
| POST | /auth/refresh | cookie | | `auth` |
| POST | /auth/logout | User | | |
| POST | /auth/verify-email | Anon (token) | | `auth` |
| POST | /auth/resend-verification | Anon | | `auth-strict` |
| POST | /auth/forgot-password | Anon | | `auth-strict` |
| POST | /auth/reset-password | Anon (token) | | `auth-strict` |
| POST | /auth/change-password | User | | `auth` |
| GET/PUT | /me, /me/profile `{displayName, bio, preferredCurrency, preferredLanguage?}` | User | | `preferredLanguage`: ISO 639-1 code messages are translated into (400 unsupported) |
| POST | /me/avatar | User | | `upload` |
| GET | /me/export | User | | `auth` (GDPR export) |
| GET | /me/consents | User | | Terms, Privacy, MarketingEmails, ProductAnalytics with policy version |
| PUT | /me/consents/{purpose} | User | | Append-only record; withdrawing Terms/Privacy → 422 |
| POST | /host/properties/{id}/listing-writer `{notes?, tone?}` | Host (own listing) | | AI listing writer: draft title/description/highlights + warnings; saves nothing; 20/day per host (429), AI rate limit |
| GET | /host/properties/{id}/calendar-sync | Host (own listing) | | Export feed URL + imported calendars (status, last sync, error, blocked nights, double-booking conflicts); no-store |
| POST | /host/properties/{id}/calendar-sync/export/rotate | Host (own listing) | | New export URL; the old one 404s |
| POST | /host/properties/{id}/calendar-sync/imports `{name, url}` | Host (own listing) | | Import an iCal feed (https/webcal, public hosts only, max 5) and sync it now; 422 bad URL, 409 limit |
| DELETE | /host/properties/{id}/calendar-sync/imports/{importId} | Host (own listing) | | Stop importing; releases the dates it blocked |
| POST | /host/properties/{id}/calendar-sync/imports/{importId}/sync | Host (own listing) | | Sync now (429 within a minute of the last attempt) |
| GET | /calendar/{token}.ics | Anonymous (secret token) | | The listing's iCal feed (text/calendar): StaySphere bookings + host blocks, no guest details; 404 for unknown/rotated tokens |
| GET, PUT | /host/properties/{id}/arrival-guide | Host (own listing) | | Check-in guide (204 if none); codes encrypted at rest; null keeps a code, "" clears it; no-store |
| GET | /host/properties/{id}/pricing-suggestion | Host (own listing) | | Smart pricing: suggested base price + weekend adjustment, factors with effects, 60-night calendar (flag `DynamicPricing`) |
| POST | /host/properties/{id}/pricing-suggestion/apply `{basePrice, weekendAdjustmentPercent}` | Host (own listing) | | Applies through the normal pricing rules; audited |
| GET | /host/performance?days=30\|90\|365&propertyId | Host | | Performance dashboard: KPIs vs previous period, daily/weekly series, funnel, responsiveness, reviews, market comparison, tips; 422 bad days, 404 not own listing |
| GET | /host/cleaning/turnovers?from&to&propertyId | Host | | Turnover schedule (default yesterday → +30 days, max 92; 422 longer range, 404 not own listing): turnovers with next arrival, window, tight flag, cleaner, status, notes; counts; pay this month per cleaner. Plans the host's listings first |
| PUT | /host/cleaning/turnovers/{id} `{cleanerId?, hostNote?}` | Host (own) | | Assign/unassign (resets the cleaner's notification) and set the note; 422 inactive/other host's cleaner, 409 closed |
| POST | /host/cleaning/turnovers/{id}/complete `{note?}` | Host (own) | | Mark done (from the day before checkout); 422 too early, 409 closed |
| GET/POST | /host/cleaning/cleaners `{name, email?, phone?}` | Host | | Active team with private link + upcoming jobs; 409 over 20 |
| PUT/DELETE | /host/cleaning/cleaners/{id} | Host (own) | | Edit, or remove (link stops working, open jobs unassigned, listing defaults cleared) |
| POST | /host/cleaning/cleaners/{id}/link/rotate | Host (own) | | New private link; the old one 404s |
| GET | /host/cleaning/settings | Host | | Per listing: default cleaner, duration, checklist, pay, currency |
| PUT | /host/cleaning/settings/{propertyId} `{defaultCleanerId?, durationMinutes, checklist[], pay?}` | Host (own listing) | | 30–720 min, ≤30 tasks of ≤120 chars; open future jobs get the new pay/default; 404 not own listing |
| GET | /cleaning/{token} | Anonymous (secret token), RL `anonymous` | | Cleaner's jobs (today−7 → +60): checklist, next arrival, pay, notes; address only for open jobs within 14 days; no-store, noindex, no-referrer; 404 unknown/rotated/removed |
| POST | /cleaning/{token}/jobs/{jobId}/start, /complete `{note?}`, /issue `{note}` | Anonymous (secret token) | | Start or finish a job (409 closed, 422 too early), or report a problem (3–1000 chars) — host notified |
| GET | /cleaning/{token}/calendar.ics | Anonymous (secret token) | | iCal feed of the cleaner's open jobs |
| GET/POST | /host/verification | Host | | Request verification (confirmed email; 409 while pending/verified) |
| POST | /host/verification/identity → `{url}` | Host | | Starts an ID-document check at the identity provider (422 when none is configured) |
| POST | /host/verification/identity/refresh | Host | | Reads the check's verdict after returning from the provider |
| GET | /admin/host-verifications | Admin | | Queue, `status` defaults to Pending |
| POST | /admin/host-verifications/{userId} | Admin | | Approve, or reject with a reason; host notified (in-app + email) |
| DELETE | /me | User | | (anonymise and delete) |

## Catalog & hosting
| Method | Path | Access |
|---|---|---|
| POST | /hosts (become a host) | User |
| GET | /properties/{id} | Anon (published) / Owner (draft) |
| POST | /properties | `CanCreateProperty` |
| PUT/PATCH | /properties/{id} | `CanManageProperty` (owner or admin) |
| DELETE | /properties/{id} | `CanManageProperty` (soft delete) |
| POST | /properties/{id}/publish, /unpublish | `CanManageProperty` |
| POST | /properties/{id}/images (multipart) | `CanManageProperty`, RL `upload` |
| PUT | /properties/{id}/images/order | `CanManageProperty` |
| DELETE | /properties/{id}/images/{imageId} | `CanManageProperty` |
| PUT | /properties/{id}/amenities, /rules, /policy | `CanManageProperty` |
| GET | /amenities | Anon |
| GET | /host/properties | Host |
| POST | /properties/{id}/view | Anon, RL `anonymous` | Counts a listing view (once per visitor per day; host excluded); 204, 404 unless published |
| GET | /properties/{id}/similar | Anon |
| GET | /properties/{id}/weather | Anon (cached) |

## Availability & pricing
| Method | Path | Access |
|---|---|---|
| GET | /properties/{id}/availability?from&to | Anon |
| PUT | /properties/{id}/blocked-dates | `CanManageProperty` |
| GET/PUT | /properties/{id}/pricing (base, cleaning, rules, seasonal) | `CanManageProperty` |
| POST | /properties/{id}/quote `{checkIn, checkOut, guests, couponCode}` | Anon. The server-authoritative quote returns a line-item breakdown and a signed `quoteId`. |

## Search & geo
| Method | Path | Access |
|---|---|---|
| GET | /search/properties?q&lat&lng&radiusKm&bbox&checkIn&checkOut&guests&type&minPrice&maxPrice&bedrooms&beds&bathrooms&amenities[]&tags[]&hasTour&minRating&instantBook&petFriendly&sort&page&pageSize&cursor | Anon, RL `anon` |
| GET | /search/suggest?q | Anon (destinations autocomplete) |
| GET | /properties/{id}/reviews/insights | Anon | Review digest (summary, guests love, worth knowing, tags); 204 until built |
| POST | /search/interpret `{query}` | Anon, RL `ai` | Plain-language trip description → validated filters + "understood" chips; AI model or rules parser |
| GET | /admin/search-insights?days | Admin | Anonymised top destinations and zero-result searches (min 3 searches per term) |
| GET | /geo/geocode?q | Anon (cached, throttled proxy to provider) |
| GET | /destinations/featured | Anon |
| GET | /currencies, /currencies/rates | Anon |

## Reservations
| Method | Path | Access | Idem. |
|---|---|---|---|
| POST | /reservations `{propertyId, checkIn, checkOut, guests, quoteId, couponCode}`: creates a **Held** reservation (10 min) | User | ✅ |
| GET | /reservations (mine as guest) | User | |
| GET | /reservations/{id} | `CanViewReservation` (guest, host of property, support, admin) | |
| POST | /properties/{id}/tour/scenes (multipart `file`, `name`) | Host (own listing), RL `upload`, 31 MB | Adds a 360° room; 422 unless equirectangular 2:1 |
| PUT | /properties/{id}/tour/scenes/{sceneId} `{name, initialYaw, hotspots[{targetSceneId, yaw, pitch}]}` | Host | Doorways must lead to another room of the tour |
| GET | /properties/{id}/tour/scenes/{sceneId}/full, …/thumb | Anon (drafts: host/admin), RL `anon` | Tour image served same-origin (the viewer fetches it; cross-origin storage would need CORS and a looser CSP); `Cache-Control: immutable` |
| DELETE | /properties/{id}/tour/scenes/{sceneId} | Host | Also removes doorways that led to it |
| PUT | /properties/{id}/tour/order `{sceneIds}` | Host | |
| GET | /reservations/{id}/arrival-guide | Guest (own, confirmed/completed) | Check-in guide; address+directions from 7 days before, codes from the day before; 409 if not confirmed; no-store, audited |
| POST, GET | /reservations/{id}/split | Organizer (guest) | Split a paid, confirmed trip with friends by email / view it (204 if not split) |
| DELETE | /reservations/{id}/split/shares/{shareId} | Organizer | Withdraw an unpaid invitation |
| GET | /split-shares | User | Shares sent to your account's email |
| POST | /split-shares/{shareId}/pay | Invited friend | Pay a share with a provider token; 402 declined, `Processing` = awaiting provider |
| GET, POST | /price-alerts | User | Your price alerts / watch a stay (idempotent per stay; optional target total) |
| DELETE | /price-alerts/{id} | Owner | Stop watching |
| GET/POST | /wishlists | User | Your group wishlists / create one |
| GET/PUT/DELETE | /wishlists/{id} | Member (rename/delete: owner) | 404 for non-members |
| POST, DELETE | /wishlists/{id}/items, /wishlists/{id}/items/{propertyId} | Member (remove: owner or adder) | Adding counts as a 👍 |
| PUT | /wishlists/{id}/items/{propertyId}/vote `{value: 1, -1, 0}` | Member | 0 clears your vote |
| GET | /wishlists/invites/{token} | User, RL `auth` | What an invite is for, before joining |
| POST | /wishlists/join `{token}` | User, RL `auth` | |
| DELETE | /wishlists/{id}/members/me, /wishlists/{id}/members/{userId} | Member / owner | Leave / remove someone |
| POST | /wishlists/{id}/invite/rotate | Owner | New link; the old one stops working |
| GET | /reservations/{id}/trip-plan | Guest (own, confirmed, upcoming), RL `ai` | Day-by-day plan with weather and bookable experience sessions; generated on first view |
| POST | /reservations/{id}/trip-plan/regenerate | Guest, RL `ai` | Plans the stay again |
| POST | /reservations/{id}/cancel/preview | Owner. Returns the refund amount from the policy. | |
| POST | /reservations/{id}/cancel | `CanManageReservation` | ✅ |
| GET | /host/reservations | Host | |
| POST | /host/reservations/{id}/accept, /decline `{reason}` (request-to-book) | Owner host or admin | ✅ |

## Payments
| Method | Path | Access | Idem. |
|---|---|---|---|
| POST | /reservations/{id}/payment `{paymentMethodToken}` | Owner guest, RL `payment` | ✅ required |
| GET | /reservations/{id}/payment | Owner | |
| POST | /payments/webhook/{provider} | Signature-verified (no JWT) | event-id based |
| POST | /admin/payments/{id}/refund | `CanProcessRefund` | ✅ |
| GET | /host/earnings?from&to, /host/payouts | Host | |
| PUT | /host/payout-account `{accountHolder, iban, country}` | Host | | Simulator only; 422 when Stripe Connect collects bank details |
| POST | /host/payouts/onboarding → `{url}` | Host | | Stripe Connect hosted onboarding link (creates the connected account once per host) |
| POST | /host/payouts/account/refresh | Host | | Re-reads the connected account (payouts enabled, bank last 4, outstanding requirements) |
| POST | /host/payouts (pay out available balance now) | Host, RL `payment` | ✅ |
| GET | /admin/payouts | Admin | |
| GET, POST | /host/promotions; POST /host/promotions/{id}/deactivate | Host (own listings only) | |
| GET, POST | /admin/promotions; POST /admin/promotions/{id}/deactivate | Admin (platform-wide) | |
| GET | /properties/{id}/promotions | Anon | |
| GET | /countries (ISO code, name, flag, currencies; REST Countries, cached, built-in fallback) | Anon | |

## Reviews, favorites, messaging, notifications
| Method | Path | Access |
|---|---|---|
| GET | /properties/{id}/reviews?page | Anon |
| POST | /reviews `{reservationId, ratings…, comment}` | Owner guest (completed stay, within 30 days of checkout, once only) |
| POST | /reviews/{id}/response | Host of property |
| POST | /reviews/{id}/report | User |
| GET | /favorites | User |
| PUT / DELETE | /favorites/{propertyId} | User (idempotent by design) |
| GET | /conversations | User |
| POST | /conversations `{propertyId, reservationId?, message}` | User |
| GET | /conversations/{id}/messages?before | Participant |
| POST | /conversations/{id}/messages | Participant, RL `messaging` — screened: contact details masked until a confirmed booking; off-platform payment requests flagged. `MessageDto.safety {kind: payment\|contact, notice}` is worded for the viewer; `MessageDto.language` is the detected language (null when unclear). `ConversationDto.otherUserLanguage` is the language the other side reads |
| POST | /conversations/{id}/translations `{messageIds[≤20], language?}` → `[{messageId, language, sourceLanguage, text, translated, safety?}]` | Participant, RL `ai` — default language: the reader's; cached per message+language; contact details never sent to the model; translations screened (safety = what the translation revealed); 422 bad batch/language, 503 no model, 429 over 300/day |
| GET | /translation → `{available, languages[{code, name, nativeName}]}` | Anon, cached 5 min |
| POST | /conversations/{id}/attachments (multipart: file, caption?) — image (re-encoded) or PDF (no active content), ≤5 MB | Participant, RL `upload` |
| GET | /conversations/{id}/messages/{messageId}/attachment — private file, `no-store`, sandbox CSP | Participant |
| POST | /conversations/{id}/read | Participant |
| POST | /conversations/{id}/report | Participant |
| GET | /notifications, POST /notifications/read-all | User |
| GET | /push → `{enabled, publicKey}` | Anon, cached 5 min | VAPID public key browsers subscribe with; `enabled: false` when no keys are configured |
| PUT | /me/push-subscriptions `{endpoint, p256dh, auth, device?}` | User | Turn on push for this browser (upsert by endpoint; the latest account on a device owns it; max 10 devices, oldest dropped). 422 endpoint not https / not a known push service / bad keys, 503 push not configured |
| DELETE | /me/push-subscriptions `{endpoint}` | User | Turn off push for this browser (own subscriptions only) |
| POST | /push/renew `{oldEndpoint, endpoint, p256dh, auth}` | Anon (old endpoint = proof), RL `anonymous` | Service worker's `pushsubscriptionchange`; 404 unknown old endpoint, 422 invalid new one |

SignalR hubs: `/hubs/chat` (SendMessage, Typing, MarkRead; server → ReceiveMessage, Typing,
Presence, ReadReceipt) and `/hubs/notifications`. Both authenticate with an access token in the
query string, and that query string is excluded from request logging.

## Support & trust
| Method | Path | Access |
|---|---|---|
| POST/GET | /support/tickets | User |
| GET/POST | /support/tickets/{id}, /messages | Owner or SupportAgent |
| PATCH | /support/tickets/{id} (status, assign) | SupportAgent |
| POST | /reports | User |

## Admin
| Method | Path | Policy |
|---|---|---|
| GET | /admin/dashboard | `CanViewAdminDashboard` |
| GET/PATCH | /admin/users, /admin/users/{id}/suspend, /reinstate | `CanManageUsers` |
| GET/PATCH | /admin/properties, /{id}/suspend | `CanModerateProperty` |
| GET | /admin/reservations, /admin/payments | `CanViewAdminDashboard` |
| GET/PATCH | /admin/reviews (moderation queue) | `CanModerateReview` |
| GET/PATCH | /admin/reports | `CanManageUsers` |
| GET | /admin/fraud-alerts?status=open\|resolved\|all&rule&page&pageSize | Admin — trust review queue (open: riskiest first) |
| GET | /admin/fraud-alerts/summary | Admin — open, high-risk (score ≥ 70), reviewed in 7 days, open by rule |
| POST | /admin/fraud-alerts/{id}/resolve `{outcome: Confirmed\|Dismissed, note?, action?: none\|suspend_user\|suspend_listing}` | Admin — 422 action without Confirmed / wrong subject, 409 already reviewed |
| POST | /admin/fraud-alerts/{id}/acknowledge | Admin — legacy alias for resolve as Confirmed |
| GET | /admin/audit?actor&entity&from&to | `CanViewAudit` |
| CRUD | /admin/promotions, /admin/coupons | `CanManagePromotions` |
| GET/PUT | /admin/feature-flags (read-only view in prod) | Admin |

## AI assistant
| Method | Path | Access |
|---|---|---|
| POST | /ai/conversations | User, flag `AiAssistant` |
| POST | /ai/conversations/{id}/messages (SSE streaming response) | Owner, RL `ai` |
| POST | /ai/conversations/{id}/confirmations/{actionId} `{approve: bool}` | Owner |

## Ops
| Path | Purpose |
|---|---|
| /health/live | process up (no dependencies) |
| /health/ready | SQL, Redis, Blob, Service Bus |
| /health | detailed (internal network or admin only) |
| /swagger, /openapi/v1.json | API docs (enabled in non-prod; spec exported in CI) |

## Pagination contract
- Offset pagination: `?page=1&pageSize=20`, where pageSize must be 50 or less. The response
  shape is `{ items, page, pageSize, totalCount }`.
- Cursor pagination (search, messages, notifications): `?cursor=<opaque base64 of sort key + id>`.
  The response shape is `{ items, nextCursor }`. Both use the same `PagedResult<T>` contract
  interface, so search can switch to cursors without a v2.

## Experiences (feature flag `Experiences`; 404 while off)
| Method | Route | Auth | Idempotent | Notes |
|---|---|---|---|---|
| GET | /experiences?city&category&date&guests | Anon | | Published experiences with an upcoming session that has room, soonest first |
| GET | /experiences/{id} | Anon (drafts: owner/admin) | | Detail with upcoming sessions and seats left |
| POST | /experiences/{id}/bookings `{slotId, guests}` | User | ✅ | Total = price × guests (server); 409 when not enough seats (atomic) |
| GET | /experience-bookings | User | | Mine |
| POST | /experience-bookings/{id}/cancel | User | | Free until 24 h before; seats go back on sale |
| GET/POST | /host/experiences | Host | | List mine / create draft |
| POST | /host/experiences/{id}/slots `{startsAt, capacity?}` | Host | | No overlapping sessions; ≥ 2 h ahead |
| POST | /host/experiences/{id}/publish | Host | | Needs an upcoming session |
