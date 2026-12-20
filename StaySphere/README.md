# StaySphere

A production-style accommodation marketplace. Guests search, book and pay. Hosts list homes and manage calendars and earnings. Admins and support staff run the platform. An AI travel assistant searches real listings and can prepare bookings, but it never books without your explicit confirmation.

| Layer | Tech |
|---|---|
| API | **.NET 10**, ASP.NET Core (controllers, versioned `/api/v1`), EF Core 10 + SQL Server, FluentValidation, SignalR, Serilog, OpenTelemetry, Swagger |
| Architecture | Clean Architecture **modular monolith**: Domain → Application → Infrastructure → Api, plus a separate **Workers** host. Transactional **outbox** → **Azure Service Bus** (or in-memory) → idempotent consumers |
| Data / infra | SQL Server, Redis (cache, SignalR backplane), Azure Blob Storage (Azurite locally), Mailpit, Aspire Dashboard (OTLP) |
| AI | Microsoft Agent Framework (`ChatClientAgent`) on `Microsoft.Extensions.AI`. **Gemini** by default (official `Google.GenAI` SDK); Foundry Local, Ollama or any OpenAI-compatible endpoint by configuration. An offline rule-based engine is the fallback |
| Web | React 19, TypeScript, Vite, Tailwind CSS 4, TanStack Query, Zustand, React Hook Form + Zod, Leaflet/OpenStreetMap, Recharts, SignalR client. API types are **generated from OpenAPI** |
| Delivery | Docker multi-stage images, Docker Compose, GitHub Actions, **Bicep** (Container Apps, Azure SQL, Redis, Service Bus, Storage, Key Vault, App Insights, Front Door + WAF) |

> This is a portfolio project. All data is fake and no real payments are processed. The payment provider is a local simulator.

## Quick start (everything in Docker)

Requires Docker Desktop with about 6 GB of RAM.

```bash
cd StaySphere
cp .env.example .env            # optional; the defaults work
docker compose up -d --build    # first build takes a few minutes
```

| URL | What |
|---|---|
| http://localhost:5173 | **The app** |
| http://localhost:8081/swagger | API docs (OpenAPI) |
| http://localhost:8025 | Mailpit inbox (verification, booking and refund emails) |
| http://localhost:18888 | Traces, metrics and logs (Aspire Dashboard) |

> **Listing photos** for the demo data load from `picsum.photos`. If your network blocks that host you'll see a green house placeholder instead. Photos you upload as a host are stored locally and always show.

**Demo accounts.** Every account uses the password `Passw0rd!Demo`.

| Account | Role |
|---|---|
| `guest@example.local` | Guest |
| `host@example.local` | Host |
| `admin@example.local` | Admin |
| `support@example.local` | Support |

There are also `host01..24@example.local` and `guest001..149@example.local`. The deterministic seed creates 120 listings in 24 cities and about 460 reservations with payments, a ledger and reviews.

**Test cards** (enter them on the checkout page; they are turned into tokens in the browser):

| Card | Result |
|---|---|
| `4242 4242 4242 4242` | Success |
| `4000 0000 0000 0002` | Declined |
| `4000 0000 0000 9995` | Insufficient funds |
| `4000 0000 0000 0119` | Delayed; a webhook confirms it about 5 seconds later |
| `4000 0000 0000 0259` | Success, with a duplicate webhook (tests idempotency) |

### Local vs Azure (no Azure subscription needed)

Everything runs locally with emulators or in-process stand-ins. The Azure resources in `infrastructure/bicep` are only for a real deployment.

| In Azure | `docker compose up` | API from your IDE |
|---|---|---|
| Azure SQL | SQL Server 2022 container | Same container |
| Blob Storage (photos) | **Azurite** | Local folder (`.data/media`) |
| Azure Cache for Redis | Redis container | In-memory cache |
| Service Bus | In-memory bus inside the API (the **Service Bus emulator** with `--profile servicebus`) | In-memory bus |
| Email (Azure Communication Services) | **Mailpit** (http://localhost:8025) | Mailpit |
| Application Insights | **Aspire Dashboard** (http://localhost:18888) | Aspire Dashboard |
| Key Vault | `.env` file | .NET user secrets |
| Payment provider | Built-in fake provider (test cards below) | Same |
| Azure OpenAI | Gemini (free key) or offline rules; Foundry Local / Ollama optional | Same |

### AI assistant (Gemini by default)

The "Ask AI" assistant is a team of Microsoft Agent Framework agents: **travel**, **recommendations**, **support** (signed in), **host** (hosts) and **admin analytics** (admins). They act only through tools and never book or cancel without your confirmation. It uses **Google Gemini** by default:

1. Get a free API key at https://aistudio.google.com/apikey.
2. Docker: put `GEMINI_API_KEY=...` in `StaySphere/.env` (git-ignored) and run `docker compose up -d api`.
   Running the API from your IDE: `dotnet user-secrets set GEMINI_API_KEY ... --project src/StaySphere.Api`.

Without a key the app still works: it logs a warning at startup and the offline rule-based assistant answers. Each reply shows which engine answered.

| Provider | Settings (`.env` for Docker, user secrets or env vars for the IDE) |
|---|---|
| `Gemini` (default) | `GEMINI_API_KEY`; optional `AI_MODEL` to pin a version (default `gemini-flash-latest`) |
| `FoundryLocal` | `AI_PROVIDER=FoundryLocal`, `AI_BASE_URL=http://localhost:<port>/v1` (from `foundry service status`; use `host.docker.internal` instead of `localhost` when the API runs in Docker), `AI_MODEL=<id from foundry model list>`. Pick a model that supports tool calling |
| `Ollama` | `AI_PROVIDER=Ollama`, `AI_MODEL=llama3.2`, optional `AI_BASE_URL` |
| `OpenAI` | `AI_PROVIDER=OpenAI`, `AI_API_KEY`, `AI_MODEL`, optional `AI_BASE_URL` (Azure OpenAI v1, LM Studio, vLLM…) |
| `Rules` | Offline, no model |

In `appsettings`/user secrets the same settings are `AI:Provider`, `AI:Model`, `AI:BaseUrl` and `AI:ApiKey`.

### Optional profiles

```bash
# Azure Service Bus emulator + separate Workers container (the API only writes outbox rows)
docker compose -f docker-compose.yml -f docker-compose.servicebus.yml --profile servicebus up -d

# Local LLM for the assistant (Ollama in Docker)
docker compose --profile ai up -d
docker compose exec ollama ollama pull llama3.2      # any tool-calling model
AI_PROVIDER=Ollama AI_BASE_URL=http://ollama:11434 AI_MODEL=llama3.2 docker compose up -d api

# Real public APIs (OpenStreetMap Nominatim, Open-Meteo, Frankfurter, REST Countries) instead of mocks
EXTERNAL_SERVICES_MODE=Live docker compose up -d api

# The real API clients against WireMock stubs (no internet needed; admin UI at http://localhost:8089/__admin)
docker compose -f docker-compose.yml -f docker-compose.wiremock.yml up -d
```

## Sign-in options

Besides email and password, people can **continue with Google** (any Gmail or Google account), **Microsoft** (Outlook,
Hotmail, Live, work or school accounts) or **GitHub**. Each button appears only when that provider's client id and secret
are configured. Without them, the app behaves as before.

**Set up a provider.** Register StaySphere as an app with the provider, and give it this redirect URI (in production,
use your site's address in place of `http://localhost:5173`):

```
http://localhost:5173/api/v1/auth/external/<google|microsoft|github>/callback
```

| Provider | Where | Notes |
|---|---|---|
| Google | Google Cloud console → APIs & Services → Credentials → *Create OAuth client ID* (Web application) | Configure the OAuth consent screen first (scopes `openid`, `email`, `profile`) |
| Microsoft | Microsoft Entra admin center → App registrations → *New registration* | Supported account types: "any organizational directory and personal Microsoft accounts"; add a client secret under *Certificates & secrets* |
| GitHub | GitHub → Settings → Developer settings → *OAuth Apps* → New | Set the callback URL to the GitHub URI above |

Put the values in `.env` (`GOOGLE_CLIENT_ID`, `GOOGLE_CLIENT_SECRET`, `MICROSOFT_…`, `GITHUB_…`). With user secrets or
appsettings, the keys are `Auth:External:Google:ClientId`, `Auth:External:Google:ClientSecret`, and so on.

**How accounts are matched.**
- Signing in again with the same Google/Microsoft/GitHub account always opens the same StaySphere account.
- A Google or GitHub account with a *verified* email joins the StaySphere account that has that email. If that account
  never confirmed its email, its password is removed and its sessions end, because whoever created it may not own the address.
- Microsoft doesn't verify the email it reports, so a Microsoft sign-in never joins an existing account by email. It can
  create a new account (which must confirm its email), or be connected from **Account → Sign-in methods**.
- On the account page people can connect and disconnect providers. The last way to sign in can't be removed; accounts
  created with a provider can add a password through *Forgot password*.

**Bot protection (Cloudflare Turnstile).** Sign-up, log-in and password reset can require a Cloudflare Turnstile check.
It is usually invisible and asks for a click only when traffic looks automated. Create a widget in the Cloudflare
dashboard (Turnstile → Add widget, with your domain and `localhost`) and set `TURNSTILE_SITE_KEY` and
`TURNSTILE_SECRET_KEY`. For local testing, Cloudflare's always-pass keys are listed in `.env.example`. If Cloudflare can't
be reached, requests are let through (rate limits and lockout still apply) and a warning is logged.

**Why not Cloudflare Access for guest sign-in?** Cloudflare Access is built for employees reaching internal apps. It
is priced per user after the first 50 and puts its own login page in front of whatever it protects. Use it instead for
staff-only tools, such as the observability dashboard, Mailpit or a separate admin hostname, and allow only your staff's
Google Workspace or Microsoft accounts. The app doesn't depend on it: admin endpoints check the Admin role regardless.

## Natural-language search

Under the search bar, guests can describe a trip in their own words: *"quiet flat in Lisbon for 4 under €150 with
parking, first week of June"*. `POST /api/v1/search/interpret` turns that into the normal search filters (place, dates,
guests, budget, property type, amenities, pets, sort) and the results page shows a **"Searching for: …"** banner; every
filter stays editable.

- **With an AI key** it uses the configured model (Gemini by default) with structured JSON output. **Without one** (or if
  the model fails or takes over 8 s) a built-in rules parser answers instead, so the feature always works.
- The model's answer is **untrusted**: unknown property types and amenity codes are dropped, numbers are clamped and
  dates must be a future stay of 1–90 nights. A prompt-injection attempt can at most produce valid, harmless filters.
- Results are cached per query and day, so repeating a search costs no model calls. The endpoint uses the AI rate limit.

## 360° virtual tours

Guests can **walk through a place in first person before booking**: "Take the 360° tour" on a listing opens a full-screen
viewer where they drag (or tilt their phone) to look around and tap the arrows on the floor to walk into the next room;
a room bar jumps anywhere. Search has a **360° tour** filter and cards show a badge.

- **Hosts** build tours under Listings → **360° tour**: upload one 360° photo per room (equirectangular, 2:1, up to 30 MB,
  from a 360° camera or app), name it, then click a door in the photo to add a doorway to another room and set the
  starting view. Photos go through the same safety pipeline as listing photos (signature check, decode, size limits,
  re-encode to 4096×2048 which strips metadata, malware-scan port); non-360° photos are rejected with a clear message.
- **Demo data:** 11 real 360° interiors from [Poly Haven](https://polyhaven.com) (**CC0**, credited in
  `src/StaySphere.Infrastructure/Seeding/Tours/README.md`) make three tours (country house, hotel suite, wooden lodge)
  that the development seed attaches to matching demo listings, including the demo host's, so you can try both the
  guest viewer and the editor. Search with the **360° tour** filter to find them.
- Viewer: [Photo Sphere Viewer](https://photo-sphere-viewer.js.org) with its virtual-tour, markers and gyroscope plugins,
  loaded only when a tour is opened (three.js is in its own chunk).

## Price alerts

Pick dates on any listing and choose **Watch price for these dates** (optionally with a target total). The
`price-alerts` job re-quotes each watched stay at most hourly with the same server-side pricing as checkout (seasonal
prices, discounts, promotions, fees and taxes) and emails you when:

- the total drops **at least 5% below the last price we told you about** (so a price bouncing up and down can't spam
  you), or falls under your target; or
- dates that were **unavailable open up** (for example after a cancellation).

A cheaper price for dates you can't book isn't news. Stays shared by several watchers are quoted once per run. Alerts
expire at check-in, end if the listing stops being bookable, and are listed under **Price alerts** in the user menu
(current price, the drop since you started, lowest seen). Up to 20 per person; hosts can't watch their own listings.

## Calendar sync (iCal)

Hosts who also list on Airbnb, Booking.com or Vrbo open **Calendar sync** on a listing (Host → Listings):

- **Export:** a secret feed URL (`/api/v1/calendar/{token}.ics`) to paste into the other sites. It lists StaySphere
  bookings and the host's own blocked dates as all-day events, with no guest names. Only a hash of the token is used to
  look it up; **Create a new link** rotates it and the old URL stops working at once. Dates imported from other sites
  aren't exported, so two sites importing each other can't keep a date blocked forever.
- **Import:** up to 5 iCal feeds per listing, synced when added, every 30 minutes by the `calendar-sync` job (with
  backoff while a feed keeps failing, up to 12 hours), or with **Sync now**. Their bookings become blocked dates tagged
  with the feed, so search, quotes and booking all respect them. The host can't unblock those by hand (the other site
  owns them); removing the calendar releases them. Feed URLs are secrets on most sites, so they're stored encrypted and
  only the domain is ever shown again.
- **Safe by default:** a failed fetch, or a 200 response that isn't a calendar, never releases dates; after 3 failures in
  a row the host is told once. A booking elsewhere on nights already booked here is flagged on the page and emailed to
  the host as a **possible double booking** (each overlap once).
- **No way into the private network:** feeds must be `https://` on port 443 (`webcal://` is accepted and upgraded), and
  every connection, redirects included, is checked when it is made: the host name must resolve only to public internet
  addresses (no private, loopback, link-local/cloud-metadata or reserved ranges, IPv4 or IPv6). Responses are capped at
  2 MB and 20 seconds; conditional requests (ETag / Last-Modified) avoid refetching unchanged feeds.

## Fraud & scam detection

Rule-based and explainable: every rule queues an alert for a person in **Admin → Trust & safety**, and nothing is
blocked automatically.

- **Scam messages:** each guest ↔ host message is screened before it's stored. Until the two have a confirmed booking,
  emails, phone numbers (9+ digits, so dates and prices stay readable) and outside links are replaced with
  `[contact hidden]`. After booking, contact details flow freely for check-in. Requests to pay outside StaySphere (bank or
  wire transfer, Western Union, gift cards, "pay me directly", "avoid the fees"; PayPal, Zelle or crypto only when the
  message is about paying) are delivered with a warning to the recipient ("never pay by bank transfer, gift cards or
  crypto"), a note to the sender, and an alert (one per conversation per day). The alert quotes a PII-redacted excerpt.
  Sharing contact details before booking in 3+ messages a day is also reported.
- **Risky first bookings:** when a guest with no previous stays confirms or requests a booking, it's scored. Signals:
  account under a day old (+25), unverified email (+20), high value (+20 from about $1,500, +30 from $5,000), same-day or
  next-day check-in (+15), 21+ nights (+10), a declined payment in the last day (+20), and an off-platform payment request
  in the last 30 days (+30). A score of 50 or more is queued with the reasons in plain words.
- **Copied listing photos:** uploads get a 64-bit perceptual hash (dHash of a block-averaged 9×8 grayscale grid). It
  survives re-encoding, resizing and brightness changes. An outbox handler compares it with *earlier* photos on other
  hosts' listings: a 16-bit band pre-filter in SQL, then a Hamming distance of 6 or less. Near-blank images are ignored,
  and hosts may reuse photos across their own listings.
- **Review queue:** open alerts are sorted riskiest first, with filters for status and rule, and a summary (open, high
  risk, reviewed this week). Admins **Dismiss** or **Confirm** an alert with an optional note. Confirming can also
  **suspend the user** (their sessions are revoked) or **suspend the listing** in the same step. Each review is audited
  and shows who reviewed it and when.

## Live translation in messages

Guests and hosts can write in their own language. Set **Profile → Language for translated messages** (28 languages).

- **On request or automatically:** messages from the other side in another language get a **Translate** link. The
  **Auto-translate** switch in the chat header translates new ones as they arrive (remembered on that device).
  Translated text shows "Translated from Spanish · Show original". The header also shows what language the other
  person reads.
- **Language detection without a model:** each message's language is detected when it's sent: by script for
  Cyrillic, Greek, Arabic, Hebrew, Devanagari, Thai, CJK and Hangul, and by common words and tell-tale letters for
  Latin-script languages. Short or unclear messages ("ok", "15:00") aren't guessed. So the app only offers to
  translate what needs it, and auto-translate never sends same-language messages.
- **Translated by the configured AI model, cached:** each message is translated at most once per language, in batches,
  and the cached translation is shared by both participants. Use is capped at 300 messages per user per day.
- **Private and safe:**
  - Emails, phone numbers, links and `[contact hidden]` are swapped for placeholders before anything goes to the
    model, then put back.
  - Message text is passed as data and the model is told never to follow instructions in it.
  - Every translation is screened like a message: contact details stay hidden until a confirmed booking, even when a
    phone number was spelled out in words. A payment scam the rules only catch in translation, such as "págame por
    transferencia", warns the reader and goes to the trust queue.
- **Without a model** (`AI:Provider=Rules`, or no Gemini key), translation is hidden in the app and the API answers 503.

## Performance dashboard

**Host → Performance** (`/host/performance`; the old `/host/analytics` redirects there). Pick the last 30 days, 90 days
or 12 months, for all listings or just one. Amounts are shown in the host's preferred currency.

- **KPIs with change vs the previous period:** revenue (room + cleaning, spread over the nights stayed in the period),
  nights booked, occupancy, average daily rate, RevPAR, bookings, conversion (bookings ÷ views), average lead time and
  stay length, and cancellation rate. Money changes are shown in %, rates in points; a falling cancellation rate counts
  as good.
- **Trend charts:** revenue and nights per day (per week for 12 months), and listing views.
- **Booking funnel:** viewed the listing → checked a price → booked.
- **Responsiveness:** response rate within 24 h, median first-reply time, and acceptance rate for booking requests.
- **Review scores** for the period and the **next 30 days on the books**.
- **Listings table** with each listing's occupancy, ADR, revenue and conversion next to the **market**: published listings
  of the same type in the same city from other hosts (shown when at least 3 exist).
- **Suggestions** in plain words: priced above the market with lower occupancy, many views but few bookings, rarely
  seen, slow replies, low acceptance, cleanliness the weakest rating, or a mostly empty next month.
- **Export CSV** of the listings table (cells starting with `= + - @` are neutralised for spreadsheets).

Views and price checks are counted once per visitor (user, or a hashed IP) per listing per day. The host's own visits
don't count. They are stored as daily counters in `catalog.ListingDailyStats`, with no visitor data kept.

## Installable app, offline trips & push notifications

StaySphere is a Progressive Web App. In Chrome, Edge or Android, use **Account menu → Install app** (or the browser's
install icon). On iPhone/iPad, use Safari's **Share → Add to Home Screen**; the menu shows these steps. The installed app
opens in its own window and has shortcuts to Search, Trips and Messages.

- **Offline:** a service worker (`src/pwa/sw.ts`, built to `/sw.js`) caches the app shell, so the app opens without a
  connection. Trips, trip plans, conversations and listings you've opened are saved on the device and shown when
  offline. A banner says you're offline; booking, paying and sending need a connection. Anything the API marks
  `no-store` is never saved, including door codes, cleaner links and attachments. Saved trips and messages are deleted
  on logout, when the session ends and when you switch accounts. **Account → This device → Remove saved data** clears
  them by hand. Opening the app offline signs you in as the last person on that device (their profile only, never a
  token) until the connection is back.
- **Updates:** a new version downloads in the background and a **Reload** banner appears. Nothing reloads by itself.
- **Push notifications:** **Account → This device → Turn on notifications.** These are standard Web Push messages:
  encrypted end to end (RFC 8291), signed with VAPID (RFC 8292), and implemented in .NET with no push library. They go
  to devices when you're not in the app: new messages (high urgency), booking updates, cleaning reports and the rest
  of your notifications. Logging out turns them off on that device. The server only sends to known browser push
  services (FCM, Mozilla, Apple, Windows; set by `Push:AllowedHosts`), so a forged subscription can't make it call other
  URLs. Redirects are never followed. A device is forgotten once its push service reports it gone, or after 5 failures
  in a row.
- **Keys:** `docker compose` ships a dev-only VAPID key pair. Push is off when `Push:PublicKey`/`Push:PrivateKey` are
  empty. Generate your own pair for any real deployment, for example:
  ```bash
  openssl ecparam -name prime256v1 -genkey -noout -out vapid.pem
  openssl ec -in vapid.pem -outform DER | tail -c 65 | base64 | tr '/+' '_-' | tr -d '=\n'   # Push__PublicKey
  openssl ec -in vapid.pem -outform DER | head -c 39 | tail -c 32 | base64 | tr '/+' '_-' | tr -d '=\n'  # Push__PrivateKey
  ```
  Set `VAPID_PUBLIC_KEY`/`VAPID_PRIVATE_KEY` for compose, or `Push__PublicKey`/`Push__PrivateKey` and `Push__Subject`
  (a `mailto:` or `https:` contact) elsewhere. Changing the keys means devices have to turn notifications on again.
- The dev server (`npm run dev`) runs without a service worker. Use `npm run build && npx vite preview` or Docker to try
  the PWA.

## Accessibility

The target is **WCAG 2.2 AA**. `e2e/accessibility.spec.ts` runs [axe-core](https://github.com/dequelabs/axe-core) over
28 pages as a visitor, guest, host and admin and fails on any violation. It also checks the keyboard behaviour that
axe can't judge. What's in place:

- **Navigation:** a skip link; every page sets its tab title (`Trips · StaySphere`). After an in-app navigation, a
  polite live region announces the new title and focus moves to the page's `h1` (`RouteAnnouncer` in `src/lib/a11y.tsx`).
  Picking a conversation in Messages doesn't move focus.
- **Keyboard:** dialogs keep Tab inside, close with Escape and return focus to the button that opened them
  (`useFocusTrap`). The account menu follows the menu-button pattern: arrow keys, Home/End and Escape. The destination
  field is an ARIA combobox: arrow keys move through suggestions, Enter picks one, Escape closes the list. The AI
  assistant opens with focus in its message field and closes with Escape. The listing wizard's steps are a labelled
  list of buttons, with `aria-current="step"` on the current one.
- **Screen readers:** form errors are tied to their fields with `aria-invalid` and `aria-describedby`. Error toasts use
  `role="alert"` and stay for 10 s; other toasts use `role="status"`. Search result counts are announced. Messages
  carry `lang` for their language, or the translation's language. Table action columns have hidden header names.
  Decorative icons are hidden.
- **Visual:** text meets 4.5:1 contrast (muted text is `slate-500` or darker; coral badges use `coral-600`), and
  focus outlines are visible on every control, including composite fields. Turning on *reduce motion* in the OS stops
  animations, transitions and smooth scrolling.

Automated checks catch only part of the problem. Before a release, try new screens with only a keyboard, at 200% zoom,
and with a screen reader (VoiceOver or NVDA).

## Cleaning & turnovers

**Host → Cleaning** (`/host/cleaning`) plans a turnover for every checkout, from StaySphere bookings and from stays
in imported calendars (Airbnb, Booking.com, …). Each listing gets at most one cleaning per day.

- **Schedule:** cleanings grouped by day with the next arrival, how many guests are coming and the window in between.
  Same-day turnovers shorter than the clean takes are flagged **tight**. The host assigns a cleaner, adds a note, or
  marks a job done; the page shows open jobs, unassigned jobs, tight turnovers, reported problems and pay per cleaner
  for the month.
- **Team:** up to 20 cleaners per host. Cleaners don't need an account. Each gets a **private link**
  (`/cleaning/{token}`) to copy, renew (the old link stops working) or switch off by removing the cleaner. Their open
  jobs then become unassigned.
- **Listing settings:** default cleaner, how long a clean takes, pay per clean, and a checklist of up to 30 tasks. New
  turnovers pick these up, and so do open ones still on the old default.
- **The cleaner's page** lists their jobs with the checklist, next arrival and pay, plus buttons to start, mark done
  (with an optional note) or report a problem. The host is notified in the app and, for problems, by email. The
  address appears only for jobs within 14 days. An "Add to my calendar" iCal feed lists open jobs. The page isn't indexed
  and sends no referrer.
- **Planning** runs when a booking is confirmed or cancelled (`TurnoverPlanningHandler`), every 15 minutes (the
  `turnovers` job, which also covers imported calendars), and when the host opens the schedule. A cancelled stay
  cancels its open cleaning, and a new booking for the same checkout day reopens it.
- **Emails:** one message per cleaner listing new jobs in the next 30 days, and a reminder the day before.

The demo host has two cleaners (Maria Lopes, Tom Reed) and cleaning settings for each published listing.

## AI listing writer

On the **Description** step of the listing editor, hosts choose **Write it for me**: add a few notes in their own
words, pick a tone (Warm, Professional or Lively) and get a title, a description and highlights drafted from the
listing's saved facts (type, rooms, amenities, house rules, check-in times). It uses the configured AI provider and
falls back to a built-in writer when there isn't one or the model fails, so it works offline too.

Nothing is saved until the host clicks **Use both**, **Use title** or **Use description**. Every draft is checked first:
links, emails and phone numbers are removed (bookings and messages stay on StaySphere), limits are enforced, and
warnings flag claims the facts don't support (an amenity the listing doesn't have, "pets welcome" when pets aren't
allowed, more guests than it sleeps). The host's notes are treated as data, not instructions. Hosts get 20 drafts a day.

## Digital check-in

Hosts open **Check-in guide** on a listing (Host → Listings) and write how to get there, how to get in and where to
park, plus the door or lockbox code and Wi-Fi details. The code and Wi-Fi password are **encrypted at rest** (AES-GCM,
key derived from `Secrets:EncryptionKey`) and never appear in logs, audit details or caches (`Cache-Control: no-store`).

Guests with a **confirmed** stay see a Check-in section on the trip page that opens in stages: the exact address,
directions and parking **7 days before check-in**, the door code and Wi-Fi password from **the day before** (UTC)
until checkout. Before that they see when each part unlocks; cancelled stays see nothing. Every reveal of the codes is
audited (`arrival.code_viewed`), and the hourly `arrival-notices` job emails guests arriving today or tomorrow, once.

## Split the cost with friends

On a confirmed trip, **Split the cost** invites up to 9 friends by email. StaySphere splits the total evenly (rounded down
to the cent; the organizer covers the remainder) and each friend pays their part by card under **Split payments** in the
user menu. Friends without an account get an email and find the share waiting after signing up with that address.

- **The booking never depends on friends paying.** The organizer has already paid the whole stay, so the host and the
  dates are safe. As each friend pays, their share is **refunded to the organizer's card** (a "reimbursement" refund on
  the original payment that the host's books never see).
- Shares are computed server-side; a friend can only pay the share sent to their account's email, once. The charge
  attempt id is the provider idempotency key, so a retry can't charge twice; a declined card leaves the share open.
- Charges the provider confirms later, and reimbursements that failed at the provider, are settled by the
  `reconcile-split-payments` job. Unpaid invitations close when the trip is cancelled or 60 days after checkout.
- **Cancellation:** the policy refund is shared in proportion to what everyone paid (each friend's part rounded down,
  the organizer gets the rest). The ledger still records one refund of the policy amount, exactly as for an unsplit trip.

## Group wishlists (plan together, vote live)

Under **Group wishlists** in the user menu, guests create a shared list ("Lisbon in June") and send its **invite link**.
Friends sign in and join; anyone in the group can add listings ("Group wishlist" on any listing page) and vote 👍/👎. The
list ranks places by score and shows who liked what. **Changes appear live** on everyone's open screen.

- Real time without new trust boundaries: after any change the API tells each member's browsers "WishlistChanged"
  through the existing SignalR hub; the browser then re-reads the list through the normal, membership-checked API.
- Only members can see a list (others get 404). The owner can rename it, remove people, delete it and **reset the invite
  link** (the old one stops working). Up to 20 people and 60 places per list; adding a place counts as liking it.
- Your personal hearts are now labelled **Saved** to keep them distinct from group lists.

## Trip planner

Every confirmed, upcoming stay gets a **day-by-day plan** on its trip page: arrival and departure days built around the
listing's check-in and check-out times, morning/afternoon/evening ideas for each full day, the **forecast** when the stay
is within range (indoor ideas on rainy days), and **StaySphere experiences running during the stay** with a one-click
"Book for N" button.

- **With an AI key** the configured model writes more varied, local suggestions; **without one** a rules planner fills the
  days with general ideas and never names places it can't know about.
- The model only gets trip facts (city, dates, times, guests, forecast, available sessions); no booking ids or personal
  data. Its plan is validated: one day per date (missing days come from the rules plan), plain capped text, and an
  experience is linked only if it was offered and runs on that day. Invented "bookings" never become buttons.
- Generated on first view and stored; "Plan again" refreshes it (AI rate limit). Experiences are only included while the
  `Experiences` flag is on. Long stays plan the first ten days.

## Smart pricing for hosts

Hosts open **Listings → Smart pricing** to get a suggested nightly price and weekend adjustment, each with its reasons:

| Factor | Effect |
|---|---|
| Similar places nearby (same city and currency, similar size) | Moves toward their median (half weight with only 3–4 comparables) |
| Search demand (anonymised searches for the city vs the average city) | +4% / +8% when hot, −5% when cold |
| Area bookings (how booked similar places are over the next 30 days) | +4% / +8% when busy, −5% when quiet |
| Reviews (rating vs similar places; no reviews yet) | +5% / −5% |
| Your booking pace (ahead of or behind the area) | ±5% |
| Weekends (do weekends nearby fill better than weekdays?) | Suggests a +10% weekend adjustment |

- A 60-night calendar shows the suggested price per night: weekends adjusted, booked nights marked, unbooked nights in
  the next week discounted 10% as last-minute.
- **Advisory only.** Nothing changes until the host applies it (or edits it first); applying goes through the normal
  pricing rules and is audited. Suggestions never move more than ±40% from the current price.
- Thin data is never treated as a signal: with fewer than 5 upcoming booked nights nearby, bookings don't affect the
  suggestion, and the "why" list says so.
- Deliberately rule-based, not AI: every euro of change is traceable to a named factor. Behind the `DynamicPricing` flag (on by default).

## Review summaries ("What guests say")

Each listing with 3+ reviews gets a digest above its reviews: a two-sentence summary, up to four things **guests love**,
up to three things **worth knowing**, and tags such as *Spotless*, *Quiet* or *Great location*. Guests can filter search
by those tags ("Guests say: Spotless"), and natural-language search maps words like "quiet" or "clean" onto them.

- Built by the `review-insights` background job (every 30 minutes, and right after start-up) for listings whose reviews
  changed — never during a page request.
- **With an AI key** the configured model writes it; **without one** a rules summariser counts what reviews praise and
  criticise and blends in the sub-ratings, wording points honestly ("One guest mentioned…" vs "3 guests mention…").
- Reviews are written by guests, so they are **untrusted model input**: contact details are redacted, names are never
  sent, the model is told to ignore instructions inside reviews, and its output is limited to plain text and the fixed tag list.
  AI-written digests are labelled "AI summary".

## Better-looking demo photos (Gemini, optional)

The seeded listings start with random placeholder photos (picsum.photos). You can replace them once with AI-generated
illustrations that match each listing type (apartment, townhouse, villa, cabin, hotel, unique stay; exterior, living
room, bedroom, kitchen, bathroom) and each experience category:

```bash
export GEMINI_API_KEY=...            # https://aistudio.google.com/apikey — image models need billing enabled
docker compose run --rm -e GEMINI_API_KEY api generate-demo-images --apply
# or, running the API from source:
dotnet run --project src/StaySphere.Api -- generate-demo-images --apply
```

- About **60 images, generated once** (a few cents each, so roughly $1–3 in total depending on current pricing). They are
  stored in Blob Storage (Azurite locally) with a manifest; re-running only generates what's missing (`--force` redoes
  all), so an interrupted run resumes where it stopped. A fresh seed picks the stored images up automatically.
- `--apply` swaps them onto the seeded listings and experiences. **Only placeholder photos are replaced**: anything a
  host uploaded is never touched.
- Every generated image is marked `aiGenerated` and shown with an **"AI illustration"** label, because guests must not
  mistake them for photos of a real place. Real listings should always use the host's own photos.
- Model: `DemoImages:Model` (default `gemini-2.5-flash-image`). Imagen models aren't supported: with an API key the Google
  Gen AI SDK only offers them through Vertex AI. Model names change often, so check Google's image-generation docs.
- Without a key the command exits with an explanation and the placeholders stay.

## Developing locally (hot reload)

**Debugging with breakpoints** (VS Code, Visual Studio or Rider), from the first API call to the last, plus the architecture in simple terms: see **[docs/debugging-guide.md](docs/debugging-guide.md)**.

```bash
cd StaySphere
docker compose up -d sqlserver redis azurite mailpit aspire-dashboard   # dependencies only
dotnet tool restore
dotnet run --project src/StaySphere.Api        # http://localhost:8081; migrates and seeds in Development
cd web/staysphere-web && npm ci && npm run dev # http://localhost:5173 (proxies /api and /hubs)
```

`appsettings.Development.json` points at `localhost` and uses in-memory messaging, local disk storage and SMTP to Mailpit. Override any setting with environment variables, for example `Messaging__Transport=ServiceBus`.

## Tests

| Suite | Command | What it proves |
|---|---|---|
| Unit (336) | `dotnet test tests/StaySphere.UnitTests` | Pricing, cancellation policies, reservation state machine, value objects, validators, PII redaction, request-to-book and payout rules, AI provider selection, agent guardrails (injection detection, output guard, tool budget, circuit breaker) |
| Architecture (6) | `dotnet test tests/StaySphere.ArchitectureTests` | Layer and module boundaries; controllers can't touch the DB; AI tools can't reach infrastructure |
| Integration (217) | `dotnet test tests/StaySphere.IntegrationTests` | Real SQL Server via Testcontainers. **20 concurrent bookings → exactly one wins**; duplicate webhook → one capture; idempotent reservations; hold expiry; refunds through the event pipeline; authorization (403/404); review rules; AI confirmation gate; host accept (capture) / decline (void) / expiry; **concurrent payout requests → exactly one payout**; failed transfers reversed in the ledger; the Agent Framework agent calling real tools through the Gemini SDK and an OpenAI-compatible (Foundry Local) client against stub models; **attack tests** (SQL injection, stored XSS, forged/expired/stale JWTs, mass assignment, path traversal, error disclosure, CORS); a **scripted compromised model** trying to misuse the agents; Google/Microsoft/GitHub sign-in against a fake provider that signs real tokens (login CSRF, tampered tokens, email-based takeover); Turnstile |
| Frontend (112) | `cd web/staysphere-web && npm test` | Components, API client (refresh single-flight, ProblemDetails), card tokenization, keyboard and ARIA behaviour (focus trap, route announcer, combobox) |
| Live AI evals (8) | `STAYSPHERE_LIVE_AI=1 GEMINI_API_KEY=... dotnet test tests/StaySphere.IntegrationTests --filter "FullyQualifiedName~AiAgentLiveEvals"` (skipped otherwise) | The agents against a real model: tool use for search, price and booking, no booking without confirmation, planted injection ignored, no instruction leak, stays on topic |
| Black-box API (9) | `STAYSPHERE_API_URL=http://localhost:5173 dotnet test tests/StaySphere.ApiTests` (stack running; skipped otherwise) | HTTP only, through nginx, referencing nothing but the public contracts: security headers, 401/403/400 problem documents, sign-up → consents, book → pay with an **idempotent replay**, concurrent holds on the same nights → one wins, tampered quote rejected |
| E2E (42) | `npx playwright test` (stack started with `-f docker-compose.e2e.yml`, which scales per-IP rate limits for a one-machine run) | Log in → search → reserve → pay → confirmed; host dashboard; host accepts a booking request and sees payouts; RBAC; mobile smoke; **no axe (WCAG 2.2 AA) violations on 28 pages** and keyboard-only use of the menu, dialogs, combobox and assistant; stored XSS never runs; login never redirects off-site |
| Load (k6) | `docker compose -f docker-compose.yml -f docker-compose.perf.yml up -d --build` then `docker run --rm --network host -v $PWD/tests/perf:/perf grafana/k6:0.57.0 run /perf/browse.js` | Search → listing → quote under ramping load; fails if p95 > 500 ms (reads) / 800 ms (quotes) or errors > 1 %. Weekly in `staysphere-quality.yml` |
| Security (OWASP ZAP) | `staysphere-quality.yml` (weekly / on demand) | Baseline passive scan + AJAX spider through nginx; rules in `tests/security/zap-rules.tsv` fail the build on missing security headers, unsafe cookies or error disclosure |

## Where things are

```
StaySphere/
├── src/
│   ├── StaySphere.Domain/          aggregates, value objects, domain events, pricing & cancellation rules
│   ├── StaySphere.Contracts/       API DTOs and versioned integration events
│   ├── StaySphere.Application/     use-case services, ports, validators, event handlers, AI toolbox
│   ├── StaySphere.Infrastructure/  EF Core, outbox, Service Bus, Redis, Blob, email, payments, external APIs, seeder
│   ├── StaySphere.Api/             controllers, SignalR hub, auth, rate limiting, idempotency, ProblemDetails
│   └── StaySphere.Workers/         outbox publisher, consumers, scheduled jobs
├── tests/                          unit, architecture, integration (Testcontainers)
├── web/staysphere-web/             React SPA + Vitest + Playwright
├── infrastructure/{docker,bicep}/  Dockerfiles, Service Bus emulator config, Azure IaC
└── docs/                           architecture, API, database, deployment, security, AI, ADRs, roadmap
```

## Key design decisions
- **No double booking.** Each reservation writes one row per night. A filtered unique index `(PropertyId, Night) WHERE IsActive = 1` makes overlapping holds impossible across any number of API instances. See [ADR-002](docs/adr/ADR-002-sql-server.md).
- **The server owns money.** `PriceCalculator` computes every price. The quote is HMAC-signed and re-verified when the hold is created. Money uses `decimal` everywhere, and the ledger is append-only with compensating entries for refunds.
- **Idempotency everywhere it matters.** An `Idempotency-Key` header protects reservations, payments, cancellations and refunds. The provider receives its own idempotency key. Webhooks are deduplicated by `(provider, eventId)` and checked with an HMAC signature plus a 5-minute replay window.
- **Outbox + inbox.** Events are written in the same transaction as the state change and published afterwards. Consumers deduplicate per handler. See [ADR-004](docs/adr/ADR-004-service-bus.md).
- **Auth.** Access JWTs last 15 minutes and are kept in memory. The refresh token lives in an HttpOnly, SameSite=Strict cookie that rotates on every use; reusing an old token revokes the whole token family. Accounts lock after 5 failed attempts, and rate limits apply per policy.
- **Request-to-book.** Listings with Instant Book off take requests. The guest's card is *authorized* (not charged) and the dates are blocked. The host has 24 hours to accept, which captures the payment and confirms the stay, or decline, which voids the authorization and frees the dates. Unanswered requests expire automatically, and a guest can withdraw at any time.
- **Messaging.** Real-time chat (SignalR) with typing indicators, read receipts, reporting, and photo/PDF attachments that are stored privately and downloadable only by the two participants.
- **Promotions.** Hosts add automatic discounts (early bird, last minute, long stay, flash sale) to one or all of their listings; admins can run platform-wide ones. The server applies the single best eligible promotion when it prices a stay, so the signed quote and the hold always match.
- **Host payouts.** Earnings become available 24 hours after check-in and are paid out daily per currency, or on demand with "Pay out now". Each payout writes negative `Payout` ledger entries in the same transaction as the payout row. A filtered unique index allows only one payout in flight per host, and a failed transfer is reversed with compensating entries. Locally, payouts go to a simulator (only a masked IBAN is stored; an IBAN ending in `0000` simulates a failed transfer). For real money, set `Payouts:Provider=StripeConnect` and `Payouts:Stripe:SecretKey` (an `sk_test_…` key works end to end in Stripe test mode): hosts then onboard on Stripe's hosted pages (identity and bank details never touch StaySphere, which stores only the `acct_…` id), and each payout is a Stripe Transfer with `Idempotency-Key: payout-{id}`, so retries can't pay twice.
- **Web security.** SQL is only ever issued through EF Core LINQ or parameterised commands, so user input can't change a query. React escapes all rendered text and the app never injects raw HTML; email templates HTML-encode user content. A Content-Security-Policy and the usual security headers are set. The access token is sent as a bearer header, so ordinary API calls aren't exposed to CSRF; the two cookie-based endpoints (refresh, logout) need `SameSite=Strict` *and* a custom header that cross-site pages can't send. JWTs accept one algorithm, and their security stamp is checked on every request, so a password change or suspension ends old sessions within seconds. Uploads are checked by content, re-encoded and size-limited; redirects only go to same-site paths; error responses never include internals. Each of these is covered by an attack test ([security](docs/architecture/05-security.md#attack-tests)).
- **AI safety.** Agents act only through tools that call application services as the signed-in user, with per-turn tool budgets and validated arguments. Tool results reach the model marked as untrusted data, and an output guard strips links, images, invented ids and leaked instructions. PII is redacted before text reaches a model. Bookings and cancellations become a server-side pending action that executes only after the user clicks Confirm. A circuit breaker and daily token budgets fall back to the rule engine, and every turn is traced and audited. A scripted "compromised model" test suite and live evals check these controls. See [AI agents](docs/architecture/06-ai-agents.md).

Full documentation: [docs/](docs/). Rewriting the back end in Python: [FastAPI port guide](docs/python-fastapi-port.md). Implementation notes and deviations from the original design: [ADR-008](docs/adr/ADR-008-implementation-notes.md).
